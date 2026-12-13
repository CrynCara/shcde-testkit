// ExampleScenario: an automated skirmish test, written as an example for other mod authors.
// It shows how a test plugin uses the shared harness (Testkit.Harness.dll, mods/TestHelpers).
//
// What it does (only when config Enabled = true; the default is false so normal players are never affected):
//   1. Scenario.Launch (harness) waits for APIShared and the main menu, starts one APIShared Automation run,
//      guards it with a global time limit, keeps the game running without focus and can mute it.
//   2. Step "start-skirmish" (unbound): from the main menu, picks the map, adds the opponents, presses Play.
//      Built-in lords only: the plain StartSkirmish overload (any APIShared with Automation). Custom lords,
//      castles, start positions or teams: SkirmishStartOptions (APIShared 0.85.0 or later).
//   3. Step "close-briefing" (mission bound): the game shows a briefing screen after the start and the simulation
//      stands still until it is closed. Closes it with the game's own resume command; continues without it if
//      no briefing appears within a few seconds. A briefing that shows up later (slow loading with several games
//      running) is closed by the harness (CloseLateBriefing). With CloseBriefing = false neither happens.
//   4. Step "run-game-time" (mission bound): waits for a fresh PlayState and native tick progress, checks inside
//      the simulation that the configured number of AI players exists (check "opponents"), then waits for
//      RunMinutes of GAME time (native map ticks, 40 per second; not wall-clock time).
//   5. Optional step "screenshot": centres the camera on the middle of the map (check "camera") and saves a
//      screenshot (check "screenshot") to BepInEx/testkit/screenshots.
//   6. APIShared logs "INGAME_TEST run=... result=PASS|FAIL ...", the harness adds one line per check and a
//      summary; optionally the game quits.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using APIShared;
using APIShared.Automation;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CrusaderDE;
using SHCDESE.API;
using Testkit.Harness;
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
        private const int TicksPerSecond = 40;  // same value the Observer uses for its clock
        private const double BriefingGraceSeconds = 10; // how long to wait for the briefing screen to show up
        private const int MaxPlayerId = 8;

        private static readonly ModApiClient Api = ApiShared.ForMod(Guid);

        private static ManualLogSource _log;
        private static Scenario _scenario;
        private static string _map;
        private static List<OpponentSpec> _opponents;
        private static int? _peaceTime;
        private static int _runMinutes;
        private static bool _spectator, _screenshot, _useSlotOptions, _closeBriefing;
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
                "Comma-separated opponents. Built-in lords by AILords name with or without SK_ prefix (Rat, Snake, Pig, " +
                "Wolf, Saladin, ...). Installed custom lords as custom:Name. Optional per entry: /Castle (1-8, or a castle " +
                "name for custom lords), #Start (zero-based start position) and #Start#Team (one-based team). Example: " +
                "Rat/2#0#1, custom:My Lord/3#1#2. Castles, positions, teams and custom lords need APIShared 0.85.0 or later.");
            var peace = Config.Bind("Scenario", "PeaceTimeMinutes", -1,
                new ConfigDescription("Peace time in minutes; -1 leaves the lobby default untouched.",
                    new AcceptableValueRange<int>(-1, 120)));
            var run = Config.Bind("Scenario", "RunMinutes", 3,
                new ConfigDescription("Minutes of GAME time to run after the skirmish has started.",
                    new AcceptableValueRange<int>(1, 600)));
            var timeout = Config.Bind("Scenario", "TimeoutMinutes", 0,
                new ConfigDescription("Wall-clock limit for the whole run; the run is cancelled when it is reached. " +
                    "0 = automatic (RunMinutes * 4 + 15).", new AcceptableValueRange<int>(0, 2400)));
            var quit = Config.Bind("Scenario", "QuitWhenDone", false,
                "Quit the game after the result has been logged (pass, fail or cancel).");
            var spectator = Config.Bind("Scenario", "Spectator", false,
                "Start the skirmish in spectator mode (no human player; the AI lords play each other). " +
                "Needs an APIShared build with spectator support, see the README.");
            var background = Config.Bind("Scenario", "RunInBackground", true,
                "Keep the game running while its window has no focus (the game pauses otherwise). " +
                "Needed when several game instances run scenarios at the same time.");
            var mute = Config.Bind("Scenario", "Mute", false,
                "Silence the game in this process while the scenario runs. Changes no setting.");
            var menuIdle = Config.Bind("Scenario", "MenuIdleMinutes", 0,
                new ConfigDescription("Close the game when it sits idle in the main menu this many minutes (also " +
                    "when the run never started). Input in the game window resets the time. 0 = off; otherwise more " +
                    "than 4.", new AcceptableValueRange<int>(0, 1440)));
            var closeBriefing = Config.Bind("Scenario", "CloseBriefing", true,
                "Close the briefing screen after the start, also when it shows up late. With false the mission waits " +
                "for someone to close it (useful to watch it, or to test StallMinutes).");
            var stall = Config.Bind("Scenario", "StallMinutes", 0,
                new ConfigDescription("Close the game when its mission gets no game time this many minutes (for " +
                    "example a screen nobody closes). Input in the game window resets the time. 0 = off.",
                    new AcceptableValueRange<int>(0, 1440)));
            var screenshot = Config.Bind("Scenario", "Screenshot", false,
                "After the run, centre the camera on the middle of the map and save a screenshot to BepInEx/testkit/screenshots.");

            if (!enabled.Value)
            {
                _log.LogInfo("TESTKIT scenario: disabled (set [Scenario] Enabled = true to run).");
                return;
            }

            // Validate the whole configuration up front so a typo fails immediately with a clear message.
            if (string.IsNullOrWhiteSpace(map.Value))
            {
                _log.LogError("TESTKIT scenario: [Scenario] Map is empty. Set it to a skirmish map file name from the lobby list.");
                return;
            }
            if (!OpponentSpec.TryParseList(opponents.Value, SkirmishSlots.BuiltInLordNames(), out var specs, out string error))
            {
                _log.LogError("TESTKIT scenario: [Scenario] Opponents: " + error);
                return;
            }
            _useSlotOptions = specs.Any(s => s.NeedsSlotOptions);
            if (_useSlotOptions && !ApiFeatures.HasSkirmishStartOptions)
            {
                _log.LogError("TESTKIT scenario: custom lords, castles, start positions and teams need APIShared 0.85.0 or later " +
                              "(SkirmishStartOptions); loaded: " + ApiFeatures.ApiSharedVersion + ". Nothing was started.");
                return;
            }

            _spectator = spectator.Value;
            if (_spectator && !_useSlotOptions)
            {
                _spectatorStart = SpectatorOverload.Find(typeof(AutomationRun), typeof(AILords), typeof(AutomationWait));
                if (_spectatorStart == null)
                {
                    _log.LogError("TESTKIT scenario: Spectator=true needs an APIShared build with spectator support " +
                                  "(StartSkirmish(..., bool spectator)). Nothing was started.");
                    return;
                }
            }

            _map = map.Value.Trim();
            _opponents = specs;
            _peaceTime = peace.Value < 0 ? (int?)null : peace.Value;
            _runMinutes = run.Value;
            _screenshot = screenshot.Value;
            _closeBriefing = closeBriefing.Value;

            var checks = new List<string> { "opponents" };
            if (_screenshot) checks.AddRange(new[] { "camera", "screenshot" });
            _scenario = Scenario.Launch(Api, _log, new ScenarioOptions
            {
                Name = "scenario",
                QuitWhenDone = quit.Value,
                RunInBackground = background.Value,
                Mute = mute.Value,
                GlobalTimeout = TimeSpan.FromMinutes(timeout.Value > 0 ? timeout.Value : _runMinutes * 4 + 15),
                MenuIdleLimit = TimeSpan.FromMinutes(menuIdle.Value > 0 ? Math.Max(menuIdle.Value, 4) : 0),
                StallLimit = TimeSpan.FromMinutes(stall.Value),
                CloseLateBriefing = _closeBriefing,
                Checks = checks,
            }, BuildSteps);
            _scenario.Info("prepared: map=" + _map + " opponents=" + string.Join(",", _opponents) +
                           " peace=" + (_peaceTime?.ToString() ?? "default") + " run=" + _runMinutes + "min quit=" + quit.Value +
                           " spectator=" + _spectator + " screenshot=" + _screenshot +
                           " menuIdle=" + (menuIdle.Value > 0 ? Math.Max(menuIdle.Value, 4) + "min" : "off") +
                           " stall=" + (stall.Value > 0 ? stall.Value + "min" : "off") + " closeBriefing=" + _closeBriefing);
        }

        private static IEnumerable<AutomationStep> BuildSteps(Scenario scenario)
        {
            // Unbound: the mission does not exist yet. Loading and lobby setup can take a while.
            yield return new AutomationStep("start-skirmish", TimeSpan.FromMinutes(5), StartSkirmish);

            // The game opens a briefing after the start and the simulation waits until it is closed.
            if (_closeBriefing)
                yield return new AutomationStep("close-briefing", TimeSpan.FromSeconds(60), CloseBriefing, missionBound: true);

            // Mission-bound: fails if the mission ends or is replaced. The step deadline is wall-clock and
            // generous (4x real time plus 2 minutes) because the game speed setting changes how fast game time runs.
            yield return new AutomationStep("run-game-time", TimeSpan.FromMinutes(_runMinutes * 4 + 2), RunGameTime,
                missionBound: true);

            if (_screenshot)
                yield return new AutomationStep("screenshot", TimeSpan.FromMinutes(2), TakeScreenshot, missionBound: true);
        }

        private static IEnumerable<AutomationWait> StartSkirmish(AutomationRun run)
        {
            if (_useSlotOptions) return StartWithSlotOptions(run);
            var lords = _opponents.Select(SkirmishSlots.ToLord).ToList();
            return _spectator ? StartSpectator(run, lords) : run.StartSkirmish(_map, lords, _peaceTime);
        }

        // Separate method: SkirmishStartOptions exists only in APIShared 0.85.0 and later, and Mono resolves the type
        // only when this method is compiled, i.e. only when slot options are really used.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IEnumerable<AutomationWait> StartWithSlotOptions(AutomationRun run) =>
            run.StartSkirmish(new SkirmishStartOptions(_map, SkirmishSlots.Create(_opponents))
            {
                Spectator = _spectator,
                PeaceTimeMinutes = _peaceTime,
            });

        // Calls the reflected overload; unwraps TargetInvocationException so the step fails with the real cause.
        private static IEnumerable<AutomationWait> StartSpectator(AutomationRun run, List<AILords> lords)
        {
            try
            {
                return (IEnumerable<AutomationWait>)_spectatorStart.Invoke(run, new object[] { _map, lords, _peaceTime, null, true });
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw; // unreachable
            }
        }

        private static IEnumerable<AutomationWait> CloseBriefing(AutomationRun run)
        {
            var clock = Stopwatch.StartNew();
            bool close = false;
            yield return AutomationWait.Until("briefing screen, or " + BriefingGraceSeconds + " s without one", () =>
            {
                var decision = BriefingGate.Decide(Scenario.BriefingShown(), clock.Elapsed.TotalSeconds, BriefingGraceSeconds);
                close = decision == BriefingDecision.Close;
                return decision != BriefingDecision.Wait;
            });
            if (!close)
            {
                _scenario.Warn("no briefing seen within " + BriefingGraceSeconds + " s; continuing.");
                yield break;
            }
            _scenario.Info("closing the briefing screen.");
            MainViewModel.Instance.ButtonBriefingResume(null);
            yield return AutomationWait.Until("briefing closed", () => !Scenario.BriefingShown());
            _scenario.Info("briefing closed.");
        }

        private static IEnumerable<AutomationWait> RunGameTime(AutomationRun run)
        {
            var mission = run.CurrentMission;
            yield return run.WaitForPlayState(mission);               // a fresh PlayState for THIS mission
            yield return run.WaitForTicks(mission, TicksPerSecond);   // the simulation really advances (1 s of game time)
            _scenario.Info("mission " + mission.SessionId + " is running" +
                           MapLabel.Suffix(mission.MapName, GameData.Instance?.currentMapName) + ", waiting " + _runMinutes + " min of game time.");

            // Read game state inside the simulation; Simulation.Run retries while the engine is busy.
            int aiPlayers = -1;
            foreach (var wait in Simulation.Run(run, mission, CountAiPlayers, n => aiPlayers = n)) yield return wait;
            _scenario.Report.Report("opponents", aiPlayers == _opponents.Count,
                "expected=" + _opponents.Count + " found=" + aiPlayers);

            yield return run.WaitForTicks(mission, _runMinutes * 60 * TicksPerSecond);
        }

        private static int CountAiPlayers()
        {
            var players = GamePlayerManagerAPI.Instance;
            int count = 0;
            for (int id = 1; id <= MaxPlayerId; id++)
                if ((AILords)(int)players.GetAILord(id) > AILords.SK_NULL) count++;
            return count;
        }

        private static IEnumerable<AutomationWait> TakeScreenshot(AutomationRun run)
        {
            var camera = new CameraResult();
            if (CameraFocus.MapCentreTile(out int x, out int y))
            {
                foreach (var wait in CameraFocus.CentreOn(x, y, camera)) yield return wait;
                _scenario.Report.Report("camera", camera.Ok || camera.Clamped, "tile=" + x + "," + y + " " + camera.Text);
            }
            else _scenario.Report.Report("camera", false, "no map centre tile");

            string path = Path.Combine(Paths.BepInExRootPath, "testkit", "screenshots",
                "scenario-" + _scenario.RunId.ToString("N") + ".png");
            var shot = new ScreenshotResult();
            foreach (var wait in Screenshots.Capture(run, path, shot)) yield return wait;
            CameraFocus.ReleaseCamera();
            _scenario.Report.Report("screenshot", shot.Ok, shot.ToString());
        }
    }
}
