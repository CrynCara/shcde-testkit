// Serializes Observer records as single JSON lines (docs/OBSERVER_FORMAT.md, schema 1).
// Pure: no Unity, BepInEx or game references; also compiled into mods/Observer.Tests.
//
// Rules implemented here:
// - invariant culture for every number, '.' as decimal separator, never quoted;
// - only finite numbers: a non-finite optional field is omitted, a non-finite 't' drops the record (null);
// - unknown (null) optional fields are omitted, never written as 0 or null;
// - booleans only where the format defines a bool;
// - unit/building maps contain only counts > 0, sorted by name (ordinal) for stable output.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Testkit.Observer
{
    public static class JsonlWriter
    {
        public const int Schema = 1;

        /// <summary>Builds a <c>mission_start</c> line, or null if <paramref name="t"/> is not finite.</summary>
        /// <param name="tick">Optional extra field: elapsed map ticks since observation start.</param>
        /// <param name="mapTick">Optional extra field: raw native map tick at observation start.</param>
        /// <param name="ticksPerSecond">Optional extra field: conversion factor used for 't'.</param>
        /// <param name="modeDetail">Optional extra field: detailed mode name (e.g. APIShared GameModeKind).</param>
        /// <param name="spectator">Optional extra field: true/false when known, omitted when null.</param>
        public static string MissionStart(double t, DateTime wall, string map, string mode,
            IList<StartPlayer> players, long? tick = null, long? mapTick = null, double? ticksPerSecond = null,
            string modeDetail = null, bool? spectator = null)
        {
            if (!IsFinite(t)) return null;
            var sb = Begin("mission_start", t, wall);
            AppendExtraLong(sb, "tick", tick);
            AppendExtraLong(sb, "map_tick", mapTick);
            AppendOptionalNumber(sb, "ticks_per_second", ticksPerSecond);
            sb.Append(",\"map\":"); AppendString(sb, map ?? string.Empty);
            sb.Append(",\"mode\":"); AppendString(sb, string.IsNullOrEmpty(mode) ? "unknown" : mode);
            if (modeDetail != null) { sb.Append(",\"mode_detail\":"); AppendString(sb, modeDetail); }
            if (spectator.HasValue) sb.Append(",\"spectator\":").Append(spectator.Value ? "true" : "false");
            sb.Append(",\"players\":[");
            bool first = true;
            if (players != null)
            {
                foreach (var p in players)
                {
                    if (p == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"id\":").Append(p.Id.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"lord\":"); AppendStringOrNull(sb, p.Lord);
                    sb.Append(",\"custom_lord\":"); AppendStringOrNull(sb, p.CustomLord);
                    sb.Append(",\"is_ai\":").Append(p.IsAi ? "true" : "false");
                    sb.Append(",\"is_local\":").Append(p.IsLocal ? "true" : "false");
                    sb.Append('}');
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>Builds a <c>sample</c> line, or null if <paramref name="t"/> is not finite.</summary>
        public static string Sample(double t, DateTime wall, IList<SamplePlayer> players, long? tick = null)
        {
            if (!IsFinite(t)) return null;
            var sb = Begin("sample", t, wall);
            AppendExtraLong(sb, "tick", tick);
            sb.Append(",\"players\":[");
            bool first = true;
            if (players != null)
            {
                foreach (var p in players)
                {
                    if (p == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"id\":").Append(p.Id.ToString(CultureInfo.InvariantCulture));
                    if (p.Alive.HasValue) sb.Append(",\"alive\":").Append(p.Alive.Value ? "true" : "false");
                    AppendExtraLong(sb, "gold", p.Gold);
                    AppendOptionalNumber(sb, "popularity", p.Popularity);
                    AppendExtraLong(sb, "population", p.Population);
                    AppendCounts(sb, "units", p.Units);
                    AppendCounts(sb, "buildings", p.Buildings);
                    sb.Append('}');
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>Builds a <c>mission_end</c> line, or null if <paramref name="t"/> is not finite.</summary>
        /// <param name="winners">Optional; omitted when null or empty.</param>
        /// <param name="endCause">Optional extra field: lifecycle end cause (e.g. APIShared MissionEndReason).</param>
        /// <param name="observerStopped">Optional extra field: true when observation stopped early after an error.</param>
        public static string MissionEnd(double t, DateTime wall, string reason, IList<int> winners = null,
            long? tick = null, string endCause = null, bool observerStopped = false)
        {
            if (!IsFinite(t)) return null;
            var sb = Begin("mission_end", t, wall);
            AppendExtraLong(sb, "tick", tick);
            sb.Append(",\"reason\":"); AppendString(sb, string.IsNullOrEmpty(reason) ? "unknown" : reason);
            if (winners != null && winners.Count > 0)
            {
                sb.Append(",\"winners\":[");
                for (int i = 0; i < winners.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(winners[i].ToString(CultureInfo.InvariantCulture));
                }
                sb.Append(']');
            }
            if (endCause != null) { sb.Append(",\"end_cause\":"); AppendString(sb, endCause); }
            if (observerStopped) sb.Append(",\"observer_stopped\":true");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>Local wall-clock time, ISO-8601 without zone, milliseconds, invariant culture.</summary>
        public static string FormatWall(DateTime wall) =>
            wall.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);

        /// <summary>Formats a finite double invariantly; 't' style keeps a decimal point (e.g. 30.0).</summary>
        public static string FormatNumber(double value, bool keepDecimalPoint)
        {
            if (!IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "Only finite numbers are valid JSON.");
            string s = value.ToString("R", CultureInfo.InvariantCulture);
            if (keepDecimalPoint && s.IndexOf('.') < 0 && s.IndexOf('E') < 0 && s.IndexOf('e') < 0) s += ".0";
            return s;
        }

        public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static StringBuilder Begin(string type, double t, DateTime wall)
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"schema\":").Append(Schema.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"type\":\"").Append(type).Append('"');
            sb.Append(",\"t\":").Append(FormatNumber(t, true));
            sb.Append(",\"wall\":\"").Append(FormatWall(wall)).Append('"');
            return sb;
        }

        private static void AppendExtraLong(StringBuilder sb, string name, long? value)
        {
            if (!value.HasValue) return;
            sb.Append(",\"").Append(name).Append("\":").Append(value.Value.ToString(CultureInfo.InvariantCulture));
        }

        private static void AppendOptionalNumber(StringBuilder sb, string name, double? value)
        {
            if (!value.HasValue || !IsFinite(value.Value)) return;
            sb.Append(",\"").Append(name).Append("\":").Append(FormatNumber(value.Value, false));
        }

        private static void AppendCounts(StringBuilder sb, string name, IDictionary<string, int> counts)
        {
            if (counts == null) return;
            sb.Append(",\"").Append(name).Append("\":{");
            bool first = true;
            foreach (var kv in counts.Where(kv => kv.Key != null && kv.Value > 0).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (!first) sb.Append(',');
                first = false;
                AppendString(sb, kv.Key);
                sb.Append(':').Append(kv.Value.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append('}');
        }

        private static void AppendStringOrNull(StringBuilder sb, string value)
        {
            if (value == null) sb.Append("null");
            else AppendString(sb, value);
        }

        /// <summary>JSON string with escaping of quotes, backslash and all control characters.</summary>
        public static void AppendString(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
