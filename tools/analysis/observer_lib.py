"""Reader for Observer JSONL logs (see docs/OBSERVER_FORMAT.md). Python 3, stdlib only."""
import json
import math
import sys

KNOWN_TYPES = ("mission_start", "sample", "mission_end")
_warned_duplicates = set()


class ReadResult:
    def __init__(self):
        self.records = []        # records of known type
        self.skipped = 0         # invalid / non-object lines
        self.unknown_types = {}  # type name -> count (ignored records)
        self.schemas = set()


class Mission:
    def __init__(self, start=None):
        self.start = start      # mission_start record or None (log began mid-mission)
        self.samples = []       # sample records in file order
        self.end = None         # mission_end record or None (crash, truncation)


def read_jsonl(path, stderr=None):
    """Read a log (UTF-8, BOM tolerated). Raises OSError if the file cannot be read.

    Invalid, truncated or non-object lines are skipped with a notice (blank lines silently).
    Records of an unknown type are ignored with one notice per type. A schema other than 1
    gives one warning; known fields are still read.
    """
    err = stderr if stderr is not None else sys.stderr
    result = ReadResult()
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        for number, raw in enumerate(f, 1):
            line = raw.strip()
            if not line:
                continue
            try:
                record = json.loads(line)
            except ValueError as e:
                result.skipped += 1
                err.write("notice: %s: skipped invalid line %d (%s)\n" % (path, number, e))
                continue
            if not isinstance(record, dict):
                result.skipped += 1
                err.write("notice: %s: skipped line %d (not a JSON object)\n" % (path, number))
                continue
            schema = record.get("schema")
            key = repr(schema)
            if schema != 1 and key not in result.schemas:
                err.write("warning: %s: line %d has schema %s, expected 1; reading known fields anyway\n"
                          % (path, number, key))
            result.schemas.add(key)
            kind = record.get("type")
            if kind not in KNOWN_TYPES:
                tkey = kind if isinstance(kind, str) else repr(kind)
                result.unknown_types[tkey] = result.unknown_types.get(tkey, 0) + 1
                continue
            result.records.append(record)
    if result.skipped:
        err.write("notice: %s: %d line(s) skipped in total\n" % (path, result.skipped))
    for tkey, count in sorted(result.unknown_types.items()):
        err.write("notice: %s: ignored %d record(s) of unknown type %r\n" % (path, count, tkey))
    return result


def group_missions(records):
    """Group records into missions. A mission_start opens a new mission."""
    missions = []
    current = None
    for r in records:
        kind = r.get("type")
        if kind == "mission_start":
            current = Mission(r)
            missions.append(current)
        elif kind == "sample":
            if current is None or current.end is not None:
                current = Mission(None)
                missions.append(current)
            current.samples.append(r)
        elif kind == "mission_end":
            if current is None:
                current = Mission(None)
                missions.append(current)
            current.end = r
    return missions


def num(value):
    """Finite non-bool number or None (NaN, Infinity and bool are unknown)."""
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    if isinstance(value, float) and not math.isfinite(value):
        return None
    return value


def metric(player, name):
    """Numeric field or None. Missing or invalid means unknown, never 0."""
    return num(player.get(name))


def total(player, name):
    """Sum of a {type: count} map ('units'/'buildings').

    None (unknown) when the map is absent, not an object, or any value is not a finite number;
    0 only for a valid empty map.
    """
    mapping = player.get(name)
    if not isinstance(mapping, dict):
        return None
    s = 0
    for v in mapping.values():
        v = num(v)
        if v is None:
            return None
        s += v
    return s


def sample_players(sample, stderr=None):
    """{player id: player dict} of one sample. Bool/non-int ids rejected; duplicates noted (first wins)."""
    err = stderr if stderr is not None else sys.stderr
    out = {}
    for p in sample.get("players") or []:
        if not isinstance(p, dict):
            continue
        pid = p.get("id")
        if isinstance(pid, bool) or not isinstance(pid, int):
            continue
        if pid in out:
            key = (repr(sample.get("t")), pid)
            if key not in _warned_duplicates:
                _warned_duplicates.add(key)
                err.write("notice: duplicate player id %d in sample at t=%r; using the first entry\n"
                          % (pid, sample.get("t")))
            continue
        out[pid] = p
    return out


def start_player_ids(mission):
    """Player ids listed in mission_start (empty if there is no start record)."""
    ids = []
    if mission.start:
        for p in mission.start.get("players") or []:
            if isinstance(p, dict) and isinstance(p.get("id"), int) and not isinstance(p.get("id"), bool):
                ids.append(p["id"])
    return ids


def valid_samples(mission, stderr=None):
    """Samples whose t is a finite number; the rest are dropped with one summarized notice."""
    err = stderr if stderr is not None else sys.stderr
    good = [s for s in mission.samples if num(s.get("t")) is not None]
    dropped = len(mission.samples) - len(good)
    if dropped:
        err.write("notice: skipped %d sample(s) without a valid finite 't'\n" % dropped)
    return good


def fmt(value):
    value = num(value)
    if value is None:
        return "?"
    if isinstance(value, float) and value == int(value):
        return str(int(value))
    return str(value)
