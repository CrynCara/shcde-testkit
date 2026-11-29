import os
import unittest

from _helpers import tmpdir
import test_results

LOG = """[Info   :   BepInEx] loaded
[Info   :APIShared] INGAME_TEST run=0123456789abcdef0123456789abcdef step=Start skirmish
[Info   :APIShared] INGAME_TEST run=0123456789abcdef0123456789abcdef result=PASS step=Wait detail=
[Message:TestKit] TESTKIT observer started interval=30
TESTKIT plain line
[Info   :APIShared] INGAME_TEST run=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa step=Check
[Info   :APIShared] INGAME_TEST run=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa result=FAIL step=Check detail=Timed out waiting for x. extra=1
[Info   :APIShared] INGAME_TEST run=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb result=success
[Info   :APIShared] INGAME_TEST run=cccccccccccccccccccccccccccccccc step=Only start
"""


class TestResultsExtractsIngameTestLines(unittest.TestCase):
    def test_extracts_results_and_testkit_lines(self):
        parsed = test_results.parse_log(LOG.splitlines())
        results = {r["run"]: r for r in parsed.results}
        self.assertEqual(results["0123456789abcdef0123456789abcdef"]["result"], "PASS")
        self.assertEqual(results["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"]["result"], "FAIL")
        self.assertEqual(results["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"]["step"], "Check")
        self.assertIn("Timed out", results["aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"]["detail"])
        self.assertEqual(results["bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"]["result"], "success")
        self.assertEqual(results["cccccccccccccccccccccccccccccccc"]["result"], "INCOMPLETE")
        self.assertEqual(parsed.testkit, ["observer started interval=30", "plain line"])

    def test_exit_code_mapping(self):
        with tmpdir() as d:
            log = os.path.join(d, "LogOutput.log")
            with open(log, "w", encoding="utf-8") as f:
                f.write("INGAME_TEST run=1 result=PASS\nINGAME_TEST run=2 result=success\n")
            self.assertEqual(test_results.main([log]), 0)
            with open(log, "a", encoding="utf-8") as f:
                f.write("INGAME_TEST run=3 result=CANCELLED\n")
            self.assertEqual(test_results.main([log]), 1)

    def test_no_results_is_not_a_failure(self):
        with tmpdir() as d:
            log = os.path.join(d, "LogOutput.log")
            with open(log, "w", encoding="utf-8") as f:
                f.write("nothing\n")
            self.assertEqual(test_results.main([log]), 0)


    def test_real_game_log_with_timestamp_prefix(self):
        fixture = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures", "real_run_log.txt")
        with open(fixture, encoding="utf-8") as f:
            parsed = test_results.parse_log(f)
        self.assertEqual(len(parsed.results), 1)
        r = parsed.results[0]
        self.assertEqual(r["run"], "440112cd888040b9a9124ab4cd3fe5b1")
        self.assertEqual(r["result"], "PASS")
        self.assertEqual(r["step"], "evaluate")
        self.assertEqual(r["detail"], "")
        self.assertEqual(len(parsed.testkit), 1)
        self.assertEqual(test_results.main([fixture, "--require-runs"]), 0)

    def test_timestamp_step_lines_and_detail_with_spaces(self):
        lines = [
            "[Info   :X] [2026-11-29 16:12:21.978] INGAME_TEST run=r1 step=start skirmish",
            "[Error  :X] [2026-11-29 16:15:18.047] INGAME_TEST run=r1 result=FAIL step=start skirmish detail=Timed out waiting for x.",
            "[Info   :X] [2026-11-29 16:15:19.000] INGAME_TEST run=r2 result=PASS step=a detail=",
        ]
        parsed = test_results.parse_log(lines)
        by = {r["run"]: r for r in parsed.results}
        self.assertEqual(by["r1"]["result"], "FAIL")
        self.assertEqual(by["r1"]["step"], "start skirmish")
        self.assertEqual(by["r1"]["detail"], "Timed out waiting for x.")
        self.assertEqual(by["r2"]["result"], "PASS")

    def test_malformed_timestamped_lines_fail_closed(self):
        for line in ("[Info   :X] [2026-11-29 16:15:18.047] INGAME_TEST result=PASS step=a",
                     "[Info   :X] [t] INGAME_TEST garbage",
                     "[Info   :X] [t] INGAME_TEST result PASS"):
            parsed = test_results.parse_log([line])
            self.assertEqual(len(parsed.results), 1, line)
            self.assertEqual(parsed.results[0]["result"], "MALFORMED", line)
            with tmpdir() as d:
                log = os.path.join(d, "LogOutput.log")
                with open(log, "w", encoding="utf-8") as f:
                    f.write(line + chr(10))
                self.assertEqual(test_results.main([log]), 1, line)


if __name__ == "__main__":
    unittest.main()
