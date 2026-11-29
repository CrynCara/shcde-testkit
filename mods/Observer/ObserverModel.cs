// Plain data handed from the game-side sampler to the pure JSONL writer.
// No Unity, BepInEx or game references: this file is also compiled into mods/Observer.Tests.
using System.Collections.Generic;

namespace Testkit.Observer
{
    /// <summary>One player entry of a <c>mission_start</c> record.</summary>
    public sealed class StartPlayer
    {
        public int Id;
        /// <summary>AI lord enum name, or null when not an AI or unknown.</summary>
        public string Lord;
        /// <summary>Custom (mod) lord name occupying the slot, or null.</summary>
        public string CustomLord;
        public bool IsAi;
        public bool IsLocal;
    }

    /// <summary>One player entry of a <c>sample</c> record. Null means unknown and the field is omitted.</summary>
    public sealed class SamplePlayer
    {
        public int Id;
        public bool? Alive;
        public long? Gold;
        public double? Popularity;
        public long? Population;
        /// <summary>Type name to count. Null = unknown (omitted); empty = known, none.</summary>
        public IDictionary<string, int> Units;
        /// <summary>Type name to count. Null = unknown (omitted); empty = known, none.</summary>
        public IDictionary<string, int> Buildings;
    }

    /// <summary>Chooses the map name written to <c>mission_start</c>. Never guesses.</summary>
    public static class MapNames
    {
        /// <summary>
        /// The lifecycle name wins when present. A skirmish started from the lobby carries none, so for
        /// mode "skirmish" only, the game's own current map name (the lobby row text the game stored
        /// when it loaded the map) is used. Other modes can hold a stale value from an earlier game and
        /// stay empty rather than risk a wrong name.
        /// </summary>
        public static string Resolve(string lifecycleName, string mode, string gameCurrentMapName)
        {
            if (!string.IsNullOrWhiteSpace(lifecycleName)) return lifecycleName;
            if (mode == "skirmish" && !string.IsNullOrWhiteSpace(gameCurrentMapName)) return gameCurrentMapName;
            return string.Empty;
        }
    }
}
