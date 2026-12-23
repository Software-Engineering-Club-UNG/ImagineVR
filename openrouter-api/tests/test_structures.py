import json
import math
import random
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))      # run by hand, the package is not on it

import pytest

import rooms_as_they_were
from imagine.catalog import Catalog
from imagine.language import Checker, WorldState, reframe
from imagine.structures import normalize
from test_fanout import run

ROOT = Path(__file__).resolve().parents[2]
CATALOG = Catalog.load(ROOT / "shared" / "catalog.json")
# what is built and walked through in Unity (RoomPlanTests.cs); run this file with python to write it again
KEPT = ROOT / "client" / "Assets" / "ImagineVR" / "Tests" / "RoomsSent.txt"


def checker(frame=None):
    return Checker(CATALOG, WorldState(), frame, structures=True)


def test_default_dungeon_is_connected_and_deterministic():
    plan = normalize({"id": "dungeon", "enter": True})
    assert plan == normalize({"id": "dungeon", "enter": True})
    assert len(plan["rooms"]) == 3 and len(plan["zones"]) == 5 and len(plan["doors"]) == 3
    assert plan["enter"] and plan["entry"] == "entry"
    assert all(len(z["openings"]) > 0 for z in plan["zones"])


def test_dimensions_limits_and_unique_room_names():
    plan = normalize({"height": 99, "rooms": [{"id": "a", "size": [999, -5]}] * 20})
    assert len(plan["rooms"]) == 8 and len(plan["zones"]) == 15
    assert len({r["id"] for r in plan["rooms"]}) == 8
    assert all(r["size"] == [30, 12, 2] for r in plan["rooms"])
    old = normalize({"height": 99, "rooms": [{"id": "a", "size": [999, -5]}] * 20}, wide=False)
    assert all(r["size"] == [16, 6, 4] for r in old["rooms"]), "a first-version client is sent only sizes it can build"
    assert normalize({"rooms": [{"id": "room_2_1"}, {"id": "room_2_1"}, {"id": "room_2_1"}]})


def overlapping(plan):
    """The pairs the headset will not build (`Build` in StructureSystem.cs): they share more than a centimetre of floor both ways."""
    return [(a["id"], b["id"]) for i, a in enumerate(plan["zones"]) for b in plan["zones"][i + 1:]
            if all(abs(a["center"][k] - b["center"][k]) < (a["size"][k] + b["size"][k]) / 2 - 0.01 for k in (0, 2))]


def unreached(plan):
    """The rooms with no way in, as the headset finds them (`Connected` in StructureSystem.cs): side by side, in line, an opening in each."""
    sides = {(0, 1): ("east", "west"), (0, -1): ("west", "east"), (2, 1): ("north", "south"), (2, -1): ("south", "north")}

    def joined(a, b):
        for k, other in ((0, 2), (2, 0)):
            apart = b["center"][k] - a["center"][k]
            if abs(abs(apart) - (a["size"][k] + b["size"][k]) / 2) < 0.02 and abs(a["center"][other] - b["center"][other]) <= 0.01:
                out, back = sides[k, 1 if apart > 0 else -1]
                return any(o["side"] == out for o in a["openings"]) and any(o["side"] == back for o in b["openings"])
        return False

    reached = [plan["zones"][0]]
    for a in reached:
        reached += [b for b in plan["zones"] if b not in reached and joined(a, b)]
    return [z["id"] for z in plan["zones"] if z not in reached]


def test_hub_rooms_do_not_overlap():
    plan = normalize({"layout": "hub", "rooms": [{"size": [16, 16]}] * 8})
    assert len(plan["rooms"]) == 5 and len(plan["zones"]) == 9
    assert not overlapping(plan) and not unreached(plan)


LOBBY = {"id": "hotel", "layout": "hub", "enter": "east_wing",
         "rooms": [{"id": "lobby", "size": [4, 4]}, {"id": "north_wing", "size": [20, 20]}, {"id": "east_wing", "size": [20, 20]}]}
UNEQUAL = {"id": "museum", "layout": "hub", "rooms": [
    {"id": "foyer", "size": [5, 3]}, {"id": "whale", "size": [26, 14]}, {"id": "maps", "size": [6, 22]},
    {"id": "armour", "size": [18, 9]}, {"id": "shop", "size": [12, 30], "door": False}]}


@pytest.mark.parametrize("wide", [True, False])
@pytest.mark.parametrize("asked", [LOBBY, UNEQUAL, {**LOBBY, "halls": False}, {**UNEQUAL, "halls": False}])
def test_large_wings_round_a_small_middle_room_stand_clear_of_each_other(asked, wide):
    assert overlapping(rooms_as_they_were.normalize(asked, wide=wide)), "or this shows nothing"
    plan = normalize(asked, wide=wide)
    assert not overlapping(plan) and not unreached(plan)
    assert plan == normalize(asked, wide=wide) == normalize(plan, wide=wide), "the same every time, and when it is written back"
    # nothing but the ways between has changed: who is where, how big, which doors, and where they stand first
    old = rooms_as_they_were.normalize(asked, wide=wide)
    assert [(r["id"], r["size"], r["openings"]) for r in plan["rooms"]] == [(r["id"], r["size"], r["openings"]) for r in old["rooms"]]
    assert plan["doors"] == old["doors"] and plan["entry"] == old["entry"] and plan["enter"] == old["enter"]


def test_a_way_is_made_longer_only_where_two_wings_would_meet():
    plan = normalize(LOBBY)
    ways = {z["id"]: z["size"] for z in plan["zones"][3:]}
    assert ways == {"corridor_1": [2, 3, 8.4], "corridor_2": [4, 3, 2]}, "one of the two moves out, just past the other's wall"
    assert sorted(max(z["size"][0], z["size"][2]) for z in normalize({**LOBBY, "halls": False})["zones"][3:]) == [2, 8.4]


def asked_at_random(rng, layout):
    def size():
        return [rng.choice((2, 2.5, 3, 4, 5.5, 8, 12, 20, 30)), rng.choice((2, 3.25, 4, 6, 10, 16, 24, 30))]
    raw = {"id": "place", "layout": layout, "rooms": [{"id": f"r{i}", "size": size()} for i in range(rng.randint(1, 8))]}
    for key, values in (("halls", (False,)), ("windows", (True, ["north", "east"])), ("rot_y", (30, -90, 200)), ("altitude", (40,)), ("height", (2.4, 5)),
                        ("ceiling", ("vault",)), ("theme", ("dungeon", "house", "castle")), ("wall", ("#102030", "blue")), ("floor", ("#FED",)),
                        ("light", ("#FFB060",)), ("brightness", (0, 0.4, 7)), ("at", ([20, 0, 35], [-90, 0, 60], [100, 0, 100])), ("enter", (True, "r1")), ("exit", (False,))):
        if rng.random() < 0.35:
            raw[key] = rng.choice(values)
    return raw


def test_a_hub_that_fitted_is_the_hub_it_was():
    rng, same, mended = random.Random(253), 0, 0
    for _ in range(1500):
        raw, wide = asked_at_random(rng, "hub"), rng.random() < 0.7
        was, now = rooms_as_they_were.normalize(raw, wide=wide), normalize(raw, wide=wide)
        assert not overlapping(now) and not unreached(now), raw
        if overlapping(was):
            mended += 1
        else:
            same += 1
            assert [json.dumps(z) for z in now["zones"]] == [json.dumps(z) for z in was["zones"]], raw
    assert same > 300 and mended > 100


def placed(plan, frame=None):
    """Every corner of a plan as the headset puts it in the world (`Build` in StructureSystem.cs)."""
    def turned(x, z, yaw):
        c, s = math.cos(math.radians(yaw)), math.sin(math.radians(yaw))
        return x * c + z * s, z * c - x * s
    x, z, yaw = frame or (0, 0, 0)
    ox, oz = turned(plan["at"][0], plan["at"][2], yaw)
    for zone in plan["zones"]:
        for i in (-0.5, 0.5):
            for j in (-0.5, 0.5):
                a, b = turned(zone["center"][0] + i * zone["size"][0], zone["center"][2] + j * zone["size"][2], yaw + plan["rot_y"])
                yield x + ox + a, z + oz + b


def furthest(plan, frame=None):
    return max(math.hypot(*corner) for corner in placed(plan, frame))


def read(name):
    return (ROOT / "client" / "Assets" / "ImagineVR" / "Scripts" / "World" / name).read_text(encoding="utf-8")


def test_the_headset_has_room_for_what_the_server_lets_through():
    edge = [float(re.search(pattern, read("TerrainSystem.cs"))[1]) for pattern in (r"Extent = (\d+)f \* _scale;", r"World.Radius = TerrainMath.Extent - (\d+)f;")]
    kept = float(re.search(r"magnitude > World.Radius - (\d+)\) throw", read("StructureSystem.cs"))[1])
    scale = {name: float(value) for name, value in re.findall(r'size == "(\w+)" \? ([\d.]+)f', read("TerrainSystem.cs"))}
    assert set(scale) == {"wide", "vast"}
    for size, times in {"normal": 1, **scale}.items():
        c = checker()
        c.play = True
        c.check({"op": "terrain", "type": "flat", "size": size})
        far = c.check({"op": "structure", "at": [5000, 0, 0]})
        assert furthest(far) == pytest.approx(edge[0] * times - edge[1] - kept - 2, abs=0.01), "two metres are left to walk on"


ROW = {"id": "station", "rooms": [{"id": f"hall_{i}", "size": [30, 30]} for i in range(1, 9)]}
NEAR_NORMAL, NEAR_WIDE = [70, -60, 130], [260, -230, 130]


def row_on(size, frame=None, **more):
    c = Checker(CATALOG, WorldState(), frame, structures=True, play=True)
    c.check({"op": "terrain", "type": "flat", "size": size})
    return c.check({"op": "structure", **ROW, **more}), c.remark


@pytest.mark.parametrize("frame, more", [(None, {}), (NEAR_NORMAL, {"at": [10, 0, 20], "rot_y": 35}), ([0, 109, 200], {"at": [0, 0, -100]})])
def test_a_row_too_long_for_the_ground_is_made_to_fit_it(frame, more):
    plan, remark = row_on("normal", frame, **more)
    assert furthest(plan, frame) <= 110 and not overlapping(plan) and not unreached(plan)
    assert [r["id"] for r in plan["rooms"]] == [r["id"] for r in ROW["rooms"]] and len(plan["zones"]) == 15 and len(plan["doors"]) == 8
    assert {z["size"][2] for z in plan["zones"][8:]} == {2}, "the halls give way first"
    assert [r["size"] for r in plan["rooms"]] == [[30, 3, 25.49]] * 8, "and then only as much as is needed of the rooms"
    assert remark == ("Those rooms in a row would be 268 m, too long for ground 220 m across, so the halls between them are 2 m long "
                      "and no room is more than 25.49 m deep.")
    again, _ = row_on("normal", frame, **{**more, "rooms": plan["rooms"], "at": plan["at"]})
    assert [z["size"] for z in again["zones"]] == [z["size"] for z in plan["zones"]], "written back, it is not made smaller again"


@pytest.mark.parametrize("frame, more", [(None, {}), (NEAR_WIDE, {"at": [10, 0, 20], "rot_y": 35})])
def test_the_same_row_is_as_long_as_it_was_asked_for_where_there_is_room(frame, more):
    plan, remark = row_on("wide", frame, **more)
    assert [r["size"] for r in plan["rooms"]] == [[30, 3, 30]] * 8 and remark is None
    assert {z["size"][2] for z in plan["zones"][8:]} == {4} and furthest(plan, frame) <= 385


def test_only_what_is_too_deep_gives_way():
    rooms = [{"id": "shed", "size": [2, 2]}, *({"id": f"hangar_{i}", "size": [20, 30]} for i in range(7))]
    told = []
    plan = normalize({"rooms": rooms}, told=told)
    assert told and plan["rooms"][0]["size"] == [2, 3, 2] and {r["size"][2] for r in plan["rooms"][1:]} == {29.01}
    told = []
    plan = normalize({"rooms": [{"size": [6, 28]}] * 7}, told=told)       # 196 m of rooms and 24 of halls
    assert {r["size"][2] for r in plan["rooms"]} == {28} and {z["size"][2] for z in plan["zones"][7:]} == {3.9}
    assert told == ["Those rooms in a row would be 220 m, too long for ground 220 m across, so the halls between them are 3.9 m long."]
    told = []
    assert normalize({"halls": False, "rooms": [{"size": [30, 30]}] * 8}, told=told)["zones"][8]["size"][2] == 0.4 and "halls" not in told[0]


def test_a_plan_is_moved_only_as_far_as_it_has_to_be():
    # its corners are inside the edge, though a circle drawn round it is not
    assert normalize({"at": [94, 0, 0], "rooms": [{"size": [30, 6]}]})["at"] == [94, 0, 0]
    assert normalize({"at": [-104, 0, 0], "rooms": [{"size": [4, 4]}]}, [95, 0, 0])["at"] == [-104, 0, 0], "as far from them as that, it is still well inside"
    plan = normalize({"at": [100, 0, 40], "rot_y": 20, "rooms": [{"size": [30, 30]}, {"size": [5, 30]}]})
    assert furthest(plan) == pytest.approx(110, abs=0.001) and plan["at"][2] / plan["at"][0] == pytest.approx(0.4)


def test_a_plan_that_fitted_is_the_plan_it_was():
    rng, same = random.Random(254), 0
    for _ in range(3000):
        raw, frame = asked_at_random(rng, rng.choice(("chain", "chain", "hub"))), rng.choice((None, [0, 0, 0], [30, -45, 70], [-80, 60, 200]))
        told, asked = [], raw.get("at", [0, 0, 0])
        was, now = rooms_as_they_were.normalize(raw, frame), normalize(raw, frame, told=told)
        assert furthest(now, frame) <= 110.0001 and not overlapping(now) and not unreached(now), raw
        assert bool(told) == ([r["size"] for r in now["rooms"]] != [r["size"] for r in was["rooms"]]) or "halls" in told[0]
        if furthest({**was, "at": asked}, frame) <= 110 and not overlapping(was):
            assert now["at"] == asked and not told, raw
            if was["at"] == asked:
                same += 1
                assert json.dumps(now) == json.dumps(was), raw
    assert same > 1000


def test_the_user_is_told_what_became_of_a_row_too_long(monkeypatch):
    for size, notes in (("normal", 1), ("wide", 0)):
        out, _, _ = run(monkeypatch, {"director": [{"op": "terrain", "type": "flat", "size": size}, {"op": "structure", **ROW}, {"op": "say", "text": "There."}]},
                        text="a station I can walk down")
        assert [s["op"] for s in out if s["op"] in ("note", "structure", "say")] == ["note"] * notes + ["structure", "say"]
        assert all("268 m" in s["text"] for s in out if s["op"] == "note")


def test_world_bounds_respect_user_frame():
    frame = [110, 100, 90]
    plan = normalize({"at": [90, 0, 90], "rooms": [{"size": [16, 16]}] * 8}, frame)
    origin = [frame[0] + plan["at"][2], frame[1] - plan["at"][0]]
    for z in plan["zones"]:
        for x in (-1, 1):
            for zz in (-1, 1):
                p = [z["center"][0] + x * z["size"][0] / 2, z["center"][2] + zz * z["size"][2] / 2]
                assert math.hypot(origin[0] + p[1], origin[1] - p[0]) <= 110


def test_old_clients_cannot_receive_structure_operations():
    c = Checker(CATALOG, WorldState())
    assert c.check({"op": "structure"}) is None and "update" in c.problem
    assert c.world.structure is None


def test_room_placement_and_door_state():
    c = checker([10, 20, 90])
    structure = c.check({"op": "structure", "id": "dungeon"})
    assert structure["frame"] == [10, 20, 90]
    prop = c.check({"op": "spawn", "asset": "chair", "room": "entry", "at": [99, 0, 99]})
    assert prop["room"] == "entry" and "frame" not in prop and prop["at"] == [2.7, 0, 3.7]
    assert reframe(prop, [30, 40, 180])["at"] == prop["at"]
    door = structure["doors"][0]["id"]
    assert c.check({"op": "door", "id": door, "state": "open"})["state"] == "open"
    assert c.world.structure["doors"][0]["state"] == "open"
    c.check({"op": "door", "id": door, "state": "toggle"})
    assert c.world.structure["doors"][0]["state"] == "closed"
    # nothing is refused: a door or a room named wrongly is the nearest there is
    assert c.check({"op": "door", "id": door[:-2], "state": "open"})["id"] == door
    assert c.check({"op": "door", "room": structure["doors"][1]["room"]})["id"] == structure["doors"][1]["id"]
    assert c.check({"op": "spawn", "asset": "chair", "room": "the entry"})["room"] == "entry"
    assert c.check({"op": "spawn", "asset": "chair", "room": "ballroom"})["room"] == "entry"
    assert c.problem is None
    assert "structure" in c.world.render()
    c.check({"op": "remove", "id": "dungeon"})
    assert c.world.structure is None


def test_replacement_clear_and_structure_reframing():
    c = checker([10, 20, 90])
    original = c.check({"op": "structure", "id": "first", "rot_y": 30})
    assert reframe(original, [10, 20, 0])["rot_y"] == 120
    c.check({"op": "structure", "id": "second"})
    assert c.world.structure["id"] == "second"
    c.check({"op": "spawn", "asset": "chair", "room": "entry"})
    c.check({"op": "clear"})
    assert c.world.structure is None
    assert not c.world.things


def test_long_identifiers_remain_targetable():
    c = checker()
    s = c.check({"op": "structure", "id": "a" * 40, "rooms": [{"id": "b" * 40}] * 3})
    assert len({d["id"] for d in s["doors"]}) == len(s["doors"])
    for d in s["doors"]:
        assert len(d["id"]) <= 40
        assert c.check({"op": "door", "id": d["id"], "state": "open"})


def test_normalized_world_can_be_reused_without_losing_dimensions():
    plan = normalize({"rooms": [{"id": "entry", "size": [12, 16]}, {"id": "hall", "size": [8, 10]}], "height": 5})
    assert normalize(plan) == plan


def test_an_interior_may_look_like_anything():
    plan = normalize({"theme": "castle", "wall": "#EEDDCC", "floor": "pink", "light": "#FFAA00", "brightness": 7})
    assert plan["theme"] == "plain", "an unknown theme is the default one"
    assert normalize({"theme": "castle"}, wide=False)["theme"] == "dungeon"
    assert plan["wall"] == "#EEDDCC" and plan["light"] == "#FFAA00" and plan["brightness"] == 1
    assert "floor" not in plan, "a colour that is not one is left to the theme"
    assert normalize(plan) == plan
    assert "wall" not in normalize({"theme": "house"})


def test_a_door_with_no_structure_is_nothing_and_no_complaint():
    c = checker()
    assert c.check({"op": "door", "id": "front"}) is None and c.problem is None
    assert c.check({"op": "spawn", "asset": "chair", "room": "kitchen"})["asset"] == "chair"


def test_an_interior_is_the_shape_of_the_thing_it_is():
    """A cockpit, a cabin, a hangar, a cupboard: none of them is a 6 by 8 dungeon cell with a corridor."""
    plan = normalize({"id": "jet", "halls": False, "windows": True, "altitude": 60, "ceiling": "vault", "enter": "cockpit",
                      "rooms": [{"id": "cabin", "size": [4, 18], "height": 2.4, "windows": ["east", "west", "up"]},
                                {"id": "cockpit", "size": [3, 2.5], "door": False}]})
    cabin, cockpit = plan["rooms"]
    assert cabin["size"] == [4, 2.4, 18] and cockpit["size"] == [3, 3, 2.5]
    assert cabin["windows"] == ["east", "west"]
    assert cockpit["windows"] == ["north", "east", "west"], "every outside wall, and never the one with the doorway in it"
    assert plan["doors"] == [], "nothing opens onto a drop, and the cockpit has an open doorway"
    assert plan["altitude"] == 60 and plan["ceiling"] == "vault" and plan["halls"] is False
    assert plan["enter"] and plan["entry"] == "cockpit"
    # wall to wall: only the thickness of the wall between them, and it is lower than the taller room
    corridor = plan["zones"][2]
    assert corridor["size"] == [2, 2.4, 0.4]
    assert abs((cockpit["center"][2] - cabin["center"][2]) - (18 + 2.5) / 2 - 0.4) < 1e-6
    assert normalize(plan) == plan
    # a first-version client is sent none of it
    old = normalize({"halls": False, "windows": True, "altitude": 60, "rooms": [{"size": [3, 3]}]}, wide=False)
    assert "windows" not in old["rooms"][0] and "altitude" not in old and old["rooms"][0]["size"] == [4, 3, 4]
    assert [d["id"] for d in old["doors"]] == ["interior_exit"]


def test_on_the_ground_there_is_a_way_out_unless_told_otherwise():
    assert [d["id"] for d in normalize({"id": "hut", "rooms": [{"id": "a"}]})["doors"]] == ["hut_exit"]
    assert normalize({"id": "sub", "exit": False, "rooms": [{"id": "a"}]})["doors"] == []
    assert len(normalize({"id": "tree", "altitude": 9, "exit": True, "rooms": [{"id": "a"}]})["doors"]) == 1


def test_many_of_one_thing_in_a_room_are_arranged_there():
    c = checker([10, 20, 90])
    c.check({"op": "structure", "id": "school", "rooms": [{"id": "hallway"}, {"id": "room_a", "size": [8, 8]}]})
    desks = c.check({"op": "scatter", "id": "desks", "asset": "table", "count": 12, "room": "room_a", "arrange": "rows",
                     "face": "south", "area": "front", "radius": [2, 4]})
    assert desks["room"] == "room_a" and desks["arrange"] == "rows" and desks["face"] == "south"
    assert "frame" not in desks and "area" not in desks and "radius" not in desks
    chairs = c.check({"op": "scatter", "asset": "chair", "count": 12, "room": "room a", "arrange": "rows", "at": [0, 0, -0.7], "gap": 0.5})
    assert chairs["room"] == "room_a" and chairs["at"] == [0, 0, -0.7] and chairs["gap"] == 0.5
    # the model forgets the room: a scatter whose own id speaks of one goes there, and one that does not is left alone
    assert c.check({"op": "scatter", "id": "room_a_lockers", "asset": "bookshelf", "count": 6})["room"] == "room_a"
    assert "room" not in c.check({"op": "scatter", "id": "clouds", "asset": "cloud", "count": 6, "area": "sky"})
    assert "room" not in c.check({"op": "scatter", "id": "students", "asset": "child", "count": 6})
    assert reframe(desks, [30, 40, 180]) == desks
    c.check({"op": "structure", "id": "other"})
    assert set(c.world.things) == {"clouds", "students"}, "what furnished the old interior goes with it"


def test_rows_in_the_open_and_what_a_first_version_client_is_sent():
    c = checker([0, 0, 0])
    blocks = c.check({"op": "scatter", "asset": "office_block", "count": 12, "arrange": "rows", "gap": 14})
    assert blocks["arrange"] == "rows" and blocks["gap"] == 14 and "room" not in blocks
    assert "arrange" not in c.check({"op": "scatter", "asset": "office_block", "count": 12, "arrange": "walls"}), "walls need a room"
    old = Checker(CATALOG, WorldState(), None, structures=True, wide=False)
    old.check({"op": "structure", "id": "keep"})
    sent = old.check({"op": "scatter", "asset": "table", "count": 4, "room": "entry", "arrange": "rows"})
    assert "room" not in sent and "arrange" not in sent


CLUB = {"id": "club", "theme": "house", "wall": "#C8C4BC", "floor": "#8A8478", "light": "#FFF4E0", "brightness": 0.5, "rooms": [
    {"id": "library", "size": [6, 8], "wall": "#7A4A2A", "floor": "#4A2A1A", "light": "#FFA050", "brightness": 0.35},
    {"id": "passage", "size": [3, 4], "door": False},
    {"id": "observatory", "size": [8, 8], "door": False, "wall": "#24406A", "floor": "#1A2A4A", "light": "#60A0FF", "brightness": 0.2}]}


def test_a_room_may_look_like_no_other():
    c = checker()
    plan = c.check({"op": "structure", **CLUB})
    library, passage, observatory = plan["rooms"]
    own = ("wall", "floor", "light", "brightness")
    for room, asked in ((library, CLUB["rooms"][0]), (observatory, CLUB["rooms"][2])):
        assert {key: room[key] for key in own} == {key: asked[key] for key in own}
    for zone in (passage, *plan["zones"][3:]):
        assert not any(key in zone for key in own), "what a room does not say is the interior's to say, and so are the ways between"
    assert {key: plan[key] for key in own} == {key: CLUB[key] for key in own}
    assert [z for z in plan["zones"] if z["id"] in ("library", "observatory")] == [library, observatory], "the headset builds from the zones"
    assert normalize(plan) == {k: v for k, v in plan.items() if k != "op"}, "written back, it is as it was"
    assert '"wall":"#24406A"' in c.world.render(), "and whoever is asked to change it is shown it"


def test_what_is_no_colour_leaves_a_room_as_the_interior_is():
    odd = {"wall": "bluish", "floor": 7, "light": ["#FFFFFF"], "brightness": "dim"}
    plan = normalize({**CLUB, "rooms": [{"id": "library", "size": [6, 8], **odd}, {"id": "attic", "size": [6, 8], **odd, "wall": "#abc", "brightness": 9}]})
    assert plan["rooms"][0].keys() == {"id", "center", "size", "openings"}
    assert plan["rooms"][1]["wall"] == "#AABBCC" and plan["rooms"][1]["brightness"] == 1 and "floor" not in plan["rooms"][1]
    # and all of one house is as a headset of the first version knows it
    assert all(room.keys() == {"id", "center", "size", "openings"} for room in normalize(CLUB, wide=False)["zones"])


GROUND = {size: {"op": "terrain", "type": "flat", "height": 0.1, "size": size} for size in ("normal", "wide")}

# title -> where the user stands, and what is written: each is sent to a headset that has nothing yet
SENT = {
    "a small lobby and two large wings": (None, [LOBBY]),
    "a small lobby and two large wings, no halls": (None, [{**LOBBY, "halls": False}]),
    "four unequal wings": ([12, -20, 40], [{**UNEQUAL, "theme": "house"}]),
    "four unequal wings, no halls": (None, [{**UNEQUAL, "halls": False}]),
    "eight long rooms": (None, [GROUND["normal"], {**ROW, "theme": "dungeon"}]),
    "eight long rooms by the edge": (NEAR_NORMAL, [GROUND["normal"], {**ROW, "at": [10, 0, 20], "rot_y": 35, "enter": True}]),
    "eight long rooms on wide ground": (None, [GROUND["wide"], {**ROW, "theme": "dungeon"}]),
    "eight long rooms by the edge of wide ground": (NEAR_WIDE, [GROUND["wide"], {**ROW, "theme": "house", "at": [10, 0, 20], "rot_y": 35, "enter": True}]),
    "a library and an observatory": (None, [CLUB]),
}


def kept():
    lines = []
    for title, (frame, written) in SENT.items():
        c = Checker(CATALOG, WorldState(), frame, structures=True, play=True)
        lines += ["# " + title, *(json.dumps(c.check({"op": "structure", **raw}), separators=(",", ":")) for raw in written)]
    return "\n".join(lines) + "\n"


def test_unity_walks_through_the_rooms_that_are_sent_today():
    assert KEPT.read_text(encoding="utf-8") == kept(), "python tests/test_structures.py writes it again"


if __name__ == "__main__":
    KEPT.write_text(kept(), encoding="utf-8")
