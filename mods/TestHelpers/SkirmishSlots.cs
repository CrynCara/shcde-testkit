// Turns parsed OpponentSpec entries into APIShared SkirmishAiSlot objects for
// AutomationRun.StartSkirmish(SkirmishStartOptions).
//
// SkirmishStartOptions/SkirmishAiSlot exist in APIShared 0.85.0 and later. This class is the only place in the
// harness that touches them, so the rest of the harness also works with an older APIShared as long as this
// class is not used. Check ApiFeatures.HasSkirmishStartOptions first.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using APIShared.Automation;
using AILords = SHCDESE.Interop.AILords; // the native enum Automation expects (Rat is 1)

namespace Testkit.Harness
{
    public static class SkirmishSlots
    {
        /// <summary>Names of the built-in lords StartSkirmish accepts (enum members between SK_NULL and SK_X1).</summary>
        public static IEnumerable<string> BuiltInLordNames() => BuiltInLords().Select(l => l.ToString());

        public static IEnumerable<AILords> BuiltInLords() =>
            Enum.GetValues(typeof(AILords)).Cast<AILords>().Where(l => l > AILords.SK_NULL && l < AILords.SK_X1);

        /// <summary>The built-in lord of a parsed entry; throws for a custom lord.</summary>
        public static AILords ToLord(OpponentSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (spec.IsCustom) throw new ArgumentException("'" + spec + "' is a custom lord.", nameof(spec));
            return (AILords)Enum.Parse(typeof(AILords), spec.Name);
        }

        /// <summary>
        /// Builds the lobby slots. A custom lord's castle number n becomes the castle file
        /// "&lt;CustomLords&gt;/&lt;Name&gt;/&lt;Name&gt; n.aivjson" when that file exists, else the catalog name "&lt;Name&gt; n".
        /// A built-in lord's castle number selects the shipped variant n.
        /// </summary>
        public static List<SkirmishAiSlot> Create(IEnumerable<OpponentSpec> opponents)
        {
            var slots = new List<SkirmishAiSlot>();
            foreach (OpponentSpec spec in opponents ?? throw new ArgumentNullException(nameof(opponents)))
            {
                SkirmishAiSlot slot = spec.IsCustom ? new SkirmishAiSlot(spec.Name) : new SkirmishAiSlot(ToLord(spec));
                if (spec.CastleName != null)
                    slot.Aivs = new[] { new SkirmishAiv(spec.CastleName) };
                else if (spec.CastleVariant.HasValue)
                    slot.Aivs = new[] { spec.IsCustom ? new SkirmishAiv(CustomCastle(spec.Name, spec.CastleVariant.Value)) : new SkirmishAiv(spec.CastleVariant.Value) };
                if (spec.StartPosition.HasValue || spec.Team.HasValue)
                    slot.Placement = new SkirmishSlotPlacement(spec.StartPosition, spec.Team);
                slots.Add(slot);
            }
            return slots;
        }

        private static string CustomCastle(string lord, int variant)
        {
            string catalogName = lord + " " + variant;
            try
            {
                string file = Path.Combine(UnityEngine.Application.persistentDataPath, "CustomLords", lord, catalogName + ".aivjson");
                return File.Exists(file) ? file : catalogName;
            }
            catch (Exception) { return catalogName; }
        }
    }
}
