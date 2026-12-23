"""Where things are, told by one half and read by the other: a clear sends the user home, and what follows is placed from there.

shared/frame-cases.json holds what the model wrote and the very lines the headset is then sent.
FrameTests.cs plays those lines and measures where everything stands. After a change that is meant to
alter them: `python tests/test_frames.py` writes them again, and FrameTests must still pass.
"""

import json
import math
from pathlib import Path

import pytest
from test_fanout import CATALOG, run

from imagine.session import Session

TABLE = Path(__file__).resolve().parents[2] / "shared" / "frame-cases.json"
CASES = json.loads(TABLE.read_text(encoding="utf-8"))
AWAY = [100, 30, 90]
SHOWN = ("status", "think", "say", "done")


def written(world, frame=None):
    """What the next prompt says is there, as statements."""
    return [json.loads(line) for line in world.render(frame).split("\n") if line.startswith("{")]


def turned(monkeypatch, case, session=None):
    """The lines a whole turn sends that put something somewhere."""
    session = session or Session("frames")
    out, calls, _ = run(monkeypatch, {"director": case["said"], "detail": case.get("detail", []), "play": []}, session=session, frame=case["pose"], text="a new place")
    return [s for s in out if s["op"] not in SHOWN], calls, session


# ---------------------------------------------------------------------------- where the headset puts them

def in_world(frame, p):
    x, z, yaw = frame or (0, 0, 0)
    c, s = math.cos(math.radians(yaw)), math.sin(math.radians(yaw))
    return (x + p[0] * c + p[2] * s, p[1], z - p[0] * s + p[2] * c)


def measured(stmt):
    """Where the headset puts a spawn, in the world."""
    d = stmt.get("distance", 4)
    return in_world(stmt.get("frame"), stmt.get("at") or {"right": [d, 0, 0]}.get(stmt.get("place"), [0, 0, d]))


# ---------------------------------------------------------------------------- a clear brings the user home

@pytest.mark.parametrize("case", CASES["turns"], ids=lambda case: case["why"])
def test_a_turn_places_things_from_where_the_user_is_by_then(monkeypatch, case):
    lines, _, session = turned(monkeypatch, case)
    assert lines == case["sent"]
    there = {s["id"]: s for s in written(session.world) if s["op"] == "spawn"}
    for name, at in case["stands"].items():
        assert measured(there[name]) == pytest.approx(at, abs=0.02), name


@pytest.mark.parametrize("clear", [{"op": "clear"}, {"op": "clear", "everything": True}, {"op": "clear", "keep": ["sky", "terrain"]}])
def test_after_a_clear_the_checker_the_passes_and_the_next_turn_agree(monkeypatch, clear):
    said = [clear, {"op": "terrain", "type": "flat"}, *({"op": "spawn", "id": f"box_{n}", "asset": "cube", "at": [n, 0, 4]} for n in range(3))]
    lines, calls, session = turned(monkeypatch, {"said": said, "pose": AWAY, "detail": [{"op": "spawn", "id": "extra", "asset": "cube", "at": [0, 0, 6]}]})
    assert not any("frame" in s for s in lines)
    asked = {c["who"]: c["content"] for c in calls}
    assert '"id":"box_0","asset":"cube","at":[0.0,0.0,4.0]' in asked["detail"] and '"at":[0.0,0.0,4.0]' in asked["play"]
    assert [s["at"] for s in written(session.world) if s["op"] == "spawn"] == [[0, 0, 4], [1, 0, 4], [2, 0, 4], [0, 0, 6]]


def test_what_waited_to_be_made_is_placed_from_home_too(monkeypatch):
    said = [{"op": "clear"}, {"op": "terrain", "type": "flat"}, {"op": "spawn", "id": "craft", "asset": "hovercraft", "at": [0, 0, 9]}]
    make = [{"op": "make", "name": "hovercraft", "kind": "flyer", "parts": [{"shape": "cube", "scale": [2, 2, 6], "color": "#305030"}]}]
    lines, calls, session = turned(monkeypatch, {"said": lambda content: make if "not in the CATALOG" in content else said, "pose": AWAY})
    assert [s["op"] for s in lines if s["op"] in ("clear", "make", "spawn")] == ["clear", "make", "spawn"], "it waited"
    assert lines[-1]["at"] == [0, 0, 9] and "frame" not in lines[-1]
    assert [s["at"] for s in written(session.world) if s["op"] == "spawn"] == [[0, 0, 9]]


@pytest.mark.parametrize("clear", [[], [{"op": "clear"}]], ids=["as it was", "after a clear"])
def test_what_is_put_in_a_room_is_said_from_its_floor(monkeypatch, clear):
    said = [*clear, {"op": "structure", "id": "house", "at": [0, 0, 14], "rooms": [{"id": "hall", "size": [12, 3, 10]}]},
            {"op": "spawn", "id": "seat", "asset": "chair", "room": "hall", "at": [-3, 0, 2]}]
    lines, _, session = turned(monkeypatch, {"said": said, "pose": AWAY})
    house, seat = lines[-2:]
    assert house.get("frame") == (None if clear else AWAY)
    assert seat["at"] == [-3, 0, 2] and "frame" not in seat
    for pose in (None, AWAY, [7, 7, 7]):
        assert next(s for s in written(session.world, pose) if s.get("id") == "seat")["at"] == [-3, 0, 2]


def test_without_a_clear_the_passes_are_told_from_where_the_user_stands(monkeypatch):
    said = [{"op": "terrain", "type": "flat"}, *({"op": "spawn", "id": f"box_{n}", "asset": "cube", "at": [n, 0, 4]} for n in range(3))]
    lines, calls, _ = turned(monkeypatch, {"said": said, "pose": AWAY})
    assert [s["frame"] for s in lines if s["op"] == "spawn"] == [AWAY] * 3
    assert all('"id":"box_0","asset":"cube","at":[0.0,0.0,4.0]' in c["content"] for c in calls if c["who"] in ("detail", "play"))


if __name__ == "__main__":
    with pytest.MonkeyPatch.context() as patch:
        for turn_ in CASES["turns"]:
            turn_["sent"] = turned(patch, turn_)[0]

    def rows(cases):
        return "[\n" + ",\n".join("{" + ",\n ".join(f"{json.dumps(k)}: {json.dumps(v)}" for k, v in case.items()) + "}" for case in cases) + "\n]"

    TABLE.write_text('{\n"_comment": ' + json.dumps(CASES["_comment"]) + ',\n"turns": ' + rows(CASES["turns"]) + "\n}\n", encoding="utf-8")
