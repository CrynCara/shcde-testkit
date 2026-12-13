# MenuWatchdog

A small BepInEx 5 plugin for **test copies of the game**: it closes a game that is stuck.

Two checks:

- **Idle in the main menu** (`IdleMinutes`): the test plugin did not start its run, the game went back to the menu
  after a run without quitting, or a script started the game and lost track of it.
- **Mission without game time** (`StallMinutes`): the mission waits for a screen nobody closes (a late briefing),
  sits in the pause menu, or froze.

Without the watchdog such a game keeps its memory (several GB) and any booking of the copy until someone stops it
by hand.

**Disabled by default.** `Enabled = false` means the plugin does nothing. Do not enable it in a game you play.

## How it works

- Every frame the plugin notes what the game shows: a menu screen without a mission (main menu, skirmish lobby,
  options and the other front-end screens, but not the intro video), or a mission scene (skirmish, campaign mission
  or tutorial, loading or running; the intro and story videos do not count). "Main menu"
  below means all front-end screens: a run that failed while setting up a skirmish leaves the game in the lobby, not
  on the main menu page.
- The game time comes from APIShared's simulation ticks (`SimulationTickEvents`). A mission without a tick for
  5 seconds counts as stalled; map loading, the pause menu, an open briefing and the victory or defeat screen
  count too.
- A background thread measures both times. Leaving the state resets its time (a tick ends a stall). With
  `ResetOnInput` (default), keyboard or mouse input while this game's window is in the foreground resets them as
  well, so a person using the game is never thrown out.
- At a limit the game is closed: `Application.Quit` on the next frame. If no frame comes within 10 seconds (a
  game without focus and without `runInBackground` stops rendering), the main window gets a close message instead,
  like `tools/win32/game-stop.ps1`.
- If the game is still running `ForceAfterSeconds` after that, the process is ended. A modded game can hang while
  it shuts down, and then the game's own threads (this watchdog too) may stop. So the quit also starts a small hidden
  PowerShell process that waits for the game to exit and ends it after `ForceAfterSeconds` if it did not; it checks
  the process start time, so a new process with the same id is never touched.

The decision runs on a background thread on purpose: a game paused in the background is still closed.

The same code is in the shared helpers (`Testkit.Harness.MenuWatchdog`, see [TestHelpers](../TestHelpers)); a test
plugin can use it through `ScenarioOptions.MenuIdleLimit` and `StallLimit` instead of installing this plugin.
This plugin does not need the harness DLL.

## Requirements

- Game build 2.8.0.2, BepInEx 5
- APIShared for the stalled-mission check (simulation ticks). The APIShared calls are kept apart so that the menu
  check should still work without it (then the plugin logs that stalled missions are not detected); this case is
  not tested.
- Windows (input and window functions of `user32.dll`)

## Install

1. Build: `dotnet build -c Release` (output: `build/MenuWatchdog/bin/Release/net481`).
2. Create `BepInEx/plugins/MenuWatchdog` in the game folder, copy `Testkit.MenuWatchdog.dll` and `info.json` there.
3. Start the game once; this writes `BepInEx/config/xcara.testkit.menuwatchdog.cfg`. Set `Enabled = true`.

## Configuration

Section `[MenuWatchdog]`:

| key | default | meaning |
|---|---|---|
| `Enabled` | `false` | use the watchdog |
| `IdleMinutes` | `10` | idle time in the main menu before the game is closed; `0` = off; must be longer than your test plugin waits in the menu before it starts (ExampleScenario: up to about 3 minutes) |
| `ResetOnInput` | `true` | keyboard or mouse input in this game's foreground window resets both times |
| `StallMinutes` | `10` | time in a mission without game time before the game is closed; `0` = off |
| `ForceAfterSeconds` | `120` | end the process if the game is still running this long after the close; `0` = never |

## Expected log lines

```
[Info   :Testkit Menu Watchdog] TESTKIT watchdog: started: closes the game after 10 min idle in the main menu or 10 min in a mission without game time (input in the game window resets the time); ends the process 120 s later if it is still running.
[Info   :Testkit Menu Watchdog] TESTKIT watchdog: simulation ticks available; stalled missions are detected.
[Info   :Testkit Menu Watchdog] TESTKIT watchdog: main menu idle; closing the game in 10 min unless it leaves the menu or gets input.
[Info   :Testkit Menu Watchdog] TESTKIT watchdog: main menu idle for 10 min; closing the game.
[Info   :Testkit Menu Watchdog] TESTKIT watchdog: a helper process ends the game if it still runs 120 s after the quit.
[Info   :Testkit Menu Watchdog] TESTKIT watchdog: Application.Quit
```

A stalled mission logs `no game time for 5 s in scene <scene>[, briefing shown]; closing the game in ...` and later
`no game time for 10 min in scene ...; closing the game.`; the scene name and the briefing flag tell what the game
was waiting for.

The "main menu idle" and "no game time" lines appear once each time the state starts; restarts of the time after
input are not logged.
