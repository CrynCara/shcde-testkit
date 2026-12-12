using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Testkit.Harness;

namespace Testkit.Harness.Tests
{
    [TestClass]
    public sealed class OpponentSpecTests
    {
        private static readonly string[] BuiltIn = { "SK_RAT", "SK_SNAKE", "SK_PIG" };

        private static List<OpponentSpec> Parse(string text)
        {
            Assert.IsTrue(OpponentSpec.TryParseList(text, BuiltIn, out var list, out var error), error);
            return list;
        }

        private static string Error(string text)
        {
            Assert.IsFalse(OpponentSpec.TryParseList(text, BuiltIn, out var list, out var error));
            Assert.AreEqual(0, list.Count);
            return error;
        }

        [TestMethod]
        public void BuiltInNamesIgnoreCaseSpacesAndPrefix()
        {
            var list = Parse(" rat, Snake ,SK_pig,,");
            CollectionAssert.AreEqual(new[] { "SK_RAT", "SK_SNAKE", "SK_PIG" }, list.Select(o => o.Name).ToArray());
            Assert.IsTrue(list.All(o => !o.IsCustom && !o.NeedsSlotOptions));
        }

        [TestMethod]
        public void KeepsDuplicates()
        {
            Assert.AreEqual(2, Parse("Rat,Rat").Count);
        }

        [TestMethod]
        public void CustomLordWithCastleStartAndTeam()
        {
            var o = Parse("custom:My Lord/3#1#2").Single();
            Assert.IsTrue(o.IsCustom);
            Assert.AreEqual("My Lord", o.Name);
            Assert.AreEqual(3, o.CastleVariant);
            Assert.IsNull(o.CastleName);
            Assert.AreEqual(1, o.StartPosition);
            Assert.AreEqual(2, o.Team);
            Assert.IsTrue(o.NeedsSlotOptions);
            Assert.AreEqual("custom:My Lord/3#1#2", o.ToString());
        }

        [TestMethod]
        public void CustomPrefixIgnoresCase()
        {
            var o = Parse("CUSTOM: Lord").Single();
            Assert.IsTrue(o.IsCustom);
            Assert.AreEqual("Lord", o.Name);
            Assert.IsTrue(o.NeedsSlotOptions);
        }

        [TestMethod]
        public void CustomLordCastleByName()
        {
            var o = Parse("custom:Lord/Lord Keep").Single();
            Assert.AreEqual("Lord Keep", o.CastleName);
            Assert.IsNull(o.CastleVariant);
        }

        [TestMethod]
        public void BuiltInWithCastleAndStartOnly()
        {
            var o = Parse("Rat/2#0").Single();
            Assert.AreEqual("SK_RAT", o.Name);
            Assert.AreEqual(2, o.CastleVariant);
            Assert.AreEqual(0, o.StartPosition);
            Assert.IsNull(o.Team);
            Assert.AreEqual("SK_RAT/2#0", o.ToString());
        }

        [TestMethod]
        public void TeamWithoutStart()
        {
            var o = Parse("Snake##2").Single();
            Assert.IsNull(o.StartPosition);
            Assert.AreEqual(2, o.Team);
        }

        [TestMethod]
        public void UnknownBuiltInIsRejectedWithHint()
        {
            string error = Error("Rat,Wolfie");
            StringAssert.Contains(error, "unknown lord 'Wolfie'");
            StringAssert.Contains(error, "custom:");
            StringAssert.Contains(error, "RAT");
        }

        [TestMethod]
        public void BadValuesAreRejected()
        {
            StringAssert.Contains(Error("Rat/9"), "castle variant");
            StringAssert.Contains(Error("Rat/0"), "castle variant");
            StringAssert.Contains(Error("Rat/Keep"), "castle number");
            StringAssert.Contains(Error("Rat#8"), "start position");
            StringAssert.Contains(Error("Rat#x"), "start position");
            StringAssert.Contains(Error("Rat#0#0"), "team");
            StringAssert.Contains(Error("Rat#0#9"), "team");
            StringAssert.Contains(Error("Rat#0#1#2"), "more than two");
            StringAssert.Contains(Error("custom:"), "no lord name");
            StringAssert.Contains(Error("custom:Lord/"), "empty castle");
        }

        [TestMethod]
        public void AllProblemsAreNamedTogether()
        {
            string error = Error("Foo,Rat/9,Bar");
            StringAssert.Contains(error, "Foo");
            StringAssert.Contains(error, "Bar");
            StringAssert.Contains(error, "castle variant");
        }

        [TestMethod]
        public void EmptyListAndTooManyAreRejected()
        {
            StringAssert.Contains(Error(" , "), "No opponents");
            StringAssert.Contains(Error(null), "No opponents");
            StringAssert.Contains(Error("Rat,Rat,Rat,Rat,Rat,Rat,Rat,Rat"), "At most 7");
            Assert.AreEqual(7, Parse("Rat,Rat,Rat,Rat,Rat,Rat,Rat").Count);
        }
    }
}
