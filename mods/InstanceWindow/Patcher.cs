using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BepInEx.Logging;
using Mono.Cecil;

namespace Testkit.InstanceWindow
{
    /// <summary>
    /// A game instance gets its own product name ("...Edit_K1", see game-instance.ps1) so its registry key and
    /// LocalLow folder are separate. Unity titles the window with that name. UU-ImGUI (Script Extender) finds the
    /// game window only by the exact title "Stronghold Crusader Definitive Edition" and otherwise gets no HWND
    /// (D3D11 error, no ImGui overlay). This patcher sets the title back before the plugins load.
    /// In the original game folder the title already matches and nothing is changed.
    /// </summary>
    public static class Patcher
    {
        public const string OriginalTitle = "Stronghold Crusader Definitive Edition";
        const string Prefix = "Stronghold Crusader";
        static readonly ManualLogSource Log = Logger.CreateLogSource("InstanceWindow");

        public static IEnumerable<string> TargetDLLs { get; } = new string[0];
        public static void Patch(AssemblyDefinition assembly) { }

        public static void Finish()
        {
            // the window may not exist yet: look in the background for up to 60 s
            var t = new Thread(() =>
            {
                string msg = null;
                for (int i = 0; i < 1200 && msg == null; i++)
                {
                    if (!TryFix(out msg)) { msg = null; Thread.Sleep(50); }
                }
                // Between preloader and chainloader no disk log listener exists and messages would be lost:
                // report once the chainloader's LogOutput.log listener is attached (up to 60 s more).
                for (int i = 0; i < 600 && !HasDiskListener(); i++) Thread.Sleep(100);
                if (msg != null) Log.LogInfo(msg);
                else Log.LogWarning("no game window found within 60 s; title left unchanged.");
            }) { IsBackground = true, Name = "InstanceWindow" };
            t.Start();
        }

        static bool HasDiskListener()
        {
            try { foreach (var l in Logger.Listeners) if (l is DiskLogListener) return true; } catch { }
            return false;
        }

        // true when the window has the original title (now or after renaming it); msg says what happened
        static bool TryFix(out string msg)
        {
            msg = null;
            uint pid = (uint)Process.GetCurrentProcess().Id;
            IntPtr found = IntPtr.Zero; string title = null;
            EnumWindows((h, l) =>
            {
                GetWindowThreadProcessId(h, out uint p);
                if (p != pid) return true;
                var cls = new StringBuilder(256); GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() != "UnityWndClass") return true;
                var sb = new StringBuilder(GetWindowTextLength(h) + 1); GetWindowText(h, sb, sb.Capacity);
                if (!sb.ToString().StartsWith(Prefix, StringComparison.Ordinal)) return true;
                found = h; title = sb.ToString();
                return false;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero) return false;
            if (title == OriginalTitle) { msg = "window title is already the original; nothing to do."; return true; }
            bool ok = SetWindowText(found, OriginalTitle);
            msg = ok ? $"window title '{title}' -> '{OriginalTitle}'" : $"could not rename window '{title}' (error {Marshal.GetLastWin32Error()})";
            return true;
        }

        delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetWindowText(IntPtr h, string s);
    }
}
