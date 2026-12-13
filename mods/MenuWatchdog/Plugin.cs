// MenuWatchdog: closes a stuck test game. Typical cases: the test plugin did not start its run, the game went
// back to the menu after a run without quitting, or a mission stopped getting game time (a screen nobody closes, a
// freeze). Such a game would otherwise keep its memory and its booking until someone stops it by hand.
//
// Only when config Enabled = true (default false). Awake reads the configuration, starts the watchdog thread
// (Testkit.Harness.MenuWatchdog) and creates its own hidden DontDestroyOnLoad GameObject whose Update reports every
// frame what the game shows. The stalled-mission check gets its ticks from APIShared (SimulationTickEvents); the
// APIShared calls sit in TickFeed so the menu check works without it. Keyboard or mouse input in this game's window
// resets the times (ResetOnInput).
using System;
using System.Runtime.CompilerServices;
using APIShared;
using APIShared.Simulation;
using BepInEx;
using BepInEx.Logging;
using Testkit.Harness;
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
                "Close the game when it sits idle in the main menu or its mission gets no game time. For test copies of the game; keep false for normal play.");
            var minutes = Config.Bind("MenuWatchdog", "IdleMinutes", 10.0,
                "Idle time in the main menu (minutes) before the game is closed; 0 = off. Must be longer than the time your " +
                "test plugin waits in the menu before it starts (ExampleScenario: up to about 3 minutes).");
            var resetOnInput = Config.Bind("MenuWatchdog", "ResetOnInput", true,
                "Keyboard or mouse input while this game's window is in the foreground resets the idle time, so a " +
                "person using the menu is never thrown out.");
            var stall = Config.Bind("MenuWatchdog", "StallMinutes", 10.0,
                "Time in a mission without game time (minutes) before the game is closed, for example when it waits " +
                "for a screen nobody closes or froze. Counts the pause menu and map loading too. 0 = off. Needs APIShared " +
                "(simulation ticks); without it this check stays off.");
            var force = Config.Bind("MenuWatchdog", "ForceAfterSeconds", 120,
                "If the game is still running this many seconds after the close, end the process. 0 = never.");

            if (!enabled.Value)
            {
                Log.LogInfo(Prefix + "watchdog: disabled (set [MenuWatchdog] Enabled = true to use it).");
                return;
            }
            if (minutes.Value < 0 || minutes.Value > 24 * 60 || stall.Value < 0 || stall.Value > 24 * 60)
            {
                Log.LogError(Prefix + "watchdog: IdleMinutes and StallMinutes must be between 0 and 1440; not started.");
                return;
            }
            Watchdog.Log = text => Log.LogInfo(Prefix + text);
            Watchdog.Start(new WatchdogOptions
            {
                MenuLimit = TimeSpan.FromMinutes(minutes.Value),
                StallLimit = TimeSpan.FromMinutes(stall.Value),
                ForceAfter = TimeSpan.FromSeconds(Math.Max(0, force.Value)),
                ResetOnInput = resetOnInput.Value,
            });
            if (!Watchdog.Running) { Log.LogInfo(Prefix + "watchdog: both limits are 0; nothing to do."); return; }
            var holder = new GameObject("Testkit.MenuWatchdog") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(holder);
            holder.AddComponent<Observer>();
            if (stall.Value > 0) TryTickFeed();
        }

        // APIShared is optional: if it is missing, loading TickFeed fails here and only the menu check runs.
        private static void TryTickFeed()
        {
            try { TickFeed.Start(Guid); }
            catch (Exception e) { Log.LogWarning(Prefix + "watchdog: APIShared not available, stalled missions are not detected (" + e.GetType().Name + ")."); }
        }
    }

    internal static class TickFeed
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Start(string guid)
        {
            ApiShared.ForMod(guid).WhenReady(_ =>
            {
                // May run on any thread; the tick callback runs on the simulation thread and only writes a timestamp.
                if (SimulationTickEvents.TryRegister(guid, "watchdog-tick", __ => Watchdog.NoteTick(), out string reason))
                    Watchdog.UseTickFeed();
                else
                    Plugin.Log.LogWarning("TESTKIT watchdog: simulation ticks unavailable, stalled missions are not detected: " + reason);
            });
        }
    }

    internal sealed class Observer : MonoBehaviour
    {
        private void Update() => Watchdog.Observe();
    }
}
