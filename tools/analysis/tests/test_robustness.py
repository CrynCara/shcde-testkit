import contextlib
import io
import os
import unittest

from _helpers import tmpdir, write_lines, start, sample, end
import compare_runs
import observer_lib
import observer_summary
import test_results


def load(path):
    return observer_lib.group_missions(observer_lib.read_jsonl(path).records)[0]


def quiet_main(fn, argv):
    err = io.StringIO()
    with contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
        code = fn(argv)
    return code, err.getvalue()


class MissingFileExit2(unittest.TestCase):
    def test_all_clis_exit_2(self):
        missing = os.path.join("no", "such", "file")
        for fn, argv in ((observer_summary.main, [missing]),
                         (compare_runs.main, [missing, missing]),
                         (test_results.main, [missing])):
            code, err = quiet_main(fn, argv)
            self.assertEqual(code, 2)
            self.assertEqual(len(err.strip().splitlines()), 1)
            self.assertTrue(err.startswith("error:"))


class NumericRobustness(unittest.TestCase):
    def test_bool_and_nonfinite_are_unknown(self):
        p = {"gold": True, "popularity": float("nan"), "population": float("inf"), "x": 5}
        self.assertIsNone(observer_lib.metric(p, "gold"))
        self.assertIsNone(observer_lib.metric(p, "popularity"))
        self.assertIsNone(observer_lib.metric(p, "population"))
        self.assertEqual(observer_lib.fmt(True), "?")
        self.assertEqual(observer_lib.fmt(float("nan")), "?")
        self.assertEqual(compare_runs._delta(True, 3), "?")
        self.assertEqual(compare_runs._delta(float("inf"), 3), "?")

    def test_total_unknown_when_any_value_invalid(self):
        self.assertIsNone(observer_lib.total({"units": {"A": 1, "B": "x"}}, "units"))
        self.assertIsNone(observer_lib.total({"units": {"A": True}}, "units"))
        self.assertIsNone(observer_lib.total({}, "units"))
        self.assertEqual(observer_lib.total({"units": {}}, "units"), 0)

    def test_bool_ids_rejected_and_duplicates_noted(self):
        err = io.StringIO()
        s = {"t": 1, "players": [{"id": True}, {"id": 2, "gold": 1}, {"id": 2, "gold": 9}]}
        out = observer_lib.sample_players(s, stderr=err)
        self.assertEqual(list(out), [2])
        self.assertEqual(out[2]["gold"], 1)
        self.assertIn("duplicate", err.getvalue())

    def test_samples_with_bad_t_skipped_once(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            bad = [sample(None, 1), sample("x", 2), sample(True, 3), sample(float("nan"), 4)]
            write_lines(p, [start(), sample(30, 100)] + bad)
            with open(p, "a", encoding="utf-8") as f:
                f.write('{"schema":1,"type":"sample","t":Infinity,"players":[]}\n')
            m = load(p)
            err = io.StringIO()
            self.assertEqual(len(observer_lib.valid_samples(m, stderr=err)), 1)
            self.assertEqual(err.getvalue().count("notice"), 1)
            with contextlib.redirect_stderr(io.StringIO()):
                rows = observer_summary.summarize(m)
            self.assertEqual([r["t"] for r in rows], [30])

    def test_unknown_type_and_schema_notices(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            extra = {"schema": 2, "type": "future_event", "t": 1}
            write_lines(p, [start(), extra, extra, dict(sample(30, 1), schema=2)])
            err = io.StringIO()
            res = observer_lib.read_jsonl(p, stderr=err)
            self.assertEqual(len(res.records), 2)
            self.assertEqual(err.getvalue().count("unknown type"), 1)
            self.assertEqual(err.getvalue().count("schema 2"), 1)

    def test_bom_tolerated(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            with open(p, "w", encoding="utf-8-sig") as f:
                f.write('{"schema":1,"type":"mission_start","players":[]}\n')
            res = observer_lib.read_jsonl(p, stderr=io.StringIO())
            self.assertEqual(len(res.records), 1)
            self.assertEqual(res.skipped, 0)


class CompareUnknownAndUnsampled(unittest.TestCase):
    def test_unknown_gold_gives_question_marks(self):
        with tmpdir() as d:
            a = os.path.join(d, "a.jsonl")
            b = os.path.join(d, "b.jsonl")
            sb = sample(30, 100)
            del sb["players"][0]["gold"]
            write_lines(a, [start(), sample(30, 100)])
            write_lines(b, [start(), sb])
            md = compare_runs.compare(load(a), load(b))
            self.assertIn("| gold | 100 | ? | ? |", md)
            self.assertIn("| 30 | 30 | 100 | ? | ? |", md)

    def test_declared_but_never_sampled_player(self):
        with tmpdir() as d:
            a = os.path.join(d, "a.jsonl")
            write_lines(a, [start(players=(1, 2, 3)), sample(30, 100, 50)])
            md = compare_runs.compare(load(a), load(a))
            self.assertIn("Player 3 not sampled in A or B", md)


class TestResultsFailClosed(unittest.TestCase):
    def test_result_without_run_is_failure(self):
        with tmpdir() as d:
            log = os.path.join(d, "x.log")
            with open(log, "w", encoding="utf-8") as f:
                f.write("INGAME_TEST run=1 result=PASS\nINGAME_TEST result=PASS step=x\n"
                        "INGAME_TEST result=FAIL\n")
            parsed = test_results.parse_log(open(log, encoding="utf-8"))
            self.assertEqual(len(parsed.results), 3)
            self.assertEqual(test_results.main([log]), 1)

    def test_failed_stays_failed(self):
        parsed = test_results.parse_log(["INGAME_TEST run=1 result=FAIL detail=a",
                                         "INGAME_TEST run=1 result=PASS"])
        self.assertEqual(parsed.results[0]["result"], "FAIL")
        parsed = test_results.parse_log(["INGAME_TEST run=1 result=PASS",
                                         "INGAME_TEST run=1 result=FAIL"])
        self.assertEqual(parsed.results[0]["result"], "FAIL")

    def test_require_runs(self):
        with tmpdir() as d:
            log = os.path.join(d, "x.log")
            with open(log, "w", encoding="utf-8") as f:
                f.write("nothing\n")
            code, err = quiet_main(test_results.main, [log])
            self.assertEqual(code, 0)
            self.assertIn("warning: no INGAME_TEST runs", err)
            code, _ = quiet_main(test_results.main, [log, "--require-runs"])
            self.assertEqual(code, 1)


if __name__ == "__main__":
    unittest.main()
