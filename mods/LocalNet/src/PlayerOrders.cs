// The orders both players give during a run: the same calls the game makes for a click of a player. Each one becomes a
// chore (the game's network order) that both sides execute, so nothing here changes the simulation directly.
// Host and guest follow the same plan, the guest 400 ticks later. Unity thread only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CrusaderDE;
using HarmonyLib;
using SHCDESE.API;
using SHCDESE.Interop;
using SHCDESE.Interop.Enums;

namespace LocalNetTest
{
    internal static unsafe class PlayerOrders
    {
        // ---- native addresses, game build 24816905 only ----
        private const string SupportedHash = "FBCB93195FC7EFCA9BDAC5204852EFDD76F9818F59A6711750D77C9CEF2831E2";
        private const int PlacementStateRva = 0x60AD4AC;                                   // 0 after a preview = the place is valid
        private const int UnitsRva = 0x67E8400, GroupsRva = 0x7CC6720, ChoresRva = 0x8574320, ArgumentsRva = 0x86C132C;
        private const int ClearGroupRva = 0x19A5B0, FormGroupRva = 0x1914B0, QueueChoreRva = 0x23990;
        private const int UnitSize = 0x490, Selected = 0x68C, State = 0x6E4, Type = 0x6E6, Owner = 0x6EE, TileX = 0x71C, TileY = 0x71E, Dying = 0x8F8;
        private const byte MoveChore = 17, GroupOrderChore = 36;
        private const int AttackBuilding = 9;

        [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ClearGroupCall();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FormGroupCall(IntPtr units);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void QueueChoreCall(IntPtr chores, byte type);

        private static byte* _module;
        private static object _engineLock;
        private static bool _bound, _unsupported;
        private static int _player, _keepId, _keepX, _keepY;
        private static int _built;

        private static bool Bind()
        {
            if (_bound) return true;
            if (_unsupported) return false;
            _module = (byte*)GetModuleHandle("CrusaderDE.dll");
            _engineLock = AccessTools.Field(typeof(EngineInterface), "threadLock")?.GetValue(null);
            string file = System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
                .FirstOrDefault(m => string.Equals(m.ModuleName, "CrusaderDE.dll", StringComparison.OrdinalIgnoreCase))?.FileName;
            string hash = "";
            if (file != null) using (var sha = SHA256.Create()) using (var s = File.OpenRead(file)) hash = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
            if (_module == null || _engineLock == null || hash != SupportedHash)
            {
                _unsupported = true;
                Plugin.Log("ORDERS off: unknown CrusaderDE.dll " + hash);
                return false;
            }
            return _bound = true;
        }

        // ---- plan ----
        private sealed class Entry { internal int Tick, Tries; internal string Name; internal Func<bool> Run; }
        private static List<Entry> _plan;

        private static List<Entry> MakePlan()
        {
            var plan = new List<Entry>();
            void At(int tick, string name, Func<bool> run) => plan.Add(new Entry { Tick = tick + (Settings.Host ? 0 : 400), Name = name, Run = run });
            At(800, "tax", () => Tax(Settings.Host ? 5 : 6));
            At(1200, "build hovel", () => Build(Buildings.Hovel));
            At(2000, "build hovel", () => Build(Buildings.Hovel));
            At(2800, "build tradepost", () => Build(Buildings.TradePost));
            At(3600, "build mercenary post", () => Build(Buildings.MercenaryPost));
            for (int t = 5000; t < Settings.Ticks - 2000; t += 6000)
            {
                At(t, "sell stone", () => Trade(false, eGoods.STORED_STONE_BLOCKS));
                At(t + 300, "buy wood", () => Trade(true, eGoods.STORED_WOOD_PLANKS));
                At(t + 600, "buy iron", () => Trade(true, eGoods.STORED_IRON_INGOTS));
                At(t + 900, "recruit slaves", () => Recruit(eChimps.CHIMP_TYPE_ARAB_SLAVE, 5));
                At(t + 1300, "recruit archers", () => Recruit(eChimps.CHIMP_TYPE_ARAB_BOW, 5));
                At(t + 2200, "build hovel", () => Build(Buildings.Hovel));
                At(t + 3000, "move", Gather);
                At(t + 4400, "attack", Attack);
            }
            int change = 0;
            for (int t = 10000; t < Settings.Ticks - 2000; t += 12000) { int value = 3 + change++ % 3; At(t, "tax", () => Tax(value)); }
            return plan.OrderBy(e => e.Tick).ToList();
        }

        // One order per call at most. An order that cannot be given yet is tried again a few times, then dropped and reported.
        private static DateTime _next;
        internal static void Update(int tick)
        {
            if (_taxPanelUntil != default && DateTime.UtcNow > _taxPanelUntil) CloseTaxPanel();
            if (DateTime.UtcNow < _next || !Bind()) return;
            if (_plan == null)
            {
                _plan = MakePlan();
                _player = SyncMonitor.LocalPlayer;
                _keepId = GamePlayerManagerAPI.Instance.GetPlayerKeepId(_player);
                if (_keepId > 0 && GameBuildingManagerAPI.Instance.TryGetBuildingById(_keepId, out GameBuilding* keep)) { _keepX = keep->r_TilePositionXBegin; _keepY = keep->r_TilePositionYBegin; }
                Plugin.Log("ORDERS planned=" + _plan.Count + " player=" + _player + " keep=" + _keepId + " at " + _keepX + "," + _keepY);
            }
            if (_plan.Count == 0 || _plan[0].Tick > tick) return;
            _next = DateTime.UtcNow.AddSeconds(0.5);
            var e = _plan[0];
            e.Tries++;
            _detail = "";
            bool ok = e.Run();
            if (!ok && e.Tries < 5) return;
            _plan.RemoveAt(0);
            Plugin.Log((ok ? "ORDER " : "ORDER_SKIPPED ") + e.Name + " player=" + _player + " tick=" + tick + " " + _detail);
        }
        private static string _detail;

        // ---- keep panel: the game sends the tax rate when the panel is left ----
        private static DateTime _taxPanelUntil;
        private static bool Tax(int value)
        {
            if (!GameBuildingManagerAPI.Instance.TryGetBuildingById(_keepId, out GameBuilding* keep)) { _detail = "no keep"; return false; }
            EngineInterface.GameAction(global::Enums.GameActionCommand.SelectBuildingType, (int)keep->r_BuildingType, -1);
            EngineInterface.GameAction(global::Enums.GameActionCommand.SetTaxRate, _keepId, value);
            _taxPanelUntil = DateTime.UtcNow.AddSeconds(5);
            _detail = "value=" + value;
            return true;
        }
        private static void CloseTaxPanel()
        {
            _taxPanelUntil = default;
            EditorDirector.instance.placeBuildingInteraction(Buildings.Hovel);
            MainControls.instance.CurrentAction = 0;
            EngineInterface.StartMapperItem(0);
        }

        // ---- buildings ----
        private static class Buildings
        {
            internal const global::Enums.eMappers Hovel = global::Enums.eMappers.MAPPER_HOVEL, TradePost = global::Enums.eMappers.MAPPER_TRADEPOST,
                MercenaryPost = global::Enums.eMappers.MAPPER_BARRACKS_WOOD;
        }

        private static bool Build(global::Enums.eMappers what)
        {
            EditorDirector.instance.placeBuildingInteraction(what);
            int item = MainControls.instance.CurrentSubAction;
            try
            {
                for (int radius = 12; radius <= 44; radius += 2)
                    for (int w = 0; w < 24; w++)
                    {
                        double angle = (w + 5 * _built) * Math.PI / 12;
                        int x = _keepX + (int)Math.Round(radius * Math.Cos(angle)), y = _keepY + (int)Math.Round(radius * Math.Sin(angle));
                        if (x < 2 || y < 2) continue;
                        EngineInterface.PlaceMapperItem(item, x, y, 0, _player, true, true, 0);
                        if (*(int*)(_module + PlacementStateRva) != 0) continue;
                        EngineInterface.PlaceMapperItem(item, x, y, 0, _player, true, false, 1);
                        _built++;
                        _detail = "at " + x + "," + y;
                        return true;
                    }
                _detail = "no valid place";
                return false;
            }
            finally { MainControls.instance.CurrentAction = 0; EngineInterface.StartMapperItem(0); }
        }

        private static bool Owns(eStructs type)
        {
            var all = GameBuildingManagerAPI.Instance.GetBuildingsAsSpan();
            for (int i = 0; i < all.Length; i++)
                if (all[i].r_AliveState == AliveState.IsAlive && all[i].r_PlayerIdOwner == _player && all[i].r_BuildingType == type) return true;
            return false;
        }

        // A destroyed building is ordered again, so a player who loses it keeps giving orders afterwards.
        private static DateTime _rebuildAllowed;
        private static bool Missing(eStructs type, global::Enums.eMappers item)
        {
            if (Owns(type)) return false;
            bool ordered = false;
            if (DateTime.UtcNow > _rebuildAllowed && Build(item))
            {
                ordered = true;
                _rebuildAllowed = DateTime.UtcNow.AddSeconds(5);
                Plugin.Log("ORDER rebuild " + type + " player=" + _player + " tick=" + SyncMonitor.Tick + " " + _detail);
            }
            _detail = "no " + type + (ordered ? ", ordered again" : "");
            return true;
        }

        // ---- market and mercenary post: the calls behind their buttons ----
        private static bool Trade(bool buy, eGoods good)
        {
            if (Missing(eStructs.STRUCT_TRADEPOST, Buildings.TradePost)) return false;
            int refusal = EngineInterface.GameAction(buy ? global::Enums.GameActionCommand.BuyGoods : global::Enums.GameActionCommand.SellGoods, 0, (int)good);
            _detail = "good=" + good + " refusal=" + refusal;
            return refusal == 0;
        }

        private static bool Recruit(eChimps type, int amount)
        {
            if (Missing(eStructs.STRUCT_BARRACKS_WOOD, Buildings.MercenaryPost)) return false;
            EngineInterface.GameAction(global::Enums.GameActionCommand.MakeTroop, amount, (int)type);
            _detail = "type=" + type + " amount=" + amount;
            return true;
        }

        // ---- troops: form a group from these units and give it one order, as a click does ----
        internal static bool IsSoldier(short type) => type >= (int)eChimps.CHIMP_TYPE_ARCHER && type <= (int)eChimps.CHIMP_TYPE_KNIGHT ||
            type >= (int)eChimps.CHIMP_TYPE_ARAB_BOW && type <= (int)eChimps.CHIMP_TYPE_ARAB_GRENADIER;

        private static byte* Unit(int id) => _module + UnitsRva + (long)id * UnitSize;

        private static List<int> Soldiers()
        {
            var list = new List<int>();
            int count = *(int*)(_module + UnitsRva);
            for (int id = 1; id < count; id++)
            {
                byte* u = Unit(id);
                if (*(short*)(u + State) == 2 && *(short*)(u + Dying) == 0 && *(short*)(u + Owner) == _player && IsSoldier(*(short*)(u + Type))) list.Add(id);
            }
            return list;
        }

        private static bool Order(Func<List<int>, bool> setArguments, byte chore)
        {
            lock (_engineLock)
            {
                var soldiers = Soldiers();
                if (soldiers.Count == 0) { _detail = "no soldiers"; return false; }
                // The game forms the group from the local selection marks. They belong to this player's screen only.
                int count = *(int*)(_module + UnitsRva);
                var before = new short[count];
                int formed;
                var chosen = new HashSet<int>(soldiers);
                for (int id = 1; id < count; id++) { short* mark = (short*)(Unit(id) + Selected); before[id] = *mark; *mark = (short)(chosen.Contains(id) ? 1 : 0); }
                try
                {
                    Marshal.GetDelegateForFunctionPointer<ClearGroupCall>((IntPtr)(_module + ClearGroupRva))();
                    formed = Marshal.GetDelegateForFunctionPointer<FormGroupCall>((IntPtr)(_module + FormGroupRva))((IntPtr)(_module + UnitsRva));
                }
                finally { for (int id = 1; id < count; id++) *(short*)(Unit(id) + Selected) = before[id]; }
                int group = *(int*)(_module + GroupsRva);
                if (formed == 0 || group <= 0) { _detail = "no group formed"; return false; }
                int* arguments = (int*)(_module + ArgumentsRva);
                for (int i = 0; i < 5; i++) arguments[i] = 0;
                arguments[0] = group;
                _detail = "soldiers=" + formed + " group=" + group;
                if (!setArguments(soldiers)) return false;
                Marshal.GetDelegateForFunctionPointer<QueueChoreCall>((IntPtr)(_module + QueueChoreRva))((IntPtr)(_module + ChoresRva), chore);
                return true;
            }
        }

        private static int _gatherings;
        private static bool Gather()
        {
            double angle = (_gatherings++ * 7 % 24) * Math.PI / 12;
            int x = _keepX + (int)Math.Round(14 * Math.Cos(angle)), y = _keepY + (int)Math.Round(14 * Math.Sin(angle));
            return Order(_ =>
            {
                int* a = (int*)(_module + ArgumentsRva);
                a[1] = x; a[2] = y; a[3] = 0; a[4] = 1;
                _detail += " to " + x + "," + y;
                return true;
            }, MoveChore);
        }

        // The nearest building of another player, seen from the first soldier.
        private static bool Attack() => Order(soldiers =>
        {
            int sx = *(short*)(Unit(soldiers[0]) + TileX), sy = *(short*)(Unit(soldiers[0]) + TileY);
            var all = GameBuildingManagerAPI.Instance.GetBuildingsAsSpan();
            int best = -1; long bestDistance = long.MaxValue;
            for (int i = 0; i < all.Length; i++)
            {
                ref GameBuilding b = ref all[i];
                if (b.r_AliveState != AliveState.IsAlive || b.r_PlayerIdOwner < 1 || b.r_PlayerIdOwner > 8 || b.r_PlayerIdOwner == _player) continue;
                long dx = b.r_TilePositionXBegin - sx, dy = b.r_TilePositionYBegin - sy, d = dx * dx + dy * dy;
                if (d < bestDistance) { bestDistance = d; best = i; }
            }
            if (best < 0) { _detail += " no target"; return false; }
            int* a = (int*)(_module + ArgumentsRva);
            a[1] = AttackBuilding; a[2] = best + 1; a[3] = (int)all[best].r_GlobalId;
            _detail += " building=" + (best + 1) + " type=" + all[best].r_BuildingType + " of player " + all[best].r_PlayerIdOwner;
            return true;
        }, GroupOrderChore);
    }
}
