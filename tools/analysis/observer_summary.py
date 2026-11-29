"""Per-player timeline of an Observer log: gold, popularity, population, units, buildings.

Usage: observer_summary.py <file.jsonl> [--csv out.csv] [--markdown] [--plot out.png] [--mission N]
"""
import argparse
import csv
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import observer_lib as lib

COLUMNS = ("t", "player", "alive", "gold", "popularity", "population", "units", "buildings")


def summarize(mission):
    """One row per (sample, player); unknown values are None."""
    rows = []
    for s in lib.valid_samples(mission):
        for pid, p in sorted(lib.sample_players(s).items()):
            rows.append({
                "t": s.get("t"), "player": pid,
                "alive": p.get("alive") if isinstance(p.get("alive"), bool) else None,
                "gold": lib.metric(p, "gold"), "popularity": lib.metric(p, "popularity"),
                "population": lib.metric(p, "population"),
                "units": lib.total(p, "units"), "buildings": lib.total(p, "buildings"),
            })
    return rows


def _cell(row, col):
    if col == "alive":
        return "?" if row[col] is None else ("yes" if row[col] else "no")
    return lib.fmt(row[col])


def to_markdown(rows):
    lines = ["| " + " | ".join(COLUMNS) + " |", "|" + "---|" * len(COLUMNS)]
    for r in rows:
        lines.append("| " + " | ".join(_cell(r, c) for c in COLUMNS) + " |")
    return "\n".join(lines) + "\n"


def write_csv(rows, path):
    with open(path, "w", encoding="utf-8", newline="") as f:
        w = csv.writer(f)
        w.writerow(COLUMNS)
        for r in rows:
            w.writerow(["" if r[c] is None else r[c] for c in COLUMNS])


def plot(rows, path):
    try:
        import matplotlib
        matplotlib.use("Agg")
        import matplotlib.pyplot as plt
    except ImportError:
        sys.stderr.write("error: --plot needs matplotlib (pip install matplotlib)\n")
        return False
    series = ("gold", "popularity", "population", "units", "buildings")
    fig, axes = plt.subplots(len(series), 1, figsize=(9, 2.2 * len(series)), sharex=True)
    for ax, name in zip(axes, series):
        for pid in sorted({r["player"] for r in rows}):
            pts = [(r["t"], r[name]) for r in rows if r["player"] == pid and r[name] is not None]
            if pts:
                ax.plot([p[0] for p in pts], [p[1] for p in pts], label="player %d" % pid)
        ax.set_ylabel(name)
    axes[0].legend(loc="upper left", fontsize="small")
    axes[-1].set_xlabel("mission time (s)")
    fig.tight_layout()
    fig.savefig(path)
    plt.close(fig)
    sys.stderr.write("wrote %s\n" % path)
    return True


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("file")
    ap.add_argument("--csv")
    ap.add_argument("--markdown", action="store_true")
    ap.add_argument("--plot")
    ap.add_argument("--mission", type=int, default=1, help="1-based mission number in the file (default 1)")
    args = ap.parse_args(argv)
    try:
        missions = lib.group_missions(lib.read_jsonl(args.file).records)
    except OSError as e:
        sys.stderr.write("error: cannot read %s: %s\n" % (args.file, e.strerror or e))
        return 2
    if not 1 <= args.mission <= len(missions):
        sys.stderr.write("error: no mission %d in %s (found %d)\n" % (args.mission, args.file, len(missions)))
        return 2
    rows = summarize(missions[args.mission - 1])
    if args.csv:
        try:
            write_csv(rows, args.csv)
        except OSError as e:
            sys.stderr.write("error: cannot write %s: %s\n" % (args.csv, e.strerror or e))
            return 2
        sys.stderr.write("wrote %s\n" % args.csv)
    if args.plot and not plot(rows, args.plot):
        return 2
    if args.markdown or not (args.csv or args.plot):
        sys.stdout.write(to_markdown(rows))
    return 0


if __name__ == "__main__":
    sys.exit(main())
