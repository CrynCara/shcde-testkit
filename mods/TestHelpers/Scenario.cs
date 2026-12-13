// Run frame for an in-game test: everything around the Automation steps that every test plugin needs.
//
//   Scenario.Launch(...) from the plugin's Awake:
//   1. waits until APIShared is ready and registers one before-render callback (Unity thread, every frame);
//   2. waits for the main menu (front-end scene, menu shown, no intro video), then MenuDelay more;
//   3. starts the Automation run; while APIShared still refuses (services not ready) it retries until StartBudget;
//   4. watchdog: after GlobalTimeout (wall clock) the run is cancelled, so a hanging step cannot block forever;
//   5. every frame: Application.runInBackground (optional; the game resets it while loading a map) and AudioMute
//      (optional);
//   6. on completion: TestReport.Summarize (checks that never reported count as FAIL), then your callback;
//      with QuitWhenDone the game also quits when the run could not be started at all, and a helper process
//      ends it if it still runs EndHungQuitAfter later (a modded game can hang while it shuts down);
//   7. optional MenuWatchdog (MenuIdleLimit, StallLimit): closes the game when it sits idle in the main menu or
//      its mission stops getting game time;
//   8. optional CloseLateBriefing: a briefing screen that shows up while the run is active is closed (the
//      simulation waits for it otherwise).
//
// The start does not use Update of a plugin MonoBehaviour: Script Extender destroys early plugin components
// during startup, so only the APIShared before-render registration is reliable.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using APIShared;
using APIShared.Automation;
using APIShared.Presentation;
using BepInEx.Logging;

namespace Testkit.Harness
{
    public sealed class ScenarioOptions
    {
        /// <summary>Short name without spaces: used for registrations and the "TESTKIT &lt;name&gt;:" log prefix.</summary>
        public string Name { get; set; } = "scenario";
        /// <summary>Pause after the main menu is shown, before the run starts.</summary>
        public TimeSpan MenuDelay { get; set; } = TimeSpan.FromSeconds(5);
        /// <summary>How long Automation.Start may be retried after the main menu.</summary>
        public TimeSpan StartBudget { get; set; } = TimeSpan.FromMinutes(3);
        /// <summary>Wall-clock limit for the whole run from its start; zero or less disables the watchdog.</summary>
        public TimeSpan GlobalTimeout { get; set; } = TimeSpan.FromMinutes(30);
        /// <summary>Quit the game after the result (pass, fail or cancel).</summary>
        public bool QuitWhenDone { get; set; }
        /// <summary>
        /// With QuitWhenDone: end the process if the game is still running this long after the quit (a modded game can
        /// hang while it shuts down). A separate helper process does this. Zero or less turns it off.
        /// </summary>
        public TimeSpan EndHungQuitAfter { get; set; } = TimeSpan.FromMinutes(2);
        /// <summary>Keep the game running without window focus (needed for several game instances side by side).</summary>
        public bool RunInBackground { get; set; } = true;
        /// <summary>Silence the game in this process (see AudioMute).</summary>
        public bool Mute { get; set; }
        /// <summary>
        /// Close the game when it sits idle in the main menu this long (MenuWatchdog), for example after the run
        /// went back to the menu without quitting. Zero (default) disables it. Must be longer than MenuDelay plus
        /// StartBudget. Input in the game window resets the idle time.
        /// </summary>
        public TimeSpan MenuIdleLimit { get; set; } = TimeSpan.Zero;
        /// <summary>
        /// Close the game when a mission gets no game time this long (MenuWatchdog), for example when it waits for
        /// a screen nobody closes. Zero (default) disables it. Input in the game window resets the time.
        /// </summary>
        public TimeSpan StallLimit { get; set; } = TimeSpan.Zero;
        /// <summary>Close a briefing screen that has been shown for LateBriefingDelay while the run is active.</summary>
        public bool CloseLateBriefing { get; set; }
        /// <summary>How long a briefing may stay before CloseLateBriefing closes it (your own step may close it first).</summary>
        public TimeSpan LateBriefingDelay { get; set; } = TimeSpan.FromSeconds(3);
        /// <summary>Names of the checks this test reports, in order. Unreported checks count as FAIL.</summary>
        public IEnumerable<string> Checks { get; set; } = Enumerable.Empty<string>();
    }

    public sealed class Scenario
    {
        /// <summary>Owner GUID for APIShared registrations made by the harness itself.</summary>
        public const string HarnessGuid = "xcara.testkit.harness";

        private readonly ModApiClient _api;
        private readonly ScenarioOptions _options;
        private readonly Func<Scenario, IEnumerable<AutomationStep>> _steps;
        private readonly Action<Scenario, AutomationResult> _completed;
        private IUiFrameWorkRegistration _frame;
        private Stopwatch _menuClock, _runClock;
        private bool _starting, _cancelRequested;
        private Stopwatch _briefingClock;

        private Scenario(ModApiClient api, ManualLogSource log, ScenarioOptions options,
            Func<Scenario, IEnumerable<AutomationStep>> steps, Action<Scenario, AutomationResult> completed)
        {
            _api = api;
            Log = log;
            _options = options;
            _steps = steps;
            _completed = completed;
            RunId = Guid.NewGuid();
            Prefix = "TESTKIT " + options.Name + ": ";
            Report = new TestReport(log.LogInfo, RunId.ToString("N"), options.Checks);
        }

        public Guid RunId { get; }
        public ManualLogSource Log { get; }
        /// <summary>Result protocol of this run; its run id is the Automation run id.</summary>
        public TestReport Report { get; }
        /// <summary>The Automation run once it has started, else null.</summary>
        public AutomationRun Run { get; private set; }
        public bool Finished { get; private set; }
        public bool TimedOut { get; private set; }
        public string Prefix { get; }

        /// <summary>Logs "TESTKIT &lt;name&gt;: text"; test_results.py lists these lines.</summary>
        public void Info(string text) => Log.LogInfo(Prefix + text);
        public void Warn(string text) => Log.LogWarning(Prefix + text);
        public void Error(string text) => Log.LogError(Prefix + text);

        /// <summary>
        /// Prepares the run; call once from the plugin's Awake after the configuration has been validated.
        /// <paramref name="steps"/> is called once, on the Unity thread, right before the run starts.
        /// </summary>
        public static Scenario Launch(ModApiClient api, ManualLogSource log, ScenarioOptions options,
            Func<Scenario, IEnumerable<AutomationStep>> steps, Action<Scenario, AutomationResult> completed = null)
        {
            if (api == null) throw new ArgumentNullException(nameof(api));
            if (log == null) throw new ArgumentNullException(nameof(log));
            if (steps == null) throw new ArgumentNullException(nameof(steps));
            options = options ?? new ScenarioOptions();
            if (string.IsNullOrWhiteSpace(options.Name) || options.Name.Any(char.IsWhiteSpace))
                throw new ArgumentException("ScenarioOptions.Name must be non-empty and without spaces.", nameof(options));

            var scenario = new Scenario(api, log, options, steps, completed);
            if (options.Mute) AudioMute.Log = text => log.LogInfo(scenario.Prefix + text);
            if (options.MenuIdleLimit > TimeSpan.Zero && options.MenuIdleLimit <= options.MenuDelay + options.StartBudget)
                throw new ArgumentException("ScenarioOptions.MenuIdleLimit must be longer than MenuDelay plus StartBudget.", nameof(options));
            if (options.MenuIdleLimit > TimeSpan.Zero || options.StallLimit > TimeSpan.Zero)
            {
                MenuWatchdog.Log = text => log.LogInfo(scenario.Prefix + text);
                MenuWatchdog.Start(new WatchdogOptions { MenuLimit = options.MenuIdleLimit, StallLimit = options.StallLimit });
            }
            api.WhenReady(scenario.OnApiReady); // may run on any thread: only register the frame callback here
            return scenario;
        }

        private void OnApiReady(ModApiClient api)
        {
            try
            {
                if (!api.Ui.TryRegisterBeforeRender(_options.Name + "-frame", OnFrame, out _frame, out string reason))
                {
                    Error("no Unity frame callback available, nothing started: " + reason);
                    return;
                }
                _frame.SetContinuous(true);
                if (_options.StallLimit > TimeSpan.Zero)
                {
                    // Simulation thread: only a timestamp is written.
                    if (APIShared.Simulation.SimulationTickEvents.TryRegister(HarnessGuid, _options.Name + "-watchdog-tick",
                            _ => MenuWatchdog.NoteTick(), out string tickReason))
                        MenuWatchdog.UseTickFeed();
                    else
                        Warn("simulation ticks unavailable, stalled missions are not detected: " + tickReason);
                }
                Info("waiting for the main menu.");
            }
            catch (Exception e)
            {
                Error("initialization failed: " + e);
            }
        }

        // Unity thread, every rendered frame.
        private void OnFrame()
        {
            if (_options.RunInBackground && !UnityEngine.Application.runInBackground) UnityEngine.Application.runInBackground = true;
            if (_options.Mute) AudioMute.Tick();
            MenuWatchdog.Observe();
            if (Finished) return;
            if (_options.CloseLateBriefing && Run != null) CloseLateBriefing();
            if (Run == null) TryStart();
            else Watch();
        }

        private void TryStart()
        {
            if (_menuClock == null)
            {
                if (!MainMenuShown()) return;
                _menuClock = Stopwatch.StartNew();
                Info("main menu is shown; starting in " + _options.MenuDelay.TotalSeconds + " s.");
                return;
            }
            if (_menuClock.Elapsed < _options.MenuDelay || _starting) return;

            _starting = true;
            try
            {
                Run = _api.Automation.Start(RunId, _steps(this), Log, OnCompleted, _options.QuitWhenDone);
                _runClock = Stopwatch.StartNew();
                Info("run " + RunId.ToString("N") + " started.");
            }
            catch (Exception e)
            {
                // Start throws while APIShared services are not ready yet: retry for a while, then give up once.
                if (_menuClock.Elapsed < _options.MenuDelay + _options.StartBudget) return;
                Finished = true;
                Error("the Automation run could not be started within " + (int)_options.StartBudget.TotalSeconds + " s: " + e);
                Report.Summarize(false, "not started");
                if (_options.QuitWhenDone)
                {
                    Info("quitting the game (QuitWhenDone).");
                    GuardQuit();
                    UnityEngine.Application.Quit();
                }
            }
            finally { _starting = false; }
        }

        private void CloseLateBriefing()
        {
            if (!BriefingShown()) { _briefingClock = null; return; }
            if (_briefingClock == null) { _briefingClock = Stopwatch.StartNew(); return; }
            if (_briefingClock.Elapsed < _options.LateBriefingDelay) return;
            _briefingClock = null;
            if (GameScreens.TryCloseBriefing()) Info("closed a briefing screen that was still open (CloseLateBriefing).");
        }

        private void Watch()
        {
            if (_cancelRequested || _options.GlobalTimeout <= TimeSpan.Zero || _runClock.Elapsed < _options.GlobalTimeout) return;
            _cancelRequested = true;
            TimedOut = true;
            Error("global time limit of " + _options.GlobalTimeout.TotalMinutes + " min reached; cancelling the run.");
            try { Run.Cancel(); }
            catch (Exception e) { Error("cancel failed: " + e); }
        }

        private void OnCompleted(AutomationResult result)
        {
            if (Finished) return;
            Finished = true;
            try
            {
                string text = result.Status + " in step " + result.Step + (TimedOut ? " (global time limit)" : "") +
                              (string.IsNullOrEmpty(result.Detail) ? "" : ": " + FirstLine(result.Detail));
                bool passed = Report.Summarize(result.Status == AutomationStatus.Passed && !TimedOut, text);
                Info("run " + RunId.ToString("N") + " finished: " + (passed ? "PASS" : "FAIL") + " (" + text + ")");
            }
            catch (Exception e) { Error("summary failed: " + e); }
            try { _completed?.Invoke(this, result); }
            catch (Exception e) { Error("completion callback failed: " + e); }
            if (_options.QuitWhenDone) GuardQuit(); // APIShared quits the game after this callback
        }

        // The game may hang while it shuts down; a helper process ends it if it does.
        private void GuardQuit()
        {
            if (_options.EndHungQuitAfter <= TimeSpan.Zero) return;
            Info("the game is ended if it still runs " + (int)_options.EndHungQuitAfter.TotalSeconds + " s after the quit.");
            MenuWatchdog.EndProcessIfStillRunningAfter(_options.EndHungQuitAfter);
        }

        /// <summary>True when the main menu is on screen (front-end scene, menu visible, no intro video).</summary>
        public static bool MainMenuShown() => GameScreens.MainMenuShown();

        /// <summary>True while the briefing screen after a mission start is shown.</summary>
        public static bool BriefingShown() => GameScreens.BriefingShown();

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? text : text.Substring(0, end);
        }
    }
}
