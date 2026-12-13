# ExampleScenario

An example for mod authors: a BepInEx 5 plugin that uses the APIShared in-game **Automation** to run a
repeatable test without touching the menus. It starts a local skirmish against built-in or custom AI lords, lets
it run for N minutes of **game** time, logs an `INGAME_TEST` result and can quit the game. Together with the
[Observer](../Observer) it produces a timeline log of the match that you can analyse offline.

It is also the usage example for the shared test helpers [TestHelpers](../TestHelpers) (`Testkit.Harness.dll`):
run frame with watchdog (`Scenario`), result protocol (`TestReport`), simulation access (`Simulation.Run`),
opponent list with custom lords (`OpponentSpec`, `SkirmishSlots`), mute, camera (`CameraFocus`) and screenshot
(`Screenshots`).

**Disabled by default.** `Enabled = false` means the plugin does nothing, so it cannot affect normal play.

## Requirements

- Game build 2.8.0.2, BepInEx 5, Script Extender 2.14.0 or later (tested with 2.14.1)
- APIShared (`APIShared_Serp`) 0.26.0 or later with the Automation API (`StartSkirmish`, `WaitForTicks`)
- Only for `Spectator = true`: an APIShared build whose `AutomationRun` has the overload
  `StartSkirmish(string map, IEnumerable<AILords> opponents, int? peaceTimeMinutes, Action beforeLaunch, bool spectator)`.
  This overload is not in a released APIShared at the time of writing (spectator support is pending upstream); it
  was verified only with a local, unreleased APIShared build. The mod still builds and runs without it (see below)
- Only for custom lords, castles, start positions or teams in `Opponents`: APIShared 0.85.0 or later
  (`SkirmishStartOptions`; at the time of writing only in APIShared `develop`). With these entries `Spectator`
  uses `SkirmishStartOptions.Spectator` instead of the reflected overload

## Install

1. Build (below). Create `BepInEx/plugins/ExampleScenario` in the game folder.
2. Copy `Testkit.ExampleScenario.dll`, `Testkit.Harness.dll` (the shared helpers, built with it) and `info.json` there.
3. Start the game once; this writes `BepInEx/config/xcara.testkit.examplescenario.cfg`. Edit it, set `Enabled = true`.

Back up your game folder first. Never launch through Steam online if you keep an older build.

## Configuration

Section `[Scenario]`:

| key | default | meaning |
|---|---|---|
| `Enabled` | `false` | run the scenario at game start |
| `Map` | empty (required) | map file name exactly as in the skirmish lobby list, e.g. `Some Map.map`; a full path also works. Must match exactly one lobby row. No default is shipped because the maps in an install differ (Workshop and community maps); look at your `StreamingAssets/Maps` folder |
| `Opponents` | `Rat,Snake` | comma-separated opponents, 1 to 7. Built-in lords: names of the game's `AILords` enum, case-insensitive, optional `SK_` prefix (`Rat`, `Snake`, `Pig`, `Wolf`, `Saladin`, ...). Installed custom lords: `custom:<exact catalog name>`. Optional per entry: `/Castle` (1-8, for custom lords also a castle name), `#Start` (zero-based start position), `#Start#Team` (one-based team), e.g. `Rat/2#0#1, custom:My Lord/3#1#2`. Format details: [TestHelpers](../TestHelpers/README.md#use-in-your-test-plugin). Unknown names are rejected with the list of valid ones. A lord may appear more than once |
| `PeaceTimeMinutes` | `-1` | `-1` keeps the lobby default; `0..120` sets peace time (needs a lobby that offers it) |
| `RunMinutes` | `3` | minutes of game time to run (native map ticks, 40 per second; paused time does not count) |
| `TimeoutMinutes` | `0` | wall-clock limit for the whole run; when it is reached the run is cancelled and fails. `0` = `RunMinutes * 4 + 15` |
| `QuitWhenDone` | `false` | quit the game after the result (pass, fail or cancel) |
| `RunInBackground` | `true` | keep the game running while its window has no focus; needed when several instances run scenarios at the same time |
| `Spectator` | `false` | start the skirmish in spectator mode: no human player, the AI lords play each other. Needs an APIShared with the spectator overload (see Requirements); the overload is called through reflection, so the mod builds against any APIShared. Without it the mod logs one error, `Spectator=true needs an APIShared build with spectator support (StartSkirmish(..., bool spectator))`, and starts nothing. Use at least two opponents: a single AI lord wins after a few seconds and the victory screen stops the game time |
| `Mute` | `false` | silence the game in this process while the scenario runs (no setting is changed) |
| `MenuIdleMinutes` | `0` | close the game when it sits idle in the main menu this many minutes, also when the run never started; input in the game window resets the time. `0` = off; values below 4 count as 4 (the run may wait up to about 3 minutes in the menu) |
| `StallMinutes` | `0` | close the game when its mission gets no game time this many minutes (a screen nobody closes, a freeze); input in the game window resets the time. `0` = off |
| `CloseBriefing` | `true` | close the briefing screen after the start (step `close-briefing`), also when it shows up late; `false` leaves it open, so the mission waits (to watch it, or to test `StallMinutes`) |
| `Screenshot` | `false` | after the run, centre the camera on the middle of the map and save `BepInEx/testkit/screenshots/scenario-<run>.png` (checks `camera` and `screenshot`) |

An invalid configuration (empty map, unknown lord, bad castle/start/team, custom lords without APIShared 0.85.0)
is logged once as an error and nothing is started.

## Flow

0. The harness (`Scenario.Launch`) waits for APIShared and the main menu, waits 5 s more and starts the
   Automation run. A watchdog cancels the run after `TimeoutMinutes`.
1. `start-skirmish` (unbound step, 5 min deadline): main menu -> local skirmish lobby -> map -> opponents ->
   (peace time) -> Play, until APIShared reports the managed mission.
2. `close-briefing` (mission-bound step, 60 s deadline): after the start the game shows a **briefing screen**
   (map title, lord portraits) and the simulation does not advance until it is closed. The step waits up to
   10 s (wall clock, from the start of this step) for `MainViewModel.Instance.Show_HUD_Briefing` to become true,
   then closes it with the game's own `MainViewModel.Instance.ButtonBriefingResume(null)` and waits until
   `Show_HUD_Briefing` is false. If no briefing appears within those 10 s the step logs that and continues.
3. `run-game-time` (mission-bound step): waits for a **fresh PlayState** of that mission, then for native tick
   progress (1 s of game time), counts the AI players inside the simulation (check `opponents`: as many as
   configured), then waits for `RunMinutes` of game time. The deadline is wall-clock time
   (`RunMinutes * 4 + 2` minutes) so a hung or paused game fails instead of waiting forever. If the mission
   ends or is replaced the step fails.
4. Only with `Screenshot = true`: `screenshot` (mission-bound, 2 min): centres the camera on the map centre
   (check `camera`, passes also when the game limits the camera at the map edge) and saves a screenshot
   (check `screenshot`).
5. APIShared logs the terminal `INGAME_TEST ... result=PASS|FAIL|CANCELLED` line; the harness adds
   `step=summary` (every check that never reported counts as FAIL) and a `TESTKIT scenario:` line. With `QuitWhenDone` the game exits about 2 seconds later (after the log is flushed).

The start is driven by an APIShared before-render registration, not by `Update`: Script Extender destroys early
plugin components during startup, so a plugin MonoBehaviour cannot be relied on after `Awake`.

## Expected log lines

From a real run (2026-12-12, spectator, `Opponents = Rat/2#0#1, custom:<lord>/1#1#2`, `RunMinutes = 2`,
`Mute = true`, `Screenshot = true`; map, lord and folder names replaced):

```
[Info   :Testkit Example Scenario] TESTKIT scenario: waiting for the main menu.
[Info   :Testkit Example Scenario] TESTKIT scenario: prepared: map=Some Map.map opponents=SK_RAT/2#0#1,custom:Some Lord/1#1#2 peace=default run=2min quit=True spectator=True screenshot=True
[Info   :Testkit Example Scenario] TESTKIT scenario: muted: AudioListener.volume = 0
[Info   :Testkit Example Scenario] TESTKIT scenario: main menu is shown; starting in 5 s.
[Info   :Testkit Example Scenario] TESTKIT scenario: run 6d82b43c5a694643aee953765677ff6f started.
[Info   :Testkit Example Scenario] [2026-12-12 21:58:05.181] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f step=start-skirmish
[Info   :Testkit Example Scenario] [2026-12-12 21:58:08.381] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f step=close-briefing
[Info   :Testkit Example Scenario] TESTKIT scenario: closing the briefing screen.
[Info   :Testkit Example Scenario] TESTKIT scenario: briefing closed.
[Info   :Testkit Example Scenario] [2026-12-12 21:58:08.629] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f step=run-game-time
[Info   :Testkit Example Scenario] TESTKIT scenario: mission 1 is running (Some Map), waiting 2 min of game time.
[Info   :Testkit Example Scenario] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f result=PASS step=opponents detail=expected=2 found=2
[Info   :Testkit Example Scenario] [2026-12-12 21:59:32.045] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f step=screenshot
[Info   :Testkit Example Scenario] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f result=PASS step=camera detail=tile=399,399 ok=True clamped=False attempts=set>centre=400,400 err=1 cam=0.03,100.22
[Info   :Testkit Example Scenario] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f result=PASS step=screenshot detail=<game>\BepInEx\testkit\screenshots\scenario-6d82b43c5a694643aee953765677ff6f.png (2065021 bytes)
[Info   :Testkit Example Scenario] [2026-12-12 21:59:33.144] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f result=PASS step=screenshot detail=
[Info   :Testkit Example Scenario] INGAME_TEST run=6d82b43c5a694643aee953765677ff6f result=PASS step=summary detail=passed=3/3 run=Passed in step screenshot
[Info   :Testkit Example Scenario] TESTKIT scenario: run 6d82b43c5a694643aee953765677ff6f finished: PASS (Passed in step screenshot)
```

The plugin hands its own BepInEx logger to `Automation.Start`, so the `INGAME_TEST` lines carry the same log
source as the plugin's own lines: the plugin name, `Testkit Example Scenario`. `tools/analysis/test_results.py`
accepts any number of `[...]` prefixes in front of `INGAME_TEST`, so these lines are found as they are.
APIShared's logger adds the `[yyyy-MM-dd HH:mm:ss.fff]` timestamp after the BepInEx `[Level:Source]` prefix; the
`TESTKIT` lines of this plugin have no timestamp. The map name in the `is running` line is the lifecycle name,
else the game's current map name; if both are empty the parentheses are left out.

A failed check (for example `result=FAIL step=camera`) makes `step=summary` FAIL, and `test_results.py` then
reports the whole run as FAIL even though the APIShared steps passed. Without a briefing the two `closing`/`closed` lines are replaced by
a warning, `[Warning:Testkit Example Scenario] TESTKIT scenario: no briefing seen within 10 s; continuing.` With `Spectator = true` and an APIShared that lacks
the spectator overload the only output is the error line from the Configuration table; no run is started.
The lines above are copied from a real run; only the map, the custom lord and the game folder are replaced. The test fixture `tools/analysis/tests/fixtures/real_run_log.txt` holds verbatim lines of a real run.

## Spectator mode by hand (no APIShared support needed)

If your APIShared has no spectator overload you can still start a spectator skirmish by clicking through the
menus with `tools/win32/game-control.ps1`; see
[Spectator skirmish by Win32 clicks](../../docs/METHOD.md#spectator-skirmish-by-win32-clicks).
Use it, for example, to produce an Observer log of AI lords playing each other.

## Run it with the Observer

1. Install both mods, Observer `Enabled = true` (default), ExampleScenario `Enabled = true`, `Map` set, `QuitWhenDone = true`.
2. Start the game (or `BepInEx` via your usual launcher). Do not touch the menu.
3. After the game quit, evaluate:

```
py -3 tools/analysis/test_results.py "<game>/BepInEx/LogOutput.log" --require-runs
py -3 tools/analysis/observer_summary.py "<game>/BepInEx/testkit/observer-<timestamp>.jsonl"
```

`test_results.py` exits 0 only if every run passed (`--require-runs` also fails when no run was logged).
`observer_summary.py` prints gold, popularity, population, units and buildings per player.
Set `Enabled = false` again when you are done.

## Custom AI lords

With APIShared 0.85.0 or later, `Opponents` takes installed custom lords as `custom:<exact catalog name>`, for
example `custom:My Lord` or `custom:My Lord/2#3#2` (castle 2, start position 3, team 2). The scenario then starts
through `SkirmishStartOptions`. The plain `StartSkirmish` overload of older APIShared builds accepts only the
built-in lords (`SK_RAT` (1) up to `SK_DLC4B` (29)); APIShared does not bypass DLC eligibility.

An AI installed by replacing a Vanilla lord's files (same file names as, say, the Rat) is picked by that lord's
name: `Opponents = Rat` then plays your replacement. The Observer cannot tell it apart and reports `SK_RAT`.

## Build

```
dotnet build -c Release
```

from `mods/ExampleScenario`; output in `build/ExampleScenario/bin/Release/net481/`. Set `GameDir` if the game is
not in the default Steam folder. This also builds `mods/TestHelpers` and copies `Testkit.Harness.dll` to the output. Tests for the pure parts
(`BriefingGate`, `SpectatorOverload`, `MapLabel`): `dotnet test -c Release` in `mods/ExampleScenario.Tests`; the
opponent list and the result protocol are tested in `mods/TestHelpers.Tests`. Everything else needs the running game and is verified there.
