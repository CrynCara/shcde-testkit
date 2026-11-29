# Testing method

How to test a Stronghold Crusader: Definitive Edition (SHC DE) mod in the **real game**, reproducibly, and
back the result with evidence. The method works for people and for AI assistants; the section
[For AI assistants](#for-ai-assistants) lists the extra rules for the latter.

Principle: build the match **inside the game** with APIShared Automation (no clicking at screen
coordinates), observe it with a read-only log, evaluate the log offline. Use outside input (the Win32 tools)
only for what cannot be done from inside.

## Compatibility frame

| Component | Version |
|---|---|
| Game | Stronghold Crusader Definitive Edition, Steam build **24816905** (version **2.8.0.2**); `CrusaderDE.dll` SHA-256 `FBCB9319...2831E2` (short form) |
| Script Extender | 2.14.0 or later (tested with 2.14.1) |
| Mod loader | BepInEx 5 |
| APIShared | current `develop` with the `Automation` API |

Other builds may work but are not covered. Note the build you tested in every report (step 5).

## The five steps

### 1. Back up

Before you change anything in the game folder (installing a mod, editing a config), copy the whole folder
to a dated backup, for example:

```powershell
robocopy "<game folder>" "<backup folder>\<date>_game_build24816905" /E /R:1 /W:1
```

Keep the Steam file `appmanifest_3024040.acf` (in `steamapps`) next to it; it records the build. Optionally
compare key files by hash (`Get-FileHash`) after copying.

### 2. Start offline

**Never start the game through Steam online** if you keep an older build: Steam updates it immediately.
Start the game directly from its exe with `tools/win32/game-start.ps1`: it refuses to start when Steam has
an update queued, when the build differs from `-ExpectedBuild`, or when `steam_appid.txt` is missing next to
the exe (without it the game hands over to Steam, which may update it; create that file yourself, the tool
never does). Alternatively put Steam in offline mode first, or use a launcher you set up for this. Then check in
the BepInEx console/log that your plugins loaded (`-WaitForLog` waits for the ready line).
`tools/win32/game-stop.ps1` ends the game gracefully afterwards (the graceful path is not yet verified in game).

### 3. Set up the match

Use the APIShared **Automation** API from a BepInEx plugin. Get the client with
`ApiShared.ForMod(yourGuid).Automation`, then start a run: a GUID, a sequence of named steps and a BepInEx
logger. Building blocks:

- `StartSkirmish(map, opponents, peaceTimeMinutes, beforeLaunch)`: main menu to a running local skirmish
  against built-in AI lords.
- `LoadSave(path)`: load a local save instead.
- `WaitForTicks(mission, count)`: wait for game (simulation) time; paused time does not count.
- Steps yield `AutomationWait.NextFrame`, `Delay` or `Until`, and fail by throwing. **Every step has a
  deadline** (also while the game is paused), so a hung game fails instead of waiting forever.
- Unbound steps (start skirmish, load save) come first; mission-bound steps (assertions) after. Wait
  separately for fresh PlayState and for native tick progress.
- The run logs one terminal line, `INGAME_TEST run=<id> result=PASS|FAIL|CANCELLED step=<name> detail=<text>` (the
  BepInEx logger puts `[Info   :Source] [2026-11-29 16:15:18.047] ` in front; `detail` may be empty or contain spaces), and can quit the
  game afterwards (explicit; applies after success, failure and cancellation).

The full contract is in the APIShared guide, section
[In-game test automation](https://github.com/SHCDE-APIShared/APIShared/blob/develop/docs/THIRD_PARTY_GUIDE.md#in-game-test-automation).
A small working scenario in this repository is [mods/ExampleScenario](../mods/ExampleScenario/README.md)
(configuration, flow, expected log lines); it is disabled by default.

Two things the scenario handles that a hand-written one must too:

- **The briefing screen.** After the skirmish starts the game shows a briefing (map title, lord portraits) and
  the simulation does not progress until it is closed, so waiting for ticks right after `StartSkirmish` would
  time out. The scenario has a `close-briefing` step: wait (up to 10 s) for
  `MainViewModel.Instance.Show_HUD_Briefing`, call `MainViewModel.Instance.ButtonBriefingResume(null)`, wait
  until `Show_HUD_Briefing` is false, and only then wait for PlayState and ticks.
- **Spectator mode** (`Spectator = true`): AI lords play each other with no human player. It uses the
  `StartSkirmish(map, opponents, peaceTimeMinutes, beforeLaunch, spectator)` overload, which exists only in an
  APIShared branch that is not released yet (spectator support is pending upstream); it was verified only with a local, unreleased APIShared build. The scenario calls it by reflection and, when it is missing, logs
  one error and starts nothing.

#### Spectator skirmish by Win32 clicks

Alternative that needs no APIShared support: drive the menus with `tools/win32/game-control.ps1` (relative
coordinates, 16:9 client area). **Verified 2026-11-29, German UI, 3840x2160; positions may change with game
updates.** Take a screenshot (`shot`) between steps to check. The pauses in the command below are the ones that
worked in that run.

| # | What | Click (x,y) |
|---|---|---|
| 1 | Skirmish | 0.7448,0.0926 |
| 2 | Custom skirmish | 0.7000,0.7963 |
| 3 | Advanced options | 0.8458,0.7833 |
| 4 | Spectator mode | 0.4990,0.6852 |
| 5 | AI picker | 0.4094,0.2093 |
| 6 | First four lord portraits (y 0.5667) | x 0.0771, 0.1354, 0.1938, 0.2521 |
| 7 | Close the picker | 0.5307,0.5259 |
| 8 | Map search field, then type the map name | 0.2839,0.8815 (`text:<map name>`) |
| 9 | First map row | 0.1891,0.5648 |
| 10 | Play | 0.9271,0.9398 |
| 11 | Wait about 18 s for the map to load | `wait:18000` |
| 12 | Briefing: continue | 0.8411,0.8750 |

As one command (replace `MapName` with your map name):

```
.\game-control.ps1 -Actions "click:0.7448,0.0926;wait:2000;click:0.7000,0.7963;wait:3000;click:0.8458,0.7833;wait:2000;click:0.4990,0.6852;wait:2000;click:0.4094,0.2093;wait:2000;click:0.0771,0.5667;wait:1200;click:0.1354,0.5667;wait:1200;click:0.1938,0.5667;wait:1200;click:0.2521,0.5667;wait:1200;click:0.5307,0.5259;wait:1500;click:0.2839,0.8815;wait:800;text:MapName;wait:2000;click:0.1891,0.5648;wait:2500;click:0.9271,0.9398;wait:18000;click:0.8411,0.8750;wait:6000;shot" -Out started.png
```

Serp's (APIShared maintainer) APIShared test examples `UiAcceptance` and `AutoLoadSave` are further references (UI acceptance
runs, automatic save loading). They were not found in the APIShared `develop` tree when this page was written,
so there is no link; ask the APIShared maintainers where they live. No code from them is copied here.

### 4. Observe

- **Observer log.** Install [mods/Observer](../mods/Observer/README.md). It writes one JSON-lines file per
  mission to `BepInEx/testkit/observer-<timestamp>.jsonl` (gold, popularity, population, units and buildings
  per player every N seconds of game time). Format: [OBSERVER_FORMAT.md](OBSERVER_FORMAT.md).
- **BepInEx log.** `BepInEx/LogOutput.log` holds the `INGAME_TEST` lines and your diagnostic lines (below).
- **Screenshots.** For a visual record use [tools/win32](../tools/win32/README.md):

  ```powershell
  .\tools\win32\game-control.ps1 -Actions "shot" -Out run1.png
  .\tools\win32\keep-running.ps1 -MaxMinutes 30 -IntervalMinutes 2 -OutDir .\shots
  ```

  `keep-running.ps1` keeps the game in the foreground (it pauses otherwise) and takes a screenshot every few
  minutes; it never sends input.

### 5. Evaluate and report

```
py -3 tools/analysis/test_results.py "<game>/BepInEx/LogOutput.log" --require-runs
py -3 tools/analysis/observer_summary.py "<game>/BepInEx/testkit/observer-<timestamp>.jsonl" [--csv FILE] [--markdown] [--plot FILE.png] [--mission N]
py -3 tools/analysis/compare_runs.py a.jsonl b.jsonl [--mission N]
```

- `test_results.py` lists every `INGAME_TEST` run and every `TESTKIT` line; it accepts any bracketed prefixes
  (level/source, timestamp) before `INGAME_TEST`; an `INGAME_TEST` line without `run=` is reported as a `MALFORMED` run and fails the check. Exit code 0 only if all runs
  passed; 1 for failed or incomplete runs (with `--require-runs` also when there is no run); 2 if the log
  cannot be read.
- `observer_summary.py` prints a per-player timeline of one mission (`--mission` is 1-based).
- `compare_runs.py` compares two runs, for example the same scenario with and without the feature under test.

Report the verdict **with** its evidence: the result lines, the file names, the screenshots and the game
build you ran on. A claim without a log line or file behind it is not a test result.

## Diagnostic log technique

For anything the Observer does not cover, let your own mod log what it did:

- **Prefix every line** with a fixed tag, for example `TESTKIT mymod: ...`. `test_results.py` collects all
  lines starting with `TESTKIT ` (a leading BepInEx `[Level:Source] ` prefix is allowed) and prints them.
- **Log once per key.** Per-tick or per-frame code must not log on every call: keep a set of keys (for
  example unit type plus reason) and log only the first occurrence. Floods hide the signal, slow the game and
  blow up the log on long runs.
- Log **facts with values** (what was seen, what was decided). Log an error once, then stop the feature,
  not the game.
- Read game state on the right thread (simulation reads inside APIShared's simulation callbacks, file and
  log output outside). The [Observer README](../mods/Observer/README.md) describes how it does this.

## For AI assistants

You may run this method for a user. Follow these rules; they protect the user's installation.

**Never**
- Start the game through Steam online, or any other way that lets Steam update it. The update replaces the
  game build and cannot be undone without a manual depot download. Starting and stopping the game is allowed
  only with `game-start.ps1` and `game-stop.ps1`, and only when the user has allowed it; do not launch the exe
  any other way, and never create `steam_appid.txt` yourself.
- Change anything in the game folder without a fresh backup **and** the user's explicit permission for that
  change. Reading is fine.
- Send input to the game (clicks, keys, text via `game-control.ps1`) unless the user knows it is happening
  and will not use mouse and keyboard meanwhile. The input goes to the real desktop.
- Delete or overwrite files you did not create for this task.

**Do**
- Ask first when something is ambiguous (map, opponents, build, game location) and point out what the user may
  not have thought of, for example that the game pauses when it is not in the foreground.
- Read results from files: `BepInEx/LogOutput.log` (with `test_results.py`) and `BepInEx/testkit/*.jsonl`
  (with `observer_summary.py` and `compare_runs.py`). Do not infer them from what you expect to happen.
- Take screenshots with `game-control.ps1 ... shot` or `keep-running.ps1`, and look at them before you
  describe them.
- Back every claim with evidence: quote the log lines, name the files, reference the screenshots, and note the
  game build (and the `CrusaderDE.dll` hash if you computed it) and the mod versions used.
- Log overnight or unattended runs: give the run a hard end (`QuitWhenDone` in the scenario,
  `keep-running.ps1 -MaxMinutes`), keep a small run log (start time, configuration, commands, exit codes,
  where the output went) and check afterwards with `test_results.py --require-runs` that the run was logged.
  A run that logged steps but no result counts as failed (the game probably crashed); say so.
- State plainly what was not verified.

## Known limitations

- **Spectator start through the Automation API needs an APIShared build with the spectator overload**, which is
  not released yet (pending upstream) and was verified only with a local, unreleased build; use the Win32 click
  sequence above until it is.
- **The Discord in-game overlay (`DiscordHook64.dll`) crashed the game twice during map load in automated runs.**
  Disable the overlay for test runs.
- **Custom AI lords cannot be selected through `StartSkirmish`.** Only the built-in lords are accepted; see
  [Custom AI lords](../mods/ExampleScenario/README.md#custom-ai-lords) in the ExampleScenario README for the
  workarounds.
- **The game must stay in the foreground and visible.** It pauses otherwise, and screenshots show whatever
  covers the window. A locked screen or disconnected display breaks screenshots and input.
- Windows may refuse to bring the game to the foreground from a background process; ask the user to click the game window once.
- The Observer records only what Script Extender and APIShared deliver reliably; omitted fields are listed in
  its README under "Not recorded".
- Everything beyond the pure parts (parsers, writers, argument checks) can only be verified in the running game.

## Verification status

**Verified in game on 2026-11-29.** Setup: Steam build 24816905 / 2.8.0.2, `CrusaderDE.dll` SHA-256 FBCB9319...2831E2, Script Extender 2.14.1, APIShared local build (`develop` plus the unreleased spectator / "automation sprite probe" pull request), German UI, 3840x2160.

Verified:

- Manual spectator start with the click sequence via `game-control.ps1`.
- `keep-running.ps1` kept the game focused, took screenshots and exited when the game ended.
- Observer gold, popularity and population matched the HUD; map name and spectator field were written.
- Observer `mission_end` was written on window close (`end_cause` `ApplicationExit`) and on Automation quit (`Application.quitting`), exactly once.
- `game-start.ps1` started the exe directly, the checks passed, `-WaitForLog` reached ready, and the Steam manifest was unchanged afterwards (buildid 24816905, StateFlags 4, TargetBuildID 0).
- ExampleScenario with `Spectator = true`: start, `close-briefing`, 3 min game time, `INGAME_TEST` result=PASS, `QuitWhenDone`.
- `test_results.py` on the real log: PASS.

Not yet verified: the `game-stop.ps1` graceful path (including the game's own quit confirmation in a mission); the spectator overload against a released APIShared; other builds, UI languages and resolutions for the click coordinates.

Known: the Discord in-game overlay (`DiscordHook64.dll`) crashed the game twice during map load in automated runs; disabling the overlay fixed it. An AI lord (Wolf) shows negative gold early (the game's own value).
