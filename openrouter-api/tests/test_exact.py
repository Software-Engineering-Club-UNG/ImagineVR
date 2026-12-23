"""Exact changes to what already stands (exact.py): what is taken off a thing, and what is moved by so much."""

import json

import pytest

from imagine import exact, feedback, language
from imagine.language import Checker, WorldState
from imagine.router import modules_for
from imagine.saves import restore
from imagine.session import Session

from test_fanout import CATALOG, run

NEW = "structures-v1,structures-v2,play-v1,saves-v2,edits-v1,gen-v1"
SHOP = {"op": "spawn", "id": "shop", "asset": "barn", "at": [0, 0, 9], "tint": "#AA3322", "label": "Open", "sign": "BAKERY", "light": "#FFD9A0"}
SAY = {"op": "say", "text": "Done."}


def checker(*lines, frame=None, exactly=True):
    c = Checker(CATALOG, WorldState(), frame, structures=True, wide=True, play=True, exactly=exactly)
    for line in lines:
        assert c.check(line), line
    return c


# ---------------------------------------------------------------------------- #194: a label, a sign, a light

@pytest.mark.parametrize("written, gone", [
    ({"unset": ["light"]}, {"light"}), ({"unset": "sign"}, {"sign"}), ({"unset": ["label", "sign", "light"]}, {"label", "sign", "light"}),
    ({"light": False}, {"light"}), ({"light": "off"}, {"light"}), ({"light": None}, {"light"}), ({"label": ""}, {"label"}), ({"sign": "none"}, {"sign"}),
    ({"label": "", "light": False}, {"label", "light"}), ({"unset": ["light", "health"]}, {"light"}), ({"unset": ["Label"], "tint": "#FFFFFF"}, {"label"})])
def test_what_is_taken_off_goes_as_null_and_is_in_no_later_prompt(written, gone):
    c = checker(SHOP)
    before = dict(c.world.things["shop"])
    out = c.check({"op": "modify", "id": "shop", **written})
    assert {key for key, value in out.items() if value is None} == gone
    kept = {k: v for k, v in before.items() if k not in gone}
    assert c.world.things["shop"] == {**kept, **({"tint": "#FFFFFF"} if "tint" in written else {})}
    said = c.world.render()
    assert all((f'"{key}"' in said) == (key not in gone) for key in ("label", "sign", "light")) and "null" not in said and '"tint"' in said


def test_taking_off_twice_is_harmless_and_it_can_be_put_on_again():
    c = checker(SHOP)
    for _ in range(2):
        assert c.check({"op": "modify", "id": "shop", "unset": ["sign", "light"]}) == {"op": "modify", "id": "shop", "sign": None, "light": None}
    assert not {"sign", "light"} & c.world.things["shop"].keys()
    assert c.check({"op": "modify", "id": "shop", "sign": "BOOKS", "light": True, "unset": ["sign"]})["sign"] == "BOOKS", "given and taken off at once, it is given"
    assert c.world.things["shop"]["sign"] == "BOOKS" and c.world.things["shop"]["light"]["color"] == "#FFD9A0"


@pytest.mark.parametrize("written", [{"unset": ["health"]}, {"unset": ["wobble"]}, {"unset": 7}, {"unset": []}, {"unset": None}, {}])
def test_an_unset_of_something_else_changes_nothing_and_says_so(written):
    c = checker({**SHOP, "health": 5})
    before = dict(c.world.things["shop"])
    assert c.check({"op": "modify", "id": "shop", **written}) is None and "shop" in c.problem
    assert c.world.things["shop"] == before


def test_a_ride_and_an_older_headset_are_sent_no_nulls():
    c = checker(SHOP, {"op": "ride", "asset": "car"})
    assert c.check({"op": "modify", "id": "ride", "speed": 2, "unset": ["light"]}) == {"op": "modify", "id": "ride", "speed": 2.0}
    old = checker(SHOP, exactly=False)
    assert old.check({"op": "modify", "id": "shop", "unset": ["light"], "label": ""}) is None
    assert old.check({"op": "modify", "id": "shop", "tint": "#FFFFFF", "light": False}) == {"op": "modify", "id": "shop", "tint": "#FFFFFF"}
    assert old.world.things["shop"]["light"]


def test_a_saved_place_is_told_again_without_what_was_taken_off():
    session = Session("s")
    lines = '{"op":"spawn","id":"shop","asset":"barn","label":"Open","sign":"BAKERY"}\n{"op":"modify","id":"shop","label":null}\n'
    assert restore(session, lines.encode(), CATALOG) == 2
    assert session.world.things["shop"].get("sign") == "BAKERY" and "label" not in session.world.things["shop"]


def test_a_turn_is_told_how_only_when_it_can_be_played(monkeypatch):
    def turn(capabilities, text="take the sign off the shop"):
        session = Session("s")
        session.world.apply({**SHOP, "light": {"color": "#FFD9A0"}})
        out, calls, _ = run(monkeypatch, {"director": [{"op": "modify", "id": "shop", "unset": ["sign"]}, SAY]}, text=text, session=session, capabilities=capabilities)
        return out, calls[0]["system"], session

    out, system, session = turn(NEW)
    assert '"unset"' in system and "sign" not in session.world.things["shop"]
    assert [s for s in out if s["op"] == "modify"] == [{"op": "modify", "id": "shop", "sign": None}] and out[-1]["outcome"] == "world_changed"
    out, system, session = turn(NEW.replace("edits-v1,", ""))
    assert '"unset"' not in system and session.world.things["shop"]["sign"] == "BAKERY" and out[-1]["outcome"] == "answered"
    assert '"unset"' not in turn(NEW, "make it night")[1]
    assert "exact" not in modules_for("a shop with a sign", WorldState()), "there is nothing yet to take it off"


# ---------------------------------------------------------------------------- #192: moved and turned by so much

SIGN = {"op": "spawn", "id": "sign", "asset": "cube", "at": [2, 0, 6], "scale": [2, 1, 0.1], "solid": True, "label": "Bob"}


def where(c, name="sign"):
    """Where the server has a thing in the world's own metres, and which way it is turned there."""
    thing = exact.standing(c.world, name)
    x, y, z = exact.at(c.world, thing)
    return [x, y, z], ((thing.get("frame") or [0, 0, 0])[2] + language._faces(thing, thing["at"]) + thing.get("rot_y", 0)) % 360


def test_half_a_metre_to_the_left_is_the_users_left_and_twice_is_a_metre():
    c = checker(SIGN)
    c.frame = [5, 3, 90]        # facing along +X, so that left is +Z
    out = c.check({"op": "modify", "id": "sign", "move": [-0.5, 0, 0], "turn": 15})
    assert out == {"op": "modify", "id": "sign", "move": [-0.5, 0, 0], "turn": 15, "frame": [5, 3, 90]}
    at, yaw = where(c)
    assert at == pytest.approx([2, 0, 6.5], abs=0.001) and yaw == pytest.approx(15)
    c.check({"op": "modify", "id": "sign", "move": [-0.5, 0, 0], "turn": 15})
    at, yaw = where(c)
    assert at == pytest.approx([2, 0, 7], abs=0.001) and yaw == pytest.approx(30)
    thing = c.world.things["sign"]
    assert not {"move", "turn", "frame"} & thing.keys() and thing["label"] == "Bob" and thing["solid"]
    # and told as they see it now: four metres off to the left of them and three behind
    assert '"at":[-4.0,0.0,-3.0]' in c.world.render(c.frame) and '"rot_y":-60.0' in c.world.render(c.frame)


def test_what_faces_the_user_goes_on_facing_the_way_it_did():
    c = checker({"op": "spawn", "id": "barn", "asset": "barn", "place": "left", "distance": 9})
    was = language._faces({"asset": "barn"}, [-9, 0, 0]) % 360
    c.check({"op": "modify", "id": "barn", "move": [0, 0.5, 9]})
    at, yaw = where(c, "barn")
    assert at == pytest.approx([-9, 0.5, 9], abs=0.001) and yaw == pytest.approx(was, abs=0.01)
    assert not {"place", "distance"} & c.world.things["barn"].keys()


def test_a_move_starts_from_where_the_headset_has_it_and_then_that_is_forgotten():
    c = checker(SIGN)
    c.world.came["thing:sign"] = feedback.Came("placed", at=(3.0, 0.0, 6.0))      # it had to give way to the user
    c.check({"op": "modify", "id": "sign", "move": [0, 0, 1]})
    assert where(c)[0] == pytest.approx([3, 0, 7]) and "thing:sign" not in c.world.came
    # what the headset says afterwards of where it stands, and how it is turned, is what is told
    c.world.came["thing:sign"] = feedback.Came("placed", at=(3.02, 0.0, 7.01), rot=12.5)
    assert '"at":[3.02,0.0,7.01]' in c.world.render() and '"rot_y":12.5' in c.world.render()


def test_in_a_room_it_moves_the_way_the_user_faces_and_is_measured_as_the_room_is():
    c = checker({"op": "structure", "id": "place", "rooms": [{"id": "hall", "size": [10, 10]}], "rot_y": 90},
                {"op": "spawn", "id": "sign", "asset": "cube", "room": "hall", "at": [1, 0, 2]})
    c.check({"op": "modify", "id": "sign", "move": [0, 0, 1], "turn": 10})      # along the world's z, which is the room's -x
    thing = c.world.things["sign"]
    assert thing["at"] == pytest.approx([0, 0, 2], abs=0.001) and thing["rot_y"] == pytest.approx(10) and thing["room"] == "hall"


@pytest.mark.parametrize("there, why", [
    ([{**SIGN, "id": "sign_1"}, {**SIGN, "id": "sign_2"}], "2 things go by that name (sign_1, sign_2)"),
    ([{**SIGN, "repeat": 3, "step": [3, 0, 0]}], "3 things put there together"),
    ([{"op": "scatter", "id": "sign", "asset": "barrel", "count": 6}], "6 things put there together"),
    ([{**SIGN, "path": [[0, 0, 5], [9, 0, 5]]}], "moves by itself"),
    ([{"op": "spawn", "id": "sign", "asset": "person", "persona": "A baker."}], "moves by itself"),
    ([{"op": "spawn", "id": "sign", "asset": "cow", "behavior": "wander"}], "moves by itself"),
    ([{**SIGN, "motion": "orbit"}], "moves by itself"),
    ([{**SIGN, "physics": True}], "it is loose"),
    ([{"op": "give", "id": "sign", "asset": "sword"}], "to be held"),
    ([SIGN, {"op": "joint", "id": "j", "kind": "rope", "a": "bucket", "to": "sign"}], "joined to it"),
    ([], "nothing called sign"),
])
def test_what_is_not_one_still_thing_is_left_where_it_is_and_the_user_told_why(there, why):
    c = checker(*there)
    before = {name: dict(thing) for name, thing in c.world.things.items()}
    assert c.check({"op": "modify", "id": "sign", "move": [1, 0, 0], "turn": 5}) is None and why in c.problem
    assert c.world.things == before
    if there:       # what else was asked of it is done, and the rest explained
        out = c.check({"op": "modify", "id": "sign", "move": [1, 0, 0], "tint": "#FF0000"})
        assert out == {"op": "modify", "id": "sign", "tint": "#FF0000"} and why in c.remark


def test_no_further_than_the_edge_of_the_place():
    c = checker(SIGN)
    assert c.check({"op": "modify", "id": "sign", "move": [0, 0, 150]}) is None and "past the edge" in c.problem
    assert c.check({"op": "modify", "id": "sign", "move": ["far", 0, 0]}) is None and c.check({"op": "modify", "id": "sign", "move": [0, 0, 0], "turn": 0}) is None
    assert where(c)[0] == [2, 0, 6]
    assert c.check({"op": "modify", "id": "sign", "move": [1, 2]})["move"] == [1, 0, 2], "written as places on the ground are"


def test_what_the_headset_could_not_move_is_told_and_stands_where_it_says(monkeypatch):
    session = Session("s")
    Checker(CATALOG, session.world, play=True, exactly=True).check(SIGN)
    session.world.source["thing:sign"] = (1, 3)
    move = {"op": "modify", "id": "sign", "move": [1, 0, 0]}
    run(monkeypatch, {"director": [move, SAY]}, text="slide the sign right", session=session, capabilities=NEW, outcomes='{"turn":2,"played":[1,9],"of":[]}')
    outcomes = {"turn": 3, "played": [2, 9], "of": [{"k": "modify:sign", "by": [2, 2], "did": "failed", "why": "you are standing there"},
                                                  {"k": "thing:sign", "by": [1, 3], "did": "placed", "at": [2, 0, 6], "rot": 0}]}
    _, calls, _ = run(monkeypatch, {"director": [SAY]}, text="and now?", session=session, capabilities=NEW, outcomes=json.dumps(outcomes))
    assert "you are standing there" in calls[0]["content"] and '"at":[2.0,0.0,6.0]' in calls[0]["content"] and "NOT THERE" not in calls[0]["content"]


def test_the_builder_is_told_how_when_something_is_to_be_moved(monkeypatch):
    session = Session("s")
    Checker(CATALOG, session.world, play=True, exactly=True).check(SIGN)
    _, calls, _ = run(monkeypatch, {"director": [SAY]}, text="nudge the sign to the left", session=session, capabilities=NEW)
    assert '"move":[-0.5,0,0]' in calls[0]["system"]


def test_an_older_headset_is_asked_to_move_nothing():
    old = checker(SIGN, exactly=False)
    assert old.check({"op": "modify", "id": "sign", "move": [1, 0, 0], "turn": 9}) is None and where(old)[0] == [2, 0, 6]
