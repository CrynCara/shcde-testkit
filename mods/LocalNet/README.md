# LocalNet

Test tool for game copies: two copies of the game on **one PC** play a real multiplayer match with each other, without a
second Steam account and without the internet. Both sides record their state and count every resync, so a mod can be
checked for multiplayer desyncs automatically.

It does nothing unless it is started for a test (see "Safety").

## Why it is needed

The game's multiplayer runs entirely through Steam: lobby (`SteamMatchmaking`), messages (`SteamNetworkingMessages`) and
players identified by their Steam ID. Two copies on one PC have the same Steam ID, so each would take the other for
itself. The simulation does not know Steam: every PC calculates everything itself, and only orders ("chores") and
checksums are exchanged.

## How it works

Harmony prefixes on the **Steamworks.NET** wrapper functions, not on the game. Game, Script Extender, APIShared and other
mods all call these, so they run unchanged on top. `steam_api64.dll` is not touched and Steam keeps running normally.

| Steam part | Replacement |
|---|---|
| `SteamUser.GetSteamID`, `BLoggedOn`, names, avatars | one invented ID and name per role (`LocalHost`, `LocalGuest`) |
| `SteamMatchmaking` (create, list, join, leave, lobby data, member data, chat) | one shared lobby; the host owns the data, every change goes to the other side in order |
| `SteamNetworkingMessages` (send, receive, sessions) and `SteamNetworkingMessage_t.Release` | one TCP connection on 127.0.0.1, one queue per channel, order kept, optional delay |
| Call results and callbacks | delivered after `SteamAPI.RunCallbacks` on the Unity thread, through the listeners Steamworks.NET has registered itself |
| `SteamUserStats` (set, store), leaderboard upload | switched off, so a test match never changes the achievements and statistics of the real account |

Files:

- `src/Plugin.cs` - start conditions, settings
- `src/LocalSteam.cs` - lobby, messages, connection, callback delivery
- `src/SteamPatches.cs` - the list of replaced functions
- `src/MatchDriver.cs` - from the main menu to the running match through the game's own menu commands; chooses lords, AI players, map and peace time
- `src/PlayerOrders.cs` - the fixed order sequence of both human players
- `src/SyncMonitor.cs` - state fingerprint, chore counters, counter-check
- `tools/win32/local-net-pair.ps1` - runs a pair: start, wait, stop, merge logs, compare

### What is measured

1. **Own comparison:** every 200 map ticks both sides write a line with checksums over all living units (ID, type, owner,
   health, tile), all buildings (ID, type, owner, health, tile) and each player's gold, tax rate and goods. It is taken on the simulation thread at the same
   point of the tick. The script compares the lines with equal ticks.
2. **The game's comparison:** the game compares checksums itself all the time. If they differ it starts a resync (chore 54) and
   ends it with chore 67. Both are counted in the outgoing (`Platform_Multiplayer.SendChores`) and incoming
   (`EngineInterface.ReceiveChore`) data. Every 54 is a desync.
3. **Orders:** both human players repeat a fixed sequence: build, set the tax, buy and sell at the trade post, recruit at the
   mercenary post, form a group, move it, attack. A destroyed trade post or mercenary post is built again. The orders go
   through the same paths as a click. For each order type the script compares how many chores one side sent and the other
   received (28 build, 34 tax, 38 trade, 31 recruit, 16 form group, 17 move, 36 group order). Orders that are not possible at
   that moment (no gold, no soldiers, no building) are skipped and counted as `ordersSkipped`.
4. **Counter-check:** after the main run the guest alone takes one health point from its own lord. The game must answer with a
   resync on both sides. Without this a clean run would prove nothing.

## Safety

- Inactive unless the variable `SHCDE_LOCALNET` is set for the game process. The pair script sets it only for its two games.
- Refuses to run outside a game copy: the game folder must contain `instance.json` from the testkit's `game-instance.ps1`,
  naming this folder and a different source folder.
- All or nothing: if one function cannot be replaced, all patches are removed again.
- Listens on 127.0.0.1 only.
- The script ends only the two games in the given folders and checks the booking (`instance-check.ps1`) before it changes a copy.

## Use

Requirements: two game copies made with `game-instance.ps1` (and booked, if you use `game-booking.ps1`), about 13 GB of free memory,
Steam running. Build the plugin with `dotnet build -c Release`, then:

```powershell
.\tools\win32\local-net-pair.ps1 -HostDir <copy 1> -GuestDir <copy 2> -OutDir <result folder> `
    -Map "2v2 KI-Turnier Fertility.map" -Ai "0,1"
```

| Parameter | Default | Meaning |
|---|---|---|
| `-Map` | the game's default | map file name as in the lobby list; must exist in both copies. Use maps without outposts |
| `-Ai` | none | AI lords to add, numbers as in the lobby menu, for example `"0,1"` |
| `-Ticks` | 24000 | length of the main run in map ticks (40 ticks = one game second at normal speed, so 10 game minutes) |
| `-Speed` | 90 | game speed, 10 to 90 |
| `-LatencyMs` | 0 | delays every received message |
| `-PeaceMinutes` | the game's default | peace time of the match; 0 for fighting from the start |
| `-NoCounterCheck`, `-CounterCheckTicks` | off, 2000 | skip the counter-check, or its length |
| `-Keep`, `-AllPlugins` | Script Extender, APIShared, the Mute plugin | plugin folders that stay; all others are moved aside for the run and put back afterwards. `-AllPlugins` tests the copy as it is |
| `-ExpectedBuild`, `-TimeoutMinutes`, `-Port`, `-PluginDir` | none, 30, 29171, this repository's build output | |

Results in `-OutDir`: `summary.json`, `merged.log` (the tool's lines of both games by time), `host.log`, `guest.log`.
Exit code 0: main run without resync, without different state and without a lost order, and the counter-check was detected. 1: finished with
another result. 2: wrong use. 3: the match did not finish.

If a run is interrupted hard, the plugin folders are still in `<copy>\_localnet_aside`. The script refuses to start until
they are moved back to `BepInEx\plugins`.

## Limits

- Real Steam lobbies and invitations, a real internet connection and two different processors are not covered. Play one real match before
  calling a mod multiplayer-ready.
- Two players. The lobby and the connection are built for exactly one host and one guest.
- Session requests are accepted at once; Steam would ask the game first.
- The own comparison covers units, buildings, gold, tax and goods only. The game's checksums cover more categories.
- The test orders use fixed addresses of game build 24816905. The plugin checks the SHA-256 of `CrusaderDE.dll` first; with another
  build these orders are not given.
- The players follow a fixed plan and do not defend themselves well. In long matches against AI lords they can be defeated early.

## Status

With gameplay mods (2026-12-16 and 2026-12-17, same build, a set of 13 plugin folders with custom buildings, goods
and AI lords, `-AllPlugins`):

| Run | Equal states | Resyncs | Notes |
|---|---|---|---|
| save at tick 16000, load, play on to 24000, save again | 80 of 80 after loading | 0 / 0 | counter-check detected |
| load chain (load, play, save, load again), three parts | 100 of 100, 70 of 70, 40 of 40 | 0 / 0 | |
| 100 ms and 200 ms delay | 120 of 120 each | 0 / 0 | counter-check detected |
| 49-minute match, AI raids with battering rams (switched on by a separate private helper) | 590 of 590 | 0 / 0 | 11 rams built, 15 ram attacks on buildings; both sides log the same ram moves |

The own comparison covers mod buildings only as far as they count as buildings in the game. A mod that registers
itself for protected saves can block the multiplayer start; the script then stops with a message instead of waiting.
Stalls of 6 to 30 seconds in some runs came from buffered copies onto the instance drive outside the match (see
`tools/win32/README.md`, `game-booking.ps1`); after 20 seconds the game drops the other player.

Without gameplay mods: 0.2.0, tested in game on 2026-12-16 (game build 24816905, Script Extender 2.15.2, APIShared 0.91.0, no gameplay mods).
Map `2v2 KI-Turnier Fertility.map`, two human players and two AI lords, speed 90.

Full order sequence, no peace time, 72000 ticks (30 game minutes, about 15 minutes real time):

| Run | Equal states | Resyncs (host / guest) | Orders | Counter-check |
|---|---|---|---|---|
| 1 | 360 of 360 | 0 / 0 | every order type received as often as sent; 123 given, 73 skipped | different state at 72200, one resync on both sides, equal again |
| 2, roles swapped, with rebuilding | 360 of 360 | 0 / 0 | every order type received as often as sent; 171 given, 52 skipped | different state at 72200, one resync on both sides, equal again |

In run 1 the guest lost its trade post and mercenary post at about tick 12000 and gave few orders afterwards, which is why
destroyed posts are now built again. In run 2 the host player was defeated at about tick 49400 and the guest player at about
tick 67000; the match went on with the AI lords.

Building orders only (version 0.1.0), 24000 ticks (10 game minutes, about 4.5 minutes real time):

| Run | Equal states | Resyncs (host / guest) | Building orders received | Counter-check |
|---|---|---|---|---|
| no delay | 120 of 120 | 0 / 0 | 6 of 6 | changed at tick 24101, different state at 24200, one resync on both sides, equal again at 24400 |
| roles swapped, 100 ms delay | 120 of 120 | 0 / 0 | 6 of 6 | changed at tick 24102, different state at 24200, one resync on both sides, equal again at 24400 |

A whole run of 24000 ticks including start and shutdown takes about seven minutes. Also checked: inactive in a copy without the start variable; the
folder check refuses the main game folder (checked outside the game). Not tested yet: a player leaving on purpose, sending a map the guest lacks.

Known: the host game does not react to the close request after a multiplayer match and is ended by force after 20 seconds.
