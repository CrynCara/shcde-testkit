// MenuWatchdog: closes a game that sits idle in the main menu, for test copies of the game. Typical cases: the test
// plugin did not start its run, or the game went back to the menu after a run without quitting. Such a game would
// otherwise keep its memory and its booking until someone stops it by hand.
//
// Only when config Enabled = true (default false). Awake reads the configuration, starts the watchdog thread
// (MenuWatchdog) and creates its own hidden DontDestroyOnLoad GameObject whose Update reports every frame whether
// the main menu is shown. Keyboard or mouse input in this game's window resets the idle time (ResetOnInput).
using System;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;
using Watchdog = Testkit.Harness.MenuWatchdog;

namespace Testkit.MenuWatchdogPlugin
{
    [BepInPlugin(Guid, "Testkit Menu Watchdog", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "xcara.testkit.menuwatchdog";
        public const string Version = "0.1.0";
        private const string Prefix = "TESTKIT ";
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            var enabled = Config.Bind("MenuWatchdog", "Enabled", false,
                "Close the game when it sits idle in the main menu. For test copies of the game; keep false for normal play.");
            var minutes = Config.Bind("MenuWatchdog", "IdleMinutes", 10.0,
                "Idle time in the main menu (minutes) before the game is closed. Must be longer than the time your " +
                "test plugin waits in the menu before it starts (ExampleScenario: up to about 3 minutes).");
            var resetOnInput = Config.Bind("MenuWatchdog", "ResetOnInput", true,
                "Keyboard or mouse input while this game's window is in the foreground resets the idle time, so a " +
                "person using the menu is never thrown out.");
            var force = Config.Bind("MenuWatchdog", "ForceAfterSeconds", 120,
                "If the game is still running this many seconds after the close, end the process. 0 = never.");

            if (!enabled.Value)
            {
                Log.LogInfo(Prefix + "menu watchdog: disabled (set [MenuWatchdog] Enabled = true to use it).");
                return;
            }
            if (!(minutes.Value > 0) || minutes.Value > 24 * 60)
            {
                Log.LogError(Prefix + "menu watchdog: IdleMinutes must be between 0 and 1440 (is " + minutes.Value + "); not started.");
                return;
            }
            Watchdog.Log = text => Log.LogInfo(Prefix + text);
            Watchdog.Start(TimeSpan.FromMinutes(minutes.Value), TimeSpan.FromSeconds(Math.Max(0, force.Value)), resetOnInput.Value);
            var holder = new GameObject("Testkit.MenuWatchdog") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(holder);
            holder.AddComponent<Observer>();
        }
    }

    internal sealed class Observer : MonoBehaviour
    {
        private void Update() => Watchdog.Observe();
    }
}
