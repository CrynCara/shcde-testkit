using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Testkit.Harness;

namespace Testkit.Harness.Tests
{
    [TestClass]
    public sealed class TestReportTests
    {
        private readonly List<string> _lines = new List<string>();

        private TestReport NewReport(params string[] checks) => new TestReport(_lines.Add, "abc123", checks);

        [TestMethod]
        public void LineFormatMatchesTestResultsPy()
        {
            NewReport("a").Report("a", true, "x=1\r\ny=2");
            // result= before step=: test_results.py reads the step name up to " detail=".
            Assert.AreEqual("INGAME_TEST run=abc123 result=PASS step=a detail=x=1 y=2", _lines[0]);
        }

        [TestMethod]
        public void MissingChecksFailInSummary()
        {
            var report = NewReport("a", "b", "c");
            report.Report("a", true);
            Assert.IsFalse(report.Summarize(true, "Passed"));
            CollectionAssert.AreEqual(new[]
            {
                "INGAME_TEST run=abc123 result=PASS step=a detail=",
                "INGAME_TEST run=abc123 result=FAIL step=b detail=not reached (Passed)",
                "INGAME_TEST run=abc123 result=FAIL step=c detail=not reached (Passed)",
                "INGAME_TEST run=abc123 result=FAIL step=summary detail=passed=1/3 run=Passed",
            }, _lines);
        }

        [TestMethod]
        public void SummaryPassesOnlyWithAllChecksAndPassedRun()
        {
            var report = NewReport("a");
            report.Report("a", true);
            Assert.IsTrue(report.Summarize(true, "Passed"));
            StringAssert.StartsWith(_lines[1], "INGAME_TEST run=abc123 result=PASS step=summary");

            _lines.Clear();
            var failedRun = NewReport("a");
            failedRun.Report("a", true);
            Assert.IsFalse(failedRun.Summarize(false, "Failed"));
        }

        [TestMethod]
        public void FailWinsWhenReportedTwice()
        {
            var report = NewReport("a");
            report.Report("a", false);
            report.Report("a", true);
            Assert.AreEqual(false, report.ResultOf("a"));
            Assert.IsFalse(report.Summarize(true, "Passed"));
        }

        [TestMethod]
        public void UnlistedFailedCheckFailsSummary()
        {
            var report = NewReport("a");
            report.Report("a", true);
            report.Report("extra", false);
            Assert.IsFalse(report.Summarize(true, "Passed"));
            StringAssert.Contains(_lines[_lines.Count - 1], "unlistedFailed=1");
        }

        [TestMethod]
        public void SummarizeRunsOnce()
        {
            var report = NewReport();
            Assert.IsTrue(report.Summarize(true, "Passed"));
            Assert.IsTrue(report.Summarize(false, "later"));
            Assert.AreEqual(1, _lines.Count);
        }

        [TestMethod]
        public void NamesWithSpacesAreRejected()
        {
            Assert.ThrowsExactly<ArgumentException>(() => new TestReport(_lines.Add, "a b", new string[0]));
            Assert.ThrowsExactly<ArgumentException>(() => NewReport("a b"));
            Assert.ThrowsExactly<ArgumentException>(() => NewReport().Report("a b", true));
        }
    }
}
