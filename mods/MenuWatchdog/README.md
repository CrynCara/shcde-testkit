# MenuWatchdog

A small BepInEx 5 plugin for **test copies of the game**: it closes a game that sits idle in the main menu.

Typical cases:

- the test plugin did not start its run (disabled, wrong configuration, APIShared not ready);
- the game went back to the main menu after a run without quitting;
- a script started the game and then lost track of it.

Without the watchdog such a game keeps its memory (several GB) and any booking of the copy until someone stops it
by hand.

**Disabled by default.** `Enabled = false` means the plugin does nothing. Do not enable it in a game you play.

## How it works

- Every frame the plugin notes whether the game shows a menu screen without a mission: main menu, skirmish
  lobby, options and the other front-end screens, but not the intro video. ("Main menu" below means all of them: a
  run that failed while setting up a skirmish leaves the game in the lobby, not on the main menu page.)
- A background thread measures how long the main menu has been shown **with nobody using the game**. Leaving the
  menu resets the time. With `ResetOnInput` (default), keyboard or mouse input while this game's window is in the
  foreground resets it as well, so a person sitting in the menu is never thrown out.
- After `IdleMinutes` the game is closed: `Application.Quit` on the next frame. If no frame comes within
  10 seconds (a game without focus and without `runInBackground` stops rendering), the main window gets a close
  message, like `tools/win32/game-stop.ps1`.
- If the game is still running `ForceAfterSeconds` after that, the process is ended. Nothing is saved in the main
  menu, so nothing is lost.

The decision runs on a background thread on purpose: a game paused in the background is still closed.

The same code is in the shared helpers (`Testkit.Harness.MenuWatchdog`, see [TestHelpers](../TestHelpers)); a test
plugin can use it through `ScenarioOptions.MenuIdleLimit` instead of installing this plugin. This plugin does not
need the harness DLL.

## Requirements

- Game build 2.8.0.2, BepInEx 5 (no Script Extender or APIShared API is used)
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
| `IdleMinutes` | `10` | idle time in the main menu before the game is closed; must be longer than your test plugin waits in the menu before it starts (ExampleScenario: up to about 3 minutes) |
| `ResetOnInput` | `true` | keyboard or mouse input in this game's foreground window resets the idle time |
| `ForceAfterSeconds` | `120` | end the process if the game is still running this long after the close; `0` = never |

## Expected log lines

```
[Info   :Testkit Menu Watchdog] TESTKIT menu watchdog: started: closes the game after 10 min idle in the main menu (input in the game window resets the time); ends the process 120 s later if it is still running.
[Info   :Testkit Menu Watchdog] TESTKIT menu watchdog: main menu idle; closing the game in 10 min unless it leaves the menu or gets input.
[Info   :Testkit Menu Watchdog] TESTKIT menu watchdog: main menu idle for 10 min; closing the game.
[Info   :Testkit Menu Watchdog] TESTKIT menu watchdog: Application.Quit
```

The "main menu idle" line appears once each time the game comes back to the main menu; restarts of the idle time
after input are not logged.
