"""Guns that aim: a turret's parts are worked out from however the model wrote them."""

import json
from pathlib import Path

from imagine.catalog import Catalog
from imagine.language import Checker, WorldState

ROOT = Path(__file__).resolve().parents[2]
CATALOG = Catalog.load(ROOT / "shared" / "catalog.json")
HULL = {"shape": "cube", "id": "hull", "position": [0, 0.8, 0], "scale": [3, 0.8, 6]}
DOME = {"shape": "cube", "role": "turret", "position": [0, 1.5, 0], "scale": [2, 0.6, 2.4]}
GUN = {"shape": "cylinder", "role": "gun", "position": [0, 1.5, 2.6], "rotation": [90, 0, 0], "scale": [0.2, 3.2, 0.2]}


def make(*parts, play=True, **more):
    checker = Checker(CATALOG, WorldState(), structures=True, wide=True, play=play)
    return checker.check({"op": "make", "name": "tank", "kind": "vehicle", "fires": {"sound": "boom"}, "parts": [dict(p) for p in parts], **more})


def of(part):
    return part.get("role"), part.get("turret")


def test_guns_and_what_sits_on_a_turret_go_with_it():
    brake = {"shape": "cylinder", "position": [0, 1.5, 4.2], "rotation": [90, 0, 0], "scale": [0.3, 0.3, 0.3]}
    hatch = {"shape": "cylinder", "position": [0.4, 1.85, -0.3], "scale": [0.6, 0.15, 0.6]}
    antenna = {"shape": "cylinder", "position": [0, 1.4, -2.5], "scale": [0.05, 1.5, 0.05]}
    bow = {"shape": "cylinder", "role": "gun", "position": [0.8, 0.8, 3.2], "rotation": [90, 0, 0], "scale": [0.1, 0.8, 0.1]}
    hull, dome, gun, brake, hatch, antenna, bow = make(HULL, DOME, GUN, brake, hatch, antenna, bow)["parts"]
    assert of(hull) == (None, None) and of(antenna) == (None, None), "what stands on the hull stays with it"
    assert of(dome) == ("turret", "main") and of(gun) == ("gun", "main")
    assert of(brake) == ("gun", "main"), "the end of the barrel tilts with the barrel"
    assert of(hatch) == (None, "main")
    assert of(bow) == ("gun", None), "a gun in the hull is not the turret's"


def test_a_gun_can_be_kept_fixed_and_a_child_follows_its_parent():
    assert of(make(HULL, DOME, {**GUN, "turret": "none"})["parts"][2]) == ("gun", None)
    child = {"shape": "cylinder", "role": "gun", "parent": "top", "position": [0, 0, 2.6], "rotation": [90, 0, 0], "scale": [0.2, 3, 0.2]}
    out = make(HULL, {**DOME, "id": "top"}, child)
    assert of(out["parts"][2]) == ("gun", "main")


def test_turrets_apart_are_different_turrets():
    def moved(part, z):
        return {**part, "position": [part["position"][0], part["position"][1], part["position"][2] + z]}
    out = make({**HULL, "scale": [6, 1, 30]}, moved(DOME, 10), moved(GUN, 10), moved(DOME, -2), moved(GUN, -2))
    assert [p.get("turret") for p in out["parts"]] == [None, "main", "main", "main_2", "main_2"]
    out = make(HULL, {**DOME, "turret": "Fore"}, GUN)
    assert [p.get("turret") for p in out["parts"]] == [None, "fore", "fore"]


def test_sloppy_ways_of_saying_it():
    plain = {k: v for k, v in GUN.items() if k != "role"}
    assert of(make(HULL, DOME, plain)["parts"][2]) == ("gun", "main"), "nobody said which part is the gun"
    assert of(make(HULL, DOME, {**plain, "role": "turret"})["parts"][2]) == ("gun", "main")
    assert of(make(HULL, DOME, {**plain, "role": "barrel"})["parts"][2]) == ("gun", "main")
    unroled = {k: v for k, v in DOME.items() if k != "role"}
    assert of(make(HULL, {**unroled, "id": "turret"}, GUN)["parts"][1]) == ("turret", "main")
    assert of(make(HULL, {**unroled, "turret": True}, GUN)["parts"][1]) == ("turret", "main")
    assert of(make(HULL, {**plain, "role": "turret"})["parts"][1]) == ("gun", None), "one long part called a turret is a gun"


def test_an_emplacement_shoots_and_is_sat_in():
    out = make(DOME, GUN, kind="thing", fires=None)
    assert out["kind"] == "vehicle" and out["fires"]["speed"] == 60 and "grip" not in out
    assert "fires" not in make(DOME, GUN, fires=False)
    held = make(DOME, GUN, kind="tool")
    assert held["kind"] == "tool" and all("turret" not in p and p.get("role") != "turret" for p in held["parts"])
    crane = make(HULL, DOME, {"shape": "cube", "position": [0, 2, 4], "scale": [0.3, 0.3, 8]}, fires=None)
    assert "fires" not in crane and of(crane["parts"][2]) == (None, None), "a crane is not given a gun"


def test_what_has_no_turret_is_left_as_it_was():
    out = make(HULL, GUN)
    assert of(out["parts"][1]) == ("gun", None)
    castle = make({**HULL, "id": "turret_1"}, kind="thing", fires=None)
    assert castle["kind"] == "thing" and "role" not in castle["parts"][0]
    old = make(HULL, DOME, GUN, play=False)
    assert all("role" not in p and "turret" not in p for p in old["parts"]), "an older headset is told nothing of it"


def test_nonsense_costs_nothing():
    out = make(DOME, {"shape": "tube", "role": "gun", "turret": 7, "points": "x"}, {"shape": "lathe", "role": "turret", "turret": {}, "profile": [[0, 0]]},
               {"shape": "cube", "role": "turret", "id": "a", "parent": "b"}, {"shape": "cube", "id": "b", "parent": "a"})
    assert len(out["parts"]) == 5


def test_the_library_tank_is_written_as_the_checker_would_have_it():
    rows = json.loads((ROOT / "client/Assets/ImagineVR/Resources/LibraryV3.json").read_text(encoding="utf-8"))
    tank = next(row for row in rows if row["id"] == "tank")
    want = [of(p) for p in tank["parts"]]
    assert ("gun", "main") in want and ("turret", "main") in want
    checked = make(*tank["parts"], fires=tank["fires"])
    assert [of(p) for p in checked["parts"]] == want
