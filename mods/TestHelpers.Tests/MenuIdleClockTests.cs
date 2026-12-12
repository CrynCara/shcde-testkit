using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Testkit.Harness;

namespace Testkit.Harness.Tests
{
    [TestClass]
    public sealed class MenuIdleClockTests
    {
        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);
        private static MenuIdleClock NewClock(double limit = 60, double force = 30) => new MenuIdleClock(S(limit), S(force));

        [TestMethod]
        public void QuitsAfterLimitInMenu()
        {
            var clock = NewClock();
            Assert.AreEqual(MenuIdleAction.Started, clock.Update(S(0), true, false));
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(59.5), true, false));
            Assert.AreEqual(MenuIdleAction.Quit, clock.Update(S(60), true, false));
            Assert.IsTrue(clock.QuitRequested);
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(61), true, false));
        }

        [TestMethod]
        public void NeverQuitsOutsideTheMenu()
        {
            var clock = NewClock();
            for (int t = 0; t < 600; t++) Assert.AreEqual(MenuIdleAction.None, clock.Update(S(t), false, false));
        }

        [TestMethod]
        public void LeavingTheMenuResetsTheTime()
        {
            var clock = NewClock();
            clock.Update(S(0), true, false);
            clock.Update(S(50), false, false);
            Assert.AreEqual(MenuIdleAction.Started, clock.Update(S(55), true, false));
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(110), true, false));
            Assert.AreEqual(MenuIdleAction.Quit, clock.Update(S(115), true, false));
        }

        [TestMethod]
        public void InputResetsTheTime()
        {
            var clock = NewClock();
            clock.Update(S(0), true, false);
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(50), true, true));
            Assert.AreEqual(TimeSpan.Zero, clock.IdleFor(S(50)));
            clock.Update(S(51), true, false);
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(110), true, false));
            Assert.AreEqual(MenuIdleAction.Quit, clock.Update(S(111), true, false));
        }

        [TestMethod]
        public void ForcesOnceAfterForceAfter()
        {
            var clock = NewClock(limit: 10, force: 30);
            clock.Update(S(0), true, false);
            Assert.AreEqual(MenuIdleAction.Quit, clock.Update(S(10), true, false));
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(39), false, true)); // state no longer matters
            Assert.AreEqual(MenuIdleAction.Force, clock.Update(S(40), false, true));
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(100), true, false));
        }

        [TestMethod]
        public void NoForceWhenDisabled()
        {
            var clock = NewClock(limit: 10, force: 0);
            clock.Update(S(0), true, false);
            clock.Update(S(10), true, false);
            Assert.AreEqual(MenuIdleAction.None, clock.Update(S(10000), true, false));
        }

        [TestMethod]
        public void LimitMustBePositive()
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new MenuIdleClock(TimeSpan.Zero, S(1)));
        }
    }
}
