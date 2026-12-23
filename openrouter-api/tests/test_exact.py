"""Exact changes to what already stands (exact.py): what is taken off a thing, what is moved by so much, what is put on something, and what is lined up."""

import json

import pytest

from imagine import exact, feedback, language, policy
from imagine.language import Checker, WorldState
from imagine.names import renamed
from imagine.router import modules_for
from imagine.saves import restore
from imagine.session import Session
from imagine.waiting import Waiting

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


# ---------------------------------------------------------------------------- #193: put on something

TABLE = {"op": "spawn", "id": "table", "asset": "table", "at": [-3, 0, 4], "scale": 2, "rot_y": 30, "solid": True}
MUG = {"op": "spawn", "id": "mug", "asset": "mug", "on": "table"}


def test_a_thing_is_put_on_the_one_that_is_named_and_nowhere_else_is_said():
    c = checker(TABLE)
    out = c.check({**MUG, "offset": [0.3, 5, -0.1], "at": [0, 0, 0], "place": "front", "repeat": 3, "step": [1, 0, 0], "rot_y": 15})
    assert out == {"op": "spawn", "id": "mug", "asset": "mug", "on": "table", "offset": [0.3, 0, -0.1], "rot_y": 15}
    assert checker(TABLE).check({**MUG, "offset": [0.3, -0.1]})["offset"] == [0.3, 0, -0.1]
    assert "offset" not in checker(TABLE).check({**MUG, "offset": "left"})
    # by the name of what it is, too; and in the room that is in
    c = checker({"op": "structure", "id": "place", "rooms": [{"id": "hall", "size": [10, 10]}]}, {**TABLE, "id": "dining", "room": "hall", "at": [1, 0, 1]})
    assert c.check(MUG)["on"] == "dining" and c.world.things["mug"]["room"] == "hall"


def test_it_is_told_as_standing_on_that_wherever_the_user_goes():
    c = checker(TABLE, {**MUG, "offset": [0.3, 0, 0], "rot_y": 15})
    for frame in (None, [4, 4, 90]):
        assert '"on":"table","offset":[0.3,0.0,0.0]}' in c.world.render(frame).replace('"rot_y":15.0,', "") and '"rot_y":15.0' in c.world.render(frame)
    c.world.came["thing:mug"] = feedback.Came("placed", at=(-2.7, 1.5, 4.0))       # the headset has found the top
    line = next(line for line in c.world.render([-3, 4, 90]).splitlines() if '"id":"mug"' in line)
    assert '"at":[0.0,1.5,0.3]' in line and '"on":"table"' in line and '"rot_y":15.0' in line
    # that is moved, and what was heard of the mug is no longer so
    c.check({"op": "modify", "id": "table", "move": [1, 0, 0]})
    assert "thing:mug" not in c.world.came and c.world.things["mug"]["on"] == "table"


def test_what_is_taken_off_the_table_by_a_move_stands_by_itself():
    c = checker(TABLE, {**MUG, "rot_y": 15})
    was = exact.heading(c.world, c.world.things["mug"])
    c.world.came["thing:mug"] = feedback.Came("placed", at=(-3.0, 1.5, 4.0))
    c.check({"op": "modify", "id": "mug", "move": [0.5, 0, 0]})
    thing = c.world.things["mug"]
    assert thing["at"] == pytest.approx([-2.5, 1.5, 4]) and not {"on", "offset"} & thing.keys()
    assert exact.heading(c.world, thing) % 360 == pytest.approx(was % 360, abs=0.01)


@pytest.mark.parametrize("there, why", [
    ([], "nothing called table"),
    ([{**TABLE, "id": "table_1"}, {**TABLE, "id": "table_2"}], "2 things go by that name"),
    ([{**TABLE, "repeat": 3, "step": [3, 0, 0]}], "3 things put there together"),
    ([{**TABLE, "path": [[0, 0, 5], [9, 0, 5]]}], "moves by itself"),
    ([{**TABLE, "asset": "cube", "physics": True}], "it is loose"),
])
def test_what_cannot_be_stood_on_is_explained_and_nothing_is_put_anywhere(there, why):
    c = checker(*there)
    assert c.check(MUG) is None and why in c.problem and "mug" not in c.world.things


def test_whoever_walks_about_is_put_on_nothing():
    for alive in ({"persona": "A baker."}, {"behavior": "wander"}):
        c = checker(TABLE)
        assert c.check({**MUG, "asset": "person", **alive}) is None and "stands on the ground" in c.problem
    assert checker(TABLE).check({**MUG, "behavior": "still"})["on"] == "table"


def test_nothing_stands_on_itself():
    c = checker(TABLE, MUG)
    assert c.check({**TABLE, "on": "mug"}) is None and "standing on it already" in c.problem
    assert c.check({**MUG, "on": "mug"}) is None


def test_what_is_loose_has_a_body_to_lie_on():
    c = checker({**TABLE, "solid": False}, {**MUG, "physics": True})
    assert c.world.things["table"]["solid"] is True
    assert "solid" not in checker({**TABLE, "solid": False}, MUG).world.things["table"]


def test_what_goes_on_something_that_is_still_being_made_waits_for_it():
    waiting, who = Waiting(("director", "")), ("director", "")
    waiting.add(who, "spawn", {"op": "spawn", "id": "workbench", "asset": "workbench"}, "workbench")
    assert waiting.holds(who, "spawn", {**MUG, "on": "Workbench"})
    assert not waiting.holds(who, "spawn", {**MUG, "id": "workbench_lamp", "on": "table"}) and not waiting.holds(who, "spawn", {"op": "spawn", "id": "tree", "asset": "tree"})


def test_what_stands_on_something_is_kept_through_a_save_and_a_damaged_one_is_read_too():
    session = Session("s")
    lines = [TABLE, {**MUG, "offset": [0.3, 0, 0]}, {**MUG, "id": "a", "on": "b"}, {**MUG, "id": "b", "on": "a"}, {**MUG, "id": "c", "on": "gone"}]
    assert restore(session, "\n".join(map(json.dumps, lines)).encode(), CATALOG) == 5
    assert '"on":"table","offset":[0.3,0,0]' in session.world.render([1, 2, 30])
    session.world.apply({"op": "modify", "id": "a", "move": [1, 0, 0]})
    assert "at" in session.world.things["a"]


def test_the_builder_is_told_how_to_put_things_on_things_and_an_older_headset_is_sent_a_place(monkeypatch):
    asked = "a table with a mug on it"
    _, calls, _ = run(monkeypatch, {"director": [SAY]}, text=asked, capabilities=NEW)
    assert '"on":"table"' in calls[0]["system"]
    _, calls, _ = run(monkeypatch, {"director": [SAY]}, text=asked, capabilities=NEW.replace("edits-v1,", ""))
    assert '"on":"table"' not in calls[0]["system"]
    old = checker(TABLE, exactly=False).check({**MUG, "at": [0, 0.8, 2]})
    assert old == {"op": "spawn", "id": "mug", "asset": "mug", "at": [0, 0.8, 2]}


# ---------------------------------------------------------------------------- #195: a row, evenly spaced

ROW = [{"op": "spawn", "id": f"stand_{i}", "asset": "cube", "at": [i * 2, 0, i], "scale": [1 + i / 4, 1, 1], "solid": True} for i in range(1, 6)]
IDS = [stand["id"] for stand in ROW]


def test_things_are_lined_up_in_the_order_they_are_named():
    c = checker(*ROW)
    before, edits = {name: dict(thing) for name, thing in c.world.things.items()}, dict(c.world.edits)
    assert c.check({"op": "arrange", "ids": ["stand_1", "Stand 4", "stand_2", "stand_5"], "gap": 2}) == {"op": "arrange", "ids": ["stand_1", "stand_4", "stand_2", "stand_5"]}
    assert c.check({"op": "align", "ids": IDS})["op"] == "arrange"
    assert c.world.things == before, "where they came to is the headset's to say"
    assert all(c.world.edits[name] > edits[name] for name in IDS), "and they are what was changed last"


@pytest.mark.parametrize("ids, there, why", [
    (["stand_1", "stand_2"], [], "a first, a last and something between"),
    (None, [], "a first, a last and something between"),
    (["stand_1", "bench", "stand_5"], [], "bench: there is nothing called bench"),
    (["stand_1", "stand_2", "stand_1"], [], "stand 1: it was named twice"),
    (["stand_1", "stand", "stand_5"], [], "stand: 5 things go by that name"),
    (["stand_1", "bus", "stand_5"], [{"op": "spawn", "id": "bus", "asset": "bus", "path": [[0, 0, 5], [9, 0, 5]]}], "bus: it moves by itself"),
    (["stand_1", "box", "stand_5"], [{"op": "spawn", "id": "box", "asset": "crate", "physics": True}], "box: it is loose"),
    (["stand_1", "stand_3", "stand_5"], [{"op": "joint", "id": "j", "kind": "rope", "a": "bucket", "to": "stand_3"}], "stand 3: something is joined to it"),
])
def test_a_row_that_cannot_be_is_explained_and_nothing_is_sent(ids, there, why):
    c = checker(*ROW, *there)
    assert c.check({"op": "arrange", "ids": ids}) is None and why in c.problem and c.problem.startswith("Nothing was lined up")


def test_where_a_row_came_to_is_what_the_next_prompt_says(monkeypatch):
    session = Session("s")
    c = Checker(CATALOG, session.world, play=True, exactly=True)
    for stand in ROW:
        c.check(stand)
    session.world.source.update((f"thing:{name}", (1, i)) for i, name in enumerate(IDS))
    run(monkeypatch, {"director": [{"op": "arrange", "ids": IDS}, SAY]}, text="space the stands evenly", session=session, capabilities=NEW, outcomes='{"turn":2,"played":[1,9],"of":[]}')
    outcomes = {"turn": 3, "played": [2, 9], "of": [{"k": "thing:stand_3", "by": [1, 2], "did": "placed", "at": [5.8, 0, 2.9], "rot": 0}]}
    _, calls, _ = run(monkeypatch, {"director": [SAY]}, text="line them up again", session=session, capabilities=NEW, outcomes=json.dumps(outcomes))
    assert '"at":[5.8,0.0,2.9]' in calls[0]["content"] and '"op":"arrange","ids":["stand_1"' in calls[0]["system"]
    outcomes = {"turn": 4, "played": [2, 9], "of": [{"k": "arrange:", "by": [2, 1], "did": "failed", "why": "they need 2 m more between the first and the last"}]}
    session.heard = 2
    _, calls, _ = run(monkeypatch, {"director": [SAY]}, text="and?", session=session, capabilities=NEW, outcomes=json.dumps(outcomes))
    assert "your last arrange failed on the headset: they need 2 m more" in calls[0]["content"]


def test_a_row_waits_for_what_is_still_being_made_and_is_the_directors_to_ask_for():
    waiting, who = Waiting(("director", "")), ("director", "")
    waiting.add(who, "spawn", {"op": "spawn", "id": "stand_9", "asset": "stall"}, "stall")
    assert waiting.holds(who, "arrange", {"op": "arrange", "ids": ["stand_1", "stand_9", "stand_5"]})
    assert not waiting.holds(who, "arrange", {"op": "arrange", "ids": ["post_1", "post_2", "post_3"]})
    assert not policy.may_write("detail", "arrange", WorldState()) and policy.may_write("director", "arrange", WorldState())
    assert renamed({"op": "arrange", "ids": ["a", "b", "c"]}, str, lambda name: "d_" + name, str, str)["ids"] == ["d_a", "d_b", "d_c"]


def test_an_older_headset_is_asked_for_no_row():
    assert checker(*ROW, exactly=False).check({"op": "arrange", "ids": IDS}) is None
