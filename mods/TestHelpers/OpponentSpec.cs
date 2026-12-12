// Parsing of an opponent list such as "Rat, Snake/3, custom:My Lord/2#0#1". Pure (no game types): compiled
// into mods/TestHelpers.Tests too. SkirmishSlots turns the result into APIShared SkirmishAiSlot objects.
//
// One entry:   [custom:]Name[/Castle][#Start[#Team]]
//   Name     built-in lord (name of the game's AILords enum, case-insensitive, optional SK_ prefix)
//            or, after "custom:", the exact catalog name of an installed custom lord
//   Castle   a number 1..8 (castle variant) or, for custom lords, a castle catalog name or absolute path
//   Start    zero-based start position on the map (the lobby's keep slot); empty keeps the lobby choice
//   Team     one-based team; equal teams are allied
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Testkit.Harness
{
    public sealed class OpponentSpec
    {
        public const string CustomPrefix = "custom:";
        public const int MaxPlayers = 8;

        /// <summary>True for an installed custom lord, false for a built-in lord.</summary>
        public bool IsCustom { get; private set; }
        /// <summary>Canonical built-in enum name (for example SK_RAT) or the custom lord's catalog name.</summary>
        public string Name { get; private set; }
        /// <summary>Castle variant 1..8, or null.</summary>
        public int? CastleVariant { get; private set; }
        /// <summary>Castle catalog name or absolute path (custom lords only), or null.</summary>
        public string CastleName { get; private set; }
        /// <summary>Zero-based start position, or null for the lobby's choice.</summary>
        public int? StartPosition { get; private set; }
        /// <summary>One-based team, or null for the lobby's assignment.</summary>
        public int? Team { get; private set; }

        /// <summary>True if this entry needs more than a plain built-in lord (custom lord, castle or placement).</summary>
        public bool NeedsSlotOptions => IsCustom || CastleVariant.HasValue || CastleName != null || StartPosition.HasValue || Team.HasValue;

        public override string ToString()
        {
            string text = (IsCustom ? CustomPrefix : "") + Name;
            if (CastleVariant.HasValue) text += "/" + CastleVariant.Value.ToString(CultureInfo.InvariantCulture);
            else if (CastleName != null) text += "/" + CastleName;
            if (StartPosition.HasValue || Team.HasValue)
                text += "#" + (StartPosition?.ToString(CultureInfo.InvariantCulture) ?? "") +
                        (Team.HasValue ? "#" + Team.Value.ToString(CultureInfo.InvariantCulture) : "");
            return text;
        }

        /// <summary>
        /// Parses a comma-separated opponent list. Built-in names are matched against <paramref name="builtInNames"/>
        /// (for example the AILords enum names between SK_NULL and SK_X1) ignoring case and an optional SK_ prefix.
        /// Duplicates are allowed. Returns false with one message that names every bad entry.
        /// </summary>
        public static bool TryParseList(string text, IEnumerable<string> builtInNames, out List<OpponentSpec> opponents, out string error)
        {
            opponents = new List<OpponentSpec>();
            var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string allowed in builtInNames ?? Enumerable.Empty<string>()) byKey[StripSk(allowed)] = allowed;

            var problems = new List<string>();
            foreach (string raw in (text ?? string.Empty).Split(','))
            {
                string entry = raw.Trim();
                if (entry.Length == 0) continue;
                if (TryParse(entry, byKey, out OpponentSpec spec, out string problem)) opponents.Add(spec);
                else problems.Add(problem);
            }

            error = null;
            if (problems.Count > 0)
                error = string.Join("; ", problems) + ". Built-in lords: " + string.Join(", ", byKey.Keys) + ".";
            else if (opponents.Count == 0)
                error = "No opponents configured.";
            else if (opponents.Count >= MaxPlayers)
                error = "At most " + (MaxPlayers - 1) + " opponents fit next to a player slot (" + opponents.Count + " given).";
            if (error != null) opponents.Clear();
            return error == null;
        }

        private static bool TryParse(string entry, Dictionary<string, string> builtIn, out OpponentSpec spec, out string problem)
        {
            spec = new OpponentSpec();
            problem = null;
            string[] parts = entry.Split('#');
            if (parts.Length > 3) { problem = "'" + entry + "': more than two '#'"; return false; }

            string head = parts[0].Trim();
            spec.IsCustom = head.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase);
            if (spec.IsCustom) head = head.Substring(CustomPrefix.Length).Trim();

            string castle = null;
            int slash = head.LastIndexOf('/');
            if (slash >= 0)
            {
                castle = head.Substring(slash + 1).Trim();
                head = head.Substring(0, slash).Trim();
                if (castle.Length == 0) { problem = "'" + entry + "': empty castle after '/'"; return false; }
            }
            if (head.Length == 0) { problem = "'" + entry + "': no lord name"; return false; }

            if (spec.IsCustom) spec.Name = head;
            else if (builtIn.TryGetValue(StripSk(head), out string canonical)) spec.Name = canonical;
            else { problem = "unknown lord '" + head + "' (custom lords need the prefix " + CustomPrefix + ")"; return false; }

            if (castle != null)
            {
                if (int.TryParse(castle, NumberStyles.None, CultureInfo.InvariantCulture, out int variant))
                {
                    if (variant < 1 || variant > MaxPlayers) { problem = "'" + entry + "': castle variant must be 1.." + MaxPlayers; return false; }
                    spec.CastleVariant = variant;
                }
                else if (spec.IsCustom) spec.CastleName = castle;
                else { problem = "'" + entry + "': built-in lords take a castle number 1.." + MaxPlayers; return false; }
            }

            if (parts.Length >= 2 && parts[1].Trim().Length > 0)
            {
                if (!int.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int start) || start >= MaxPlayers)
                { problem = "'" + entry + "': start position must be 0.." + (MaxPlayers - 1); return false; }
                spec.StartPosition = start;
            }
            if (parts.Length == 3)
            {
                if (!int.TryParse(parts[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int team) || team < 1 || team > MaxPlayers)
                { problem = "'" + entry + "': team must be 1.." + MaxPlayers; return false; }
                spec.Team = team;
            }
            return true;
        }

        private static string StripSk(string name) =>
            name.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) ? name.Substring(3) : name;
    }
}
