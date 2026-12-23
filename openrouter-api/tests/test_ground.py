"""What the server remembers of the ground when a turn changes something about it: the same as the headset does."""
import json

import pytest

from imagine.language import Checker, WorldState
from tests.test_frames import AWAY, CATALOG

HILLS = {"op": "terrain", "type": "hills", "material": "grass", "seed": 77, "features": ["pond", "path"], "size": "wide", "tint": "#FFDDDD",
         "regions": [{"at": [0, 20], "material": "sand", "size": [12, 8], "rot_y": 30, "height": 1.5}]}


def ground(*said, frame=AWAY) -> dict:
    world = WorldState(CATALOG)
    for n, raw in enumerate(said):
        checker = Checker(CATALOG, world, frame=frame if n == 0 else None, play=True)
        checker.check(json.loads(json.dumps(raw)))
    return world.globals["terrain"]


@pytest.mark.parametrize("again", [{"type": "hills"}, {}])
def test_snow_on_the_same_hills_changes_the_snow_and_nothing_else(again):
    was, now = ground(HILLS), ground(HILLS, {"op": "terrain", **again, "material": "snow"})
    assert now == {**was, "material": "snow"}
    assert now["frame"] == was["frame"] and now["regions"] == was["regions"] and now["seed"] == 77


def test_what_is_said_of_the_same_hills_replaces_what_was():
    now = ground(HILLS, {"op": "terrain", "type": "hills", "seed": 5, "regions": [{"at": [0, 9], "material": "dirt", "radius": 4}]})
    assert now["seed"] == 5 and [region["material"] for region in now["regions"]] == ["dirt"]
    assert "frame" not in now, "these were said from where the user started"
    assert not ground(HILLS, {"op": "terrain", "regions": []})["regions"], "none at all"
    assert ground(HILLS, {"op": "terrain", "material": "snow", "regions": ["mud"]})["regions"], "nothing that can be read is not none"


@pytest.mark.parametrize("before", [[], [{"op": "clear"}]])
def test_other_ground_has_nothing_of_what_was_there(before):
    kind = "hills" if before else "dunes"
    now = ground(HILLS, *before, {"op": "terrain", "type": kind, "material": "sand"})
    assert not now.keys() & {"seed", "features", "regions", "frame", "tint"}
    assert now.get("size") == (None if before else "wide"), "other ground in the same place is as big"
