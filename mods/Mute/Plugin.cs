// Mute: silences the game inside the process, for test runs (several game instances at once are loud).
//
// Only when config Enabled = true (default false). Awake reads the configuration and creates its own hidden
// DontDestroyOnLoad GameObject; from its first Update on, AudioMute.Tick runs every frame (Update and LateUpdate,
// in case the game writes a volume later in the same frame). That is before the main menu, so the intro video
// is silent too. Nothing is saved: the next start without this plugin has sound again.
using BepInEx;
using BepInEx.Logging;
using Testkit.Harness;
using UnityEngine;

namespace Testkit.Mute
{
    [BepInPlugin(Guid, "Testkit Mute", Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "xcara.testkit.mute";
        public const string Version = "0.1.0";
        private const string Prefix = "TESTKIT mute: ";
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            var enabled = Config.Bind("Mute", "Enabled", false,
                "Silence the game in this process (audio listener, audio sources, video sound). Changes no setting " +
                "and saves nothing. Keep false for normal play.");
            if (!enabled.Value)
            {
                Log.LogInfo(Prefix + "disabled (set [Mute] Enabled = true to silence the game).");
                return;
            }
            AudioMute.Log = text => Log.LogInfo(Prefix + text);
            var holder = new GameObject("Testkit.Mute") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(holder);
            holder.AddComponent<Muter>();
            Log.LogInfo(Prefix + "enabled; muting starts with the first Unity frame.");
        }
    }

    internal sealed class Muter : MonoBehaviour
    {
        private void Update() => AudioMute.Tick();
        private void LateUpdate() => AudioMute.MuteListener();
    }
}
