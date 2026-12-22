"""`joint`: what is repaired, who is sent it, what the server remembers and when the model is told of it."""

import json
from pathlib import Path

from imagine import config
from imagine.catalog import Catalog
from imagine.language import Checker, WorldState
from imagine.prompts import Prompts
from imagine.router import modules_for

CATALOG = Catalog.load(Path(__file__).resolve().parents[2] / "shared" / "catalog.json")


def checker(**kw):
    return Checker(CATALOG, WorldState(), **{"play": True, **kw})


def test_a_joint_is_repaired_and_never_refused_for_a_bad_field():
    out = checker().check({"op": "joint", "kind": "Chain", "a": "Ball", "to": [0, 5, 8], "length": "900", "strength": "weak",
                           "motor": 5, "axis": "sideways"})
    assert out["kind"] == "rope" and out["a"] == "ball" and out["to"] == [0, 5, 8]
    assert out["length"] == 200 and out["strength"] == 150 and out["id"].startswith("joint_")
    assert "motor" not in out and "axis" not in out


def test_the_kind_may_be_the_op_and_a_hinge_keeps_its_rest_inside_its_limits():
    out = checker().check({"op": "hinge", "id": "door", "a": "plank", "axis": "up", "limits": [20, 90], "motor": True, "loop": True})
    assert out["op"] == "joint" and out["kind"] == "hinge" and out["axis"] == "y"
    assert out["limits"] == [0.0, 90] and out["motor"] == 90 and out["loop"] is True
    assert checker().check({"op": "slider", "a": "lift", "limits": 3})["limits"] == [0.0, 3]


def test_a_joint_with_nothing_to_join_and_an_older_headset_get_nothing():
    assert checker().check({"op": "joint", "to": [0, 1, 2]}) is None
    assert checker(play=False).check({"op": "joint", "a": "ball"}) is None
    assert checker().check({"op": "weld", "to": "crate"})["a"] == "crate"


def test_it_goes_when_it_or_either_end_is_removed_and_on_clear():
    for gone in ("j", "ball", "crane"):
        c = checker()
        c.check({"op": "joint", "id": "j", "a": "ball", "to": "crane"})
        assert "joint:j" in c.world.extras
        c.check({"op": "remove", "id": gone})
        assert "joint:j" not in c.world.extras, gone
    c.check({"op": "joint", "id": "j", "a": "ball"})
    c.check({"op": "clear"})
    assert not c.world.extras


def test_it_does_not_take_the_name_of_a_thing():
    c = checker()
    c.check({"op": "spawn", "id": "ball", "asset": "sphere"})
    assert c.check({"op": "joint", "id": "ball", "kind": "rope", "a": "ball"})["id"] == "ball_rope"


def test_points_are_remembered_as_the_user_now_sees_them():
    c = checker(frame=[10, 0, 90])
    out = c.check({"op": "joint", "id": "j", "a": "ball", "to": [0, 5, 3]})
    assert out["frame"] == [10, 0, 90]
    seen = lambda frame: json.loads(c.world.render(frame))["to"]
    assert seen([10, 0, 90]) == [0, 5, 3]
    assert seen(None) == [13, 5, 0], "from the middle of the world, facing +Z"


def test_a_snap_is_an_event_and_a_rule_may_cut_a_joint():
    out = checker().check({"op": "when", "event": "snapped", "target": "j", "do": [{"act": "remove", "target": "j2"}]})
    assert out["event"] == "snap" and out["do"] == [{"act": "remove", "target": "j2"}]


def test_the_model_is_told_of_joints_only_when_they_are_wanted():
    prompts = Prompts.load(config.PROMPT_PATH, config.PROMPTS_DIR, CATALOG)
    assert len(prompts.sections["joints"]) < 1500
    assert "joints" in modules_for("build me a drawbridge")
    assert "joints" not in modules_for("make it night") and "joints" not in modules_for("take me bowling")
    world = WorldState()
    world.apply({"op": "joint", "id": "j", "kind": "rope", "a": "ball"})
    assert "joints" in modules_for("faster", world)
    assert "# Joints" in prompts.director(modules_for("a swing"))
