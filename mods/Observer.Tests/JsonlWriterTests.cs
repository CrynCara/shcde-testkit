using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Testkit.Observer;

namespace Testkit.Observer.Tests
{
    [TestClass]
    public sealed class JsonlWriterTests
    {
        private static readonly DateTime Wall = new DateTime(2026, 11, 29, 10, 0, 30, 123);

        private static List<StartPlayer> StartPlayers() => new List<StartPlayer>
        {
            new StartPlayer { Id = 1, IsLocal = true },
            new StartPlayer { Id = 2, Lord = "SK_RAT", IsAi = true },
            new StartPlayer { Id = 3, Lord = "SK_X1", CustomLord = "Kahin \"2\"", IsAi = true },
        };

        private static SamplePlayer FullPlayer() => new SamplePlayer
        {
            Id = 1, Alive = true, Gold = 1000, Popularity = 50.25, Population = 12,
            Units = new Dictionary<string, int> { { "CHIMP_TYPE_ARCHER", 2 }, { "CHIMP_TYPE_LORD", 1 }, { "CHIMP_TYPE_GONE", 0 } },
            Buildings = new Dictionary<string, int> { { "STRUCT_HOVEL", 4 } },
        };

        [TestMethod]
        public void MissionStart_MatchesFormatExactly()
        {
            string line = JsonlWriter.MissionStart(0.0, Wall, "Test", "skirmish", StartPlayers());
            Assert.AreEqual(
                "{\"schema\":1,\"type\":\"mission_start\",\"t\":0.0,\"wall\":\"2026-11-29T10:00:30.123\",\"map\":\"Test\",\"mode\":\"skirmish\",\"players\":[" +
                "{\"id\":1,\"lord\":null,\"custom_lord\":null,\"is_ai\":false,\"is_local\":true}," +
                "{\"id\":2,\"lord\":\"SK_RAT\",\"custom_lord\":null,\"is_ai\":true,\"is_local\":false}," +
                "{\"id\":3,\"lord\":\"SK_X1\",\"custom_lord\":\"Kahin \\\"2\\\"\",\"is_ai\":true,\"is_local\":false}]}",
                line);
        }

        [TestMethod]
        public void MissionStart_ExtraFieldsAndDefaults()
        {
            string line = JsonlWriter.MissionStart(0.0, Wall, null, null, null, tick: 0, mapTick: -5, ticksPerSecond: 40, modeDetail: "CustomGame");
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            Assert.AreEqual("", root.GetProperty("map").GetString());
            Assert.AreEqual("unknown", root.GetProperty("mode").GetString());
            Assert.AreEqual(0, root.GetProperty("players").GetArrayLength());
            Assert.AreEqual(-5, root.GetProperty("map_tick").GetInt32());
            Assert.AreEqual(40, root.GetProperty("ticks_per_second").GetInt32());
            Assert.AreEqual("CustomGame", root.GetProperty("mode_detail").GetString());
        }

        [TestMethod]
        public void MissionStart_SpectatorIsOptionalBoolean()
        {
            foreach (bool value in new[] { true, false })
            {
                using var doc = JsonDocument.Parse(JsonlWriter.MissionStart(0.0, Wall, "m", "skirmish", StartPlayers(), spectator: value));
                var prop = doc.RootElement.GetProperty("spectator");
                Assert.AreEqual(value ? JsonValueKind.True : JsonValueKind.False, prop.ValueKind);
            }
            using var unknown = JsonDocument.Parse(JsonlWriter.MissionStart(0.0, Wall, "m", "skirmish", StartPlayers(), spectator: null));
            Assert.IsFalse(unknown.RootElement.TryGetProperty("spectator", out _), "unknown spectator state is omitted");
        }

        [TestMethod]
        public void MapNames_LifecycleNameWins()
        {
            Assert.AreEqual("From lifecycle", MapNames.Resolve("From lifecycle", "skirmish", "From game"));
            Assert.AreEqual("From lifecycle", MapNames.Resolve("From lifecycle", "campaign", "From game"));
        }

        [TestMethod]
        public void MapNames_GameNameOnlyForSkirmish()
        {
            Assert.AreEqual("From game", MapNames.Resolve("", "skirmish", "From game"));
            Assert.AreEqual("From game", MapNames.Resolve(null, "skirmish", "From game"));
            Assert.AreEqual("", MapNames.Resolve("", "campaign", "From game"), "possibly stale name must not be used");
            Assert.AreEqual("", MapNames.Resolve(null, "editor", "From game"));
            Assert.AreEqual("", MapNames.Resolve(null, "skirmish", null));
            Assert.AreEqual("", MapNames.Resolve(" ", "skirmish", " "));
        }

        [TestMethod]
        public void Sample_WritesKnownFieldsSortedAndDropsZeroCounts()
        {
            string line = JsonlWriter.Sample(30.0, Wall, new[] { FullPlayer() }, tick: 1200);
            Assert.AreEqual(
                "{\"schema\":1,\"type\":\"sample\",\"t\":30.0,\"wall\":\"2026-11-29T10:00:30.123\",\"tick\":1200,\"players\":[" +
                "{\"id\":1,\"alive\":true,\"gold\":1000,\"popularity\":50.25,\"population\":12," +
                "\"units\":{\"CHIMP_TYPE_ARCHER\":2,\"CHIMP_TYPE_LORD\":1},\"buildings\":{\"STRUCT_HOVEL\":4}}]}",
                line);
        }

        [TestMethod]
        public void Sample_OmitsUnknownFields_EmptyMapMeansKnownNone()
        {
            var p = new SamplePlayer { Id = 2, Units = new Dictionary<string, int>() };
            string line = JsonlWriter.Sample(61.5, Wall, new[] { p });
            Assert.AreEqual(
                "{\"schema\":1,\"type\":\"sample\",\"t\":61.5,\"wall\":\"2026-11-29T10:00:30.123\",\"players\":[{\"id\":2,\"units\":{}}]}",
                line);
        }

        [TestMethod]
        public void NonFiniteNumbers_NeverReachTheOutput()
        {
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                var p = FullPlayer();
                p.Popularity = bad;
                string line = JsonlWriter.Sample(30.0, Wall, new[] { p });
                StringAssert.DoesNotMatch(line, new System.Text.RegularExpressions.Regex("NaN|Infinity"));
                using var doc = JsonDocument.Parse(line);
                Assert.IsFalse(doc.RootElement.GetProperty("players")[0].TryGetProperty("popularity", out _), "non-finite popularity must be omitted");

                Assert.IsNull(JsonlWriter.Sample(bad, Wall, new[] { FullPlayer() }), "a sample without a finite t is dropped");
                Assert.IsNull(JsonlWriter.MissionStart(bad, Wall, "m", "skirmish", StartPlayers()));
                Assert.IsNull(JsonlWriter.MissionEnd(bad, Wall, "win"));
            }
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JsonlWriter.FormatNumber(double.NaN, true));
        }

        [TestMethod]
        public void NumericFields_AreNumbersNeverBooleansOrStrings()
        {
            string line = JsonlWriter.Sample(30.0, Wall, new[] { FullPlayer() });
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            Assert.AreEqual(JsonValueKind.Number, root.GetProperty("t").ValueKind);
            Assert.AreEqual(JsonValueKind.Number, root.GetProperty("schema").ValueKind);
            var p = root.GetProperty("players")[0];
            foreach (var name in new[] { "id", "gold", "popularity", "population" })
                Assert.AreEqual(JsonValueKind.Number, p.GetProperty(name).ValueKind, name);
            foreach (var map in new[] { "units", "buildings" })
                foreach (var kv in p.GetProperty(map).EnumerateObject())
                    Assert.AreEqual(JsonValueKind.Number, kv.Value.ValueKind, map + "." + kv.Name);
            Assert.AreEqual(JsonValueKind.True, p.GetProperty("alive").ValueKind);
        }

        [TestMethod]
        public void Floats_UseInvariantDecimalPoint_UnderGermanCulture()
        {
            var saved = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                var p = FullPlayer();
                p.Popularity = 1234.5;
                string line = JsonlWriter.Sample(1.25, Wall, new[] { p });
                StringAssert.Contains(line, "\"t\":1.25");
                StringAssert.Contains(line, "\"popularity\":1234.5");
                StringAssert.Contains(line, "\"wall\":\"2026-11-29T10:00:30.123\"");
                Assert.IsFalse(line.Contains("1,25") || line.Contains("1234,5") || line.Contains("1.234"), line);
                Assert.AreEqual("30.0", JsonlWriter.FormatNumber(30, true));
                Assert.AreEqual("50", JsonlWriter.FormatNumber(50, false));
                Assert.AreEqual("0.1", JsonlWriter.FormatNumber(0.1, true));
            }
            finally { CultureInfo.CurrentCulture = saved; }
        }

        [TestMethod]
        public void MissionEnd_ReasonWinnersAndExtras()
        {
            Assert.AreEqual(
                "{\"schema\":1,\"type\":\"mission_end\",\"t\":61.5,\"wall\":\"2026-11-29T10:00:30.123\",\"tick\":2460,\"reason\":\"win\",\"winners\":[1,3],\"end_cause\":\"SceneChanged\"}",
                JsonlWriter.MissionEnd(61.5, Wall, "win", new[] { 1, 3 }, tick: 2460, endCause: "SceneChanged"));
            Assert.AreEqual(
                "{\"schema\":1,\"type\":\"mission_end\",\"t\":0.0,\"wall\":\"2026-11-29T10:00:30.123\",\"reason\":\"unknown\",\"observer_stopped\":true}",
                JsonlWriter.MissionEnd(0, Wall, null, new List<int>(), observerStopped: true));
        }

        [TestMethod]
        public void Strings_AreEscapedToValidSingleLineJson()
        {
            string nasty = "a\"b\\c\nd\re\tf\u0001g\u2028hä";
            string line = JsonlWriter.MissionStart(0, Wall, nasty, "skirmish", new List<StartPlayer>());
            Assert.IsFalse(line.Contains('\n') || line.Contains('\r') || line.Contains((char)0x2028), line);
            using var doc = JsonDocument.Parse(line);
            Assert.AreEqual(nasty, doc.RootElement.GetProperty("map").GetString());
        }
    }

    [TestClass]
    public sealed class LogFileTests
    {
        private string _dir;

        [TestInitialize]
        public void Init() => _dir = Path.Combine(Path.GetTempPath(), "testkit-observer-tests-" + Guid.NewGuid().ToString("N"));

        [TestCleanup]
        public void Cleanup() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

        [TestMethod]
        public void CreateNew_NeverReusesAnExistingFile()
        {
            var when = new DateTime(2026, 11, 29, 10, 0, 0);
            using var a = LogFile.CreateNew(_dir, when);
            using var b = LogFile.CreateNew(_dir, when);
            Assert.AreEqual("observer-20261129-100000.jsonl", Path.GetFileName(a.Path));
            Assert.AreEqual("observer-20261129-100000-1.jsonl", Path.GetFileName(b.Path));
        }

        [TestMethod]
        public void WriteLine_Utf8WithoutBom_LfEndings_FlushedPerLine()
        {
            using var f = LogFile.CreateNew(_dir, DateTime.Now);
            f.WriteLine("{\"x\":\"ä\"}");
            f.WriteLine(null); // dropped record: ignored
            f.WriteLine("{}");
            byte[] bytes; // readable while still open: every line is flushed
            using (var r = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var ms = new MemoryStream()) { r.CopyTo(ms); bytes = ms.ToArray(); }
            Assert.AreNotEqual(0xEF, bytes[0], "no BOM");
            Assert.AreEqual("{\"x\":\"ä\"}\n{}\n", Encoding.UTF8.GetString(bytes));
            Assert.ThrowsExactly<ArgumentException>(() => f.WriteLine("{}\n{}"));
        }
    }

    [TestClass]
    public sealed class PythonReaderTests
    {
        // Checked with tools/analysis/observer_lib.py: no skipped lines, no unknown types, one complete mission.
        private const string Check = @"
import sys
sys.path.insert(0, sys.argv[1])
import observer_lib as lib, observer_summary as summary
res = lib.read_jsonl(sys.argv[2])
assert res.skipped == 0, res.skipped
assert not res.unknown_types, res.unknown_types
assert res.schemas == {'1'}, res.schemas
ms = lib.group_missions(res.records)
assert len(ms) == 1 and ms[0].start is not None and ms[0].end is not None
m = ms[0]
assert len(lib.valid_samples(m)) == len(m.samples) == 3
assert lib.start_player_ids(m) == [1, 2]
rows = summary.summarize(m)
assert len(rows) == 6, rows
p1 = [r for r in rows if r['player'] == 1]
assert [r['t'] for r in p1] == [30.0, 60.0, 90.0]
assert p1[0]['gold'] == 1000 and p1[0]['popularity'] == 50.25 and p1[0]['units'] == 3 and p1[0]['buildings'] == 4
p2 = [r for r in rows if r['player'] == 2]
assert p2[0]['gold'] is None and p2[0]['units'] == 0 and p2[0]['buildings'] is None, p2
assert m.end['reason'] == 'win' and m.end['winners'] == [1]
print('OK')
";

        [TestMethod]
        public void GeneratedLog_ReadsCleanlyThroughObserverLib()
        {
            string repo = FindRepoRoot();
            string dir = Path.Combine(Path.GetTempPath(), "testkit-observer-py-" + Guid.NewGuid().ToString("N"));
            try
            {
                string path;
                var wall = new DateTime(2026, 11, 29, 10, 0, 0);
                using (var f = LogFile.CreateNew(dir, wall))
                {
                    path = f.Path;
                    f.WriteLine(JsonlWriter.MissionStart(0.0, wall, "Test map", "skirmish", new List<StartPlayer>
                    {
                        new StartPlayer { Id = 1, IsLocal = true },
                        new StartPlayer { Id = 2, Lord = "SK_RAT", IsAi = true },
                    }, tick: 0, mapTick: 0, ticksPerSecond: 40, modeDetail: "CustomGame"));
                    for (int i = 1; i <= 3; i++)
                    {
                        var p1 = new SamplePlayer
                        {
                            Id = 1, Alive = true, Gold = 1000, Popularity = 50.25, Population = 12,
                            Units = new Dictionary<string, int> { { "CHIMP_TYPE_ARCHER", 2 }, { "CHIMP_TYPE_LORD", 1 } },
                            Buildings = new Dictionary<string, int> { { "STRUCT_HOVEL", 4 } },
                        };
                        var p2 = new SamplePlayer { Id = 2, Alive = i < 3, Popularity = double.NaN, Units = new Dictionary<string, int>() };
                        f.WriteLine(JsonlWriter.Sample(30.0 * i, wall.AddSeconds(30 * i), new[] { p1, p2 }, tick: 1200 * i));
                    }
                    f.WriteLine(JsonlWriter.Sample(double.NaN, wall, new[] { new SamplePlayer { Id = 1 } })); // dropped
                    f.WriteLine(JsonlWriter.MissionEnd(95.0, wall.AddSeconds(95), "win", new[] { 1 }, tick: 3800, endCause: "SceneChanged"));
                }
                var (code, stdout, stderr) = RunPython(Check, Path.Combine(repo, "tools", "analysis"), path);
                Assert.AreEqual(0, code, "stdout: " + stdout + "\nstderr: " + stderr);
                Assert.AreEqual("OK", stdout.Trim(), stderr);
                Assert.AreEqual("", stderr.Trim(), "the reader printed notices");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        private static string FindRepoRoot()
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "tools", "analysis", "observer_lib.py"))) return d.FullName;
            Assert.Inconclusive("Repository root (tools/analysis) not found from " + AppContext.BaseDirectory);
            return null;
        }

        private static (int, string, string) RunPython(string script, string libDir, string file)
        {
            foreach (var (exe, prefix) in new[] { ("py", "-3 "), ("python3", ""), ("python", "") })
            {
                var psi = new ProcessStartInfo(exe)
                {
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                    UseShellExecute = false, CreateNoWindow = true,
                };
                foreach (var a in prefix.Split(' ', StringSplitOptions.RemoveEmptyEntries)) psi.ArgumentList.Add(a);
                psi.ArgumentList.Add("-I");
                psi.ArgumentList.Add("-");
                psi.ArgumentList.Add(libDir);
                psi.ArgumentList.Add(file);
                Process proc;
                try { proc = Process.Start(psi); }
                catch (System.ComponentModel.Win32Exception) { continue; }
                using (proc)
                {
                    proc.StandardInput.Write(script);
                    proc.StandardInput.Close();
                    var outTask = proc.StandardOutput.ReadToEndAsync();
                    var errTask = proc.StandardError.ReadToEndAsync();
                    if (!proc.WaitForExit(60000)) { proc.Kill(); Assert.Fail("python timed out"); }
                    return (proc.ExitCode, outTask.Result, errTask.Result);
                }
            }
            Assert.Inconclusive("No Python 3 launcher (py/python3/python) found.");
            return (0, null, null);
        }
    }
}
