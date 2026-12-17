# tools/win32

Small PowerShell tools (Windows PowerShell 5.1, no extra modules) to start, drive, watch and stop
Stronghold Crusader DE during test runs.

| Script | Purpose |
|---|---|
| `game-instance.ps1` | Make an isolated copy of the game (instance) so several games can run at the same time |
| `game-booking.ps1` | Booking list for the instances: who uses which one; unused bookings free themselves after 10 minutes |
| `game-start.ps1` | Start the game directly from its exe (no Steam), after safety checks |
| `game-stop.ps1` | End the running game: graceful close first, kill only with `-Force` |
| `game-control.ps1` | Send mouse/keyboard actions to the game window and take screenshots |
| `local-net-pair.ps1` | Multiplayer test: two instances play one match with each other over 127.0.0.1, see [mods/LocalNet](../../mods/LocalNet/README.md) |
| `keep-running.ps1` | Keep the game in the foreground (it pauses otherwise) and take periodic screenshots |

## Safety

- **Never start the game through Steam online** - Steam applies a queued update on launch. `game-start.ps1` starts the exe directly instead; with a `steam_appid.txt` next to the exe the game does not hand over to Steam (without it the game calls `RestartAppIfNecessary` and Steam may update it). The tools never call `steam.exe`, never use `steam://` URLs and **never create `steam_appid.txt` themselves**; you create it (a text file containing just the AppId, `3024040`).
- `game-control.ps1` and `keep-running.ps1` never start or stop the game.
- The tools send real input to the real desktop. While an action list runs, do not touch mouse or keyboard.
- Back up your game folder before testing mods.

## game-instance.ps1

Runs several games at the same time, each in its own copy with its own mods, configs, saves and settings.

```powershell
.\game-instance.ps1 -Action New -SourceDir "<...>\Stronghold Crusader Definitive Edition" -InstancesRoot F:\SHC_Instances -Name K1 -CopyUserData -WindowPatcher <path>\Testkit.InstanceWindow.dll -DisableConfig 'my.test.*.cfg'
.\game-instance.ps1 -Action List -InstancesRoot F:\SHC_Instances
.\game-start.ps1 -GameDir F:\SHC_Instances\K1 -ExpectedBuild 24816905 -Windowed -WaitForLog
.\game-stop.ps1 -GameDir F:\SHC_Instances\K1
```

What `New` changes in the copy (the source folder is only read):

| What | Why |
|---|---|
| `boot.config`: line `single-instance=` removed | with it Unity refuses every second start ("Another instance is already running") |
| product name in `<Data>\globalgamemanagers` and `<Data>\app.info` -> `Stronghold Crusader Definitive Edit_<Name>` (same length) | Unity derives the registry key `HKCU\Software\Firefly Studios\<product>` and the folder `AppData\LocalLow\Firefly Studios\<product>` (saves, settings, Script Extender `CustomLords`/`ExtendedLords`) from it, so instances do not share them |
| `-WindowPatcher`: `BepInEx\patchers\Testkit.InstanceWindow.dll` | the window title follows the product name; UU-ImGUI finds the window only by the original title ([mods/InstanceWindow](../../mods/InstanceWindow)) |
| `-DisableConfig <patterns>`: `Enabled = false` in matching configs | so a copied test plugin does not start a run on its own |
| `-CopyUserData`: original registry key and LocalLow folder copied (without `Player*.log`, `Vuplex.WebView`) | the instance starts with the same settings and lords |
| `instance.json` | name, product, source folder; used by `game-start.ps1` |

`-Name`: 1-8 letters/digits. A copy needs about 9 GB. The tool never overwrites or deletes; an existing target
folder is refused. Files locked by a running source game (session locks, Harmony cache) are skipped and recreated
at start. Each running game needs about 3-6 GB of RAM.

Running games side by side: a game without focus pauses unless a mod sets `Application.runInBackground`
(ExampleScenario does it with `RunInBackground = true`). Tools and scripts that look for the game by process name
must use the exe path instead, or they will wait for or close the other instances: use `game-stop.ps1 -GameDir`.

## game-booking.ps1

A booking list for a fixed set of instances shared by several testers (people, scripts or agent sessions).
Without it, parallel testers start games in the same copy, overwrite each other's test plugins, or make ever more copies.

```powershell
.\game-booking.ps1 -InstancesRoot F:\SHC_Instances -Action Take -Owner "AI attack test" -Purpose "rusher"
.\game-start.ps1 -GameDir F:\SHC_Instances\K1 -ExpectedBuild 24816905 -Windowed -WaitForLog
.\game-stop.ps1 -GameDir F:\SHC_Instances\K1
.\game-booking.ps1 -InstancesRoot F:\SHC_Instances -Action Release -Owner "AI attack test"
.\game-booking.ps1 -InstancesRoot F:\SHC_Instances -Action List
```

Rules:

1. **Take before the first start, release when done.** `-Action Take` books a free instance (`-Count`, or a fixed one with `-Name`).
   Instances the same owner had last are preferred. `BOOKINGS.txt` in the instances folder always shows the current state.
2. **10-minute rule:** a booking whose game is not running and that was not used for 10 minutes (`-ExpireMinutes`)
   counts as free again. So forgotten bookings free themselves. Every `game-start.ps1` (through `instance-check.ps1`,
   see below) renews the booking; before a longer pause on purpose, call `-Action Check -Name <instance>` again with the same owner or session identity.
   While its game runs, a booking never expires.
3. **Fresh copy for a new owner:** when you take an instance that someone else used last, it is first mirrored from
   its source folder (`BepInEx\plugins`, `config`, `patchers`, `core`; Script Extender `CustomLords`/`ExtendedLords`),
   before the booking can be used. If a refresh fails, the instance is marked `REFRESH REQUIRED`. Fix the cause
   and retry `Take`. An interrupted or failed mirror must complete even when `-NoRefresh` is set. Copy your test
   plugins in after the booking succeeds.
   The mirror (like the copy made by `game-instance.ps1 -Action New`) uses `robocopy /J`, unbuffered I/O: a buffered copy of
   several GB fills the Windows write cache, and on a slow drive (a QLC SSD once its own cache is full) every running test
   game on that drive then freezes on its next log write until the cache has drained, for up to 30 seconds. Copy
   large files into instances unbuffered too, or keep the instances on a fast drive.
   `-DisableConfig 'my.test.*.cfg'` switches test automation configs to `Enabled = false`; `-ExcludePattern` protects files and folders.
4. **Memory check:** `Take` needs `-MinFreeGB` (8) free, plus `-ReserveGB` (5) for every further instance taken now
   and for every booked instance whose game is not running yet. If there is not enough, wait (exit 4) - do not lower the limits to force it.
5. **No new copies** when none is free (exit 3); combine with `instances-limit.txt` (see `game-instance.ps1`).
6. **Stop only by exe path** (`game-stop.ps1 -GameDir`), never by process name: that would close everyone's games.
   With `instance-check.ps1` in place, `game-stop.ps1` also refuses to end a game in an instance that is not booked by you.

Make `game-start.ps1` enforce the list: put `instance-check.ps1` into the instances folder.

```powershell
param([string]$Name)
& "<path to>\game-booking.ps1" -InstancesRoot $PSScriptRoot -Action Check -Name $Name `
         -Owner $env:SHCDE_TESTKIT_BOOKING_OWNER
exit $LASTEXITCODE
```

Owner: `-Owner` is the display name; `-Session` (default: `CLAUDE_CODE_HOST_SESSION_ID` when set) identifies an agent
session more strictly. Before running the examples, set `SHCDE_TESTKIT_BOOKING_OWNER` to the same value as
`-Owner` on `Take`. For an explicit `-Session`, have the hook pass the same session ID from your session's environment.
A booking made with a session ID requires that ID. A booking made without one can be checked by its owner name.
Exit codes: 0 ok, 2 wrong call or list locked, 3 not enough free instances, 4 not enough memory,
5 booked by someone else, 6 not booked, 7 game still running, 8 refresh failed or is still required.

## game-start.ps1

```powershell
.\game-start.ps1 -GameDir "<...>\steamapps\common\Stronghold Crusader Definitive Edition" -ExpectedBuild 24816905 -DryRun
.\game-start.ps1 -GameDir "<...>\steamapps\common\Stronghold Crusader Definitive Edition" -ExpectedBuild 24816905 -WaitForLog
.\game-start.ps1 -SelfTest        # tests the manifest parsing and the safety decision only
```

| Parameter | Default | Meaning |
|---|---|---|
| `-GameDir` | required | game folder (contains the exe) |
| `-ExpectedBuild` | none | when set, must equal the `buildid` in the appmanifest |
| `-SteamAppsDir` | two levels above `-GameDir` | folder with `appmanifest_<AppId>.acf` |
| `-AppId` | 3024040 | Steam AppId |
| `-WaitForLog` | off | wait until `BepInEx\LogOutput.log` was rewritten after the launch and matches `-ReadyPattern` |
| `-ReadyPattern` | `Chainloader startup complete` | regex for the ready line |
| `-TimeoutSeconds` | 180 | limit for `-WaitForLog` |
| `-DryRun` | off | run all checks, print what would be started, start nothing |
| `-ExeName` | `Stronghold Crusader Definitive Edition.exe` | exact exe name in `-GameDir`; the start fails if it is missing |
| `-ProcessName` | `Stronghold Crusader Definitive Edition` | exact process name (case-insensitive) for the "already running" check |
| `-Windowed` | off | start in a window: adds `-screen-fullscreen 0 -screen-width <Width> -screen-height <Height>` |
| `-Width`, `-Height` | 1280, 720 | window size for `-Windowed` |
| `-GameArgs` | none | further arguments for the game exe |
| `-IsolateSettings` | off | instances only: own APIShared personal settings in `<instance>\_profile\APIShared` (see below) |

The "already running" check refuses only a game started from the same folder (same exe path); games running
from other folders (instances) are listed and allowed. For an instance (a folder with `instance.json`, see
`game-instance.ps1`) the manifest checks are run against its source folder.

**Own mod settings per instance (`-IsolateSettings`).** APIShared keeps personal mod settings
(`<Mod-GUID>\settings.msgpack`, `Presets`) in `Documents\SHCDE\APIShared`. All instances of one Windows user
share that folder, so one copy overwrites the settings of another. With `-IsolateSettings` the started game gets
the environment variable `SHCDE_APISHARED_SETTINGS_ROOT=<instance>\_profile\APIShared`, and APIShared uses that
folder instead (restart preparations go to `Inst` below it). `Documents\SHCDE\APIShared` stays untouched.

- Opt-in per start. Without the switch nothing changes; a variable set by the caller is passed on as before.
- Refused (exit 1) for a folder without `instance.json`, so the original game folder is never written to.
- An isolated instance starts with the mod defaults (or the plugin-local settings that APIShared migrates), not with
  the values from Documents. The folder stays between starts of the same owner. The refresh on `Take` (a new
  owner) deletes it, so the next owner does not inherit the previous owner's values; delete `_profile\APIShared`
  yourself for clean defaults in between.
- Needs an APIShared build that reads the variable; older builds ignore it and keep using Documents.

Checks before the start (any failure: exit 1, message on stderr, nothing started): game not already running;
exe present; `steam_appid.txt` present and containing the AppId; `appmanifest_<AppId>.acf` readable;
`StateFlags` is 4 (fully installed, no update pending); `TargetBuildID` is 0 or equal to `buildid` (no update
queued); with `-ExpectedBuild`, `buildid` equals it; the manifest's `installdir` equals the name of `-GameDir`.
The manifest is parsed by its top-level `"Key" "Value"` pairs.

The manifest is the one of the Steam library that contains `-GameDir` (`<library>\steamapps`, two levels above the
game folder; override with `-SteamAppsDir`). A copied game folder (for example a second "- modded" folder) is not
described by that manifest and is refused because its name differs from `installdir`; use the original folder, or
check such a copy yourself. A `-GameDir` without `steamapps\common` above it (e.g. a drive root) is rejected
with exit 2 unless `-SteamAppsDir` is given.

The exe is started with the game folder as working directory and no arguments; the PID is printed. The game
truncates `LogOutput.log` at start. Before the launch the tool records the log's length and first bytes; with
`-WaitForLog` a match of `-ReadyPattern` (a regex, validated up front, exit 2 if invalid) counts only in a
new/truncated/rewritten file or in content appended after the recorded length. On timeout
the game is left running (exit 1).

Exit codes: 0 started (and ready with `-WaitForLog`) or dry run passed, 1 a check failed / start failed /
timeout, 2 invalid usage (for example `-GameDir` missing).

## game-stop.ps1

```powershell
.\game-stop.ps1                       # graceful close, wait up to 60 s
.\game-stop.ps1 -TimeoutSeconds 30 -Force
```

With several games running (instances), use `-GameDir <folder>` to end only the game started from that folder.
If the folder that holds the instances contains `instance-check.ps1` (see `game-booking.ps1`), it is asked before a game from an
instance is ended; any exit code other than 0 refuses (exit 1, nothing closed). `-NoInstanceCheck` skips this - only for a game
that is certainly yours or orphaned.
Without `-GameDir` and more than one matching process the tool refuses (exit 1); `-All` ends all of them.

Parameters: `-GameDir`, `-All`, `-ProcessName` (default `Stronghold Crusader Definitive Edition`, exact), `-TimeoutSeconds` (default 60), `-Force`. The matched process name(s) and PID(s) are listed before anything is closed. If the process cannot be inspected or closed (for example the game runs elevated and PowerShell does not), the tool says so and exits 1.

No game process: message, exit 0. Otherwise `CloseMainWindow()` is called (the same as the window's close
button) and the tool waits for the exit: exit 0 when the game ended; without `-Force` and still running: exit 1
("use -Force to kill"); with `-Force` the process is killed (`Stop-Process`), exit 0 with a warning that BepInEx
logs and observer files may be incomplete.

Notes: in a running mission the game may first show its own quit confirmation, which this tool does not answer
(not yet verified in game: if `CloseMainWindow` does not end the game, `-Force` is the fallback). Mods that write
at quit (for example the Observer's `mission_end`) only run on a graceful exit.

## game-control.ps1

```powershell
.\game-control.ps1 -Actions "click:0.5,0.5;wait:500;key:ESC;shot" -Out menu.png
.\game-control.ps1 -Actions "wheel:0.5,0.5,3;drag:100,100,400,300;shot:after.png"
.\game-control.ps1 -SelfTest        # tests the parser only, does not need the game
```

Parameters: `-Actions` (default `shot`), `-Out` (default `game.png` in the current directory),
`-ProcessName` (exact process name, default `Stronghold Crusader Definitive Edition`; wildcards only if you pass them), `-SelfTest`.

Actions are separated by `;`:

| Action | Meaning |
|---|---|
| `click:x,y` | left click |
| `drag:x1,y1,x2,y2` | left button drag (button held, cursor moved in steps) |
| `rdrag:x1,y1,x2,y2` | right button drag (e.g. camera) |
| `wheel:x,y,n` | mouse wheel at x,y; `n > 0` scrolls up, `n < 0` down (notches) |
| `key:NAME[,holdMs]` | key press; names: `ENTER ESC BACK TAB SPACE LEFT UP RIGHT DOWN DELETE HOME END PAGEUP PAGEDOWN SHIFT CTRL ALT F1`-`F12`, single `A`-`Z` / `0`-`9`; optional hold time in ms |
| `text:abc` | type printable ASCII (cannot contain `;`). Characters that need Ctrl/Alt (AltGr) on the active keyboard layout - on a German layout `@ { [  \| ~` and similar - are rejected up front with exit code 2 and a message naming the character; nothing is sent. `€` is rejected by the printable-ASCII check (it is not ASCII), not by the AltGr check |
| `wait:ms` | pause |
| `shot[:file.png]` | screenshot of the game client area; without a file name it is saved to `-Out` (further unnamed shots get `_2`, `_3`, ...) |

### Coordinate rule

Coordinates are relative to the game window **client area** (the game picture, without title bar/borders).

- If **all** values of an action contain a decimal point and lie within `0..1` (e.g. `click:0.5,0.5`), they are **fractions** of the client area: `0.0,0.0` is the top-left pixel, `1.0,1.0` the bottom-right.
- Otherwise the values must be **non-negative integers** and are **absolute client pixels** (physical pixels, `0,0` = top-left of the client area).
- Mixing both forms in one action (`click:0.5,300`) is an error, as is a value like `1.5` or `-3`. Note `1,1` (no decimal point) is absolute pixel 1,1, while `1.0,1.0` is the bottom-right corner.

Screenshots show the client area scaled down to at most 1920 px width (aspect ratio kept). Absolute coordinates refer to the real client pixels, **not** to the scaled picture; prefer relative coordinates so the picture size does not matter. The tools are DPI-aware (measured in physical pixels), no fixed resolution is assumed.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | success |
| 1 | game not running / window unusable / runtime failure (message on stderr) |
| 2 | invalid usage: unknown action or key, malformed or out-of-range coordinates (nothing is sent to the game) |

All actions are validated before the first one is executed.

## keep-running.ps1

```powershell
.\keep-running.ps1 -MaxMinutes 30 -IntervalMinutes 2 -OutDir .\shots
```

| Parameter | Default | Meaning |
|---|---|---|
| `-MaxMinutes` | 60 | total runtime limit |
| `-IntervalMinutes` | 2 | time between screenshots (first one is taken immediately) |
| `-PollSeconds` | 3 | how often focus is checked |
| `-OutDir` | `keep-running-shots` in the current directory | PNGs `shot_001.png`, ... |
| `-ProcessName` | `Stronghold Crusader Definitive Edition` | exact process name (wildcards only if you pass them) |
| `-GraceSeconds` | 15 | game process/window must be gone this long (continuously) before the tool exits |

It restores a minimized window, brings it to the foreground when it lost focus, and exits with
code 0 when the time limit is reached or the game ends. Exit code 1 if the game is not running at start.
It never sends input to the game.

## Limits

- Windows only; the game window must be visible (not locked screen, not on a disconnected display). Screenshots are taken from the screen, so anything covering the game window appears in them.
- Windows may refuse to bring a window to the foreground from a background process (focus-stealing prevention); if so, ask the user to click the game window once.
- Input is simulated with `mouse_event`/`keybd_event`. Text typing depends on the active keyboard layout and supports printable ASCII reachable with plain keys or Shift only (no AltGr characters). If the game runs elevated, run PowerShell elevated too.
- The Discord in-game overlay (`DiscordHook64.dll`) crashed the game twice during map load in automated runs; disable the overlay for test runs.
- Relative output paths (`-Out`, `shot:file.png`, `-OutDir`) are resolved against the current PowerShell location.
- Only the primary game window found by process name is used; with several matching processes the first one wins.
