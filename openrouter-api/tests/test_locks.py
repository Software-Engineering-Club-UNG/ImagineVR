"""What they have locked stays as it is, until they say otherwise (locks.py)."""

import copy
import json

import pytest

from imagine import locks, saves
from imagine.language import Checker
from imagine.session import Session

from test_fanout import CATALOG, NEW, asked, run

LOCKS = NEW + ",edits-v1,locks-v1"
TOWER = {"op": "make", "name": "stone_tower", "kind": "thing", "parts": [{"shape": "cylinder", "scale": [4, 12, 4], "color": "#888888"}]}
# two towers that are the same made asset, a castle of several pieces, a game with a door, and a house with a room to it
PLACE = [
    {"op": "sky", "preset": "day"},
    TOWER,
    {"op": "make", "name": "twin_keep", "kind": "thing", "parts": [{"shape": "asset", "asset": "stone_tower", "at": [-3, 0, 0]}, {"shape": "asset", "asset": "stone_tower", "at": [3, 0, 0]}]},
    {"op": "spawn", "id": "clock_tower", "asset": "stone_tower", "at": [-10, 0, 20]},
    {"op": "spawn", "id": "bell_tower", "asset": "stone_tower", "at": [10, 0, 20]},
    {"op": "spawn", "id": "keep", "asset": "twin_keep", "at": [0, 0, 60]},
    {"op": "spawn", "id": "castle_wall", "asset": "castle_wall", "at": [0, 0, 40]},
    {"op": "spawn", "id": "castle_flag", "asset": "cube", "at": [0, 6, 40]},
    {"op": "structure", "id": "house", "rooms": [{"id": "kitchen", "size": [6, 6]}, {"id": "hall", "size": [6, 6]}]},
    {"op": "spawn", "id": "stove", "asset": "cube", "room": "kitchen", "at": [-2, 0, 2]},
    {"op": "spawn", "id": "button", "asset": "push_button", "room": "kitchen", "at": [2, 1, 2]},
    {"op": "spawn", "id": "chest", "asset": "chest", "at": [3, 0, 5]},
    {"op": "when", "id": "way_in", "event": "press", "target": "button", "do": [{"act": "door", "id": "house_door_1_hall", "state": "open"}, {"act": "modify", "target": "clock_tower", "tint": "#FF0000"}]},
]


def place(*locked):
    session = Session("t")
    checker = Checker(CATALOG, session.world, None, structures=True, wide=True, play=True, gen=True, exactly=True)
    session.told = [stmt for stmt in (checker.check(copy.deepcopy(each)) for each in PLACE) if stmt]
    assert len(session.told) == len(PLACE)
    for name in locked:
        stmt = {"op": "modify", "id": name, "locked": True}
        session.world.apply(stmt)
        session.told.append(stmt)
    return session


def says(monkeypatch, session, text, lines=(), **kwargs):
    kwargs.setdefault("capabilities", LOCKS)
    replies = lines if isinstance(lines, dict) else {"director": list(lines)}
    out, calls, _ = run(monkeypatch, copy.deepcopy(replies), text=text, session=session, **kwargs)
    return [s for s in out if s["op"] not in ("status", "think")], calls


def told(out):
    return " ".join(s["text"] for s in out if s["op"] == "note")


def world_ops(out):
    return [s for s in out if s["op"] not in ("say", "note", "done")]


# ---------------------------------------------------------------------------- locking and unlocking by saying it

def test_a_thing_is_locked_and_unlocked_by_saying_so_without_a_model(monkeypatch):
    session = place()
    out, calls = says(monkeypatch, session, "lock the clock tower")
    assert not calls and world_ops(out) == [{"op": "modify", "id": "clock_tower", "locked": True}]
    assert [s["text"] for s in out if s["op"] == "say"] == ['The clock tower is locked. I\'ll leave it exactly as it is until you say "unlock the clock tower".']
    assert out[-1]["outcome"] == "world_changed" and session.history[-1][0] == "lock the clock tower"
    again, calls = says(monkeypatch, session, "lock the clock tower")
    assert not calls and not world_ops(again) and again[-1]["outcome"] == "answered"

    out, calls = says(monkeypatch, session, "unlock the clock tower")
    assert not calls and world_ops(out) == [{"op": "modify", "id": "clock_tower", "locked": None}] and not session.world.things["clock_tower"].get("locked")
    red = {"op": "modify", "id": "clock_tower", "tint": "#FF0000"}
    out, _ = says(monkeypatch, session, "make the clock tower red", [red])
    assert world_ops(out) == [red], "and the next edit is allowed"


def test_what_is_built_of_several_things_is_locked_by_its_name(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "lock the castle")
    assert [s["id"] for s in world_ops(out)] == ["castle_wall", "castle_flag"], "all that the castle is made of"


def test_the_rest_of_a_request_goes_to_the_model_which_knows_what_is_done(monkeypatch):
    session = place("clock_tower")
    red = {"op": "modify", "id": "clock_tower", "tint": "#FF0000"}
    out, calls = says(monkeypatch, session, "unlock the clock tower and make it red", [red, {"op": "say", "text": "Red it is."}])
    assert [s for s in world_ops(out)] == [{"op": "modify", "id": "clock_tower", "locked": None}, red] and not told(out)
    assert "unlocking is done already, with the clock tower" in calls[0]["content"]


@pytest.mark.parametrize("text", [
    "lock the door", "unlock the chest", "lock the gate when the bell rings", "lock the dragon in the castle", "lock on to the bell tower", "the castle needs a lock",
    "make the castle locked", "is the castle locked?", "lock the unicorn", "lock it", "unlock the castle", "unlock everything", "lock the player in the kitchen",
    "Lock picking game in the castle", "unlock a new level", "lock the keep's treasure away", "put a lock on the castle", "lock the castle with a key", "don't lock the castle",
    'he says "lock the castle"', "lock",
])
def test_what_means_something_else_goes_to_the_model_as_ever(text):
    session = place()
    assert locks.read(text, Checker(CATALOG, session.world, None, play=True)) is None


@pytest.mark.parametrize("text, ids", [
    ("lock the chest as it is", ["chest"]), ("please lock both towers", ["clock_tower", "bell_tower"]), ("lock the clock tower and the castle", ["clock_tower", "castle_wall", "castle_flag"]),
    ("can you lock the bell tower?", ["bell_tower"]), ("lock the castle against changes", ["castle_wall", "castle_flag"]), ("lock the tower", []),
])
def test_what_is_meant_is_locked(text, ids):
    session = place()
    step = locks.read(text, Checker(CATALOG, session.world, None, play=True))
    assert list(step.ids) == ids
    assert ids or "clock tower or the bell tower" in step.say, "of several it asks which"


# ---------------------------------------------------------------------------- what a locked thing is held against

TINT = {"tint": "#FF0000"}
OTHER_TOWER = {**TOWER, "parts": TOWER["parts"] * 2}


@pytest.mark.parametrize("lines, played, over", [
    ([{"op": "modify", "id": "clock_tower", **TINT}], [], False),
    ([{"op": "remove", "id": "clock_tower"}], [], False),
    ([{"op": "spawn", "id": "clock_tower", "asset": "barrel", "at": [0, 0, 5]}], [], False),
    ([{"op": "scatter", "id": "clock_tower", "asset": "barrel", "count": 5, "area": "around"}], [], False),
    ([{"op": "modify", "id": "stone_tower", **TINT}], [{"op": "modify", "id": "bell_tower", **TINT}], False),
    ([{"op": "remove", "id": "stone_tower"}], [{"op": "remove", "id": "bell_tower"}], False),
    ([OTHER_TOWER], [], False),
    ([{"op": "clear"}, {"op": "spawn", "id": "rose", "asset": "flower", "at": [0, 0, 5]}], [], True),
    ([{"op": "arrange", "ids": ["clock_tower", "bell_tower", "keep", "chest"], "shape": "line", "at": [0, 0, 10]}], ["bell_tower", "keep", "chest"], False),
])
def test_a_locked_thing_is_as_it_was_whatever_is_written(monkeypatch, lines, played, over):
    session = place("clock_tower")
    was, model = copy.deepcopy(session.world.things["clock_tower"]), copy.deepcopy(session.world.models["stone_tower"])
    out, calls = says(monkeypatch, session, "make the towers red", [*lines, {"op": "say", "text": "All done."}])
    assert session.world.things["clock_tower"] == was and session.world.models["stone_tower"] == model
    done = world_ops(out)
    assert (done[0]["ids"] if played and isinstance(played[0], str) else done) == played
    assert "The clock tower is locked" in told(out) and 'unlock the clock tower' in told(out)
    assert ("I went no further" in told(out)) == over
    assert bool(played) or "All done." not in [s.get("text") for s in out], "nobody says that it was done"
    assert "LOCKED BY THEM: clock_tower" in calls[0]["content"]


def test_nothing_is_said_to_be_there_that_was_to_come_after_a_clear(monkeypatch):
    session = place("clock_tower")
    rose = {"op": "spawn", "id": "rose", "asset": "flower", "at": [0, 0, 5]}
    out, _ = says(monkeypatch, session, "start over with a beach", [rose, {"op": "clear"}, {"op": "sky", "preset": "dusk"}, {"op": "say", "text": "Here is your beach."}])
    assert [s["op"] for s in world_ops(out)] == ["spawn"] and "I went no further" in told(out) and "Here is your beach." not in [s.get("text") for s in out]


def test_what_is_made_with_it_for_a_part_is_locked_with_it(monkeypatch):
    session = place("keep")
    out, _ = says(monkeypatch, session, "give the towers a roof", [OTHER_TOWER])
    assert not world_ops(out) and "The keep is locked" in told(out)


def test_the_modellers_finer_one_does_not_replace_it(monkeypatch):
    session = place("clock_tower")
    model = copy.deepcopy(session.world.models["stone_tower"])
    out, _ = says(monkeypatch, session, "a better stone tower, and a barrel beside it", {
        "director": [{**TOWER, "refine": "a gothic clock tower"}, {"op": "spawn", "id": "tun", "asset": "barrel", "at": [2, 0, 5]}], "craft": [{**TOWER, "parts": TOWER["parts"] * 30}]})
    assert session.world.models["stone_tower"] == model and [s["op"] for s in world_ops(out)] == ["spawn"]


def test_the_story_may_not_change_it_either_and_the_rules_of_the_game_still_do(monkeypatch):
    session = place("clock_tower")
    was = copy.deepcopy(session.world.things["clock_tower"])
    out, _ = says(monkeypatch, session, None, {"event": [{"op": "modify", "id": "stone_tower", **TINT}, {"op": "narrate", "text": "It burns."}]}, event="the bell rang")
    assert session.world.things["clock_tower"] == was and session.world.things["bell_tower"]["tint"] == "#FF0000" and not told(out), "they asked for nothing"
    assert "way_in" in session.world.rules, "what a press does to it is as it was"
    again = {"op": "when", "id": "burn", "event": "grab", "target": "chest", "do": [{"act": "modify", "target": "clock_tower", "tint": "#00FF00"}]}
    out, _ = says(monkeypatch, session, "when I grab the chest the clock tower turns green", [again])
    assert "burn" in session.world.rules and not told(out)


def test_an_interior_is_not_replaced_from_under_it(monkeypatch):
    house = {"op": "structure", "id": "house", "rooms": [{"id": "kitchen", "size": [9, 9]}]}
    session = place("clock_tower")
    out, _ = says(monkeypatch, session, "a bigger kitchen", [house])
    assert [s["op"] for s in world_ops(out)][:1] == ["structure"] and not told(out), "what stands outside does not go with it"
    session = place("stove")
    out, _ = says(monkeypatch, session, "a bigger kitchen", [house, {"op": "spawn", "id": "vase", "asset": "cube", "at": [0, 0, 5]}])
    assert not world_ops(out) and "The stove is locked, and this would have taken it away" in told(out)


def test_no_model_locks_or_unlocks_anything(monkeypatch):
    session = place("clock_tower")
    says(monkeypatch, session, "make the towers nicer", [
        {"op": "modify", "id": "clock_tower", "locked": None}, {"op": "modify", "id": "bell_tower", "locked": True, "tint": "#00FF00"}, {"op": "spawn", "id": "rose", "asset": "flower", "at": [0, 0, 5], "locked": True}])
    assert locks.Locks(session.world).held() == ["clock_tower"] and session.world.things["bell_tower"]["tint"] == "#00FF00"


# ---------------------------------------------------------------------------- where it is kept

def test_a_lock_is_there_after_the_place_is_told_again(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "lock the clock tower")
    back = Session("back")
    saves.restore(back, "\n".join(map(json.dumps, (*session.told, *world_ops(out)))).encode(), CATALOG)
    assert back.world.things == session.world.things
    out, _ = says(monkeypatch, back, "make the towers red", [{"op": "modify", "id": "stone_tower", **TINT}])
    assert world_ops(out) == [{"op": "modify", "id": "bell_tower", **TINT}]
    out, _ = says(monkeypatch, back, "unlock the clock tower")
    out, _ = says(monkeypatch, back, "make the towers red", [{"op": "modify", "id": "stone_tower", **TINT}])
    assert world_ops(out) == [{"op": "modify", "id": "stone_tower", **TINT}]


def test_a_headset_that_knows_nothing_of_locks_is_served_as_before(monkeypatch):
    session = place("clock_tower")
    out, calls = says(monkeypatch, session, "lock the castle", [{"op": "modify", "id": "stone_tower", **TINT}], capabilities=NEW + ",edits-v1")
    assert len(calls) == 1 and world_ops(out) == [{"op": "modify", "id": "stone_tower", **TINT}] and "LOCKED BY THEM" not in calls[0]["content"]
