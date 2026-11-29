"""Shared helpers: build observer logs in code (no binary fixtures)."""
import json
import os
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))


def start(players=(1, 2), t=0.0):
    return {"schema": 1, "type": "mission_start", "t": t, "wall": "2026-11-29T10:00:00",
            "map": "Test", "mode": "skirmish",
            "players": [{"id": i, "lord": "Rat", "custom_lord": None, "is_ai": i != 1,
                         "is_local": i == 1} for i in players]}


def sample(t, gold1, gold2=None, pop1=10, units1=None, buildings1=None):
    p1 = {"id": 1, "alive": True, "gold": gold1, "popularity": 50, "population": pop1,
          "units": units1 if units1 is not None else {"Archer": 2, "Spearman": 3},
          "buildings": buildings1 if buildings1 is not None else {"House": 4}}
    players = [p1]
    if gold2 is not None:
        players.append({"id": 2, "alive": True, "gold": gold2, "population": 5})
    return {"schema": 1, "type": "sample", "t": t, "wall": "2026-11-29T10:00:30", "players": players}


def end(t, reason="win"):
    return {"schema": 1, "type": "mission_end", "t": t, "wall": "2026-11-29T10:05:00",
            "reason": reason, "winners": [1]}


def write_lines(path, lines):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        for line in lines:
            f.write(line if isinstance(line, str) else json.dumps(line))
            f.write("\n")


def tmpdir():
    return tempfile.TemporaryDirectory()
