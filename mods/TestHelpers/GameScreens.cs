// Which game screen is shown. Read on the Unity thread. Linked into mods/MenuWatchdog as well.
using System;
using CrusaderDE;

namespace Testkit.Harness
{
    public static class GameScreens
    {
        /// <summary>True when the main menu is on screen (front-end scene, menu visible, no intro video).</summary>
        public static bool MainMenuShown()
        {
            try
            {
                if (!MainViewModel.viewModelLoaded || FatControler.currentScene != global::Enums.SceneIDS.FrontEnd) return false;
                var view = MainViewModel.Instance;
                return view != null && view.Show_Frontend_MainMenu && !view.Show_IntroSequence;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// True when the game shows any front-end screen (main menu, skirmish lobby, options, load dialog ...) and
        /// no mission, except while the intro video plays.
        /// </summary>
        public static bool FrontEndShown()
        {
            try
            {
                if (!MainViewModel.viewModelLoaded || FatControler.currentScene != global::Enums.SceneIDS.FrontEnd) return false;
                var view = MainViewModel.Instance;
                return view != null && !view.Show_IntroSequence;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// True when a mission scene is loaded (skirmish, campaign mission, tutorial), whether it runs, is paused or
        /// still shows its briefing. Intro, story videos, options and the map editor do not count.
        /// </summary>
        public static bool MissionScene()
        {
            try
            {
                if (!MainViewModel.viewModelLoaded) return false;
                var scene = FatControler.currentScene;
                return scene == global::Enums.SceneIDS.ActualMainGame || scene == global::Enums.SceneIDS.MainGame ||
                       scene == global::Enums.SceneIDS.Tutorial;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Name of the current game scene, for log lines.</summary>
        public static string SceneName()
        {
            try { return FatControler.currentScene.ToString(); }
            catch (Exception) { return "unknown"; }
        }

        /// <summary>Closes the briefing screen if it is shown (same as its resume button). True when it was closed.</summary>
        public static bool TryCloseBriefing()
        {
            try
            {
                if (!BriefingShown()) return false;
                MainViewModel.Instance.ButtonBriefingResume(null);
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>True while the briefing screen after a mission start is shown.</summary>
        public static bool BriefingShown()
        {
            try { return MainViewModel.Instance != null && MainViewModel.Instance.Show_HUD_Briefing; }
            catch (Exception) { return false; }
        }
    }
}
