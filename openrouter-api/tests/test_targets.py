"""What a `modify` changes is what the headset changes: shared/target-cases.json is played here and in TargetTests.cs."""

import json
from pathlib import Path

import pytest

from imagine import saves, targets
from imagine.catalog import Catalog
from imagine.language import Checker, WorldState
from imagine.session import Session

SHARED = Path(__file__).resolve().parents[2] / "shared"
CATALOG = Catalog.load(SHARED / "catalog.json")
TABLE = json.loads((SHARED / "target-cases.json").read_text(encoding="utf-8"))
RED = "#FF0000"


@pytest.mark.parametrize("name,want", TABLE["meant"].items())
def test_the_asset_a_name_stands_for(name, want):
    assert targets.library_of(CATALOG).meant(name) == want


def test_what_a_name_was_found_to_be_is_not_remembered_past_what_has_been_made():
    library = targets.Library(CATALOG)
    for _ in range(2):
        assert library.find("glorbnax", {"big_glorbnax": {}}) == "big_glorbnax" and library.find("glorbnax") is None
        assert library.find("quilted street lamp") == library.find("quilted street lamp", {"big_glorbnax": {}}) == "street_lamp"


@pytest.mark.parametrize("case", TABLE["cases"], ids=lambda case: case["why"])
def test_a_modify_changes_what_the_headset_changes(case):
    world = WorldState(CATALOG)
    for stmt in case["world"]:
        world.apply(stmt)
    before = set(world.things)
    world.apply({"op": "modify", "tint": RED, **case["modify"]})
    assert {key for key, thing in world.things.items() if thing.get("tint") == RED} == set(case["changed"])
    assert before - set(world.things) == set(case.get("gone", []))
    for key, fields in case.get("after", {}).items():
        assert {name: world.things[key].get(name) for name in fields} == fields, key


def test_the_next_prompt_shows_every_member_changed():
    world = WorldState()
    c = Checker(CATALOG, world, play=True)
    for n in (1, 2):
        c.check({"op": "spawn", "id": f"pins_{n}", "asset": "bowling_pin", "at": [n, 0, 5]})
    assert c.check({"op": "modify", "id": "pins", "tint": RED}) == {"op": "modify", "id": "pins", "tint": RED}
    shown = [json.loads(line) for line in world.render().split("\n")]
    assert [(s["id"], s["tint"]) for s in shown] == [("pins_1", RED), ("pins_2", RED)]


def test_what_they_ride_is_tuned_and_never_a_thing_of_that_name():
    world = WorldState()
    c = Checker(CATALOG, world, play=True)
    c.check({"op": "spawn", "id": "ride", "asset": "car", "at": [0, 0, 5]})
    c.check({"op": "modify", "id": "ride", "tint": RED})
    assert "tint" not in world.things["ride"]
    c.check({"op": "ride", "asset": "car"})
    c.check({"op": "modify", "id": "ride", "grip": 0.2})
    assert world.globals["ride"]["grip"] == 0.2 and "grip" not in world.things["ride"]


def test_a_restored_place_finds_things_by_name_too():
    session = Session("s")
    lines = [{"op": "spawn", "id": "bob", "asset": "zombie"}, {"op": "modify", "id": "zombies", "tint": RED}]
    assert saves.restore(session, "\n".join(map(json.dumps, lines)).encode(), CATALOG) == 2
    assert session.world.things["bob"]["tint"] == RED


def test_a_scatter_of_no_said_size_resized_twice_is_the_size_last_asked_for():
    thing = {"op": "scatter", "asset": "pine"}
    thing["scale"] = targets.resized(thing, 2)
    thing["scale"] = targets.resized(thing, 3)
    assert thing["scale"] == [2.4, 3.75]
