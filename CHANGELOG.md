# Changelog

All notable changes to this project are documented in this file.

## 0.3.0 - 2026-12-17

Added:

- `mods/LocalNet` and `tools/win32/local-net-pair.ps1`: multiplayer test with two game instances on one PC. The plugin answers the Steamworks.NET calls for identity, lobby and messages over 127.0.0.1, brings both copies into one match, lets both human players build, tax, trade, recruit, move and attack, compares a state fingerprint at equal map ticks and the orders sent and received, counts the game's resyncs (chore 54/67) and checks with a deliberate difference that a desync is noticed. Only active in an instance and with the start variable set by the script. `steam_api64.dll` stays untouched.
- `tools/win32/game-booking.ps1`: booking list for a fixed set of instances shared by several testers (people, scripts or agent sessions). Take, Release, List and Check; unused bookings free themselves after 10 minutes (`-ExpireMinutes`), a booking never expires while its game runs; a booking made with a session ID requires that ID; Take refreshes the instance from its source folder and keeps it unavailable (`REFRESH REQUIRED`) until a refresh succeeds; free-memory check before Take. With `instance-check.ps1` in the instances folder, `game-start.ps1` and `game-stop.ps1` ask the list first. `game-instance.ps1` honours `instances-limit.txt`.
- `game-start.ps1 -IsolateSettings`: an instance gets its own APIShared personal settings in `<instance>\_profile\APIShared`; a refresh by `game-booking.ps1` deletes them.
- `mods/TestHelpers` (`Testkit.Harness.dll`): shared helpers for in-game test plugins. `Scenario` (wait for the main menu, `Automation.Start` with retries, watchdog with a global wall-clock limit and cancel, `runInBackground`, optional mute, summary), `TestReport` (`Report(check, ok, detail)` in the `test_results.py` format, summary in check order, unreported checks count as FAIL), `Simulation.Run` (`InSimulation` retried while the simulation is busy), `AudioMute`, `OpponentSpec`/`SkirmishSlots` (`[custom:]Name[/Castle][#Start[#Team]]` to `SkirmishAiSlot`, needs APIShared 0.85.0 or later), `CameraFocus.CentreOn` (feedback loop, map-edge limit) and `Screenshots.Capture` (waits for the file). Unit tests in `mods/TestHelpers.Tests`.
- `mods/MenuWatchdog`: stand-alone plugin that closes a stuck test game: idle in the main menu (`IdleMinutes`, default 10; every front-end screen counts, so a failed skirmish setup in the lobby too) or a mission without game time (`StallMinutes`, default 10; simulation ticks from APIShared; only mission scenes count, not the intro video). Input in the game window resets the times; `Application.Quit`, then a close message to the window if the game is paused, and a hidden helper process that ends the game after `ForceAfterSeconds` if it hangs while shutting down (the game's own threads may stop then); disabled by default. With `QuitWhenDone` the harness starts the same helper (`ScenarioOptions.EndHungQuitAfter`, default 2 minutes; `MenuWatchdog.EndProcessIfStillRunningAfter` for plugins that quit themselves). The same code is in the harness as `MenuWatchdog` (`ScenarioOptions.MenuIdleLimit`, `StallLimit`; the harness registers the tick feed), with the pure decision logic in `MenuIdleClock` (unit tested). With `QuitWhenDone` the harness now also quits when the run never started. `ScenarioOptions.CloseLateBriefing` closes a briefing that shows up while the run is active. ExampleScenario: new `MenuIdleMinutes`, `StallMinutes` and `CloseBriefing` (default `true`; a late briefing is now closed too).
- `mods/Mute`: stand-alone plugin that silences the game inside the process (audio listener, audio sources, video sound); disabled by default.
- ExampleScenario 0.2.0 uses the harness: `Opponents` accepts custom lords, castles, start positions and teams (APIShared 0.85.0 or later); new `TimeoutMinutes`, `Mute` and `Screenshot`; checks `opponents` (AI players counted inside the simulation) and, with `Screenshot`, `camera` and `screenshot`. `Testkit.Harness.dll` must be installed next to the plugin DLL. `OpponentList` moved to the harness as `OpponentSpec`.

Changed:

- `game-booking.ps1` (refresh) and `game-instance.ps1` copy with `robocopy /J` (unbuffered I/O). Buffered copies of several GB onto a slow SSD (a QLC drive once its write cache is full) filled the Windows write cache; while it drained, every write to that drive was throttled and every running test game on it froze on its next log line for 6 to 30 seconds, long enough for a multiplayer match to drop a player after 20 seconds. Unbuffered, the copy takes longer on such a drive, and the running games keep going.

Verified:

- In game on 2026-12-16 and 2026-12-17 (build 24816905, Script Extender 2.15.2, APIShared 0.91.0, two instances on one PC): LocalNet without gameplay mods 360 of 360 equal states in two 30-minute matches (roles swapped), 0 resyncs, counter-check detected; with a large set of gameplay mods equal states while saving and loading (loaded game continued, saved again and loaded again) and with 100 and 200 ms delay; a 49-minute match with AI raids and battering rams 590 of 590 equal states, 0 resyncs. Details in `mods/LocalNet/README.md`.
- On 2026-12-17: a buffered 2.5 GB plugin refresh onto a QLC SSD whose write cache was full froze two running instances for 8 and 16 seconds (the game's log write blocked, the main thread waited on the log lock); the same copy with `/J` ran without a stall (250 of 250 equal states).
- In game on 2026-12-13 (same setup, in a game instance): MenuWatchdog plugin with `IdleMinutes = 1` closed the game in the main menu by itself (`Application.Quit`). ExampleScenario with `MenuIdleMinutes = 4` and a map that does not exist: the run failed in `start-skirmish`, the game stayed in the skirmish lobby and was closed after 4 minutes (the first attempt only watched the main menu page and found this case). Stalled mission: a spectator skirmish with a single AI lord, which wins after about 9 seconds so the victory screen stops the game time; the MenuWatchdog plugin with `StallMinutes = 2` closed it 2 minutes later. The game hung while shutting down and the helper process ended it 120 s after the quit (an earlier attempt showed that the in-process kill never ran in this case, and that the intro scene was taken for a mission). Counter-check with the harness tick feed (`StallMinutes = 2`, two opponents, not spectator): briefing closed, 1 and 3 minutes of game time, `step=summary` PASS, no stall reported; the game hung after the quit and the helper ended it 120 s later. `test_results.py --require-runs` exit 0.
- In game on 2026-12-12 (build 24816905, Script Extender 2.15.2, local APIShared build 0.87.0, in a game instance): ExampleScenario 0.2.0 with the harness in spectator mode against a built-in lord with castle, start position and team plus an installed custom lord with castle, start position and team; `Mute` and the Mute plugin, checks `opponents`, `camera` (centred in one attempt) and `screenshot`, `step=summary` PASS, quit by itself; `test_results.py --require-runs` exit 0. The two earlier runs found and fixed: half the map size is not the centre tile (now `MapCentreTile`) and the camera drifted without `AllowMove = false`.

## 0.2.0 - 2026-12-08

Added:

- Several games at the same time: `tools/win32/game-instance.ps1` makes isolated copies of the game (instances). Each copy has `single-instance=` removed from `boot.config` (Unity refuses a second start otherwise) and its own product name of the same length (`...Edit_K1`), so its registry key and `AppData\LocalLow` folder (saves, settings, Script Extender lords) are separate. `-CopyUserData` copies both from the original; `instance.json` records the source folder.
- `mods/InstanceWindow`: BepInEx preloader patcher for instances. UU-ImGUI (Script Extender) finds the game window only by its original title; the patcher sets the instance's window title back so the ImGui overlay and its D3D11 hooks work.
- ExampleScenario: `RunInBackground` (default `true`) keeps the game running without focus, so instances can run scenarios side by side.
- `game-start.ps1`: the "already running" check only refuses a game started from the same folder; instances are checked against their source folder's Steam manifest; `-Windowed`/`-Width`/`-Height` and `-GameArgs`.
- `game-stop.ps1`: `-GameDir` ends only the game started from that folder; with several games running and no `-GameDir` it refuses unless `-All` is given.

Verified:

- In game on 2026-12-07 (build 24816905, Script Extender 2.14.1, local APIShared build): the original game plus two instances ran at the same time; both instances ran the ExampleScenario in spectator mode in parallel (3 min game time each, PASS, separate Observer files), quit by themselves, and the original game kept running. `game-stop.ps1 -GameDir` ended one instance while the others kept running, and refused without `-GameDir` while three games ran. ImGui found the window in each instance (`GAME WINDOW HWND` non-zero).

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
