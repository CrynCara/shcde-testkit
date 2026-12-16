// Evidence that both copies play the same match, and the count of differences.
// 1. A fingerprint of units, buildings and gold every N map ticks, taken on the simulation thread at the same point
//    of the tick on both sides. The pair script compares the lines with equal ticks.
// 2. The game's own chores: 54 starts a resync (the game found different checksums), 67 ends it.
using System;
using System.Linq;
using System.Text;
using System.Threading;
using APIShared;
using APIShared.Simulation;
using HarmonyLib;
using SHCDESE.API;
using SHCDESE.Interop;
using SHCDESE.Interop.Enums;

namespace LocalNetTest
{
    internal static unsafe class SyncMonitor
    {
        private const byte ResyncStart = 54, ResyncEnd = 67;
        private static readonly int[] Sent = new int[256], Received = new int[256];
        private static int _tick = -1;
        private static bool _registered;
        internal static int Tick => Volatile.Read(ref _tick);
        internal static int Starts, Ends, LastEndTick = -1, InjectedTick = -1;
        internal static volatile bool InjectRequested;

        private static readonly System.Reflection.FieldInfo LocalPlayerField = AccessTools.Field(typeof(Platform_Multiplayer), "localPlayerID");
        internal static int LocalPlayer => (int)LocalPlayerField.GetValue(Platform_Multiplayer.Instance);

        internal static void Apply(Harmony harmony)
        {
            if (LocalPlayerField == null) throw new MissingFieldException("Platform_Multiplayer.localPlayerID");
            harmony.Patch(AccessTools.Method(typeof(Platform_Multiplayer), "SendChores") ?? throw new MissingMethodException("SendChores"),
                new HarmonyMethod(typeof(SyncMonitor), nameof(OnSend)));
            harmony.Patch(AccessTools.Method(typeof(EngineInterface), "ReceiveChore") ?? throw new MissingMethodException("ReceiveChore"),
                new HarmonyMethod(typeof(SyncMonitor), nameof(OnReceive)));
        }

        internal static bool EnsureRegistered()
        {
            if (_registered) return true;
            _registered = SimulationTickEvents.TryRegister(Plugin.Guid, "fingerprint", OnTick, out string reason);
            if (!_registered) Plugin.Error("tick events", new InvalidOperationException(reason));
            return _registered;
        }

        // Outgoing buffer: records [int length][byte target player][chore id, payload ...], ended by a negative length.
        private static void OnSend(byte[] __0)
        {
            try
            {
                if (!Platform_Multiplayer.MPGameActive) return;
                for (int at = 0, n = 0; n < 10000 && at + 5 < __0.Length; n++)
                {
                    int length = BitConverter.ToInt32(__0, at);
                    if (length < 0) return;
                    if (length > 0) Count(Sent, __0[at + 5], "sent", LocalPlayer);
                    at += length + 5;
                }
            }
            catch (Exception e) { Plugin.Error("send", e); }
        }

        private static void OnReceive(int __0, byte[] __1, int __2)
        {
            try { if (__2 > 0) Count(Received, __1[0], "received", __0); }
            catch (Exception e) { Plugin.Error("receive", e); }
        }

        private static void Count(int[] table, byte chore, string direction, int player)
        {
            int n = Interlocked.Increment(ref table[chore]);
            if (chore == ResyncStart)
                Plugin.Log("RESYNC_START " + direction + " player=" + player + " tick=" + Tick + " n=" + Interlocked.Increment(ref Starts));
            else if (chore == ResyncEnd)
            {
                LastEndTick = Tick;
                Plugin.Log("RESYNC_END " + direction + " player=" + player + " tick=" + Tick + " n=" + Interlocked.Increment(ref Ends));
            }
            else if (n == 1) Plugin.Log("CHORE_FIRST " + chore + " " + direction + " player=" + player + " tick=" + Tick);
        }

        internal static string Counts() => "sent=" + Text(Sent) + " received=" + Text(Received);
        private static string Text(int[] t) => "{" + string.Join(",", Enumerable.Range(0, 256).Where(i => t[i] > 0).Select(i => i + ":" + t[i])) + "}";

        private static void OnTick(int tick)
        {
            Volatile.Write(ref _tick, tick);
            if (!Platform_Multiplayer.MPGameActive) return;
            if (InjectRequested) { InjectRequested = false; Inject(tick); }
            if (tick % Settings.HashEvery == 0) Fingerprint(tick);
        }

        private static readonly eGoods[] Goods = ((eGoods[])Enum.GetValues(typeof(eGoods))).Where(g => (int)g >= 2 && (int)g <= 24).Distinct().ToArray();
        private const ulong Seed = 14695981039346656037UL;
        private static void Mix(ref ulong h, ulong v) { unchecked { h ^= v; h *= 1099511628211UL; h ^= h >> 29; } }

        private static void Fingerprint(int tick)
        {
            ulong units = Seed, buildings = Seed, gold = Seed;
            int unitCount = 0, buildingCount = 0;
            var owned = new int[9];
            var soldiers = new int[9];
            var unitSpan = GameUnitManagerAPI.Instance.GetUnitsAsSpan();
            for (int i = 0; i < unitSpan.Length; i++)
            {
                ref GameUnit u = ref unitSpan[i];
                if (u.r_AliveState != AliveState.IsAlive) continue;
                unitCount++;
                if (u.r_ControllableForPlayerId >= 1 && u.r_ControllableForPlayerId <= 8 && PlayerOrders.IsSoldier((short)u.r_UnitChimp)) soldiers[u.r_ControllableForPlayerId]++;
                Mix(ref units, u.r_GlobalId); Mix(ref units, (ulong)u.r_UnitChimp); Mix(ref units, u.r_ControllableForPlayerId);
                Mix(ref units, u.r_CurrentHealth); Mix(ref units, ((ulong)u.r_CurrentTilePositionX << 16) | u.r_CurrentTilePositionY);
            }
            var buildingSpan = GameBuildingManagerAPI.Instance.GetBuildingsAsSpan();
            for (int i = 0; i < buildingSpan.Length; i++)
            {
                ref GameBuilding b = ref buildingSpan[i];
                if (b.r_AliveState != AliveState.IsAlive) continue;
                buildingCount++;
                if (b.r_PlayerIdOwner >= 1 && b.r_PlayerIdOwner <= 8) owned[b.r_PlayerIdOwner]++;
                Mix(ref buildings, b.r_GlobalId); Mix(ref buildings, (ulong)b.r_BuildingType); Mix(ref buildings, b.r_PlayerIdOwner);
                Mix(ref buildings, (ushort)b.r_CurrentHealth); Mix(ref buildings, ((ulong)b.r_TilePositionXBegin << 16) | b.r_TilePositionYBegin);
            }
            var api = GamePlayerManagerAPI.Instance;
            var players = new StringBuilder();
            for (int p = 1; p <= 8; p++)
            {
                if (owned[p] == 0) continue;
                int g = api.GetPlayerGold(p), t = (int)api.GetTaxesMode(p);
                foreach (eGoods good in Goods) Mix(ref gold, (uint)api.GetGoodAmount(p, good));
                Mix(ref gold, (ulong)p); Mix(ref gold, (uint)g); Mix(ref gold, (uint)t);
                players.Append(" p").Append(p).Append("[b").Append(owned[p]).Append(",s").Append(soldiers[p]).Append(",g").Append(g).Append(",t").Append(t).Append(']');
            }
            Plugin.Log("STATE tick=" + tick + " units=" + unitCount + ":" + units.ToString("x16") + " buildings=" + buildingCount + ":" +
                buildings.ToString("x16") + " gold=" + gold.ToString("x16") + players);
        }

        // Counter-check: this copy alone changes its lord's health by one point, on the simulation thread.
        private static void Inject(int tick)
        {
            int player = LocalPlayer, id = GamePlayerManagerAPI.Instance.GetLordUnitId(player);
            if (!UnitAccess.TryGetById(id, out GameUnit* lord, out var failure) || !UnitAccess.IsReallyAlive(lord) || lord->r_CurrentHealth < 2)
            {
                Plugin.Log("DIVERGE_FAILED player=" + player + " lord=" + id + " " + failure);
                return;
            }
            uint before = lord->r_CurrentHealth;
            lord->r_CurrentHealth = before - 1;
            InjectedTick = tick;
            Plugin.Log("DIVERGE tick=" + tick + " player=" + player + " lord=" + id + " health=" + before + "->" + (before - 1));
        }
    }
}
