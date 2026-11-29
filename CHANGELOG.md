# Changelog

All notable changes to this project are documented in this file.

## 0.1.0 - 2026-11-29

Added:

- Observer mod (`mods/Observer`): read-only mission timeline logger writing the schema 1 JSONL format (`docs/OBSERVER_FORMAT.md`), one file per mission; `mission_start.map` falls back to the game's current map name; optional `spectator` field; `mission_end` on window close and on `Application.Quit()` via `Application.quitting` (`end_cause` `ApplicationExit`).
- ExampleScenario mod (`mods/ExampleScenario`): automated local skirmish through APIShared Automation (configurable map, built-in AI lords, game-time run length, optional quit, `INGAME_TEST` result), `close-briefing` step, `Spectator` option via reflection on the not yet released APIShared spectator overload; disabled by default. Custom lords are not selectable (documented).
- Python analysis tools in `tools/analysis` (`observer_summary.py`, `compare_runs.py`, `test_results.py`) with unit tests; `test_results.py` accepts the `[timestamp]` before `INGAME_TEST`, and `INGAME_TEST` lines without `run=` fail the check.
- Win32 helpers in `tools/win32`: `game-start.ps1` (direct start without Steam, with safety checks), `game-stop.ps1`, `game-control.ps1`, `keep-running.ps1`.
- Documentation: test method (`docs/METHOD.md`) with the documented Win32 click sequence for a spectator start.
- Build output defaults to `build/` inside the repository.

Verified:

- In game on 2026-11-29 (build 24816905, Script Extender 2.14.1, local unreleased APIShared build); see "Verification status" in `docs/METHOD.md`. The `game-stop.ps1` graceful path is not yet verified.
