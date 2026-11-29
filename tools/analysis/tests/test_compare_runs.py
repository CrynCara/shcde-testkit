import os
import unittest

from _helpers import tmpdir, write_lines, start, sample, end
import observer_lib
import compare_runs


def load(path):
    return observer_lib.group_missions(observer_lib.read_jsonl(path).records)[0]


class CompareShowsDeltaAtEnd(unittest.TestCase):
    def test_delta_at_end_and_matching_times(self):
        with tmpdir() as d:
            a = os.path.join(d, "a.jsonl")
            b = os.path.join(d, "b.jsonl")
            write_lines(a, [start(), sample(30, 100), sample(60, 200), end(70)])
            write_lines(b, [start(), sample(31, 110), sample(61, 260), end(70)])
            md = compare_runs.compare(load(a), load(b))
            self.assertIn("## Player 1 - at end", md)
            self.assertIn("| gold | 200 | 260 | +60 |", md)
            self.assertIn("| 30 | 31 | 100 | 110 | +10 |", md)

    def test_player_only_in_one_run(self):
        with tmpdir() as d:
            a = os.path.join(d, "a.jsonl")
            b = os.path.join(d, "b.jsonl")
            write_lines(a, [start(), sample(30, 100, 50)])
            write_lines(b, [start(), sample(30, 100)])
            md = compare_runs.compare(load(a), load(b))
            self.assertIn("Player 2", md)
            self.assertIn("only in A", md)

    def test_main(self):
        with tmpdir() as d:
            a = os.path.join(d, "a.jsonl")
            write_lines(a, [start(), sample(30, 100)])
            self.assertEqual(compare_runs.main([a, a]), 0)


if __name__ == "__main__":
    unittest.main()
