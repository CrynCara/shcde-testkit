import os
import unittest

from _helpers import tmpdir, write_lines, start, sample, end
import observer_lib
import observer_summary


def load(path):
    return observer_lib.group_missions(observer_lib.read_jsonl(path).records)[0]


class SummaryPerPlayerOverTime(unittest.TestCase):
    def test_rows_per_player_over_time(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), sample(30, 100, 200), sample(60, 150, 250), end(90)])
            rows = observer_summary.summarize(load(p))
            p1 = [r for r in rows if r["player"] == 1]
            self.assertEqual([r["t"] for r in p1], [30, 60])
            self.assertEqual([r["gold"] for r in p1], [100, 150])
            self.assertEqual(p1[0]["units"], 5)
            self.assertEqual(p1[0]["buildings"], 4)
            p2 = [r for r in rows if r["player"] == 2]
            self.assertEqual(len(p2), 2)
            self.assertIsNone(p2[0]["popularity"])  # missing means unknown, not 0
            self.assertIsNone(p2[0]["units"])

    def test_markdown_and_csv(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), sample(30, 100)])
            rows = observer_summary.summarize(load(p))
            md = observer_summary.to_markdown(rows)
            self.assertIn("| t | player |", md)
            self.assertIn("| 30 | 1 | yes | 100 |", md)
            out = os.path.join(d, "o.csv")
            observer_summary.write_csv(rows, out)
            text = open(out, encoding="utf-8").read().splitlines()
            self.assertTrue(text[0].startswith("t,player"))
            self.assertEqual(len(text), 2)

    def test_main_returns_zero(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), sample(30, 100)])
            self.assertEqual(observer_summary.main([p, "--markdown"]), 0)


if __name__ == "__main__":
    unittest.main()
