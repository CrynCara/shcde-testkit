// Game reads through Script Extender (SE) APIs, turned into plain data.
//
// Threading: ReadRoster, ReadSample and ReadWinLoss run on the simulation thread inside the
// APIShared SimulationTickEvents callback (the game's synchronous simulation context). Native
// pointers and spans never leave these methods. ReadCustomLordName and the type-name helpers run
// on the Unity thread (custom lord names come from the in-game menu view model).
// Strictly read-only: only SE getters and direct field reads, no setters.
using System;
using System.Collections.Generic;
using APIShared;
using SHCDESE.API;
using SHCDESE.API.Components.Timer;
using SHCDESE.Interop;
using SHCDESE.Interop.Enums;
using AILords = global::Enums.AILords; // the game's enum (Assembly-CSharp), returned by SE GetAILord

namespace Testkit.Observer
{
    internal sealed class RosterEntry
    {
        public int Id;
        public AILords Lord;
        public bool IsAi;
        public bool IsLocal;
    }

    /// <summary>Raw per-player sample; type keys are raw enum values, names are resolved on Unity.</summary>
    internal sealed class RawPlayer
    {
        public int Id;
        public bool? Alive;
        public long? Gold;
        public double? Popularity;
        public long? Population;
        public Dictionary<int, int> Units;
        public Dictionary<int, int> Buildings;
    }

    internal static unsafe class Sampler
    {
        public const int MaxPlayers = 8;

        /// <summary>SE's base simulation rate; SampleSchedule.TicksPerSecond must match (checked at startup).</summary>
        public const int ExtenderTicksPerSecond = DeterministicClock.BASE_TICKS_PER_SECOND;

        /// <summary>Native popularity is stored times 100 (SE clamps SetPlayerPopularity to 10000).</summary>
        private const double PopularityScale = 100.0;

        private static readonly Dictionary<int, string> UnitNames = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> BuildingNames = new Dictionary<int, string>();

        // ---- simulation thread -------------------------------------------------------------

        /// <summary>Slots taking part in the mission: the local player, AI slots, slots with a lord
        /// unit, and slots owning at least one alive unit or building.</summary>
        public static List<RosterEntry> ReadRoster(int? contextLocalPlayerId)
        {
            var players = GamePlayerManagerAPI.Instance;
            int local = contextLocalPlayerId ?? players.GetLocalPlayerId();
            if (local < 1 || local > MaxPlayers) local = 0;

            var units = NewCounters();
            var buildings = NewCounters();
            bool unitsKnown = CountUnits(units);
            bool buildingsKnown = CountBuildings(buildings);

            var roster = new List<RosterEntry>(MaxPlayers);
            for (int id = 1; id <= MaxPlayers; id++)
            {
                AILords lord = players.GetAILord(id);
                bool isAi = lord != AILords.SK_NULL;
                bool hasLord = players.TryGetPlayerResourcesById(id, out GamePlayerResources* res) &&
                               res != null && res->r_LordUnitId != 0;
                bool ownsSomething = (unitsKnown && units[id].Count > 0) || (buildingsKnown && buildings[id].Count > 0);
                if (id == local || isAi || hasLord || ownsSomething)
                    roster.Add(new RosterEntry { Id = id, Lord = lord, IsAi = isAi, IsLocal = id == local });
            }
            return roster;
        }

        /// <summary>One sample for the roster players. Fields that cannot be read stay null.</summary>
        public static List<RawPlayer> ReadSample(List<RosterEntry> roster, long sessionId,
            IPlayerDefeatStateCapability defeat)
        {
            var players = GamePlayerManagerAPI.Instance;
            var units = NewCounters();
            var buildings = NewCounters();
            bool unitsKnown = CountUnits(units);
            bool buildingsKnown = CountBuildings(buildings);

            var result = new List<RawPlayer>(roster.Count);
            foreach (var entry in roster)
            {
                int id = entry.Id;
                var p = new RawPlayer { Id = id };
                GamePlayerResources* res = null;
                if (players.TryGetPlayerResourcesById(id, out GamePlayerResources* r) && r != null) res = r;
                if (res != null)
                {
                    p.Gold = res->r_TotalGoodsGold;
                    p.Popularity = res->r_CurrentPopularity / PopularityScale;
                    p.Population = res->r_TotalPopulation;
                }
                p.Alive = ReadAlive(sessionId, id, res, defeat);
                if (unitsKnown) p.Units = units[id];
                if (buildingsKnown) p.Buildings = buildings[id];
                result.Add(p);
            }
            return result;
        }

        /// <summary>Cheap per-tick read of Vanilla's win/loss state (no allocation).</summary>
        public static int ReadWinLoss(int playerId)
        {
            if (!GamePlayerManagerAPI.Instance.TryGetPlayerResourcesById(playerId, out GamePlayerResources* res) || res == null)
                return MissionOutcome.Unknown;
            switch (res->r_WinLossState)
            {
                case WinLossState.None: return MissionOutcome.None;
                case WinLossState.Win: return MissionOutcome.Win;
                case WinLossState.Loss: return MissionOutcome.Loss;
                default: return MissionOutcome.Unknown;
            }
        }

        private static bool? ReadAlive(long sessionId, int id, GamePlayerResources* res, IPlayerDefeatStateCapability defeat)
        {
            // Preferred: APIShared's defeat state (official loss or confirmed lord death).
            if (defeat != null && defeat.TryGetObservedState(sessionId, id, out PlayerDefeatSnapshot snap) &&
                snap != null && snap.Readable)
                return !snap.IsEliminated;
            // Fallback: Vanilla's official loss flag proves defeat; anything else stays unknown.
            if (res != null && res->r_WinLossState == WinLossState.Loss) return false;
            return null;
        }

        private static Dictionary<int, int>[] NewCounters()
        {
            var counters = new Dictionary<int, int>[MaxPlayers + 1];
            for (int i = 1; i <= MaxPlayers; i++) counters[i] = new Dictionary<int, int>();
            return counters;
        }

        /// <summary>Alive units per controlling player (SE UnitPredicates.IsAlive rule). False if the array is unavailable.</summary>
        private static bool CountUnits(Dictionary<int, int>[] perPlayer)
        {
            Span<GameUnit> span = GameUnitManagerAPI.Instance.GetUnitsAsSpan();
            if (span.Length == 0) return false;
            for (int i = 0; i < span.Length; i++)
            {
                ref GameUnit u = ref span[i];
                if (u.r_AliveState != AliveState.IsAlive || u.r_IsKilledByProjectile != 0) continue;
                int owner = u.r_ControllableForPlayerId;
                if (owner < 1 || owner > MaxPlayers) continue;
                Increment(perPlayer[owner], (int)u.r_UnitChimp);
            }
            return true;
        }

        /// <summary>Alive buildings per owning player (SE BuildingPredicates.IsAlive rule). False if unavailable.</summary>
        private static bool CountBuildings(Dictionary<int, int>[] perPlayer)
        {
            Span<GameBuilding> span = GameBuildingManagerAPI.Instance.GetBuildingsAsSpan();
            if (span.Length == 0) return false;
            for (int i = 0; i < span.Length; i++)
            {
                ref GameBuilding b = ref span[i];
                if (b.r_AliveState != AliveState.IsAlive) continue;
                int owner = b.r_PlayerIdOwner;
                if (owner < 1 || owner > MaxPlayers) continue;
                Increment(perPlayer[owner], (int)b.r_BuildingType);
            }
            return true;
        }

        private static void Increment(Dictionary<int, int> counts, int key)
        {
            counts.TryGetValue(key, out int n);
            counts[key] = n + 1;
        }

        // ---- Unity thread ------------------------------------------------------------------

        /// <summary>Name of the custom (SE) lord in the slot, or null for Vanilla lords / unknown.</summary>
        public static string ReadCustomLordName(int playerId, AILords lord)
        {
            var ai = GameAIManagerAPI.Instance;
            if (!ai.IsCustomLord(lord)) return null;
            string name = ai.GetCustomAILordNameByPlayerId(playerId);
            return string.IsNullOrEmpty(name) ? null : name;
        }

        /// <summary>The game's current map name (lobby row text stored when the map was loaded), or null.
        /// Only meaningful for skirmish starts, see <see cref="MapNames.Resolve"/>.</summary>
        public static string ReadGameMapName()
        {
            string name = GameData.Instance?.currentMapName;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }

        /// <summary>True for a spectator game, false otherwise, null while the game state is not available.
        /// Source: the engine's play state (<c>spectatorMode != 0</c>), reset to null on every map load.</summary>
        public static bool? ReadSpectator()
        {
            var state = GameData.Instance?.lastGameState;
            return state == null ? (bool?)null : state.spectatorMode != 0;
        }

        public static Dictionary<string, int> NameUnits(Dictionary<int, int> raw) =>
            Name(raw, UnitNames, k => ((eChimps)(ushort)k).ToString());

        public static Dictionary<string, int> NameBuildings(Dictionary<int, int> raw) =>
            Name(raw, BuildingNames, k => ((eStructs)(ushort)k).ToString());

        private static Dictionary<string, int> Name(Dictionary<int, int> raw, Dictionary<int, string> cache, Func<int, string> name)
        {
            if (raw == null) return null;
            var named = new Dictionary<string, int>(raw.Count, StringComparer.Ordinal);
            foreach (var kv in raw)
            {
                if (!cache.TryGetValue(kv.Key, out string n)) cache[kv.Key] = n = name(kv.Key);
                named.TryGetValue(n, out int existing);
                named[n] = existing + kv.Value;
            }
            return named;
        }
    }
}
