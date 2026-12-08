// ExampleScenario: an automated skirmish test, written as an example for other mod authors.
//
// What it does (only when config Enabled = true; the default is false so normal players are never affected):
//   1. Waits until APIShared is ready, then starts one APIShared Automation run on the Unity thread.
//   2. Step "start-skirmish" (unbound): from the main menu, picks the map, adds the AI lords, presses Play.
//   3. Step "close-briefing" (mission bound): the game shows a briefing screen after the start and the simulation
//      stands still until it is closed. Closes it with the game's own resume command; continues without it if
//      no briefing appears within a few seconds.
//   4. Step "run-game-time" (mission bound): waits for a fresh PlayState and native tick progress, then for
//      RunMinutes of GAME time (native map ticks, 40 per second; not wall-clock time).
//   5. APIShared logs "INGAME_TEST run=... result=PASS|FAIL ..." and optionally quits the game.
//   With RunInBackground = true (default) the game keeps running while its window has no focus, so several
//   instances (tools/win32/game-instance.ps1) can run scenarios side by side.
//
// SHCDE destroys early plugin components during startup cleanup, so this plugin does not rely on Update or
// its own MonoBehaviour after Awake: the start is driven by an APIShared before-render registration.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using APIShared;
using APIShared.Automation;
using APIShared.Presentation;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CrusaderDE;
using AILords = SHCDESE.Interop.AILords; // the native enum Automation expects (Rat is 1)

namespace Testkit.ExampleScenario
{
    [BepInPlugin(Guid, "Testkit Example Scenario", Version)]
    [BepInDependency("000shcdese", "2.14.0")]
    [BepInDependency("APIShared_Serp", "0.26.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "xcara.testkit.examplescenario";
        public const string Version = "0.2.0";
        private const string Prefix = "TESTKIT scenario: ";
        private const int TicksPerSecond = 40;  // same value the Observer uses for its clock
        private const double BriefingGraceSeconds = 10; // how long to wait for the briefing screen to show up
        private static readonly TimeSpan StartBudget = TimeSpan.FromSeconds(60); // wall-clock wait for APIShared to become ready

        private static readonly ModApiClient Api = ApiShared.ForMod(Guid);

        private static ManualLogSource _log;
        private static IUiFrameWorkRegistration _starter;
        private static Stopwatch _startClock;
        private static bool _started;

        private static string _map;
        private static List<AILords> _opponents;
        private static int? _peaceTime;
        private static int _runMinutes;
        private static bool _quitWhenDone;
        private static bool _spectator;
        private static bool _runInBackground;
        private static IUiFrameWorkRegistration _background;
        private static MethodInfo _spectatorStart; // StartSkirmish(..., bool spectator), null if this APIShared lacks it

        private void Awake()
        {
            _log = Logger;
            var enabled = Config.Bind("Scenario", "Enabled", false,
                "Run the scenario automatically when the game starts. Keep false for normal play.");
            var map = Config.Bind("Scenario", "Map", "",
                "Skirmish map file name exactly as in the lobby list, e.g. \"Some Map.map\" (a full path also works). " +
                "Must match exactly one lobby row. Required.");
            var opponents = Config.Bind("Scenario", "Opponents", "Rat,Snake",
                "Comma-separated built-in AI lords (names of the game's AILords enum, with or without SK_ prefix, " +
                "e.g. Rat,Snake,Pig,Wolf,Saladin). Custom lords cannot be selected this way, see the README.");
            var peace = Config.Bind("Scenario", "PeaceTimeMinutes", -1,
                new ConfigDescription("Peace time in minutes; -1 leaves the lobby default untouched.",
                    new AcceptableValueRange<int>(-1, 120)));
            var run = Config.Bind("Scenario", "RunMinutes", 3,
                new ConfigDescription("Minutes of GAME time to run after the skirmish has started.",
                    new AcceptableValueRange<int>(1, 600)));
            var quit = Config.Bind("Scenario", "QuitWhenDone", false,
                "Quit the game after the result has been logged (pass, fail or cancel).");
            var spectator = Config.Bind("Scenario", "Spectator", false,
                "Start the skirmish in spectator mode (no human player; the AI lords play each other). " +
                "Needs an APIShared build with spectator support, see the README.");
            var background = Config.Bind("Scenario", "RunInBackground", true,
                "Keep the game running while its window has no focus (the game pauses otherwise). " +
                "Needed when several game instances run scenarios at the same time.");

            if (!enabled.Value)
            {
                _log.LogInfo(Prefix + "disabled (set [Scenario] Enabled = true to run).");
                return;
            }

            // Validate the whole configuration up front so a typo fails immediately with a clear message.
            if (string.IsNullOrWhiteSpace(map.Value))
            {
                _log.LogError(Prefix + "[Scenario] Map is empty. Set it to a skirmish map file name from the lobby list.");
                return;
            }
            if (!OpponentList.TryParse(opponents.Value, BuiltInLords().Select(l => l.ToString()), out var names, out string error))
            {
                _log.LogError(Prefix + "[Scenario] Opponents: " + error);
                return;
            }

            _spectator = spectator.Value;
            if (_spectator)
            {
                _spectatorStart = SpectatorOverload.Find(typeof(AutomationRun), typeof(AILords), typeof(AutomationWait));
                if (_spectatorStart == null)
                {
                    _log.LogError(Prefix + "Spectator=true needs an APIShared build with spectator support " +
                                  "(StartSkirmish(..., bool spectator)). Nothing was started.");
                    return;
                }
            }

            _map = map.Value.Trim();
            _opponents = names.Select(n => (AILords)Enum.Parse(typeof(AILords), n)).ToList();
            _peaceTime = peace.Value < 0 ? (int?)null : peace.Value;
            _runMinutes = run.Value;
            _quitWhenDone = quit.Value;
            _runInBackground = background.Value;

            Api.WhenReady(OnApiReady); // may run on any thread: only register the Unity-thread starter here
        }

        // Built-in lords are exactly the enum members StartSkirmish accepts (between SK_NULL and SK_X1).
        private static IEnumerable<AILords> BuiltInLords() =>
            Enum.GetValues(typeof(AILords)).Cast<AILords>().Where(l => l > AILords.SK_NULL && l < AILords.SK_X1);

        private static void OnApiReady(ModApiClient api)
        {
            try
            {
                if (!api.Ui.TryRegisterBeforeRender("scenario-start", TryStart, out _starter, out string reason))
                {
                    _log.LogError(Prefix + "no Unity frame work available, scenario not started: " + reason);
                    return;
                }
                _startClock = Stopwatch.StartNew();
                _starter.SetContinuous(true); // retry every frame until Automation accepts the run
                if (_runInBackground)
                {
                    // the game may reset the flag while loading a map, so set it again every frame
                    if (api.Ui.TryRegisterBeforeRender("scenario-background", KeepRunningInBackground, out _background, out string why))
                        _background.SetContinuous(true);
                    else
                        _log.LogWarning(Prefix + "RunInBackground not available: " + why);
                }
            }
            catch (Exception e)
            {
                _log.LogError(Prefix + "initialization failed: " + e);
            }
        }

        // Unity thread, once per rendered frame until the run has started (or the wall-clock budget is used up).
        private static void TryStart()
        {
            if (_started) return;
            System.Guid runId;
            try
            {
                runId = System.Guid.NewGuid();
                Api.Automation.Start(runId, BuildSteps(), _log, OnCompleted, _quitWhenDone);
                _started = true; // from here on never call Start again, whatever happens below
            }
            catch (Exception e)
            {
                // Start throws while APIShared services are not ready yet: retry for a while, then report once.
                if (_startClock.Elapsed < StartBudget) return;
                _starter.SetContinuous(false);
                _log.LogError(Prefix + "could not start the automation run within " + (int)StartBudget.TotalSeconds +
                              " s; last error: " + e);
                return;
            }

            try
            {
                _starter.SetContinuous(false);
                _log.LogInfo(Prefix + "run " + runId.ToString("N") + " started: map=" + _map + " opponents=" +
                             string.Join(",", _opponents) + " peace=" + (_peaceTime?.ToString() ?? "default") +
                             " run=" + _runMinutes + "min quit=" + _quitWhenDone + " spectator=" + _spectator);
            }
            catch (Exception e)
            {
                _log.LogWarning(Prefix + "run started, but the follow-up bookkeeping failed: " + e);
            }
        }

        private static void KeepRunningInBackground()
        {
            if (!UnityEngine.Application.runInBackground) UnityEngine.Application.runInBackground = true;
        }

        private static IEnumerable<AutomationStep> BuildSteps()
        {
            // Unbound: the mission does not exist yet. Loading and lobby setup can take a while.
            yield return new AutomationStep("start-skirmish", TimeSpan.FromMinutes(5),
                run => _spectator
                    ? StartSpectator(run)
                    : run.StartSkirmish(_map, _opponents, _peaceTime));

            // The game opens a briefing after the start and the simulation waits until it is closed.
            yield return new AutomationStep("close-briefing", TimeSpan.FromSeconds(60), CloseBriefing, missionBound: true);

            // Mission-bound: fails if the mission ends or is replaced. The step deadline is wall-clock and
            // generous (4x real time plus 2 minutes) because the game speed setting changes how fast game time runs.
            yield return new AutomationStep("run-game-time", TimeSpan.FromMinutes(_runMinutes * 4 + 2), RunGameTime,
                missionBound: true);
        }

        // Calls the reflected overload; unwraps TargetInvocationException so the step fails with the real cause.
        private static IEnumerable<AutomationWait> StartSpectator(AutomationRun run)
        {
            try
            {
                return (IEnumerable<AutomationWait>)_spectatorStart.Invoke(run, new object[] { _map, _opponents, _peaceTime, null, true });
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw; // unreachable
            }
        }

        private static bool BriefingVisible() => MainViewModel.Instance != null && MainViewModel.Instance.Show_HUD_Briefing;

        private static IEnumerable<AutomationWait> CloseBriefing(AutomationRun run)
        {
            var clock = Stopwatch.StartNew();
            bool close = false;
            yield return AutomationWait.Until("briefing screen, or " + BriefingGraceSeconds + " s without one", () =>
            {
                var decision = BriefingGate.Decide(BriefingVisible(), clock.Elapsed.TotalSeconds, BriefingGraceSeconds);
                close = decision == BriefingDecision.Close;
                return decision != BriefingDecision.Wait;
            });
            if (!close)
            {
                _log.LogWarning(Prefix + "no briefing seen within " + BriefingGraceSeconds + " s; continuing.");
                yield break;
            }
            _log.LogInfo(Prefix + "closing the briefing screen.");
            MainViewModel.Instance.ButtonBriefingResume(null);
            yield return AutomationWait.Until("briefing closed", () => !BriefingVisible());
            _log.LogInfo(Prefix + "briefing closed.");
        }

        private static IEnumerable<AutomationWait> RunGameTime(AutomationRun run)
        {
            var mission = run.CurrentMission;
            yield return run.WaitForPlayState(mission);               // a fresh PlayState for THIS mission
            yield return run.WaitForTicks(mission, TicksPerSecond);   // the simulation really advances (1 s of game time)
            _log.LogInfo(Prefix + "mission " + mission.SessionId + " is running" +
                         MapLabel.Suffix(mission.MapName, GameData.Instance?.currentMapName) + ", waiting " + _runMinutes + " min of game time.");
            yield return run.WaitForTicks(mission, _runMinutes * 60 * TicksPerSecond);
        }

        private static void OnCompleted(AutomationResult result) =>
            _log.LogInfo(Prefix + "run " + result.RunId.ToString("N") + " finished: " + result.Status +
                         " (last step " + result.Step + ")" + (string.IsNullOrEmpty(result.Detail) ? "" : ": " + FirstLine(result.Detail)));

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? text : text.Substring(0, end);
        }
    }
}
