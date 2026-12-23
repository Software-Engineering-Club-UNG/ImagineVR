"""Exact changes to what already stands (exact.py): what is taken off a thing."""

import pytest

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
