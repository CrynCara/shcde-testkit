// Observer: read-only mission timeline logger for Stronghold Crusader DE (format: docs/OBSERVER_FORMAT.md).
//
// Flow
// - APIShared mission lifecycle Start  -> new MissionSession (no game reads, no I/O).
// - APIShared SimulationTickEvents     -> simulation thread: first tick reads the roster
//   (mission_start), then every IntervalSeconds of mission game time one sample. Between samples
//   only the win/loss flags are read (no allocation). Results are queued as plain data.
// - APIShared Ui before-render work    -> Unity thread: drains the queue, resolves names, serializes
//   and writes the file (flush per line). All file I/O happens here, outside the simulation path.
//   SHCDE destroys early plugin components during startup cleanup, so nothing relies on this
//   plugin's MonoBehaviour after Awake: all callbacks are static and the drain runs on APIShared's
//   process-lived publisher (it also runs while the game is paused).
// - Lifecycle End                      -> mission_end, file closed.
// - Application.quitting (Unity thread) -> ends the active mission with end_cause ApplicationExit, drains
//   the queue and writes mission_end synchronously. Needed because Application.Quit() (for example
//   APIShared Automation quitWhenDone) bypasses the game's ExitApp path, so no lifecycle End arrives and no
//   further frame runs the before-render drain. Double writing is excluded: the session is detached on
//   its first end and an EndEvent is ignored once the session is closed.
// Errors are logged once per mission (prefix "TESTKIT observer"); observation of that mission
// stops and the game continues.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;
using APIShared;
using APIShared.GameModes;
using APIShared.Presentation;
using APIShared.Simulation;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace Testkit.Observer
{
    [BepInPlugin(Guid, "Testkit Observer", Version)]
    [BepInDependency("000shcdese", "2.14.0")]
    [BepInDependency("APIShared_Serp", "0.26.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "xcara.testkit.observer";
        public const string Version = "0.2.0";
        private const string Prefix = "TESTKIT observer: ";
        private const int MaxPendingSamples = 64; // safety net if the drain does not run
        // Compile-time check: the pure schedule's 40 ticks/s must equal SE's DeterministicClock rate
        // (the build fails with a constant division by zero when a new SE changes it).
        private const int TickRateMatches = 1 / (Sampler.ExtenderTicksPerSecond == (int)SampleSchedule.TicksPerSecond ? 1 : 0);

        private static readonly ModApiClient Api = ApiShared.ForMod(Guid);
        private static readonly BoundedQueue<ObserverEvent> Queue =
            new BoundedQueue<ObserverEvent>(MaxPendingSamples, e => e is SampleEvent);

        private static ManualLogSource _log;
        private static int _unityThreadId;
        private static IMissionLifecycleCapability _lifecycle;
        private static IPlayerDefeatStateCapability _defeat; // Volatile access
        private static IUiFrameWorkRegistration _drain;      // Volatile access
        private static volatile MissionSession _active;
        private static MissionSession _open; // Unity thread: session whose file is open
        private static int _dropWarned;

        private static ConfigEntry<bool> _enabled;
        private static ConfigEntry<float> _interval;
        private static ConfigEntry<string> _folder;

        private void Awake()
        {
            _log = Logger;
            _unityThreadId = Thread.CurrentThread.ManagedThreadId;
            _enabled = Config.Bind("Observer", "Enabled", true,
                "Write a timeline log for each mission. Takes effect at the next mission start.");
            _interval = Config.Bind("Observer", "IntervalSeconds", 30f, new ConfigDescription(
                "Seconds of mission game time between two samples (paused time does not count).",
                new AcceptableValueRange<float>(1f, 3600f)));
            _folder = Config.Bind("Observer", "OutputFolder", "BepInEx/testkit",
                "Output folder for observer-<timestamp>.jsonl files; relative paths are relative to the game folder.");

            Application.quitting += OnApplicationQuitting;

            // Mission lifecycle: managed service, register on the Unity thread (Awake).
            if (!Api.TryGetMissionLifecycle(out _lifecycle, out var diagnostic) ||
                !_lifecycle.TryRegisterObserver("observer", OnMissionStart, OnMissionEnd, null, out diagnostic))
            {
                _lifecycle = null;
                _log.LogWarning(Prefix + "mission lifecycle unavailable, observer inactive: " + diagnostic?.Reason);
                return;
            }
            TryRegisterDrain(logFailure: false); // retried in WhenReady if APIShared's frame work is not up yet
            Api.WhenReady(OnApiReady);
        }

        private static void TryRegisterDrain(bool logFailure)
        {
            if (Volatile.Read(ref _drain) != null) return;
            if (Api.Ui.TryRegisterBeforeRender("observer-drain", Drain, out var registration, out string reason))
            {
                Volatile.Write(ref _drain, registration);
                registration.Request();
            }
            else if (logFailure)
                _log.LogError(Prefix + "no Unity frame work available, no log files will be written: " + reason);
        }

        // Native services after APIShared publication. May run on a non-Unity thread: no Unity calls.
        private static void OnApiReady(ModApiClient api)
        {
            try
            {
                TryRegisterDrain(logFailure: true);

                if (!SimulationTickEvents.TryRegister(Guid, "observer-tick", OnSimulationTick, out string reason))
                    _log.LogWarning(Prefix + "simulation ticks unavailable, no samples will be written: " + reason);

                if (api.TryGetPlayerDefeat(out var defeat, out var diagnostic) &&
                    defeat is IPlayerDefeatStateCapability states &&
                    states.TryRegisterStateObserver("observer-defeat-state", _ => { }, out diagnostic))
                    Volatile.Write(ref _defeat, states); // registering is the demand that makes APIShared observe defeat state
                else
                    _log.LogWarning(Prefix + "player defeat state unavailable, 'alive' falls back to Vanilla's loss flag: " +
                                    diagnostic?.Reason);
            }
            catch (Exception e)
            {
                _log.LogError(Prefix + "initialization failed: " + e);
            }
        }

        private static void Enqueue(ObserverEvent ev)
        {
            if (Queue.Enqueue(ev) && Interlocked.Exchange(ref _dropWarned, 1) == 0)
                _log.LogWarning(Prefix + "log writer is not keeping up; dropping the oldest pending samples.");
            Volatile.Read(ref _drain)?.Request();
        }

        // ---- lifecycle (publisher thread) --------------------------------------------------

        private static void OnMissionStart(MissionLifecycleNotification n)
        {
            try
            {
                var ctx = n.Context;
                if (ctx == null) return;
                var previous = _active;
                if (previous != null && previous.SessionId == ctx.SessionId) return; // replay of the session we already have
                if (previous != null) EndSession(previous, "ImplicitReplacement");
                if (!_enabled.Value) { _active = null; return; }

                _active = new MissionSession(ctx.SessionId, ctx.MapName ?? string.Empty, ModeName(ctx), ctx.Mode.Kind.ToString(),
                    ctx.LocalPlayerId, SampleSchedule.IntervalTicksFor(_interval.Value), ResolveFolder(_folder.Value));
            }
            catch (Exception e)
            {
                _active = null;
                _log.LogError(Prefix + "could not start observing the mission: " + e);
            }
        }

        private static void OnMissionEnd(MissionLifecycleNotification n)
        {
            var s = _active;
            if (s == null || n.Context == null || n.Context.SessionId != s.SessionId) return;
            EndSession(s, n.EndReason.ToString());
            // At application exit no further frame may be rendered: finish synchronously when on Unity.
            if (n.EndReason == MissionEndReason.ApplicationExit && Thread.CurrentThread.ManagedThreadId == _unityThreadId)
                Drain();
        }

        // Unity thread, raised by Application.Quit() and by a normal window close. If the lifecycle already
        // ended the mission (game's ExitApp path) there is no active session and this only drains.
        private static void OnApplicationQuitting()
        {
            try
            {
                var s = _active;
                if (s != null) EndSession(s, MissionEndReason.ApplicationExit.ToString());
                Drain();
            }
            catch (Exception e)
            {
                try { _log?.LogError(Prefix + "flush at application exit failed: " + e); } catch (Exception) { }
            }
        }

        private static void EndSession(MissionSession s, string cause)
        {
            _active = null;
            string reason = "unknown";
            List<int> winners = null;
            try
            {
                int[] states = s.WinLossSnapshot();
                reason = MissionOutcome.Reason(s.LocalPlayerId, states);
                winners = MissionOutcome.Winners(states);
            }
            catch (Exception) { reason = "unknown"; winners = null; }
            Enqueue(new EndEvent
            {
                Session = s, Wall = DateTime.Now, Elapsed = s.LastElapsed,
                Reason = reason, Winners = winners, EndCause = cause
            });
        }

        internal static string ModeName(MissionContext ctx)
        {
            if (ctx.IsEditor || ctx.Mode.Kind == GameModeKind.MapEditor) return "editor";
            switch (ctx.Mode.Kind)
            {
                case GameModeKind.CustomGame: return "skirmish";
                case GameModeKind.Campaign: return "campaign";
                default: return "unknown";
            }
        }

        private static string ResolveFolder(string configured)
        {
            string folder = string.IsNullOrWhiteSpace(configured) ? "BepInEx/testkit" : configured.Trim();
            return Path.IsPathRooted(folder) ? folder : Path.GetFullPath(Path.Combine(Paths.GameRootPath, folder));
        }

        // ---- simulation thread -------------------------------------------------------------

        private static void OnSimulationTick(int mapTick)
        {
            var s = _active;
            if (s == null) return;
            try
            {
                var lifecycle = _lifecycle;
                if (lifecycle == null || lifecycle.Current?.SessionId != s.SessionId) return;

                // The clock keeps running after a stop, so mission_end.t stays the real end time.
                TickAction action = s.Schedule.OnTick(mapTick);
                s.LastElapsed = s.Schedule.LastElapsed;
                if (s.Stopped) return;

                switch (action)
                {
                    case TickAction.Start:
                        s.Roster = Sampler.ReadRoster(s.ContextLocalPlayerId);
                        foreach (var p in s.Roster) if (p.IsLocal) s.LocalPlayerId = p.Id;
                        TrackWinLoss(s);
                        Enqueue(new StartEvent { Session = s, Wall = DateTime.Now, Roster = s.Roster, MapTick = mapTick });
                        return;
                    case TickAction.Sample:
                        if (s.Roster == null) return;
                        TrackWinLoss(s);
                        if (s.Roster.Count == 0) return;
                        var players = Sampler.ReadSample(s.Roster, s.SessionId, Volatile.Read(ref _defeat));
                        Enqueue(new SampleEvent { Session = s, Wall = DateTime.Now, Elapsed = s.Schedule.LastElapsed, Players = players });
                        return;
                    default:
                        if (s.Roster != null) TrackWinLoss(s);
                        return;
                }
            }
            catch (Exception e)
            {
                if (s.Stop()) Enqueue(new ErrorEvent { Session = s, Wall = DateTime.Now, Error = e, Where = "simulation read" });
            }
        }

        private static void TrackWinLoss(MissionSession s)
        {
            var roster = s.Roster;
            for (int i = 0; i < roster.Count; i++)
                s.SetWinLoss(roster[i].Id, Sampler.ReadWinLoss(roster[i].Id));
        }

        // ---- Unity thread (APIShared before-render work): serialization and file I/O ----------

        private static void Drain() => Queue.DrainAll(HandleSafely);

        private static void HandleSafely(ObserverEvent ev)
        {
            var s = ev.Session;
            try { Handle(ev); }
            catch (Exception e)
            {
                // A write failure closes the file; logged once, independent of an earlier read error.
                if (!s.WriteErrorLogged)
                {
                    s.WriteErrorLogged = true;
                    _log.LogError(Prefix + "stopped writing the log of mission " + s.SessionId + ", the game continues: " + e);
                }
                s.Stop();
                Close(s);
            }
        }

        private static void Handle(ObserverEvent ev)
        {
            var s = ev.Session;
            switch (ev)
            {
                case StartEvent start:
                    if (s.Closed || s.File != null) return;
                    if (_open != null && _open != s) Close(_open);
                    var startPlayers = new List<StartPlayer>(start.Roster.Count);
                    foreach (var r in start.Roster)
                    {
                        startPlayers.Add(new StartPlayer
                        {
                            Id = r.Id, IsAi = r.IsAi, IsLocal = r.IsLocal,
                            Lord = r.IsAi ? r.Lord.ToString() : null,
                            CustomLord = r.IsAi ? Sampler.ReadCustomLordName(r.Id, r.Lord) : null
                        });
                    }
                    s.File = LogFile.CreateNew(s.Folder, start.Wall);
                    _open = s;
                    string map = MapNames.Resolve(s.Map, s.Mode, Sampler.ReadGameMapName());
                    s.Spectator = Sampler.ReadSpectator();
                    s.File.WriteLine(JsonlWriter.MissionStart(0.0, start.Wall, map, s.Mode, startPlayers,
                        tick: 0, mapTick: start.MapTick, ticksPerSecond: SampleSchedule.TicksPerSecond, modeDetail: s.ModeDetail,
                        spectator: s.Spectator));
                    _log.LogInfo(Prefix + "mission " + s.SessionId + " (" + s.Mode + ") -> " + s.File.Path);
                    return;

                case SampleEvent sample:
                    if (s.File == null || s.Closed) return;
                    var players = new List<SamplePlayer>(sample.Players.Count);
                    foreach (var p in sample.Players)
                    {
                        players.Add(new SamplePlayer
                        {
                            Id = p.Id, Alive = p.Alive, Gold = p.Gold, Popularity = p.Popularity, Population = p.Population,
                            Units = Sampler.NameUnits(p.Units), Buildings = Sampler.NameBuildings(p.Buildings)
                        });
                    }
                    s.File.WriteLine(JsonlWriter.Sample(SampleSchedule.Seconds(sample.Elapsed), sample.Wall, players,
                        tick: sample.Elapsed));
                    return;

                case ErrorEvent error:
                    // Already stopped on the simulation thread; the file stays open for mission_end.
                    _log.LogError(Prefix + "stopped observing mission " + s.SessionId + " (" + error.Where +
                                  "), the game continues: " + error.Error);
                    return;

                case EndEvent end:
                    if (s.Closed) return;
                    if (s.File == null)
                    {
                        s.Closed = true;
                        _log.LogInfo(Prefix + "mission " + s.SessionId + " ended before the first simulation tick; no log written.");
                        return;
                    }
                    int elapsed = end.Elapsed < 0 ? 0 : end.Elapsed;
                    string endReason = MissionOutcome.ForSpectator(end.Reason, s.Spectator); // slot 1 is an AI in spectator games
                    s.File.WriteLine(JsonlWriter.MissionEnd(SampleSchedule.Seconds(elapsed), end.Wall, endReason,
                        end.Winners, tick: elapsed, endCause: end.EndCause, observerStopped: s.Stopped));
                    _log.LogInfo(Prefix + "mission " + s.SessionId + " ended (" + endReason + ", " + end.EndCause + ").");
                    Close(s);
                    return;
            }
        }

        private static void Close(MissionSession s)
        {
            if (s == null) return;
            s.Closed = true;
            try { s.File?.Dispose(); } catch (Exception) { }
            if (_open == s) _open = null;
        }
    }
}
