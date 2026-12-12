// Result protocol for in-game checks. Pure (no game types): compiled into mods/TestHelpers.Tests too.
//
// Every check writes one line in the format tools/analysis/test_results.py reads:
//   INGAME_TEST run=<id> result=PASS|FAIL step=<check> detail=<one line>
// result= comes before step= because test_results.py reads the step name up to " detail=".
// Use the run id of the APIShared Automation run (Guid "N" format): then a failed check fails the whole run in
// test_results.py, even when the Automation run itself ends with PASS.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Testkit.Harness
{
    public sealed class TestReport
    {
        private readonly Action<string> _write;
        private readonly List<string> _order;
        private readonly Dictionary<string, bool> _results = new Dictionary<string, bool>(StringComparer.Ordinal);
        private bool _summarized;

        /// <param name="write">Receives each finished line, for example <c>logger.LogInfo</c>.</param>
        /// <param name="runId">Run id written as <c>run=</c>; must not contain whitespace.</param>
        /// <param name="expectedChecks">All checks in the order they should run. A check that never reports
        /// counts as FAIL in the summary.</param>
        public TestReport(Action<string> write, string runId, IEnumerable<string> expectedChecks)
        {
            _write = write ?? throw new ArgumentNullException(nameof(write));
            if (string.IsNullOrWhiteSpace(runId) || runId.Any(char.IsWhiteSpace))
                throw new ArgumentException("A run id without whitespace is required.", nameof(runId));
            RunId = runId;
            _order = (expectedChecks ?? Enumerable.Empty<string>()).ToList();
            if (_order.Any(s => string.IsNullOrWhiteSpace(s) || s.Any(char.IsWhiteSpace)))
                throw new ArgumentException("Check names must be non-empty and without whitespace.", nameof(expectedChecks));
        }

        public string RunId { get; }
        public IReadOnlyList<string> ExpectedChecks => _order;
        public bool IsSummarized => _summarized;

        /// <summary>Result of a check so far: true, false, or null if it has not reported.</summary>
        public bool? ResultOf(string check) => _results.TryGetValue(check, out bool ok) ? ok : (bool?)null;

        /// <summary>Logs one check result. A check reported twice keeps the worse result (FAIL wins).</summary>
        public void Report(string check, bool ok, string detail = null)
        {
            if (string.IsNullOrWhiteSpace(check) || check.Any(char.IsWhiteSpace))
                throw new ArgumentException("Check names must be non-empty and without whitespace.", nameof(check));
            _results[check] = ok && (!_results.TryGetValue(check, out bool before) || before);
            _write(Line(check, ok, detail));
        }

        /// <summary>
        /// Logs every expected check that never reported as FAIL ("not reached") and then one line with
        /// step=summary. The summary passes only if all expected checks passed and <paramref name="runPassed"/>
        /// is true. Runs once; later calls return the first result.
        /// </summary>
        /// <param name="runPassed">Whether the surrounding Automation run passed.</param>
        /// <param name="runText">Short description of how the run ended, for example "Failed in step x: reason".</param>
        public bool Summarize(bool runPassed, string runText)
        {
            if (_summarized) return LastSummary;
            _summarized = true;
            foreach (string check in _order)
                if (!_results.ContainsKey(check)) Report(check, false, "not reached (" + runText + ")");
            int passed = _order.Count(c => _results[c]);
            int failedExtra = _results.Count(r => !r.Value && !_order.Contains(r.Key));
            LastSummary = runPassed && passed == _order.Count && failedExtra == 0;
            _write(Line("summary", LastSummary, "passed=" + passed + "/" + _order.Count +
                (failedExtra > 0 ? " unlistedFailed=" + failedExtra : "") + " run=" + runText));
            return LastSummary;
        }

        public bool LastSummary { get; private set; }

        private string Line(string check, bool ok, string detail) =>
            "INGAME_TEST run=" + RunId + " result=" + (ok ? "PASS" : "FAIL") + " step=" + check + " detail=" + OneLine(detail);

        /// <summary>Replaces line breaks so a detail never splits the log line.</summary>
        public static string OneLine(string text) => (text ?? string.Empty).Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
    }
}
