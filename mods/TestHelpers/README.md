# TestHelpers (Testkit.Harness)

Shared helpers for in-game test plugins that use the APIShared **Automation**. Most test plugins need the same
pieces around their actual test steps; this library has them once, so every test plugin can share them.
It is a plain library (`Testkit.Harness.dll`), not a plugin. The [ExampleScenario](../ExampleScenario) shows how to use it.

| piece | type | what it does |
|---|---|---|
| Run frame | `Scenario`, `ScenarioOptions` | waits for APIShared and the main menu, short pause, `Automation.Start` (retried while APIShared is not ready), watchdog with a global wall-clock limit that cancels the run, `Application.runInBackground`, optional mute, summary at the end; with `QuitWhenDone` the game also quits when the run never started, and a helper process ends it if it hangs while shutting down (`EndHungQuitAfter`); optional `MenuIdleLimit` and `StallLimit` (watchdog), optional `CloseLateBriefing` (closes a briefing that shows up while the run is active) |
| Result protocol | `TestReport` | `Report(check, ok, detail)` writes `INGAME_TEST run=<id> result=PASS\|FAIL step=<check> detail=...`; `Summarize` reports checks that never ran as FAIL and writes one `step=summary` line |
| Simulation access | `Simulation.Run` | `AutomationRun.InSimulation`, retried each frame while it reports "Simulation is busy" |
| Mute | `AudioMute` | silences the game inside the process: audio listener, audio sources, video sound. Also available as the stand-alone plugin [Mute](../Mute) |
| Watchdog | `MenuWatchdog`, `WatchdogOptions`, `MenuIdleClock`, `GameScreens` | closes a stuck game: idle in the main menu (for example after a run that went back to the menu) or a mission without game time (a screen nobody closes, a freeze; needs a simulation tick feed, which `Scenario` registers); input in the game window resets the times; works on a background thread, so a paused game is closed too. Also available as the stand-alone plugin [MenuWatchdog](../MenuWatchdog) |
| Opponent list | `OpponentSpec`, `SkirmishSlots` | parses `Rat, Snake/3, custom:Name/2#0#1` and builds APIShared `SkirmishAiSlot`s |
| Camera | `CameraFocus` | centres the camera on a game tile with a feedback loop; detects the map-edge limit (`Clamped`); `MapCentreTile` gives the map centre; the player's camera movement stays locked until `ReleaseCamera()` |
| Screenshot | `Screenshots.Capture` | `AutomationRun.TryCaptureScreenshot` and waits until the PNG is written |

## Requirements

- Game build 2.8.0.2, BepInEx 5, Script Extender 2.14.0 or later
- APIShared with the Automation API. `SkirmishSlots` (custom lords, castles, start positions, teams) needs
  **APIShared 0.85.0 or later** (`SkirmishStartOptions`; at the time of writing only in APIShared `develop`).
  `ApiFeatures.HasSkirmishStartOptions` tells at run time whether the loaded APIShared has it; everything else in
  the library works without it as long as `SkirmishSlots.Create` is not called.

## Use in your test plugin

Reference the project (`<ProjectReference Include="..\TestHelpers\TestHelpers.csproj" />`) or the built DLL.
Install `Testkit.Harness.dll` **next to your plugin DLL** in its plugin folder. BepInEx loads an assembly only
once per process: if several test plugins ship it, keep them on the same harness version.

```csharp
private static readonly ModApiClient Api = ApiShared.ForMod(Guid);
private static Scenario _scenario;

private void Awake()
{
    // ... read and validate the configuration first; return if disabled ...
    _scenario = Scenario.Launch(Api, Logger, new ScenarioOptions
    {
        Name = "mytest",                       // log prefix "TESTKIT mytest:"
        Checks = new[] { "castle-built" },     // every check you will report; missing ones count as FAIL
        GlobalTimeout = TimeSpan.FromMinutes(20),
        QuitWhenDone = true,
        Mute = true,
    }, BuildSteps);
}

private static IEnumerable<AutomationStep> BuildSteps(Scenario s)
{
    yield return new AutomationStep("start", TimeSpan.FromMinutes(5),
        run => run.StartSkirmish(new SkirmishStartOptions("Some Map.map", SkirmishSlots.Create(_opponents))));
    yield return new AutomationStep("check", TimeSpan.FromMinutes(5), Check, missionBound: true);
}

private static IEnumerable<AutomationWait> Check(AutomationRun run)
{
    var mission = run.CurrentMission;
    yield return run.WaitForPlayState(mission);
    int count = 0;
    foreach (var w in Simulation.Run(run, mission, CountSomething, n => count = n)) yield return w;
    _scenario.Report.Report("castle-built", count > 0, "count=" + count);
}
```

Opponent lists come from your configuration:

```csharp
OpponentSpec.TryParseList(config, SkirmishSlots.BuiltInLordNames(), out var opponents, out string error);
```

One entry is `[custom:]Name[/Castle][#Start[#Team]]`:

| part | meaning |
|---|---|
| `Name` | built-in lord (name of the game's `AILords` enum, case-insensitive, optional `SK_` prefix) |
| `custom:Name` | installed custom lord by its exact catalog name |
| `/Castle` | castle number 1-8; for custom lords also a castle catalog name or an absolute path. A custom lord's number `n` uses `<persistentDataPath>/CustomLords/<Name>/<Name> n.aivjson` when that file exists, else the catalog name `<Name> n` |
| `#Start` | zero-based start position (the map's keep slot) |
| `#Start#Team` | plus one-based team; equal teams are allied. `##2` sets only the team |

### Fix the setup: castle and start position

Without `/Castle` and `#Start` the game picks the castle and the start position at random, so two runs of the same
test differ. For a test you want to repeat or compare, always give both, and the team when it matters:

```
Opponents = Rat/2#0#1, custom:My Lord/3#1#2
```

This plays the Rat with castle 2 on start position 0 in team 1, and the custom lord with castle 3 on start
position 1 in team 2. Built-in lords with castle and start position also need `SkirmishSlots`, so APIShared
0.85.0 or later. Check the map's number of keep slots: start positions are zero-based.

### Start from a save instead

To test a fixed game situation (a built castle, a running economy), load a local single-player save instead of
starting a skirmish. `LoadSave` waits for the ready main menu itself; use an unbound step, like for `StartSkirmish`:

```csharp
yield return new AutomationStep("load", TimeSpan.FromMinutes(5),
    run => run.LoadSave("my-test-state.sav"));   // relative to the game's Saves folder, or an absolute path
yield return new AutomationStep("check", TimeSpan.FromMinutes(5), Check, missionBound: true);
```

Keep the save next to your test plugin and copy it into the instance's Saves folder before the start, so the test
does not depend on someone's own saves.

## Log lines

`TestReport` uses the Automation run id, so `tools/analysis/test_results.py` shows checks and the APIShared run
result as one run, and a failed check fails the run even when the Automation steps passed:

```
[Info   :My Test] TESTKIT mytest: run 3f9c... started.
[Info   :My Test] [2026-12-12 21:40:01.100] INGAME_TEST run=3f9c... step=check
[Info   :My Test] INGAME_TEST run=3f9c... result=PASS step=castle-built detail=count=4
[Info   :My Test] [2026-12-12 21:43:12.500] INGAME_TEST run=3f9c... result=PASS step=check detail=
[Info   :My Test] INGAME_TEST run=3f9c... result=PASS step=summary detail=passed=1/1 run=Passed in step check
[Info   :My Test] TESTKIT mytest: run 3f9c... finished: PASS (Passed in step check)
```

`result=` comes before `step=` because `test_results.py` reads the step name up to ` detail=`.

## Notes

- `Scenario` drives everything from one APIShared before-render registration. It does not rely on a plugin
  `MonoBehaviour`: Script Extender destroys early plugin components during startup.
- The watchdog limit is wall-clock time from the start of the run. A run that hits it ends as cancelled and the
  summary fails.
- `Simulation.Run` callbacks must be short, must not block or touch the UI, and must return managed data only
  (the rules of `AutomationRun.InSimulation`).
- `CameraFocus` and `Screenshots` run on the Unity thread inside a mission-bound step. A minimized window may
  produce no screenshot.
- `CameraFocus.CentreOn` sets `CameraControls2D.AllowMove = false`: otherwise keys and edge scrolling (the mouse
  may rest at a window edge while the game runs in the background) move the camera away between frames. Call
  `CameraFocus.ReleaseCamera()` after your screenshot.
- Game tile coordinates are not `0..map size`: on a 400 map the centre is about (399, 399). Use
  `CameraFocus.MapCentreTile`, or positions read from the game (units, buildings).
- `AudioMute` changes only runtime values (no game setting, nothing saved).
- `MenuIdleLimit` must be longer than `MenuDelay` plus `StartBudget` (otherwise `Launch` throws); the watchdog ends
  the process if the game is still running 2 minutes after the close. Only one watchdog runs per process: the first
  `MenuWatchdog.Start` wins.
- `StallLimit` counts map loading, the pause menu, an open briefing and the victory or defeat screen as "no game
  time"; choose it longer than your longest map load and any deliberate pause. Only mission scenes count (skirmish,
  campaign, tutorial), not the intro video.
- A modded game can hang while it shuts down (seen with build 2.8.0.2 and the current mod set). With
  `QuitWhenDone`, and whenever the watchdog closes the game, a small hidden PowerShell helper process is started that
  ends the game if it still runs `EndHungQuitAfter` (default 2 minutes) after the quit; it checks the process start
  time, so it never touches a new process with the same id. `MenuWatchdog.EndProcessIfStillRunningAfter` is public
  for plugins that quit the game themselves.
- A skirmish in spectator mode with a single AI lord ends after a few seconds: that lord wins at once and the
  victory screen stops the game time. Use at least two opponents.

## Build and tests

```
dotnet build -c Release                 # output: build/TestHelpers/bin/Release/net481
cd ../TestHelpers.Tests && dotnet test -c Release
```

The tests cover the pure parts (`TestReport`, `OpponentSpec`) and need no game installation.
