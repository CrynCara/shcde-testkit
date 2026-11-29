import io
import os
import unittest

from _helpers import tmpdir, write_lines, start, sample, end
import observer_lib


class ReadsValidLines(unittest.TestCase):
    def test_reads_all_valid_lines_and_groups_mission(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), sample(30, 100), sample(60, 150), end(90)])
            err = io.StringIO()
            res = observer_lib.read_jsonl(p, stderr=err)
            self.assertEqual(len(res.records), 4)
            self.assertEqual(res.skipped, 0)
            self.assertEqual(err.getvalue(), "")
            missions = observer_lib.group_missions(res.records)
            self.assertEqual(len(missions), 1)
            self.assertEqual(len(missions[0].samples), 2)
            self.assertEqual(missions[0].end["reason"], "win")

    def test_unknown_fields_are_ignored(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            s = sample(30, 100)
            s["future"] = {"x": 1}
            s["players"][0]["mood"] = "happy"
            write_lines(p, [start(), s])
            m = observer_lib.group_missions(observer_lib.read_jsonl(p).records)[0]
            self.assertEqual(observer_lib.metric(m.samples[0]["players"][0], "gold"), 100)

    def test_spectator_field_is_optional(self):
        # Additive optional mission_start field: present (true/false) or absent (old files), same result.
        for extra in ({"spectator": True}, {"spectator": False}, {}):
            with tmpdir() as d:
                p = os.path.join(d, "a.jsonl")
                st = start()
                st.update(extra)
                write_lines(p, [st, sample(30, 100), end(40)])
                result = observer_lib.read_jsonl(p)
                m = observer_lib.group_missions(result.records)[0]
                self.assertEqual(m.start.get("spectator"), extra.get("spectator"))
                self.assertEqual(observer_lib.metric(m.samples[0]["players"][0], "gold"), 100)
                self.assertEqual(observer_lib.start_player_ids(m), [1, 2])

    def test_negative_gold_is_kept(self):
        # A player can be in debt early in a game (observed with AI lords); it is data, not an error.
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), sample(30, -78, gold2=-300)])
            m = observer_lib.group_missions(observer_lib.read_jsonl(p).records)[0]
            self.assertEqual([observer_lib.metric(pl, "gold") for pl in m.samples[0]["players"]], [-78, -300])

    def test_two_missions_in_one_file(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), sample(30, 1), end(40), start(), sample(30, 2)])
            ms = observer_lib.group_missions(observer_lib.read_jsonl(p).records)
            self.assertEqual(len(ms), 2)
            self.assertIsNone(ms[1].end)


class SkipsTruncatedLastLineWithNotice(unittest.TestCase):
    def test_truncated_last_line_skipped_with_notice(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), sample(30, 100)])
            with open(p, "a", encoding="utf-8") as f:
                f.write('{"schema": 1, "type": "sample", "t": 60, "players": [{"id": 1, "go')
            err = io.StringIO()
            res = observer_lib.read_jsonl(p, stderr=err)
            self.assertEqual(len(res.records), 2)
            self.assertEqual(res.skipped, 1)
            self.assertIn("line 3", err.getvalue())
            self.assertIn("skipp", err.getvalue().lower())

    def test_invalid_line_in_middle_skipped(self):
        with tmpdir() as d:
            p = os.path.join(d, "a.jsonl")
            write_lines(p, [start(), "not json", "[1,2]", "", sample(30, 100)])
            err = io.StringIO()
            res = observer_lib.read_jsonl(p, stderr=err)
            self.assertEqual(len(res.records), 2)
            self.assertEqual(res.skipped, 2)  # blank lines are ignored silently
            self.assertIn("line 2", err.getvalue())
            self.assertIn("line 3", err.getvalue())


if __name__ == "__main__":
    unittest.main()
