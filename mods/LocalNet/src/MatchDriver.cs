// Brings both copies from the main menu into one match through the game's own menu commands, runs the player
// orders and ends the run. Called once per frame on the Unity thread.
using System;
using System.Linq;
using CrusaderDE;
using HarmonyLib;

namespace LocalNetTest
{
    internal static class MatchDriver
    {
        private enum Step { Menu, Lobby, Setup, Running, Done }
        private static Step _step;
        private static DateTime _next, _menuSince;
        private static bool _hostAsked, _prepared, _logged, _mainReported, _injectAsked;
        private static int _startsBefore;

        private static FRONT_Multiplayer Front => MainViewModel.Instance.FRONTMultiplayer;
        private static T Get<T>(string field) =>
            (T)(AccessTools.Field(typeof(FRONT_Multiplayer), field) ?? throw new MissingFieldException("FRONT_Multiplayer." + field)).GetValue(Front);

        // True while the pause since the last pass has not elapsed; otherwise starts a new one.
        private static bool Wait(double seconds)
        {
            if (DateTime.UtcNow < _next) return true;
            _next = DateTime.UtcNow.AddSeconds(seconds);
            return false;
        }

        internal static void Update()
        {
            switch (_step)
            {
                case Step.Menu: Menu(); break;
                case Step.Lobby: Lobby(); break;
                case Step.Setup: Setup(); break;
                case Step.Running: Running(); break;
            }
        }

        private static void Go(Step step, string text) { _step = step; _next = DateTime.UtcNow.AddSeconds(1); Plugin.Log("STEP " + step + " " + text); }
        private static void Finish(string text) { _step = Step.Done; Plugin.Log("FINISHED " + text); }

        private static void Menu()
        {
            if (!MainViewModel.viewModelLoaded || FatControler.currentScene != global::Enums.SceneIDS.FrontEnd) return;
            var view = MainViewModel.Instance;
            if (!view.Show_Frontend_MainMenu || view.Show_IntroSequence || view.HUDmain == null || view.FrontEndMenu == null || view.FRONTMultiplayer == null) return;
            if (_menuSince == default) _menuSince = DateTime.UtcNow;
            if ((DateTime.UtcNow - _menuSince).TotalSeconds < 4 || !LocalSteam.Connected || Wait(1) || !SyncMonitor.EnsureRegistered()) return;
            view.FrontEndMenu.ButtonClicked("Multiplayer");
            Go(Step.Lobby, "multiplayer menu opened, id=" + Platform_Multiplayer.Instance.GetLocalSteamID());
        }

        private static void Lobby()
        {
            if (Wait(1.5)) return;
            if (Front.currentLobby != null) { Go(Step.Setup, "in the lobby, isHost=" + Front.currentLobby.isHost); return; }
            if (Settings.Host)
            {
                Front.ButtonClicked(_hostAsked ? "DoHost" : "Host");
                _hostAsked = !_hostAsked;
                return;
            }
            var list = Get<Noesis.ListView>("RefLobbyLists");
            if (list.Items.Count > 0)
            {
                list.SelectedIndex = 0;
                Front.ButtonClicked("Join");
            }
            else Front.ButtonClicked("Refresh");
        }

        private static void Setup()
        {
            var mp = Platform_Multiplayer.Instance;
            if (Platform_Multiplayer.MPGameActive)
            {
                Go(Step.Running, "match running, localPlayer=" + SyncMonitor.LocalPlayer + " isHost=" + mp.IsHost + " members=" +
                    string.Join(",", mp.gameMembers.Select(m => m.playerID + ":" + m.playerName + (m.isSelf ? "(self)" : "") + (m.isHost ? "(host)" : "") + (m.skirmishAI ? "(ai)" : ""))));
                return;
            }
            if (Wait(1.5)) return;
            var lobby = Front.currentLobby;
            if (lobby == null)
            {
                if (FatControler.currentScene == global::Enums.SceneIDS.FrontEnd && !Get<bool>("MPGameLoading")) { _prepared = false; Go(Step.Lobby, "lobby lost"); }
                return;
            }
            if (Settings.Host && !_prepared) { _prepared = true; Prepare(); return; }
            if (lobby.CountHumanPlayers() < 2) return;
            if (!_logged)
            {
                _logged = true;
                Plugin.Log("LOBBY_MEMBERS " + string.Join(", ", lobby.members.Select(m => m.Name + " mapStatus=" + m.mapStatus)) + " map=" + lobby.mapFileName);
            }
            if (!Get<bool>("MPLocalReady")) { Front.ButtonClicked("Ready"); return; }
            if (Settings.Host && Front.RefMultiplayerPlayButton.IsEnabled && string.IsNullOrEmpty(lobby.startGame))
            {
                Plugin.Log("PLAY pressed");
                Front.ButtonClicked("Play");
                _next = DateTime.UtcNow.AddSeconds(5);
            }
        }

        private static void Prepare()
        {
            if (Settings.Map != "")
            {
                var files = Get<Noesis.ListView>("RefFileLists");
                var rows = files.ItemsSource.Cast<FileRow>().Where(r => r.fileHeader != null).ToList();
                var row = rows.FirstOrDefault(r => Plain(r.fileHeader.fileName) == Plain(Settings.Map));
                if (row == null)
                {
                    Plugin.Log("MAP_MISSING '" + Settings.Map + "', available: " + string.Join(" | ", rows.Select(r => r.fileHeader.fileName + "(" + r.fileHeader.maxPlayers + ")")));
                    Finish("map missing");
                    return;
                }
                files.SelectedItem = row;
            }
            var setup = Get<EngineInterface.MultiplayerSetupData>("MPsetupData");
            setup.starting_gamespeed = Settings.Speed;
            if (Settings.Peace >= 0) setup.peacetime = Settings.Peace;
            foreach (int lord in Settings.AiLords) Front.SkirmishAIAddClick(lord.ToString());
            (AccessTools.Method(typeof(FRONT_Multiplayer), "UpdateHostInfo") ?? throw new MissingMethodException("UpdateHostInfo")).Invoke(Front, new object[] { false });
            Plugin.Log("LOBBY_PREPARED map=" + Get<FileHeader>("selectedMPHeader")?.fileName + " settings=" + setup);
        }

        private static string Plain(string name) => (name ?? "").ToLowerInvariant().Replace(".map", "").Trim();

        private static void Running()
        {
            int tick = SyncMonitor.Tick;
            if (!Platform_Multiplayer.MPGameActive) { Finish("match ended early at tick " + tick); return; }
            if (tick < Settings.Ticks) PlayerOrders.Update(tick);
            if (tick < Settings.Ticks) return;
            if (!_mainReported)
            {
                _mainReported = true;
                _startsBefore = SyncMonitor.Starts;
                Plugin.Log("RESULT main tick=" + tick + " resyncs=" + SyncMonitor.Starts + " messagesSent=" + LocalSteam.SentMessages +
                    " messagesReceived=" + LocalSteam.ReceivedMessages + " bytesSent=" + LocalSteam.SentBytes + " bytesReceived=" + LocalSteam.ReceivedBytes);
                Plugin.Log("CHORES main " + SyncMonitor.Counts());
            }
            if (!Settings.Desync) { Finish("ok"); return; }
            // Only the guest diverges, a little later so that both sides have reported the main run.
            if (!Settings.Host && SyncMonitor.InjectedTick < 0 && !_injectAsked && tick >= Settings.Ticks + 100) { _injectAsked = true; SyncMonitor.InjectRequested = true; }
            if (tick < Settings.Ticks + Settings.DesyncTicks) return;
            Plugin.Log("RESULT counterCheck tick=" + tick + " resyncs=" + (SyncMonitor.Starts - _startsBefore) + " injectedAt=" + SyncMonitor.InjectedTick + " lastEnd=" + SyncMonitor.LastEndTick);
            Plugin.Log("CHORES total " + SyncMonitor.Counts());
            Finish("ok");
        }
    }
}
