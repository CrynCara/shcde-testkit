// Closes a game that sits idle in the main menu, for example a test copy whose test plugin did not start, or a game
// that went back to the menu after a run without quitting. Linked into mods/MenuWatchdog as well, so that plugin
// needs no harness DLL.
//
//   Start(...) once, then Observe() every frame on the Unity thread (Update or an APIShared before-render
//   registration). Observe only records whether the main menu is shown; the decision runs on a background thread,
//   because a game without window focus may stop calling Update (no runInBackground) and must still be closed.
//
//   - "Main menu" means every front-end screen without a mission (main menu, skirmish lobby, options ...): a run
//     that failed while setting up a skirmish leaves the game in the lobby.
//   - Idle time: main menu shown and nobody using the game. With ResetOnInput, keyboard or mouse input while this
//     game's window is in the foreground resets it, so a person sitting in the menu is never thrown out.
//   - At Limit: Application.Quit on the next frame; if no frame comes within QuitGrace (game paused in the
//     background), the main window gets a close message instead (like game-stop.ps1).
//   - ForceAfter after that (if greater than zero) the process is ended: the game did not exit.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Testkit.Harness
{
    public static class MenuWatchdog
    {
        /// <summary>Time after the quit request before the window gets a close message when no frame quit the game.</summary>
        public static readonly TimeSpan QuitGrace = TimeSpan.FromSeconds(10);
        /// <summary>Input younger than this counts as "someone uses the game".</summary>
        public static readonly TimeSpan InputWindow = TimeSpan.FromSeconds(2);

        private static readonly object Gate = new object();
        private static MenuIdleClock _clock;
        private static bool _resetOnInput;
        private static Thread _thread;
        private static Stopwatch _time;
        private static volatile bool _inMenu, _quitPending;
        private static long _lastFrameTicks = -1;
        private static TimeSpan _quitAt;
        private static bool _closeSent, _toldIdle;

        /// <summary>Optional log callback (may be called from a background thread).</summary>
        public static Action<string> Log { get; set; }

        public static bool Running => _thread != null;
        public static TimeSpan Limit => _clock?.Limit ?? TimeSpan.Zero;

        /// <summary>Starts the watchdog once; later calls are ignored.</summary>
        /// <param name="limit">Idle time in the main menu before the game is closed (greater than zero).</param>
        /// <param name="forceAfter">Time after the quit before the process is ended; zero or less never ends it.</param>
        /// <param name="resetOnInput">Keyboard or mouse input in this game's foreground window resets the idle time.</param>
        public static void Start(TimeSpan limit, TimeSpan forceAfter, bool resetOnInput)
        {
            lock (Gate)
            {
                if (_thread != null) return;
                _clock = new MenuIdleClock(limit, forceAfter);
                _resetOnInput = resetOnInput;
                _time = Stopwatch.StartNew();
                _thread = new Thread(Loop) { IsBackground = true, Name = "Testkit.MenuWatchdog" };
                _thread.Start();
            }
            Tell("started: closes the game after " + Minutes(limit) + " idle in the main menu" +
                 (resetOnInput ? " (input in the game window resets the time)" : "") +
                 (forceAfter > TimeSpan.Zero ? "; ends the process " + Seconds(forceAfter) + " later if it is still running." : "."));
        }

        /// <summary>Call every frame on the Unity thread.</summary>
        public static void Observe()
        {
            if (_thread == null) return;
            _inMenu = GameScreens.FrontEndShown();
            Interlocked.Exchange(ref _lastFrameTicks, _time.Elapsed.Ticks);
            if (!_quitPending) return;
            _quitPending = false;
            Tell("Application.Quit");
            UnityEngine.Application.Quit();
        }

        private static void Loop()
        {
            while (true)
            {
                try { Check(); }
                catch (Exception e) { Tell("check failed: " + e.Message); }
                Thread.Sleep(500);
            }
        }

        private static void Check()
        {
            TimeSpan now = _time.Elapsed;
            bool inMenu = _inMenu;
            bool userActive = _resetOnInput && UserUsesThisGame();
            if (!inMenu) _toldIdle = false;
            switch (_clock.Update(now, inMenu, userActive))
            {
                case MenuIdleAction.Started:
                    // Once per stay in the menu; restarts after input are not logged again.
                    if (_toldIdle) break;
                    _toldIdle = true;
                    Tell("main menu idle; closing the game in " + Minutes(_clock.Limit) + " unless it leaves the menu or gets input.");
                    break;
                case MenuIdleAction.Quit:
                    Tell("main menu idle for " + Minutes(_clock.Limit) + "; closing the game.");
                    _quitAt = now;
                    _quitPending = true;
                    break;
                case MenuIdleAction.Force:
                    Tell("the game is still running " + Seconds(_clock.ForceAfter) + " after the quit; ending the process.");
                    Process.GetCurrentProcess().Kill();
                    break;
            }
            if (!_clock.QuitRequested || _closeSent || now - _quitAt < QuitGrace) return;
            _closeSent = true;
            // A frame after the request has called Application.Quit; shutting down a modded game takes a while,
            // so only a game that rendered no frame (paused in the background) gets the close message.
            if (Interlocked.Read(ref _lastFrameTicks) >= _quitAt.Ticks) return;
            Tell("no frame since the quit request (game paused?); sending a close message to the main window.");
            Process.GetCurrentProcess().CloseMainWindow();
        }

        // Keyboard or mouse input in the last InputWindow while a window of this process is in the foreground.
        private static bool UserUsesThisGame()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            GetWindowThreadProcessId(foreground, out uint pid);
            if (pid != (uint)Process.GetCurrentProcess().Id) return false;
            var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
            if (!GetLastInputInfo(ref info)) return false;
            uint idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
            return idleMs < InputWindow.TotalMilliseconds;
        }

        private static void Tell(string text)
        {
            try { Log?.Invoke("menu watchdog: " + text); }
            catch (Exception) { /* logging must never stop the watchdog */ }
        }

        private static string Minutes(TimeSpan t) => t.TotalMinutes >= 1 && t.Seconds == 0 ? (int)t.TotalMinutes + " min" : (int)t.TotalSeconds + " s";
        private static string Seconds(TimeSpan t) => (int)t.TotalSeconds + " s";

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    }
}
