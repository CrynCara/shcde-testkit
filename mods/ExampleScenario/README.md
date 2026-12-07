# ExampleScenario

An example for mod authors: a BepInEx 5 plugin that uses the APIShared in-game **Automation** to run a
repeatable test without touching the menus. It starts a local skirmish against built-in AI lords, lets it run
for N minutes of **game** time, logs an `INGAME_TEST` result and can quit the game. Together with the
[Observer](../Observer) it produces a timeline log of the match that you can analyse offline.

**Disabled by default.** `Enabled = false` means the plugin does nothing, so it cannot affect normal play.

## Requirements

- Game build 2.8.0.2, BepInEx 5, Script Extender 2.14.0 or later (tested with 2.14.1)
- APIShared (`APIShared_Serp`) 0.26.0 or later with the Automation API (`StartSkirmish`, `WaitForTicks`)
- Only for `Spectator = true`: an APIShared build whose `AutomationRun` has the overload
  `StartSkirmish(string map, IEnumerable<AILords> opponents, int? peaceTimeMinutes, Action beforeLaunch, bool spectator)`.
  This overload is not in a released APIShared at the time of writing (spectator support is pending upstream); it
  was verified only with a local, unreleased APIShared build. The mod still builds and runs without it (see below)

## Install

1. Build (below). Create `BepInEx/plugins/ExampleScenario` in the game folder.
2. Copy `Testkit.ExampleScenario.dll` and `info.json` there.
3. Start the game once; this writes `BepInEx/config/xcara.testkit.examplescenario.cfg`. Edit it, set `Enabled = true`.

Back up your game folder first. Never launch through Steam online if you keep an older build.

## Configuration

Section `[Scenario]`:

| key | default | meaning |
|---|---|---|
| `Enabled` | `false` | run the scenario at game start |
| `Map` | empty (required) | map file name exactly as in the skirmish lobby list, e.g. `Some Map.map`; a full path also works. Must match exactly one lobby row. No default is shipped because the maps in an install differ (Workshop and community maps); look at your `StreamingAssets/Maps` folder |
| `Opponents` | `Rat,Snake` | comma-separated built-in lords: names of the game's `AILords` enum, case-insensitive, optional `SK_` prefix (`Rat`, `Snake`, `Pig`, `Wolf`, `Saladin`, ...). Unknown names are rejected with the list of valid ones. A lord may appear more than once |
| `PeaceTimeMinutes` | `-1` | `-1` keeps the lobby default; `0..120` sets peace time (needs a lobby that offers it) |
| `RunMinutes` | `3` | minutes of game time to run (native map ticks, 40 per second; paused time does not count) |
| `QuitWhenDone` | `false` | quit the game after the result (pass, fail or cancel) |
| `RunInBackground` | `true` | keep the game running while its window has no focus; needed when several instances run scenarios at the same time |
| `Spectator` | `false` | start the skirmish in spectator mode: no human player, the AI lords play each other. Needs an APIShared with the spectator overload (see Requirements); the overload is called through reflection, so the mod builds against any APIShared. Without it the mod logs one error, `Spectator=true needs an APIShared build with spectator support (StartSkirmish(..., bool spectator))`, and starts nothing |

An invalid configuration (empty map, unknown lord) is logged once as an error and nothing is started.

## Flow

1. `start-skirmish` (unbound step, 5 min deadline): main menu -> local skirmish lobby -> map -> opponents ->
   (peace time) -> Play, until APIShared reports the managed mission.
2. `close-briefing` (mission-bound step, 60 s deadline): after the start the game shows a **briefing screen**
   (map title, lord portraits) and the simulation does not advance until it is closed. The step waits up to
   10 s (wall clock, from the start of this step) for `MainViewModel.Instance.Show_HUD_Briefing` to become true,
   then closes it with the game's own `MainViewModel.Instance.ButtonBriefingResume(null)` and waits until
   `Show_HUD_Briefing` is false. If no briefing appears within those 10 s the step logs that and continues.
3. `run-game-time` (mission-bound step): waits for a **fresh PlayState** of that mission, then for native tick
   progress (1 s of game time), then for `RunMinutes` of game time. The deadline is wall-clock time
   (`RunMinutes * 4 + 2` minutes) so a hung or paused game fails instead of waiting forever. If the mission
   ends or is replaced the step fails.
4. APIShared logs the terminal `INGAME_TEST ... result=PASS|FAIL|CANCELLED` line; the plugin adds a
   `TESTKIT scenario:` summary line. With `QuitWhenDone` the game exits about 2 seconds later (after the log is flushed).

The start is driven by an APIShared before-render registration, not by `Update`: Script Extender destroys early
plugin components during startup, so a plugin MonoBehaviour cannot be relied on after `Awake`.

## Expected log lines

```
[Info   :Testkit Example Scenario] TESTKIT scenario: run 3f9c... started: map=Some Map.map opponents=SK_RAT,SK_SNAKE peace=default run=3min quit=False spectator=False
[Info   :Testkit Example Scenario] [2026-11-29 16:12:21.978] INGAME_TEST run=3f9c... step=start-skirmish
[Info   :Testkit Example Scenario] [2026-11-29 16:12:30.100] INGAME_TEST run=3f9c... step=close-briefing
[Info   :Testkit Example Scenario] TESTKIT scenario: closing the briefing screen.
[Info   :Testkit Example Scenario] TESTKIT scenario: briefing closed.
[Info   :Testkit Example Scenario] [2026-11-29 16:12:40.200] INGAME_TEST run=3f9c... step=run-game-time
[Info   :Testkit Example Scenario] TESTKIT scenario: mission 7 is running (Some Map), waiting 3 min of game time.
[Info   :Testkit Example Scenario] [2026-11-29 16:15:18.047] INGAME_TEST run=3f9c... result=PASS step=run-game-time detail=
[Info   :Testkit Example Scenario] TESTKIT scenario: run 3f9c... finished: Passed (last step run-game-time)
```

The plugin hands its own BepInEx logger to `Automation.Start`, so the `INGAME_TEST` lines carry the same log
source as the plugin's own lines: the plugin name, `Testkit Example Scenario`. `tools/analysis/test_results.py`
accepts any number of `[...]` prefixes in front of `INGAME_TEST`, so these lines are found as they are.
APIShared's logger adds the `[yyyy-MM-dd HH:mm:ss.fff]` timestamp after the BepInEx `[Level:Source]` prefix; the
`TESTKIT` lines of this plugin have no timestamp. The map name in the `is running` line is the lifecycle name,
else the game's current map name; if both are empty the parentheses are left out.

Without a briefing the two `closing`/`closed` lines are replaced by
a warning, `[Warning:Testkit Example Scenario] TESTKIT scenario: no briefing seen within 10 s; continuing.` With `Spectator = true` and an APIShared that lacks
the spectator overload the only output is the error line from the Configuration table; no run is started.
The `INGAME_TEST` line format (log prefix, timestamp, fields) is taken from a real game run; the run ids, step timestamps and the map in the example above are illustrative, and the `TESTKIT` lines are modelled on the code. The test fixture `tools/analysis/tests/fixtures/real_run_log.txt` holds verbatim lines of a real run.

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

`StartSkirmish` accepts only the **built-in** lords: native `AILords` values `SK_RAT` (1) up to `SK_DLC4B` (29);
values from `SK_X1` on (the custom slots) are rejected, and APIShared does not bypass DLC eligibility. So this
scenario cannot select a custom lord such as "Bischof" by name. Two ways to test one:

- An AI installed by replacing a Vanilla lord's files (same file names as, say, the Rat) is picked by that lord's
  name here: `Opponents = Rat` then plays your replacement. The Observer cannot tell it apart and reports `SK_RAT`.
- Otherwise add the custom lord manually in the lobby, or use `StartSkirmish`'s `beforeLaunch` hook in your own
  scenario to prepare the world; adding a custom lord in the lobby is not part of the Automation API.

## Build

```
dotnet build -c Release
```

from `mods/ExampleScenario`; output in `build/ExampleScenario/bin/Release/net481/`. Set `GameDir` if the game is
not in the default Steam folder. Tests for the pure parts (`OpponentList`, `BriefingGate`, `SpectatorOverload`, `MapLabel`): `dotnet test -c Release` in
`mods/ExampleScenario.Tests`. Everything else needs the running game and is verified there.
