// LocalNetTest: lets two copies of the game on one PC play a real multiplayer match with each other.
// Both copies share one Steam identity, so the Steamworks.NET calls for identity, lobby and messages are answered
// by a local TCP connection instead. Test tool for game copies only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace LocalNetTest
{
    [BepInPlugin(Guid, "Testkit LocalNet", "0.2.0")]
    [BepInDependency("APIShared_Serp", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal const string Guid = "xcara.testkit.localnet";
        internal const string Variable = "SHCDE_LOCALNET";
        private static ManualLogSource _log;

        private void Awake()
        {
            _log = Logger;
            string text = Environment.GetEnvironmentVariable(Variable);
            if (string.IsNullOrWhiteSpace(text)) { Logger.LogInfo("[LocalNet] inactive (" + Variable + " is not set)"); return; }
            string refusal = RefuseReason(Paths.GameRootPath);
            if (refusal != null) { Logger.LogError("[LocalNet] inactive: " + refusal); return; }
            try { Settings.Parse(text); }
            catch (Exception e) { Logger.LogError("[LocalNet] inactive: " + e.Message); return; }

            // All or nothing: with only half of the calls replaced, test data could reach the real Steam lobby service.
            var harmony = new Harmony(Guid);
            try
            {
                SteamPatches.Apply(harmony);
                SyncMonitor.Apply(harmony);
            }
            catch (Exception e)
            {
                harmony.UnpatchSelf();
                Logger.LogError("[LocalNet] inactive, patching failed: " + e);
                return;
            }
            LocalSteam.Start();
            Log("READY " + Settings.Describe());
        }

        // Only a copy made by the testkit (instance.json naming this folder and another source folder) qualifies.
        private static string RefuseReason(string root)
        {
            string file = Path.Combine(root, "instance.json");
            if (!File.Exists(file)) return "this folder is not a game copy (no instance.json)";
            string json = File.ReadAllText(file);
            string name = JsonText(json, "name"), source = JsonText(json, "source");
            string full = Path.GetFullPath(root).TrimEnd('\\', '/');
            if (!string.Equals(name, Path.GetFileName(full), StringComparison.OrdinalIgnoreCase))
                return "instance.json does not describe this folder";
            if (string.IsNullOrEmpty(source) ||
                string.Equals(Path.GetFullPath(source).TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase))
                return "instance.json names no separate source folder";
            return null;
        }

        private static string JsonText(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\/", "/") : null;
        }

        // UTC time in every line, so the pair script can merge both logs.
        private static string Stamp => "[LocalNet] " + DateTime.UtcNow.ToString("HH:mm:ss.fff") + " " + (Settings.Host ? "host " : "guest ");
        internal static void Log(string line) => _log.LogInfo(Stamp + line);

        private static readonly HashSet<string> Reported = new HashSet<string>();
        internal static void Error(string where, Exception e)
        {
            lock (Reported) if (!Reported.Add(where + e.GetType().Name + e.Message)) return;
            _log.LogError(Stamp + "ERROR " + where + ": " + e);
        }
    }

    // SHCDE_LOCALNET = "role=host;port=29171;map=...;ticks=24000;..."
    internal static class Settings
    {
        internal static bool Host;
        internal static int Port = 29171, Ticks = 24000, Speed = 90, LatencyMs, HashEvery = 200, DesyncTicks = 2000, Peace = -1;
        internal static bool Desync = true;
        internal static string Map = "";
        internal static readonly List<int> AiLords = new List<int>();

        internal static void Parse(string text)
        {
            bool role = false;
            foreach (string part in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq < 1) throw new FormatException("bad entry '" + part + "' in " + Plugin.Variable);
                string key = part.Substring(0, eq).Trim().ToLowerInvariant(), value = part.Substring(eq + 1).Trim();
                switch (key)
                {
                    case "role":
                        if (value != "host" && value != "guest") throw new FormatException("role must be host or guest");
                        Host = value == "host"; role = true; break;
                    case "port": Port = Number(key, value, 1024, 65535); break;
                    case "ticks": Ticks = Number(key, value, 1000, 10000000); break;
                    case "speed": Speed = Number(key, value, 10, 90); break;
                    case "latency": LatencyMs = Number(key, value, 0, 2000); break;
                    case "hashevery": HashEvery = Number(key, value, 1, 100000); break;
                    case "desync": Desync = Number(key, value, 0, 1) == 1; break;
                    case "desyncticks": DesyncTicks = Number(key, value, 200, 100000); break;
                    case "peace": Peace = Number(key, value, -1, 60); break;
                    case "map": Map = value; break;
                    case "ai":
                        foreach (string lord in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                            AiLords.Add(Number(key, lord.Trim(), 0, 28));
                        break;
                    default: throw new FormatException("unknown entry '" + key + "' in " + Plugin.Variable);
                }
            }
            if (!role) throw new FormatException("role is missing in " + Plugin.Variable);
        }

        private static int Number(string key, string value, int min, int max) =>
            int.TryParse(value, out int n) && n >= min && n <= max ? n
                : throw new FormatException(key + " must be a number from " + min + " to " + max);

        internal static string Describe() =>
            "port=" + Port + " ticks=" + Ticks + " speed=" + Speed + " latency=" + LatencyMs + " hashEvery=" + HashEvery +
            " desync=" + Desync + " peace=" + Peace + " map=" + (Map == "" ? "(default)" : Map) + " ai=" + string.Join(",", AiLords);
    }
}
