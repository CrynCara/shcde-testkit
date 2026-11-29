# Observer log format (schema 1)

The Observer mod writes one log file per mission to `BepInEx/testkit/observer-<timestamp>.jsonl`.
The tools in `tools/analysis` read it. This document is the contract between both.

## File rules

- UTF-8 without BOM, `\n` line endings, **one JSON object per line**, no pretty printing.
- The writer flushes after every line, so a crash leaves at most one truncated last line. Readers must skip invalid lines (the bundled reader does, with a notice on stderr).
- Readers accept several missions in one file, in sequence: each begins with `mission_start` and normally ends with `mission_end`. A mission without `mission_end` (crash, forced quit) is valid. (The bundled writer produces one mission per file.)
- **One new file per mission; never append to an existing file.** The writer creates `observer-<timestamp>.jsonl` when it writes the mission's `mission_start` (at the mission's first simulation tick; exclusive create; if the name exists, add a suffix) so truncated lines of an earlier crash can never be glued to new data. A mission that ends before its first tick produces no file.
- Numbers are JSON numbers written with `.` as decimal separator (invariant culture), never localized, never quoted. Only **finite** numbers are allowed: `NaN`/`Infinity` are not valid JSON, so the writer omits such a field instead. Counts (`gold`, `population`, values inside `units`/`buildings`) are integers; `popularity` is a number (integer or float); `t` is a float.
- Unknown extra fields (on any line, at any level) **must be ignored** by readers. New optional fields do not change `schema`; only incompatible changes bump it.

## Common fields (every line)

| field | type | meaning |
|---|---|---|
| `schema` | int | always `1` in this version |
| `type` | string | `"mission_start"`, `"sample"` or `"mission_end"` |
| `t` | number | mission game time in seconds (float), taken from the mission clock / simulation tick, **not** Unity real time. Starts near 0 per mission and does not advance while the game is paused. |
| `wall` | string | local wall-clock time, ISO-8601 without zone, e.g. `2026-11-29T10:15:30.123` |

## `mission_start`

| field | type | meaning |
|---|---|---|
| `map` | string | map name (empty string if unknown). In a skirmish this is the game's current map name: the lobby row text for lobby starts (may be the save name when a save is loaded). Campaign and editor missions currently give an empty string unless the game reports a name |
| `mode` | string | `"skirmish"`, `"campaign"`, `"editor"` or `"unknown"` |
| `spectator` | bool | optional: `true` in a spectator game (no human player), `false` otherwise. **Omitted when the writer could not tell**, and absent from files written by older versions; readers must treat a missing field as unknown, not as `false` |
| `players` | array | one entry per player slot in the mission |

Player entry:

| field | type | meaning |
|---|---|---|
| `id` | int 1..8 | player slot number |
| `lord` | string or null | AI lord name as the game's enum name, not translated (e.g. `"SK_RAT"`), null if not an AI or unknown |
| `custom_lord` | string or null | name of a custom (mod) lord occupying the slot, else null |
| `is_ai` | bool | true for AI players |
| `is_local` | bool | the game's local player slot, see "`is_local` in spectator games" below |

### `is_local` in spectator games

`is_local` reports the game's own notion of the local player id (the id the engine and Script Extender return
for "the player on this machine"). In a normal game that is the human player. In a **spectator** game nobody
is controlled: the engine keeps the local player id at slot 1, and slot 1 is an AI. So in a spectator game
exactly one player (normally slot 1) has `is_ai: true` **and** `is_local: true`. That is not an error. Use
`spectator` (when present) to tell the two cases apart. The mission `reason` in `mission_end` is judged from
the local slot's point of view, which means nothing in a spectator game: when `spectator` is true the writer
always writes `reason: "unknown"` and keeps `winners` (the players the game marked as winners).

## `sample`

Written every N seconds of game time (default 30).

| field | type | meaning |
|---|---|---|
| `players` | array | one entry per player |

Player entry:

| field | type | meaning |
|---|---|---|
| `id` | int 1..8 | matches `mission_start` |
| `alive` | bool | false once the player is defeated |
| `gold` | number | treasury. **Can be negative**: AI players have been seen with a negative value early in a game (for example -78 and then -300) while other lords held about 1900. The writer records the game's value as it is |
| `popularity` | number | popularity value |
| `population` | number | number of peasants/workers as far as readable |
| `units` | object | `{ "<type_name>": count }` military/other units, only types with count > 0 |
| `buildings` | object | `{ "<type_name>": count }` buildings, only types with count > 0 |

**Every field except `id` is optional.** The writer omits a field when the value cannot be read reliably (nothing is guessed). **Readers must treat a missing field as unknown, never as zero.** An empty `units` object means "known, none"; an absent `units` means "unknown". A player may be **absent from a sample**; that means unknown (not dead). Only `alive: false` says defeated. Type names are the game's enum names as exposed by Script Extender (e.g. `CHIMP_TYPE_ARCHER`, `STRUCT_HOVEL`) and are not translated.

## `mission_end`

| field | type | meaning |
|---|---|---|
| `reason` | string | `"win"`, `"loss"`, `"quit"` or `"unknown"` (from the local player's point of view) |
| `winners` | array of int | optional; ids of winning players |

## Forward compatibility rules for readers

- Unknown enum strings (`mode`, `reason`, ...) are accepted and shown as-is.
- Records with an unknown `type` are ignored; the reader prints one summarized notice per unknown type.
- A `schema` other than `1` gives one warning; known fields are still read on a best-effort basis.
- A `sample` whose `t` is missing, not a number, boolean or non-finite is skipped (one summarized notice). Booleans are never accepted as numbers or as player ids; duplicate player ids in one entry list use the first and print a notice.
- Readers accept a UTF-8 BOM.

## Example

```jsonl
{"schema":1,"type":"mission_start","t":0.0,"wall":"2026-11-29T10:00:00.000","map":"Test","mode":"skirmish","players":[{"id":1,"lord":null,"custom_lord":null,"is_ai":false,"is_local":true},{"id":2,"lord":"SK_RAT","custom_lord":null,"is_ai":true,"is_local":false}]}
{"schema":1,"type":"sample","t":30.0,"wall":"2026-11-29T10:00:30.100","players":[{"id":1,"alive":true,"gold":1000,"popularity":50,"population":12,"units":{"CHIMP_TYPE_ARCHER":2},"buildings":{"STRUCT_HOVEL":4}},{"id":2,"alive":true,"gold":900}]}
{"schema":1,"type":"mission_end","t":61.5,"wall":"2026-11-29T10:01:02.000","reason":"win","winners":[1]}
```

## Reader behaviour (`tools/analysis/observer_lib.py`)

- Invalid JSON, non-object lines and lines with an unknown `type` are skipped with a notice on stderr; the number of skipped lines is reported.
- Blank lines are ignored silently.
- A `sample` before any `mission_start` starts an implicit mission without start info.
