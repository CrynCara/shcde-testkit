using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Testkit.Observer;

namespace Testkit.Observer.Tests
{
    [TestClass]
    public sealed class SampleScheduleTests
    {
        private static List<(int tick, TickAction action)> Run(SampleSchedule s, IEnumerable<int> ticks) =>
            ticks.Select(t => (t, s.OnTick(t))).ToList();

        [TestMethod]
        public void IntervalTicks_FromGameSeconds()
        {
            Assert.AreEqual(1200, SampleSchedule.IntervalTicksFor(30));
            Assert.AreEqual(40, SampleSchedule.IntervalTicksFor(1));
            Assert.AreEqual(1, SampleSchedule.IntervalTicksFor(0));
            Assert.AreEqual(1, SampleSchedule.IntervalTicksFor(double.NaN));
            Assert.AreEqual(30.0, SampleSchedule.Seconds(1200));
            Assert.AreEqual(61.5, SampleSchedule.Seconds(2460));
        }

        [TestMethod]
        public void FirstTickStarts_SamplesAtEachIntervalBoundary()
        {
            var s = new SampleSchedule(10);
            var r = Run(s, Enumerable.Range(500, 31)); // ticks 500..530 -> elapsed 0..30
            Assert.AreEqual(TickAction.Start, r[0].action);
            Assert.AreEqual(500, s.StartTick);
            var samples = r.Where(x => x.action == TickAction.Sample).Select(x => x.tick - 500).ToArray();
            CollectionAssert.AreEqual(new[] { 10, 20, 30 }, samples);
            Assert.AreEqual(30, s.LastElapsed);
        }

        [TestMethod]
        public void BoundaryBeforeIntervalIsNoSample()
        {
            var s = new SampleSchedule(10);
            Assert.AreEqual(TickAction.Start, s.OnTick(0));
            Assert.AreEqual(TickAction.None, s.OnTick(9));
            Assert.AreEqual(TickAction.Sample, s.OnTick(10));
            Assert.AreEqual(TickAction.None, s.OnTick(10)); // duplicate tick
        }

        [TestMethod]
        public void PauseProducesNoTicksAndNoCatchUpBurst()
        {
            var s = new SampleSchedule(10);
            s.OnTick(0);
            s.OnTick(5);
            // pause: no ticks are published; afterwards the counter continues where it stopped
            Assert.AreEqual(TickAction.None, s.OnTick(6));
            // a skipped/coarse jump over several boundaries yields one sample, then the next boundary
            Assert.AreEqual(TickAction.Sample, s.OnTick(37));
            Assert.AreEqual(TickAction.None, s.OnTick(39));
            Assert.AreEqual(TickAction.Sample, s.OnTick(40));
        }

        [TestMethod]
        public void OlderTickDoesNotMoveTheClockBack()
        {
            var s = new SampleSchedule(10);
            s.OnTick(100);
            s.OnTick(120);
            Assert.AreEqual(TickAction.None, s.OnTick(110));
            Assert.AreEqual(20, s.LastElapsed);
        }

        [TestMethod]
        public void SignedWrapAroundIsForward()
        {
            var s = new SampleSchedule(10);
            s.OnTick(int.MaxValue - 4);
            Assert.AreEqual(TickAction.Sample, s.OnTick(int.MinValue + 5)); // 10 ticks later
            Assert.AreEqual(10, s.LastElapsed);
            Assert.IsFalse(SampleSchedule.TryGetElapsed(10, 5, out _));
        }

        [TestMethod]
        public void MissionWithoutTicks_HasNoStart()
        {
            var s = new SampleSchedule(10);
            Assert.IsFalse(s.HasStart);
            Assert.AreEqual(-1, s.LastElapsed);
        }

        [TestMethod]
        public void Outcome_ReasonAndWinners()
        {
            int U = MissionOutcome.Unknown, N = MissionOutcome.None, W = MissionOutcome.Win, L = MissionOutcome.Loss;
            var states = new[] { U, W, L, N, U, U, U, U, W };
            Assert.AreEqual("win", MissionOutcome.Reason(1, states));
            Assert.AreEqual("loss", MissionOutcome.Reason(2, states));
            Assert.AreEqual("unknown", MissionOutcome.Reason(3, states));
            Assert.AreEqual("unknown", MissionOutcome.Reason(4, states));
            Assert.AreEqual("unknown", MissionOutcome.Reason(0, states));
            Assert.AreEqual("unknown", MissionOutcome.Reason(9, states));
            Assert.AreEqual("unknown", MissionOutcome.Reason(1, null));
            CollectionAssert.AreEqual(new[] { 1, 8 }, MissionOutcome.Winners(states));
            Assert.AreEqual("unknown", MissionOutcome.ForSpectator("win", true), "spectator: local slot is an AI");
            Assert.AreEqual("unknown", MissionOutcome.ForSpectator("loss", true));
            Assert.AreEqual("win", MissionOutcome.ForSpectator("win", false));
            Assert.AreEqual("win", MissionOutcome.ForSpectator("win", null));
            Assert.AreEqual(0, MissionOutcome.Winners(new[] { U, N, L }).Count);
        }
    }

    [TestClass]
    public sealed class BoundedQueueTests
    {
        [TestMethod]
        public void DropsOldestDroppable_KeepsOthersInOrder()
        {
            var q = new BoundedQueue<string>(2, x => x.StartsWith("#"));
            Assert.IsFalse(q.Enqueue("start"));
            Assert.IsFalse(q.Enqueue("#1"));
            Assert.IsFalse(q.Enqueue("#2"));
            Assert.IsTrue(q.Enqueue("#3"));   // drops #1
            Assert.IsFalse(q.Enqueue("end"));
            var drained = new List<string>();
            while (q.TryDequeue(out var x)) drained.Add(x);
            CollectionAssert.AreEqual(new[] { "start", "#2", "#3", "end" }, drained);
            Assert.IsFalse(q.Enqueue("#4"));  // count was released by dequeue
        }

        [TestMethod]
        public void DrainAll_FlushesEverythingInOrder_IncludingItemsAddedWhileDraining()
        {
            var q = new BoundedQueue<string>(2, x => x.StartsWith("#"));
            q.Enqueue("#1"); q.Enqueue("end");
            var seen = new List<string>();
            int n = q.DrainAll(x => { seen.Add(x); if (x == "#1") q.Enqueue("late"); });
            Assert.AreEqual(3, n);
            CollectionAssert.AreEqual(new[] { "#1", "end", "late" }, seen);
            Assert.AreEqual(0, q.Count);
            Assert.AreEqual(0, q.DrainAll(x => Assert.Fail("empty")));   // second flush at exit is a no-op
            Assert.IsFalse(q.Enqueue("#2"));                              // droppable count was released
        }
    }
}
