"""Where things are, told by one half and read by the other: the user walks, turns and is sent home, and nothing moves for it.

shared/frame-cases.json holds what the model wrote and the very lines the headset is then sent.
FrameTests.cs plays those lines and measures where everything stands. After a change that is meant to
alter them: `python tests/test_frames.py` writes them again, and FrameTests must still pass.
"""

import json
import math
from pathlib import Path

import pytest
from test_fanout import CATALOG, run

from imagine.language import Checker, WorldState, reframe
from imagine.session import Session

TABLE = Path(__file__).resolve().parents[2] / "shared" / "frame-cases.json"
CASES = json.loads(TABLE.read_text(encoding="utf-8"))
AWAY = [100, 30, 90]
SHOWN = ("status", "think", "say", "done")


def written(world, frame=None):
    """What the next prompt says is there, as statements."""
    return [json.loads(line) for line in world.render(frame).split("\n") if line.startswith("{")]


def sent(lines, pose, world=None):
    """The model's lines as the headset gets them, from someone standing at `pose`."""
    c = Checker(CATALOG, world if world is not None else WorldState(), frame=pose, structures=True, play=True)
    return [c.check(json.loads(json.dumps(line))) for line in lines]


def again(case, pose):
    """The place built, shown to the model from another pose, and written back by it word for word."""
    world = WorldState()
    sent(case["said"], case["pose"], world)
    return sent(written(world, pose), pose)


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


def ahead(degrees):
    return (math.sin(math.radians(degrees)), math.cos(math.radians(degrees)))


def measured(stmt):
    """Every point and direction of a statement as the headset works them out, in the world."""
    frame = stmt.get("frame")
    yaw = frame[2] if frame else 0
    body = stmt.get("board") or stmt
    if stmt["op"] == "spawn":
        d = stmt.get("distance", 4)
        at = stmt.get("at") or {"left": [-d, 0, 0], "right": [d, 0, 0], "behind": [0, 0, -d], "center": [0, 0, 0]}.get(stmt.get("place"), [0, 0, d])
        last = [a + b * (stmt.get("repeat", 1) - 1) for a, b in zip(at, stmt.get("step") or [0, 0, 0])]
        face = 0 if stmt["asset"] == "cube" else math.degrees(math.atan2(-float(at[0]), -float(at[2])))
        return [*in_world(frame, at), *in_world(frame, last), *ahead(yaw + face + stmt.get("rot_y", 0))]
    points = [body.get("at") or [0, 0, 0]]
    if "points" in stmt:
        points = [[p[0], 0, p[-1]] for p in stmt["points"]]
    found = [v for p in points for v in in_world(frame, p)]
    if stmt["op"] in ("road", "hud") and "points" not in stmt:
        found += ahead(yaw + body.get("rot_y", 0))
    push = (stmt.get("effect") or {}).get("push")
    return found + list(in_world([0, 0, yaw], push) if push else ())


# ---------------------------------------------------------------------------- a clear brings the user home

@pytest.mark.parametrize("case", CASES["turns"], ids=lambda case: case["why"])
def test_a_turn_places_things_from_where_the_user_is_by_then(monkeypatch, case):
    lines, _, session = turned(monkeypatch, case)
    assert lines == case["sent"]
    there = {s["id"]: s for s in written(session.world) if s["op"] == "spawn"}
    for name, at in case["stands"].items():
        assert measured(there[name])[:3] == pytest.approx(at, abs=0.02), name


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


# ---------------------------------------------------------------------------- walking and turning move nothing

@pytest.mark.parametrize("case", CASES["places"], ids=lambda case: case["why"])
def test_a_place_written_back_from_elsewhere_stands_where_it_stood(case):
    assert sent(case["said"], case["pose"]) == case["sent"]
    was = {(s["op"], s.get("id")): measured(s) for s in case["sent"]}
    for view in case["views"]:
        lines = again(case, view["pose"])
        assert lines == view["sent"], view["pose"]
        for s in lines:
            assert measured(s) == pytest.approx(was[s["op"], s.get("id")], abs=0.08), (view["pose"], s)


def test_the_board_stays_put_through_what_is_said_of_the_hud_later():
    world = WorldState()
    pose = [100, 100, 90]
    c = Checker(CATALOG, world, frame=pose, play=True)
    c.check({"op": "hud", "board": {"id": "scores", "at": [0, 1, 4], "show": ["score"]}})
    assert written(world, pose)[0]["board"]["at"] == [0, 1, 4], "seen from where it was put it is where it was put"
    Checker(CATALOG, world, frame=[5, 5, 0], play=True).check({"op": "hud", "objective": "Win"})
    hud = written(world, pose)[0]
    assert hud["objective"] == "Win" and hud["board"]["at"] == [0, 1, 4]
    assert written(world)[0]["board"] == {"id": "scores", "at": [104, 1, 100], "size": 1.5, "show": ["score"], "rot_y": 90}
    Checker(CATALOG, world, play=True).check({"op": "hud", "board": {"id": "scores", "at": [0, 1, 4], "show": ["score"]}})
    assert written(world)[0]["board"]["at"] == [0, 1, 4], "one put up from home owes nothing to where the last stood"


def test_new_ground_keeps_nothing_of_where_the_old_was_said():
    world = WorldState()
    Checker(CATALOG, world, frame=AWAY, play=True).check({"op": "terrain", "type": "flat", "regions": [{"at": [0, 0, 10], "material": "sand", "radius": 5}]})
    Checker(CATALOG, world, play=True).check({"op": "terrain", "regions": [{"at": [0, 0, 10], "material": "sand", "radius": 5}]})
    assert written(world)[0]["regions"][0]["at"][::2] == [0, 10]


def test_what_is_in_a_room_is_measured_from_its_floor_wherever_the_user_is():
    room = {"op": "spawn", "id": "desk", "asset": "desk", "room": "hall", "at": [1, 0, 2], "rot_y": 30, "repeat": 3, "step": [2, 0, 0]}
    for pose in (None, AWAY, [0, 0, 90], [-40, 12, 215]):
        assert reframe(room, pose) == room


def test_ways_to_face_turn_and_what_is_fixed_to_a_thing_stays_on_it():
    joint = reframe({"op": "joint", "id": "gate", "kind": "hinge", "a": "door", "axis": "x"}, [0, 0, 90])
    assert joint["axis"] == [0, 0, 1], "the hinge ran to their right; now that is ahead"
    assert "axis" not in reframe({"op": "joint", "id": "lift", "kind": "slider", "a": "box"}, [0, 0, 90]), "up is up from anywhere"
    rule = reframe({"op": "when", "id": "r", "event": "start", "do": [{"act": "teleport", "to": [0, 0, 5], "face": 0}]}, [0, 0, 90])
    assert rule["do"] == [{"act": "teleport", "to": [-5, 0, 0], "face": -90}]
    aura = {"op": "zone", "id": "aura", "shape": "box", "on": "boat", "offset": [0, 1, 2], "size": [2, 2, 4], "rot_y": 10}
    assert reframe(aura, AWAY) == aura
    grove = reframe({"op": "scatter", "id": "g", "asset": "pine_tree", "count": 9, "area": "front"}, [0, 0, 90])
    assert grove["area"] == "left"


def test_a_wind_blows_the_way_the_user_was_told():
    world = WorldState()
    line = Checker(CATALOG, world, frame=AWAY, play=True).check({"op": "weather", "type": "rain", "wind": 0.8, "wind_dir": 0})
    assert line["wind_dir"] == 90 and "frame" not in line, "the headset has only the world to measure a wind by"
    assert [written(world, pose)[0]["wind_dir"] for pose in (AWAY, None, [0, 0, 180])] == [0, 90, -90]


if __name__ == "__main__":
    with pytest.MonkeyPatch.context() as patch:
        for turn_ in CASES["turns"]:
            turn_["sent"] = turned(patch, turn_)[0]
    for place in CASES["places"]:
        place["sent"] = sent(place["said"], place["pose"])
        for view_ in place["views"]:
            view_["sent"] = again(place, view_["pose"])

    def rows(cases):
        return "[\n" + ",\n".join("{" + ",\n ".join(f"{json.dumps(k)}: {json.dumps(v)}" for k, v in case.items()) + "}" for case in cases) + "\n]"

    TABLE.write_text('{\n"_comment": ' + json.dumps(CASES["_comment"]) + ',\n"turns": ' + rows(CASES["turns"]) + ',\n"places": ' + rows(CASES["places"]) + "\n}\n", encoding="utf-8")
