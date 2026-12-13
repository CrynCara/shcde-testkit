// Closes a test game that is stuck: idle in the main menu, or in a mission whose game time does not advance.
// Linked into mods/MenuWatchdog as well, so that plugin needs no harness DLL.
//
//   Start(options) once, then Observe() every frame on the Unity thread (Update or an APIShared before-render
//   registration). Observe only records what the game shows; the decision runs on a background thread, because a
//   game without window focus may stop calling Update (no runInBackground) and must still be closed.
//
//   - Main menu (MenuLimit): every front-end screen without a mission counts (main menu, skirmish lobby,
//     options ...): a run that failed while setting up a skirmish leaves the game in the lobby.
//   - Stalled mission (StallLimit): outside the front end, and no simulation tick for StallGrace. Needs a tick
//     feed: call UseTickFeed() once a tick callback is registered, then NoteTick() from that callback. Without a
//     feed this check stays off (no ticks would look like a stall). Loading a map counts towards the limit, and so
//     do the pause menu and a briefing nobody closes: in a test copy all of these mean "stuck".
//   - With ResetOnInput, keyboard or mouse input while this game's window is in the foreground resets both times,
//     so a person using the game is never thrown out.
//   - At a limit: Application.Quit on the next frame; if no frame comes within QuitGrace (game paused in the
//     background), the main window gets a close message instead (like game-stop.ps1).
//   - ForceAfter after that (if greater than zero) the process is ended: the game did not exit. A separate helper
//     process started with the quit does this, because a game that hangs while shutting down may stop this thread.
//   - "Mission" means a mission scene (skirmish, campaign, tutorial); the intro and story videos do not count.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Testkit.Harness
{
    public sealed class WatchdogOptions
    {
        /// <summary>Idle time in the main menu before the game is closed; zero or less turns this check off.</summary>
        public TimeSpan MenuLimit { get; set; } = TimeSpan.FromMinutes(10);
        /// <summary>Time in a mission without game time before the game is closed; zero or less turns this check off.</summary>
        public TimeSpan StallLimit { get; set; } = TimeSpan.Zero;
        /// <summary>Time after the quit before the process is ended; zero or less never ends it.</summary>
        public TimeSpan ForceAfter { get; set; } = TimeSpan.FromMinutes(2);
        /// <summary>Keyboard or mouse input in this game's foreground window resets the times.</summary>
        public bool ResetOnInput { get; set; } = true;
    }

    public static class MenuWatchdog
    {
        /// <summary>Time after the quit request before the window gets a close message when no frame quit the game.</summary>
        public static readonly TimeSpan QuitGrace = TimeSpan.FromSeconds(10);
        /// <summary>Input younger than this counts as "someone uses the game".</summary>
        public static readonly TimeSpan InputWindow = TimeSpan.FromSeconds(2);
        /// <summary>A mission without a tick for this long counts as stalled (the stall time then starts).</summary>
        public static readonly TimeSpan StallGrace = TimeSpan.FromSeconds(5);

        private static readonly object Gate = new object();
        private static WatchdogOptions _options;
        private static MenuIdleClock _menuClock, _stallClock;
        private static Thread _thread;
        private static Stopwatch _time;
        private static volatile bool _inMenu, _inMission, _briefing, _quitPending, _tickFeed;
        private static volatile string _scene = "unknown";
        private static long _lastFrameTicks = -1, _lastTickTicks = -1;
        private static TimeSpan _quitAt, _missionSince;
        private static bool _quitRequested, _closeSent, _forced, _wasInMission, _toldMenu, _toldStall;

        /// <summary>Optional log callback (may be called from a background thread).</summary>
        public static Action<string> Log { get; set; }

        public static bool Running => _thread != null;

        /// <summary>Starts the watchdog once; later calls are ignored.</summary>
        public static void Start(WatchdogOptions options)
        {
            options = options ?? new WatchdogOptions();
            lock (Gate)
            {
                if (_thread != null) return;
                _options = options;
                if (options.MenuLimit > TimeSpan.Zero) _menuClock = new MenuIdleClock(options.MenuLimit, TimeSpan.Zero);
                if (options.StallLimit > TimeSpan.Zero) _stallClock = new MenuIdleClock(options.StallLimit, TimeSpan.Zero);
                if (_menuClock == null && _stallClock == null) return;
                _time = Stopwatch.StartNew();
                _thread = new Thread(Loop) { IsBackground = true, Name = "Testkit.MenuWatchdog" };
                _thread.Start();
            }
            Tell("started: closes the game after " +
                 (_menuClock != null ? Minutes(options.MenuLimit) + " idle in the main menu" : "") +
                 (_menuClock != null && _stallClock != null ? " or " : "") +
                 (_stallClock != null ? Minutes(options.StallLimit) + " in a mission without game time" : "") +
                 (options.ResetOnInput ? " (input in the game window resets the time)" : "") +
                 (options.ForceAfter > TimeSpan.Zero ? "; ends the process " + Seconds(options.ForceAfter) + " later if it is still running." : "."));
        }

        /// <summary>Turns the stalled-mission check on; call once a tick callback that calls NoteTick is registered.</summary>
        public static void UseTickFeed()
        {
            if (_tickFeed) return;
            _tickFeed = true;
            if (_stallClock != null) Tell("simulation ticks available; stalled missions are detected.");
        }

        /// <summary>Call from a simulation tick callback (any thread). Cheap.</summary>
        public static void NoteTick()
        {
            var time = _time;
            if (time != null) Interlocked.Exchange(ref _lastTickTicks, time.Elapsed.Ticks);
        }

        /// <summary>Call every frame on the Unity thread.</summary>
        public static void Observe()
        {
            if (_thread == null) return;
            _inMenu = GameScreens.FrontEndShown();
            bool inMission = GameScreens.MissionScene();
            if (inMission != _inMission) _scene = GameScreens.SceneName();
            _inMission = inMission;
            _briefing = inMission && GameScreens.BriefingShown();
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
            if (_quitRequested)
            {
                AfterQuit(now);
                return;
            }
            bool inMenu = _inMenu, inMission = _inMission;
            bool userActive = _options.ResetOnInput && UserUsesThisGame();

            if (!inMenu) _toldMenu = false;
            if (_menuClock != null)
            {
                var action = _menuClock.Update(now, inMenu, userActive);
                if (action == MenuIdleAction.Started && !_toldMenu)
                {
                    _toldMenu = true; // once per stay in the menu; restarts after input are not logged again
                    Tell("main menu idle; closing the game in " + Minutes(_menuClock.Limit) + " unless it leaves the menu or gets input.");
                }
                else if (action == MenuIdleAction.Quit)
                {
                    RequestQuit(now, "main menu idle for " + Minutes(_menuClock.Limit));
                    return;
                }
            }

            if (inMission && !_wasInMission) _missionSince = now;
            _wasInMission = inMission;
            if (_stallClock == null || !_tickFeed) return;
            long lastTick = Interlocked.Read(ref _lastTickTicks);
            TimeSpan sinceProgress = now - (lastTick > _missionSince.Ticks ? TimeSpan.FromTicks(lastTick) : _missionSince);
            bool stalled = inMission && sinceProgress >= StallGrace;
            if (!stalled) _toldStall = false;
            var stall = _stallClock.Update(now, stalled, userActive);
            if (stall == MenuIdleAction.Started && !_toldStall)
            {
                _toldStall = true;
                Tell("no game time for " + Seconds(StallGrace) + " in scene " + _scene + State() + "; closing the game in " +
                     Minutes(_stallClock.Limit) + " unless game time advances or it gets input.");
            }
            else if (stall == MenuIdleAction.Quit)
                RequestQuit(now, "no game time for " + Minutes(_stallClock.Limit) + " in scene " + _scene + State());
        }

        private static string State() => (_briefing ? ", briefing shown" : "") +
            (Interlocked.Read(ref _lastTickTicks) < 0 ? ", no tick seen yet" : "");

        private static void RequestQuit(TimeSpan now, string why)
        {
            Tell(why + "; closing the game.");
            _quitRequested = true;
            _quitAt = now;
            _quitPending = true;
            EndProcessIfStillRunningAfter(_options.ForceAfter);
        }

        private static int _reaperStarted;

        /// <summary>
        /// Starts a small hidden helper process that ends this game if it is still running <paramref name="after"/>
        /// from now. Call right before or after quitting: a modded game can hang while it shuts down, and then its own
        /// threads (this watchdog too) may stop. The helper checks the process start time, so a new process that got
        /// the same id is never touched. Only the first call starts a helper; zero or less does nothing.
        /// </summary>
        public static void EndProcessIfStillRunningAfter(TimeSpan after)
        {
            if (after <= TimeSpan.Zero || Interlocked.Exchange(ref _reaperStarted, 1) == 1) return;
            try
            {
                var self = Process.GetCurrentProcess();
                int pid = self.Id;
                long started = self.StartTime.ToFileTimeUtc();
                int seconds = (int)Math.Ceiling(after.TotalSeconds);
                string script =
                    "Wait-Process -Id " + pid + " -Timeout " + seconds + " -ErrorAction SilentlyContinue; " +
                    "$p = Get-Process -Id " + pid + " -ErrorAction SilentlyContinue; " +
                    "if ($p -and $p.StartTime.ToFileTimeUtc() -eq " + started + ") { Stop-Process -Id " + pid + " -Force }";
                var info = new ProcessStartInfo(
                    System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"" + script + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                Process.Start(info);
                Tell("a helper process ends the game if it still runs " + Seconds(after) + " after the quit.");
            }
            catch (Exception e) { Tell("could not start the helper process (" + e.Message + ")."); }
        }

        private static void AfterQuit(TimeSpan now)
        {
            if (!_closeSent && now - _quitAt >= QuitGrace)
            {
                _closeSent = true;
                // A frame after the request has called Application.Quit; shutting down a modded game takes a while,
                // so only a game that rendered no frame (paused in the background) gets the close message.
                if (Interlocked.Read(ref _lastFrameTicks) < _quitAt.Ticks)
                {
                    Tell("no frame since the quit request (game paused?); sending a close message to the main window.");
                    Process.GetCurrentProcess().CloseMainWindow();
                }
            }
            if (_forced || _options.ForceAfter <= TimeSpan.Zero || now - _quitAt < _options.ForceAfter) return;
            _forced = true;
            Tell("the game is still running " + Seconds(_options.ForceAfter) + " after the quit; ending the process.");
            Process.GetCurrentProcess().Kill();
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
            try { Log?.Invoke("watchdog: " + text); }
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
