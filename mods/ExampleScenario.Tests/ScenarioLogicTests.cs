using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Testkit.ExampleScenario.Tests
{
    [TestClass]
    public sealed class ScenarioLogicTests
    {
        private enum FakeLord { A = 1, B = 2 }

        private sealed class OldRun
        {
            public IEnumerable<int> StartSkirmish(string map, IEnumerable<FakeLord> opponents, int? peace = null) => null;
            public IEnumerable<int> StartSkirmish(string map, IEnumerable<FakeLord> opponents, int? peace, Action beforeLaunch) => null;
        }

        private sealed class NewRun
        {
            public IEnumerable<int> StartSkirmish(string map, IEnumerable<FakeLord> opponents, int? peace = null) => null;
            public IEnumerable<int> StartSkirmish(string map, IEnumerable<FakeLord> opponents, int? peace, Action beforeLaunch) => null;
            public IEnumerable<int> StartSkirmish(string map, IEnumerable<FakeLord> opponents, int? peace, Action beforeLaunch, bool spectator) => null;
        }

        private sealed class WrongReturn
        {
            public string StartSkirmish(string map, IEnumerable<FakeLord> opponents, int? peace, Action beforeLaunch, bool spectator) => null;
        }

        private sealed class WrongLordType
        {
            public IEnumerable<int> StartSkirmish(string map, IEnumerable<int> opponents, int? peace, Action beforeLaunch, bool spectator) => null;
        }

        [TestMethod]
        public void SpectatorOverload_AbsentInOlderBuild()
        {
            Assert.IsNull(SpectatorOverload.Find(typeof(OldRun), typeof(FakeLord), typeof(int)));
            Assert.IsNull(SpectatorOverload.Find(null, typeof(FakeLord), typeof(int)));
            Assert.IsNull(SpectatorOverload.Find(typeof(OldRun), null, typeof(int)));
        }

        [TestMethod]
        public void SpectatorOverload_FoundWithExactSignature()
        {
            var m = SpectatorOverload.Find(typeof(NewRun), typeof(FakeLord), typeof(int));
            Assert.IsNotNull(m);
            Assert.AreEqual(5, m.GetParameters().Length);
            Assert.AreEqual(typeof(bool), m.GetParameters()[4].ParameterType);
        }

        [TestMethod]
        public void SpectatorOverload_RejectsOtherLordType()
        {
            Assert.IsNull(SpectatorOverload.Find(typeof(WrongLordType), typeof(FakeLord), typeof(int)));
        }

        [TestMethod]
        public void SpectatorOverload_RejectsOtherReturnType()
        {
            Assert.IsNull(SpectatorOverload.Find(typeof(WrongReturn), typeof(FakeLord), typeof(int)));
            Assert.IsNull(SpectatorOverload.Find(typeof(NewRun), typeof(FakeLord), typeof(string)), "IEnumerable<int> is not IEnumerable<string>");
        }

        [TestMethod]
        public void SpectatorOverload_CanBeInvokedByReflection()
        {
            var m = SpectatorOverload.Find(typeof(NewRun), typeof(FakeLord), typeof(int));
            object result = m.Invoke(new NewRun(), new object[] { "map", new List<FakeLord> { FakeLord.A }, null, null, true });
            Assert.IsNull(result); // the fake returns null; the call itself must bind
        }

        [TestMethod]
        public void BriefingGate_Decisions()
        {
            Assert.AreEqual(BriefingDecision.Wait, BriefingGate.Decide(false, 0, 10));
            Assert.AreEqual(BriefingDecision.Wait, BriefingGate.Decide(false, 9.99, 10));
            Assert.AreEqual(BriefingDecision.Skip, BriefingGate.Decide(false, 10, 10));
            Assert.AreEqual(BriefingDecision.Skip, BriefingGate.Decide(false, 25, 10));
            Assert.AreEqual(BriefingDecision.Close, BriefingGate.Decide(true, 0, 10));
            Assert.AreEqual(BriefingDecision.Close, BriefingGate.Decide(true, 99, 10), "a briefing that shows up late is still closed");
        }

        [TestMethod]
        public void MapLabel_UsesLifecycleName_ThenGameName_ThenOmitsParentheses()
        {
            Assert.AreEqual(" (A.map)", MapLabel.Suffix("A.map", "B"));
            Assert.AreEqual(" (B)", MapLabel.Suffix("", "B"));
            Assert.AreEqual(" (B)", MapLabel.Suffix(null, "B"));
            Assert.AreEqual("", MapLabel.Suffix(" ", null));
        }
    }
}
