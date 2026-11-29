// State of one observed mission and the events passed from the simulation/lifecycle threads
// to the Unity thread (APIShared before-render publisher), which alone does file I/O.
using System;
using System.Collections.Generic;
using System.Threading;

namespace Testkit.Observer
{
    internal sealed class MissionSession
    {
        public readonly long SessionId;
        public readonly string Map;
        public readonly string Mode;
        public readonly string ModeDetail;
        public readonly int? ContextLocalPlayerId;
        public readonly string Folder;

        // Simulation thread only.
        public readonly SampleSchedule Schedule;
        public List<RosterEntry> Roster;

        // Written on the simulation thread, read on the lifecycle thread at mission end.
        private int _lastElapsed = -1;
        private readonly int[] _winLoss = new int[Sampler.MaxPlayers + 1];
        private int _localPlayerId;
        private int _stopped;

        // Unity thread only.
        public bool? Spectator; // set when mission_start is written
        public LogFile File;
        public bool Closed;
        public bool WriteErrorLogged;

        public MissionSession(long sessionId, string map, string mode, string modeDetail,
            int? contextLocalPlayerId, int intervalTicks, string folder)
        {
            SessionId = sessionId; Map = map; Mode = mode; ModeDetail = modeDetail;
            ContextLocalPlayerId = contextLocalPlayerId; Folder = folder;
            Schedule = new SampleSchedule(intervalTicks);
            for (int i = 0; i < _winLoss.Length; i++) _winLoss[i] = MissionOutcome.Unknown;
        }

        public int LastElapsed { get => Volatile.Read(ref _lastElapsed); set => Volatile.Write(ref _lastElapsed, value); }
        public int LocalPlayerId { get => Volatile.Read(ref _localPlayerId); set => Volatile.Write(ref _localPlayerId, value); }
        /// <summary>True after a read error: no further game reads, the clock still advances.</summary>
        public bool Stopped => Volatile.Read(ref _stopped) != 0;

        /// <summary>Marks the session as stopped; true only for the first caller.</summary>
        public bool Stop() => Interlocked.Exchange(ref _stopped, 1) == 0;

        public void SetWinLoss(int playerId, int state) => Volatile.Write(ref _winLoss[playerId], state);

        /// <summary>Snapshot of the win/loss codes, index = player id.</summary>
        public int[] WinLossSnapshot()
        {
            var copy = new int[_winLoss.Length];
            for (int i = 0; i < copy.Length; i++) copy[i] = Volatile.Read(ref _winLoss[i]);
            return copy;
        }
    }

    internal abstract class ObserverEvent
    {
        public MissionSession Session;
        public DateTime Wall;
    }

    internal sealed class StartEvent : ObserverEvent
    {
        public List<RosterEntry> Roster;
        public int MapTick;
    }

    internal sealed class SampleEvent : ObserverEvent
    {
        public int Elapsed;
        public List<RawPlayer> Players;
    }

    internal sealed class ErrorEvent : ObserverEvent
    {
        public Exception Error;
        public string Where;
    }

    internal sealed class EndEvent : ObserverEvent
    {
        public int Elapsed;
        public string Reason;
        public List<int> Winners;
        public string EndCause;
    }
}
