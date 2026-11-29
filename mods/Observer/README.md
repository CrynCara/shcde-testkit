# Observer

A read-only BepInEx 5 plugin for Stronghold Crusader: Definitive Edition. During every mission it
writes a timeline log as JSON lines: one `mission_start`, a `sample` every N seconds of mission game
time, and one `mission_end`. The format is specified in [docs/OBSERVER_FORMAT.md](../../docs/OBSERVER_FORMAT.md)
(schema 1). Read the logs with the tools in [tools/analysis](../../tools/analysis), for example
`py -3 tools/analysis/observer_summary.py BepInEx/testkit/observer-20261129-100000.jsonl`.

The plugin never changes game state. It only calls Script Extender getters and APIShared observation APIs.

## Requirements

- Game build 2.8.0.2, BepInEx 5
- Script Extender (`000shcdese`) 2.14.0 or later (tested with 2.14.1)
- APIShared (`APIShared_Serp`) 0.26.0 or later (`SimulationTickEvents`/`SimulationClock` from 0.23.0,
  player defeat state from 0.24.0, `ModApiClient.Ui` before-render work from 0.26.0)

## Install

1. Build (see below), or take `Testkit.Observer.dll` and `info.json` from a release.
2. Create the folder `BepInEx/plugins/Observer` in your game folder.
3. Copy `Testkit.Observer.dll` and `info.json` there.
4. Start a mission. The BepInEx log shows `TESTKIT observer: mission <n> (<mode>) -> <path>`.

Back up your game folder first, and never launch the game through Steam online if you keep an older build.

## Output

- Folder: `BepInEx/testkit` in the game folder (config `OutputFolder`).
- **One new file per mission**: `observer-<yyyyMMdd-HHmmss>.jsonl`, created at the first simulation tick of the
  mission. An existing file is never opened again; if the name is taken, `-1`, `-2`, ... is appended.
- UTF-8 without BOM, `\n` line endings, flushed after every line.
- A mission that ends before its first simulation tick produces no file (the log says so).

## Configuration

`BepInEx/config/xcara.testkit.observer.cfg`, section `[Observer]`:

| key | default | meaning |
|---|---|---|
| `Enabled` | `true` | write a log for each mission; read at mission start |
| `IntervalSeconds` | `30` | seconds of mission game time between samples (1 to 3600); read at mission start |
| `OutputFolder` | `BepInEx/testkit` | output folder; a relative path is relative to the game folder |

## What is recorded and where it comes from

All game reads happen on the simulation thread inside the APIShared `SimulationTickEvents` callback.
Native pointers and spans never leave that callback; the results are queued as plain data. Names are
resolved, serialized and written to the file on the Unity thread by an APIShared `Ui.TryRegisterBeforeRender`
registration (requested after every queued record; it also runs while the game is paused), outside the
simulation path. The plugin does not rely on its own MonoBehaviour after `Awake`, because SHCDE destroys early
plugin components during startup cleanup. At application exit the end of the mission is written synchronously
when the lifecycle notification arrives on the Unity thread. The queue keeps at most 64 pending samples; when
the writer cannot keep up the oldest samples are dropped with one warning (start, end and errors are kept).

### Clock (`t`)

| field | source |
|---|---|
| `t` | APIShared `SimulationTickEvents` map tick (Script Extender `GetElapsedMapTicks`, does not advance while paused), elapsed since the first tick of the mission (`SimulationClock.TryGetElapsedTicks`), divided by 40 (`DeterministicClock.BASE_TICKS_PER_SECOND`) |
| `wall` | local `DateTime.Now` when the record was taken |

`t` therefore starts at 0 for every mission, including a loaded save. Samples are taken at the first tick at
or after each multiple of `IntervalSeconds * 40` ticks. Between samples only the win/loss flags are read
(no allocation).

### `mission_start`

| field | source |
|---|---|
| `map` | APIShared `MissionContext.MapName` when present. A skirmish started from the lobby has none, so for `skirmish` only the game's own `GameData.currentMapName` is used (the game's current map name: the lobby row text, `selectedMPHeader.display_filename`, for lobby starts; may be the save name when a save is loaded). Other modes stay empty rather than risk a stale name. Empty if unknown |
| `mode` | APIShared `MissionContext.Mode.Kind`: `MapEditor`/editor start = `editor`, `CustomGame` = `skirmish`, `Campaign` = `campaign`, everything else `unknown` |
| `players` | slots that take part: the local player, every AI slot, every slot with a lord unit, every slot owning an alive unit or building at the first tick |
| `id` | slot number 1..8 |
| `lord` | SE `GamePlayerManagerAPI.GetAILord` (the game's `Enums.AILords` name, e.g. `SK_RAT`; not translated); null for non-AI slots |
| `custom_lord` | SE `GameAIManagerAPI.GetCustomAILordNameByPlayerId`, only when `IsCustomLord` (slots `SK_X1`..`SK_X8`); else null. A custom AI installed by replacing a Vanilla lord's files is not detectable and shows as that Vanilla lord |
| `is_ai` | `GetAILord != SK_NULL` (same rule as SE `IsAIPlayer`) |
| `is_local` | APIShared `MissionContext.LocalPlayerId`, fallback SE `GetLocalPlayerId`: the game's local player slot. **In a spectator game this is slot 1, an AI** (the engine does not move it), so one AI player has `is_local: true`; see `spectator` below and the format document |

### `sample` (per player)

| field | source |
|---|---|
| `gold` | SE `TryGetPlayerResourcesById` -> `r_TotalGoodsGold` (what `GetPlayerGold` returns) |
| `popularity` | `r_CurrentPopularity / 100` (the native value is stored times 100; SE clamps `SetPlayerPopularity` to 10000). Shown as 0..100 like in game |
| `population` | `r_TotalPopulation` (the value Vanilla uses for food consumption and the fear-factor popularity effect) |
| `units` | SE `GameUnitManagerAPI.GetUnitsAsSpan`, alive units by the SE `UnitPredicates.IsAlive` rule (`AliveState.IsAlive` and not killed by a projectile), grouped by `r_ControllableForPlayerId` and `eChimps` name. Includes workers, peasants and the lord |
| `buildings` | SE `GameBuildingManagerAPI.GetBuildingsAsSpan`, alive buildings by the SE `BuildingPredicates.IsAlive` rule, grouped by `r_PlayerIdOwner` and `eStructs` name |
| `alive` | APIShared player defeat state (`IPlayerDefeatStateCapability.TryGetObservedState`): when readable, `alive = !IsEliminated` (official loss or confirmed lord death). Fallback: Vanilla's `r_WinLossState == Loss` gives `false`. Otherwise omitted |

A field is omitted when its source cannot be read (player resources unavailable, empty unit or building
array). Nothing is guessed. An empty `units`/`buildings` object means "read, none".

### `mission_end`

| field | source |
|---|---|
| `reason` | `win`/`loss` from the local player's last `r_WinLossState` seen in the simulation; otherwise `unknown`; always `unknown` in a spectator game (the local slot is an AI). `quit` is never written because leaving a mission is not distinguishable reliably from other ends |
| `winners` | slots whose last `r_WinLossState` was `Win`; omitted when none |
| `t` | time of the last simulation tick seen (the clock keeps running after an observation error) |

### Extra fields (readers ignore them, see the format's forward-compatibility rules)

| field | records | meaning |
|---|---|---|
| `tick` | all | elapsed map ticks since the mission's first tick (the integer behind `t`) |
| `map_tick` | `mission_start` | raw native map tick at the first tick (non-zero for loaded saves) |
| `ticks_per_second` | `mission_start` | divisor used for `t` (40) |
| `mode_detail` | `mission_start` | APIShared `GameModeKind` name (e.g. `CustomGame`, `VanillaTrail`) |
| `spectator` | `mission_start` | `true`/`false` from the engine's play state (`GameData.lastGameState.spectatorMode != 0`), read when the first record is written; omitted while no play state is available |
| `end_cause` | `mission_end` | APIShared `MissionEndReason` (`SceneChanged`, `Replaced`, `ApplicationExit`, ...) |
| `observer_stopped` | `mission_end` | `true` when observation stopped early after an error |

### Not recorded (omitted fields)

- **Peasants/workers split** in `population`: SE exposes several related counters (`r_TotalPeasants`,
  `r_TotalCivilians`, `r_ReadyPeasants`, `r_ExistingPeasants`) without documented meaning. Only
  `r_TotalPopulation` is used; the per-type breakdown is available in `units`.
- **Other goods, food, weapons**: available in SE but not part of format schema 1.
- **Walls, towers drawn as wall tiles**: buildings are counted from the building array only.
- **`quit` end reason**: see above.
- **Map name outside skirmishes**: campaign and editor missions have an empty `map` unless APIShared reports a
  name; the game's own current-map value can be stale there, so it is not used.

### Application exit

The observer hooks `Application.quitting` (Unity thread). When the game is closed, or quit by `Application.Quit()`
(for example APIShared Automation `quitWhenDone`, which does not pass the game's own exit path and therefore raises
no mission lifecycle end), the active mission is ended with `end_cause` `ApplicationExit`, the pending queue is
drained and `mission_end` is written synchronously before the process ends. It is written at most once per mission.
Only the observer's own file is written; nothing touches the simulation.

### Observations

- **Gold can be negative.** In the first real run (spectator skirmish, four AI lords) one lord (slot 4) reported
  `gold` -78 at t=30 s, then -300 at t=60, 90 and 120 s and 0 at 150 s, while the others held 1860 to 1931 at
  30 s. `gold` is read straight from the game's player resources (`r_TotalGoodsGold`, a signed 32-bit field),
  the same field Script Extender's `GetPlayerGold` returns; the other values of that run matched the in-game HUD.
  No clamping or conversion happens in the Observer, so this is the game's state (an AI that spends ahead of its
  income). It is documented, not corrected.

## Errors

Every error is logged once per mission with the prefix `TESTKIT observer` (BepInEx log). Observation of that
mission stops; the game continues. After a read error the file stays open and still gets its
`mission_end` (with `observer_stopped: true`); after a write error the file is closed (logged once, separately
from an earlier read error). Missing optional
services (simulation ticks, defeat state) are logged as warnings at startup.

## Build

```
dotnet build -c Release
```

from `mods/Observer`. The project references the installed game, Script Extender and APIShared; set `GameDir`
if your game is not in the default Steam folder. Output: `build/Observer/bin/Release/net481/`.

Tests of the pure parts (serialization, file rules, Python reader cross-check) need no game:

```
dotnet test -c Release
```

from `mods/Observer.Tests` (net10.0, MSTest). One test writes a log with the real writer and reads it through
`tools/analysis/observer_lib.py` (`py -3`); it is reported as inconclusive when Python is missing.
