// Harmony prefixes on the Steamworks.NET wrappers. Game, Script Extender, APIShared and other mods all call these,
// so none of them needs a change. steam_api64.dll stays untouched and Steam keeps running normally.
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Steamworks;

namespace LocalNetTest
{
    internal static class SteamPatches
    {
        private static Harmony _harmony;

        internal static void Apply(Harmony harmony)
        {
            _harmony = harmony;
            Dispatcher.Bind();
            Prefix(typeof(SteamUser), "GetSteamID", nameof(GetSteamID));
            Prefix(typeof(SteamUser), "BLoggedOn", nameof(True));
            Prefix(typeof(SteamFriends), "GetPersonaName", nameof(GetPersonaName));
            Prefix(typeof(SteamFriends), "GetFriendPersonaName", nameof(GetFriendPersonaName));
            foreach (string size in new[] { "GetSmallFriendAvatar", "GetMediumFriendAvatar", "GetLargeFriendAvatar" })
                Prefix(typeof(SteamFriends), size, nameof(GetAvatar));
            Prefix(typeof(SteamFriends), "ActivateGameOverlayInviteDialog", nameof(Skip));
            Prefix(typeof(SteamNetworkingUtils), "InitRelayNetworkAccess", nameof(Skip));

            var m = typeof(SteamMatchmaking);
            Prefix(m, "CreateLobby", nameof(CreateLobby));
            Prefix(m, "JoinLobby", nameof(JoinLobby));
            Prefix(m, "LeaveLobby", nameof(LeaveLobby));
            Prefix(m, "InviteUserToLobby", nameof(True));
            Prefix(m, "RequestLobbyList", nameof(RequestLobbyList));
            foreach (string filter in new[] { "AddRequestLobbyListStringFilter", "AddRequestLobbyListNumericalFilter", "AddRequestLobbyListNearValueFilter",
                "AddRequestLobbyListFilterSlotsAvailable", "AddRequestLobbyListDistanceFilter", "AddRequestLobbyListResultCountFilter" })
                Prefix(m, filter, nameof(Skip));
            Prefix(m, "GetLobbyByIndex", nameof(GetLobbyByIndex));
            Prefix(m, "GetNumLobbyMembers", nameof(GetNumLobbyMembers));
            Prefix(m, "GetLobbyMemberByIndex", nameof(GetLobbyMemberByIndex));
            Prefix(m, "GetLobbyOwner", nameof(GetLobbyOwner));
            Prefix(m, "GetLobbyData", nameof(GetLobbyData));
            Prefix(m, "SetLobbyData", nameof(SetLobbyData));
            Prefix(m, "RequestLobbyData", nameof(RequestLobbyData));
            Prefix(m, "GetLobbyMemberData", nameof(GetLobbyMemberData));
            Prefix(m, "SetLobbyMemberData", nameof(SetLobbyMemberData));
            Prefix(m, "SendLobbyChatMsg", nameof(SendLobbyChatMsg));
            Prefix(m, "GetLobbyChatEntry", nameof(GetLobbyChatEntry));
            Prefix(m, "SetLobbyType", nameof(SetLobbyType));
            Prefix(m, "SetLobbyMemberLimit", nameof(SetLobbyMemberLimit));
            Prefix(m, "SetLobbyJoinable", nameof(True));

            var n = typeof(SteamNetworkingMessages);
            Prefix(n, "SendMessageToUser", nameof(SendMessageToUser));
            Prefix(n, "ReceiveMessagesOnChannel", nameof(ReceiveMessagesOnChannel));
            Prefix(n, "AcceptSessionWithUser", nameof(True));
            Prefix(n, "CloseSessionWithUser", nameof(CloseSessionWithUser));
            Patch(AccessTools.Method(typeof(SteamNetworkingMessage_t), "Release", new[] { typeof(IntPtr) }), "SteamNetworkingMessage_t.Release", nameof(Release));

            // A test match must not change the achievements and statistics of the real account.
            foreach (var method in typeof(SteamUserStats).GetMethods().Where(x => x.Name == "SetStat" || x.Name == "SetAchievement" || x.Name == "StoreStats"))
                Patch(method, method.Name, nameof(True));
            Prefix(typeof(SteamUserStats), "UploadLeaderboardScore", nameof(NoCall));

            var run = AccessTools.Method(typeof(SteamAPI), "RunCallbacks") ?? throw new MissingMethodException("SteamAPI.RunCallbacks");
            harmony.Patch(run, postfix: new HarmonyMethod(typeof(SteamPatches), nameof(AfterCallbacks)));
        }

        private static void Prefix(Type type, string name, string prefix) => Patch(AccessTools.Method(type, name), type.Name + "." + name, prefix);

        private static void Patch(MethodInfo target, string label, string prefix)
        {
            if (target == null) throw new MissingMethodException(label);
            _harmony.Patch(target, new HarmonyMethod(typeof(SteamPatches), prefix));
        }

        // Unity thread, once per frame, right where Steam delivers its own callbacks.
        private static void AfterCallbacks()
        {
            LocalSteam.RunPending();
            try { MatchDriver.Update(); } catch (Exception e) { Plugin.Error("driver", e); }
        }

        // In the prefixes below __0, __1, ... are the parameters of the static original in order.
        private static bool Skip() => false;
        private static bool True(ref bool __result) { __result = true; return false; }
        private static bool NoCall(ref SteamAPICall_t __result) { __result = SteamAPICall_t.Invalid; return false; }

        private static bool GetSteamID(ref CSteamID __result) { __result = LocalSteam.Self; return false; }
        private static bool GetPersonaName(ref string __result) { __result = LocalSteam.NameOf(LocalSteam.Self); return false; }
        private static bool GetFriendPersonaName(CSteamID __0, ref string __result)
        {
            if (!LocalSteam.IsFake(__0)) return true;
            __result = LocalSteam.NameOf(__0);
            return false;
        }
        private static bool GetAvatar(CSteamID __0, ref int __result) { if (!LocalSteam.IsFake(__0)) return true; __result = 0; return false; }

        private static bool CreateLobby(ELobbyType __0, int __1, ref SteamAPICall_t __result) { __result = LocalSteam.CreateLobby(__0, __1); return false; }
        private static bool JoinLobby(CSteamID __0, ref SteamAPICall_t __result) { __result = LocalSteam.JoinLobby(__0); return false; }
        private static bool LeaveLobby() { LocalSteam.LeaveLobby(); return false; }
        private static bool RequestLobbyList(ref SteamAPICall_t __result) { __result = LocalSteam.RequestLobbyList(); return false; }
        private static bool GetLobbyByIndex(ref CSteamID __result) { __result = LocalSteam.LobbyId; return false; }
        private static bool GetNumLobbyMembers(ref int __result) { __result = LocalSteam.MemberCount(); return false; }
        private static bool GetLobbyMemberByIndex(int __1, ref CSteamID __result) { __result = LocalSteam.MemberAt(__1); return false; }
        private static bool GetLobbyOwner(ref CSteamID __result) { __result = LocalSteam.Owner(); return false; }
        private static bool GetLobbyData(string __1, ref string __result) { __result = LocalSteam.GetData(__1); return false; }
        private static bool SetLobbyData(string __1, string __2, ref bool __result) { __result = LocalSteam.SetData(__1, __2); return false; }
        private static bool RequestLobbyData(ref bool __result) { __result = LocalSteam.LobbyKnown(); return false; }
        private static bool GetLobbyMemberData(CSteamID __1, string __2, ref string __result) { __result = LocalSteam.GetMemberData(__1, __2); return false; }
        private static bool SetLobbyMemberData(string __1, string __2) { LocalSteam.SetMemberData(__1, __2); return false; }
        private static bool SendLobbyChatMsg(byte[] __1, int __2, ref bool __result) { __result = LocalSteam.SendChat(__1, __2); return false; }
        private static bool GetLobbyChatEntry(int __1, ref CSteamID __2, byte[] __3, int __4, ref EChatEntryType __5, ref int __result)
        {
            __result = LocalSteam.ReadChat(__1, out __2, __3, __4);
            __5 = EChatEntryType.k_EChatEntryTypeChatMsg;
            return false;
        }
        private static bool SetLobbyType(ELobbyType __1, ref bool __result) { LocalSteam.SetPublic(__1 == ELobbyType.k_ELobbyTypePublic); __result = true; return false; }
        private static bool SetLobbyMemberLimit(int __1, ref bool __result) { LocalSteam.SetLimit(__1); __result = true; return false; }

        private static bool SendMessageToUser(ref SteamNetworkingIdentity __0, IntPtr __1, uint __2, int __4, ref EResult __result)
        {
            __result = LocalSteam.SendMessage(__0.GetSteamID(), __1, __2, __4);
            return false;
        }
        private static bool ReceiveMessagesOnChannel(int __0, IntPtr[] __1, int __2, ref int __result) { __result = LocalSteam.Receive(__0, __1, __2); return false; }
        private static bool CloseSessionWithUser(ref bool __result) { LocalSteam.CloseSession(); __result = true; return false; }
        private static bool Release(IntPtr __0) => !LocalSteam.Release(__0);
    }
}
