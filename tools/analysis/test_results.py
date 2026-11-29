"""Extract in-game test results from a BepInEx LogOutput.log.

Usage: test_results.py <LogOutput.log> [--require-runs]

Recognised lines (any leading bracketed prefixes are allowed, e.g. "[Info   :Source] [timestamp] "):
  INGAME_TEST run=<id> step=<name>                      step start (APIShared Automation)
  INGAME_TEST run=<id> result=<R> [step=..] [detail=..] terminal result of a run
  TESTKIT <free text>                                   diagnostic line of this toolkit

Exit code: 0 if every run result is PASS or SUCCESS (case-insensitive), else 1.
FAIL, CANCELLED, unknown values and runs that logged steps but never a result
(INCOMPLETE, e.g. game crashed) count as failures. Any INGAME_TEST line without run=
(with or without result=, e.g. garbage) counts as a failed synthetic run with result MALFORMED and the raw text
as detail (fail closed). Once a run has failed it stays failed, even if a
later PASS line follows. A log without any run exits 0 with a warning on stderr; with
--require-runs it exits 1. An unreadable file gives a one-line error and exit 2.
"""
import argparse
import re
import sys

PASS_VALUES = ("pass", "success")
_PREFIX = r"^(?:\[[^\]]*\]\s*)*"
_INGAME = re.compile(_PREFIX + r"INGAME_TEST\s+(.*)$")
_TESTKIT = re.compile(_PREFIX + r"TESTKIT (.*)$")
_RUN = re.compile(r"\brun=(\S+)")
_RESULT = re.compile(r"\bresult=(\S+)")
_STEP = re.compile(r"\bstep=(.*?)(?=\s+detail=|$)")
_DETAIL = re.compile(r"\bdetail=(.*)$")


class Parsed:
    def __init__(self):
        self.results = []   # dicts: run, result, step, detail (in order of first appearance)
        self.testkit = []   # texts after "TESTKIT "


def is_pass(result):
    return result.lower() in PASS_VALUES


def parse_log(lines):
    parsed = Parsed()
    runs = {}
    for number, raw in enumerate(lines, 1):
        line = raw.rstrip("\r\n")
        m = _INGAME.match(line)
        if m:
            body = m.group(1)
            run = _RUN.search(body)
            step, detail, result = _STEP.search(body), _DETAIL.search(body), _RESULT.search(body)
            malformed = not run
            if run:
                run_id = run.group(1)
            else:
                run_id = "(malformed line %d)" % number
            entry = runs.get(run_id)
            if entry is None:
                entry = {"run": run_id, "result": "INCOMPLETE", "step": "", "detail": ""}
                runs[run_id] = entry
                parsed.results.append(entry)
            if malformed:
                entry["result"] = "MALFORMED"
                entry["detail"] = body.strip()
                continue
            if step:
                entry["step"] = step.group(1).strip()
            if result:
                new, old = result.group(1), entry["result"]
                already_failed = old != "INCOMPLETE" and not is_pass(old)
                if not already_failed:
                    entry["result"] = new
                    entry["detail"] = detail.group(1).strip() if detail else ""
            continue
        m = _TESTKIT.match(line)
        if m:
            parsed.testkit.append(m.group(1).rstrip())
    return parsed


def render(parsed):
    out = ["| run | result | step | detail |", "|---|---|---|---|"]
    for r in parsed.results:
        out.append("| %s | %s | %s | %s |" % (r["run"], r["result"], r["step"], r["detail"].replace("|", "\\|")))
    if not parsed.results:
        out.append("| (no INGAME_TEST runs found) | | | |")
    if parsed.testkit:
        out += ["", "TESTKIT lines:", ""] + ["- " + t for t in parsed.testkit]
    return "\n".join(out) + "\n"


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("log")
    ap.add_argument("--require-runs", action="store_true", help="exit 1 if the log contains no INGAME_TEST run")
    args = ap.parse_args(argv)
    try:
        with open(args.log, "r", encoding="utf-8-sig", errors="replace") as f:
            parsed = parse_log(f)
    except OSError as e:
        sys.stderr.write("error: cannot read %s: %s\n" % (args.log, e.strerror or e))
        return 2
    sys.stdout.write(render(parsed))
    if not parsed.results:
        sys.stderr.write("warning: no INGAME_TEST runs found in %s\n" % args.log)
        return 1 if args.require_runs else 0
    return 1 if any(not is_pass(r["result"]) for r in parsed.results) else 0


if __name__ == "__main__":
    sys.exit(main())
