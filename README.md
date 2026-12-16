# shcde-testkit

A testing toolkit for mods of **Stronghold Crusader: Definitive Edition** (SHC DE).
It helps you test mods reproducibly in the real game instead of guessing:

- **In-game setup** via APIShared Automation (scripted starting conditions)
- **Observer mod** that writes a timeline log of what happens during a match
- **Offline analysis** of those logs (Python)
- **Win32 helpers** for window and input automation

## Quick start

1. Back up your game folder; start the game **offline** (never through Steam online). The offline start is `tools/win32/game-start.ps1`, which starts the exe directly and needs `steam_appid.txt` next to it.
2. Install the [Observer](mods/Observer/README.md) and, to automate the match, the [ExampleScenario](mods/ExampleScenario/README.md). Configure the scenario in `BepInEx/config/xcara.testkit.examplescenario.cfg`, section `[Scenario]`: `Enabled = true`, `Map`, `QuitWhenDone = true`.
3. Start the game and let the scenario run.
4. Evaluate:

```
py -3 tools/analysis/test_results.py "<game>/BepInEx/LogOutput.log" --require-runs
py -3 tools/analysis/observer_summary.py "<game>/BepInEx/testkit/observer-<timestamp>.jsonl"
```

The full method is in [docs/METHOD.md](docs/METHOD.md). Verified in game on 2026-11-29 (see its "Verification status"); the spectator start was verified only with a local, unreleased APIShared build (spectator support is pending upstream), and the `game-stop.ps1` graceful path is not yet verified in game.

## Contents

- [docs/METHOD.md](docs/METHOD.md) - test method: five-step workflow, diagnostic log technique, rules for AI assistants, known limitations
- [docs/OBSERVER_FORMAT.md](docs/OBSERVER_FORMAT.md) - log format of the Observer mod (JSONL, schema 1)
- [mods/Observer](mods/Observer) - read-only timeline logging mod (BepInEx 5; tests in `mods/Observer.Tests`: `dotnet test -c Release`)
- [mods/ExampleScenario](mods/ExampleScenario) - example test scenario: automated skirmish via APIShared Automation, disabled by default (tests in `mods/ExampleScenario.Tests`: `dotnet test -c Release`)
- [mods/TestHelpers](mods/TestHelpers) - shared helpers for test plugins (`Testkit.Harness.dll`): run frame with watchdog, result protocol, simulation access, opponent list with custom lords, mute, camera on a tile, screenshot (tests in `mods/TestHelpers.Tests`: `dotnet test -c Release`)
- [mods/Mute](mods/Mute) - silences the game inside the process for test runs, disabled by default
- [mods/LocalNet](mods/LocalNet) - two game copies on one PC play a multiplayer match with each other over 127.0.0.1 (no second Steam account) and report every desync; run with `tools/win32/local-net-pair.ps1`, inactive otherwise
- [mods/MenuWatchdog](mods/MenuWatchdog) - closes a test game that sits idle in the main menu, disabled by default
- [tools/analysis](tools/analysis) - offline log analysis (`observer_summary.py`, `compare_runs.py`, `test_results.py`; Python 3, stdlib only; tests: `py -3 -m unittest discover -s tools/analysis/tests`)
- [mods/InstanceWindow](mods/InstanceWindow) - preloader patcher for game instances (window title for UU-ImGUI)
- [tools/win32](tools/win32) - Win32 helpers: `game-instance.ps1` (isolated game copies so several games run at once), `game-booking.ps1` (booking list for the copies, unused bookings free themselves after 10 minutes), `game-start.ps1` (start the exe directly, no Steam, with safety checks), `game-stop.ps1` (graceful close; graceful path not yet verified in game), `game-control.ps1` (mouse/keyboard/screenshots) and `keep-running.ps1` (keep game focused, periodic screenshots); PowerShell 5.1

## Requirements

- Stronghold Crusader Definitive Edition, Steam build **24816905** (version **2.8.0.2**)
- BepInEx 5
- Script Extender **>= 2.14.0** (tested with 2.14.1)
- [APIShared](https://github.com/SHCDE-APIShared/APIShared) (`develop`, with the Automation API)
- Python 3 (analysis tools) and Windows PowerShell 5.1 (Win32 tools)

## Safety

- Never launch the game through Steam online while you keep an older build. Steam will update it immediately.
- Back up your game folder before making any changes to it.
- Change the game folder only with the owner's explicit permission. AI assistants: see [For AI assistants](docs/METHOD.md#for-ai-assistants).
- This repository contains **no game assets**. Bring your own installation.

## License

MIT - see [LICENSE](LICENSE).
