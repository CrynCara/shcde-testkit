"""Compare two Observer logs per player: at the end and at matching times (nearest sample).

Usage: compare_runs.py <a.jsonl> <b.jsonl> [--mission N]
Output: Markdown on stdout. Delta = B - A. "?" = unknown (field missing in a sample).
"""
import argparse
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import observer_lib as lib
import observer_summary as summ

FIELDS = ("gold", "popularity", "population", "units", "buildings")


def _values(player):
    return {"gold": lib.metric(player, "gold"), "popularity": lib.metric(player, "popularity"),
            "population": lib.metric(player, "population"),
            "units": lib.total(player, "units"), "buildings": lib.total(player, "buildings")}


def _delta(a, b):
    a, b = lib.num(a), lib.num(b)
    if a is None or b is None:
        return "?"
    d = b - a
    if isinstance(d, float):
        d = round(d, 3)
        if d == int(d):
            d = int(d)
    return ("+%s" % d) if d > 0 else str(d)


def _last_with(mission, pid):
    for s in reversed(mission.samples):
        p = lib.sample_players(s).get(pid)
        if p is not None:
            return s, p
    return None, None


def _nearest(mission, pid, t):
    best = None
    for s in mission.samples:
        p = lib.sample_players(s).get(pid)
        if p is None or lib.num(s.get("t")) is None:
            continue
        if best is None or abs(s["t"] - t) < abs(best[0]["t"] - t):
            best = (s, p)
    return best


def _players(mission):
    ids = set()
    for s in mission.samples:
        ids.update(lib.sample_players(s))
    return ids


def _clean(mission):
    m = lib.Mission(mission.start)
    m.end = mission.end
    m.samples = lib.valid_samples(mission)
    return m


def compare(a, b):
    a, b = _clean(a), _clean(b)
    out = []
    ids_a, ids_b = _players(a), _players(b)
    declared = set(lib.start_player_ids(a)) | set(lib.start_player_ids(b))
    for pid in sorted(ids_a | ids_b | declared):
        out.append("## Player %d - at end\n" % pid)
        if pid not in ids_b or pid not in ids_a:
            if pid in ids_a:
                msg = "only in A (not sampled in B)"
            elif pid in ids_b:
                msg = "only in B (not sampled in A)"
            else:
                msg = "not sampled in A or B"
            out.append("Player %d %s; no comparison.\n" % (pid, msg))
            continue
        sa, pa = _last_with(a, pid)
        sb, pb = _last_with(b, pid)
        va, vb = _values(pa), _values(pb)
        out.append("Last sample: A t=%s, B t=%s\n" % (lib.fmt(sa.get("t")), lib.fmt(sb.get("t"))))
        out.append("| field | A | B | delta |\n|---|---|---|---|")
        for f in FIELDS:
            out.append("| %s | %s | %s | %s |" % (f, lib.fmt(va[f]), lib.fmt(vb[f]), _delta(va[f], vb[f])))
        out.append("")
        out.append("## Player %d - over time (gold)\n" % pid)
        out.append("| t (A) | t (B) | gold A | gold B | delta |\n|---|---|---|---|---|")
        for s in a.samples:
            p = lib.sample_players(s).get(pid)
            if p is None or lib.num(s.get("t")) is None:
                continue
            near = _nearest(b, pid, s["t"])
            if near is None:
                continue
            ga, gb = lib.metric(p, "gold"), lib.metric(near[1], "gold")
            out.append("| %s | %s | %s | %s | %s |" % (lib.fmt(s["t"]), lib.fmt(near[0]["t"]),
                                                      lib.fmt(ga), lib.fmt(gb), _delta(ga, gb)))
        out.append("")
    return "\n".join(out) + "\n"


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("a")
    ap.add_argument("b")
    ap.add_argument("--mission", type=int, default=1, help="1-based mission number in each file (default 1)")
    args = ap.parse_args(argv)
    ms = []
    for path in (args.a, args.b):
        try:
            missions = lib.group_missions(lib.read_jsonl(path).records)
        except OSError as e:
            sys.stderr.write("error: cannot read %s: %s\n" % (path, e.strerror or e))
            return 2
        if not 1 <= args.mission <= len(missions):
            sys.stderr.write("error: no mission %d in %s (found %d)\n" % (args.mission, path, len(missions)))
            return 2
        ms.append(missions[args.mission - 1])
    sys.stdout.write(compare(ms[0], ms[1]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
