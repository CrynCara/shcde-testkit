using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Testkit.ExampleScenario;

namespace Testkit.ExampleScenario.Tests
{
    [TestClass]
    public sealed class OpponentListTests
    {
        private static readonly string[] Allowed = { "SK_RAT", "SK_SNAKE", "SK_PIG" };

        [TestMethod]
        public void ParsesNamesIgnoringCaseSpacesAndPrefix()
        {
            Assert.IsTrue(OpponentList.TryParse(" rat, Snake ,SK_pig,,", Allowed, out var names, out var error), error);
            CollectionAssert.AreEqual(new List<string> { "SK_RAT", "SK_SNAKE", "SK_PIG" }, names);
        }

        [TestMethod]
        public void KeepsDuplicates()
        {
            Assert.IsTrue(OpponentList.TryParse("Rat,Rat", Allowed, out var names, out _));
            CollectionAssert.AreEqual(new List<string> { "SK_RAT", "SK_RAT" }, names);
        }

        [TestMethod]
        public void UnknownNamesAreListed()
        {
            Assert.IsFalse(OpponentList.TryParse("Rat,Bischof,Wolfie", Allowed, out var names, out var error));
            Assert.AreEqual(0, names.Count);
            StringAssert.Contains(error, "Bischof, Wolfie");
            StringAssert.Contains(error, "Valid:");
        }

        [TestMethod]
        public void EmptyListIsAnError()
        {
            Assert.IsFalse(OpponentList.TryParse(" , ", Allowed, out _, out var error));
            StringAssert.Contains(error, "No opponents");
            Assert.IsFalse(OpponentList.TryParse(null, Allowed, out _, out _));
        }

        [TestMethod]
        public void LonePrefixIsRejected()
        {
            Assert.IsFalse(OpponentList.TryParse("SK_", Allowed, out var names, out var error));
            Assert.AreEqual(0, names.Count);
            StringAssert.Contains(error, "SK_");
        }

        [TestMethod]
        public void MixedValidAndInvalidRejectsEverything()
        {
            Assert.IsFalse(OpponentList.TryParse("Rat,SK_,Snake,Nobody", Allowed, out var names, out var error));
            Assert.AreEqual(0, names.Count);
            StringAssert.Contains(error, "SK_, Nobody");
        }

        [TestMethod]
        public void DuplicatesWithDifferentSpellingKeepOrder()
        {
            Assert.IsTrue(OpponentList.TryParse("Snake,sk_snake,SNAKE", Allowed, out var names, out _));
            CollectionAssert.AreEqual(new List<string> { "SK_SNAKE", "SK_SNAKE", "SK_SNAKE" }, names);
        }
    }
}
