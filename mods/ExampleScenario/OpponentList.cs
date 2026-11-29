// Pure parsing of the "Opponents" config value (no game types, unit-tested in ExampleScenario.Tests).
using System;
using System.Collections.Generic;

namespace Testkit.ExampleScenario
{
    public static class OpponentList
    {
        /// <summary>
        /// Parses a comma-separated lord list such as "Rat, snake, SK_Pig" against the allowed enum names
        /// (for example SK_RAT). Matching ignores case and an optional "SK_" prefix. Duplicates are allowed
        /// (a lord may be added several times). Returns false with a message that names every unknown entry.
        /// </summary>
        public static bool TryParse(string text, IEnumerable<string> allowedNames, out List<string> names, out string error)
        {
            names = new List<string>();
            error = null;
            var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string allowed in allowedNames) byKey[Strip(allowed)] = allowed;

            var unknown = new List<string>();
            foreach (string raw in (text ?? string.Empty).Split(','))
            {
                string entry = raw.Trim();
                if (entry.Length == 0) continue;
                if (byKey.TryGetValue(Strip(entry), out string canonical)) names.Add(canonical);
                else unknown.Add(entry);
            }

            if (unknown.Count > 0)
                error = "Unknown opponent(s): " + string.Join(", ", unknown) + ". Valid: " +
                        string.Join(", ", byKey.Keys) + ".";
            else if (names.Count == 0)
                error = "No opponents configured.";
            if (error != null) names.Clear();
            return error == null;
        }

        private static string Strip(string name) =>
            name.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) ? name.Substring(3) : name;
    }
}
