"""One line in, and what the headset is sent for it out: no loop is running, no model is asked and nothing is fetched."""

import asyncio
import copy

import pytest

from imagine import config
from imagine.language import Checker
from imagine.playable import Playable
from imagine.session import Session
from imagine.statements import Statements, Turn
from imagine.turn import TALK_OPS, Caps

from test_fanout import CATALOG, NEW

LEAD = ("director",)
BOB = {"op": "spawn", "id": "bob", "asset": "zzzqqq", "at": [0, 0, 5]}
MADE = {"op": "make", "name": "zzzqqq", "kind": "animal", "parts": [{"shape": "sphere"}]}
CAR = {"op": "spawn", "id": "car", "asset": "sports_car", "at": [3, 0, 8]}
POSTER = {"op": "make", "name": "poster", "parts": [{"shape": "cube", "scale": [2, 3, 0.1]}]}
FINER = {**POSTER, "refine": "a film poster"}


class Asked:
    """Effects that only remember what they were asked for."""

    def __init__(self, room=True):
        self.all, self.room = [], room

    def voice(self, text, voice):
        self.all.append(("voice", text, voice))
        return "voice"

    def picture(self, kind, prompt):
        self.all.append(("picture", kind, prompt))
        return "picture"

    def model(self, rough, brief, nth):
        self.all.append(("model", rough["name"], brief))
        return self.room

    def drop(self, *kind):
        self.all.append(("drop", *kind))


def lines(kind="user", world=(), text="a town", capabilities=NEW, room=True, **how):
    session = Session("t")
    for stmt in world:
        session.world.apply(stmt)
    caps = Caps(capabilities)
    checker = Checker(CATALOG, session.world, None, structures=caps.structures, wide=caps.wide, play=caps.play, gen=caps.gen, only=TALK_OPS if kind == "talk" else None)
    return Statements(Turn.begun(session, kind, text, caps, **how), session, checker, Playable(checker, ""), Asked(room))


def everything(of: Statements):
    """All that a line can change."""
    turn = {name: copy.deepcopy(value) for name, value in vars(of.turn).items() if name != "caps"}
    return of.session.world.render([0.0, 0.0, 0.0]), dict(of.session.world.edits), turn, list(of.effects.all), dict(of.crafts)


def ops(out):
    return [s["op"] for s in out]


@pytest.fixture(autouse=True)
def no_loop():
    with pytest.raises(RuntimeError):
        asyncio.get_running_loop()


def test_a_line_that_stands_changes_the_world_and_what_the_turn_knows():
    it = lines()
    assert ops(it.play(CAR, True, LEAD)) == ["status", "spawn"] and ops(it.play({**CAR, "id": "two"}, True, LEAD)) == ["spawn"]
    assert set(it.session.world.things) == {"car", "two"} and it.turn.changed and (it.turn.placed, it.turn.added) == (2, 2)
    assert it.play({"op": "say", "text": "There."}, True, LEAD) == [{"op": "say", "text": "There.", "audio": "voice"}]
    assert it.turn.said == ["There."] and it.effects.all == [("voice", "There.", "narrator")]


@pytest.mark.parametrize("source,raw", [
    (LEAD, {"op": 7}), (LEAD, {"op": "nonsense"}), (LEAD, {}),
    (("detail",), {"op": "clear"}), (("detail",), {"op": "say", "text": "Not mine to say."}), (("detail",), {"op": "var", "name": "score"}),
    (("play",), {"op": "sky", "preset": "dusk", "image": "a red sky"}), (("play",), {"op": "modify", "id": "car", "count": 0}),
    (("missing", "x"), {"op": "spawn", "id": "a", "asset": "cube", "image": "a diner"}), (("event",), {"op": "saves", "act": "load", "name": "home"}),
    (("question",), {"op": "door", "id": "way", "open": True}), (("repair",), {"op": "spawn", "id": "car", "asset": "barrel"}),
], ids=str)
def test_what_is_refused_changes_nothing_and_sets_nothing_going(source, raw):
    it = lines(world=[POSTER, CAR])
    before = everything(it)
    assert it.play(raw, True, source) == [] and everything(it) == before


def test_what_is_put_off_changes_nothing_until_it_can_stand():
    it = lines()
    before = everything(it)
    with_a_picture = {**BOB, "image": "a face"}
    for raw in (with_a_picture, {"op": "modify", "id": "bob", "tint": "#FF0000"}):
        assert it.play(raw, True, LEAD) == [] and everything(it) == before
    assert it.waiting.needs() == ["zzzqqq"] or set(it.waiting.needs()) == {"zzzqqq"}
    assert ops(it.play(MADE, True, ("missing", "zzzqqq"))) == ["status", "make", "spawn", "modify"], "and then in the order it was written"
    assert it.session.world.things["bob"]["tint"] == "#FF0000" and not it.waiting.needs()


def test_what_cannot_be_done_is_told_and_is_not_said_to_be_done():
    it = lines(world=[CAR])
    before = it.session.world.render([0.0, 0.0, 0.0])
    assert ops(it.play({"op": "modify", "id": "car"}, True, LEAD)) == ["note"] and it.turn.unmet and not it.turn.changed
    assert it.play({"op": "say", "text": "Painted it."}, True, LEAD) == [] and it.effects.all == []
    assert it.session.world.render([0.0, 0.0, 0.0]) == before


def test_a_finer_model_is_asked_for_once_the_rough_one_stands_and_let_go_when_it_is_written_again():
    it = lines()
    out = it.play(FINER, True, LEAD)
    assert "refine" not in out[-1] and it.effects.all == [("model", "poster", "a film poster")] and "poster" in it.session.world.made
    it.play({**POSTER, "parts": [{"shape": "sphere"}]}, True, LEAD)
    assert it.effects.all[1:] == [("drop", "craft", "poster")] and not it.crafts
    full = lines(room=False)
    assert ops(full.play(FINER, True, LEAD)) == ["status", "make"] and not full.crafts and full.modelled == 0, "no room: the rough one stays"


def test_no_more_are_modelled_than_may_be(monkeypatch):
    monkeypatch.setattr(config, "CRAFTS", 1)
    it = lines()
    it.play(FINER, True, LEAD)
    it.play({**FINER, "name": "sign"}, True, LEAD)
    assert [each[1] for each in it.effects.all] == ["poster"]


def test_a_picture_is_asked_for_only_for_what_can_show_one():
    it = lines()
    out = it.play({"op": "spawn", "id": "ad", "asset": "cube", "image": "a diner"}, True, LEAD)
    assert out[-1]["image_url"] == "picture" and it.effects.all == [("picture", "picture", "a diner")]
    assert "image_url" not in it.play({**CAR, "image": "flames"}, True, LEAD)[-1] and len(it.effects.all) == 1
    old = lines(capabilities="structures-v1,play-v1")
    old.play({"op": "spawn", "id": "ad", "asset": "cube", "image": "a diner"}, True, LEAD)
    assert old.effects.all == []


def test_after_a_load_nothing_else_is_built():
    it = lines(world=[CAR])
    it.play(BOB, True, LEAD)
    assert ops(it.play({"op": "saves", "act": "load", "name": "home"}, True, LEAD)) == ["saves"] and it.effects.all == [("drop", "craft")]
    before = everything(it)
    for raw in (MADE, CAR, {"op": "clear"}, {"op": "sky", "preset": "dusk"}):
        assert it.play(raw, True, LEAD) == [] and everything(it) == before
    assert it.waiting.rest() == [], "nor what was waiting"


def test_a_character_speaks_as_itself():
    it = lines("talk", world=[{"op": "spawn", "id": "tom", "asset": "pirate", "voice": "gruff"}], talk_to="tom")
    out = it.play({"op": "say", "text": "Arr."}, False, ("talk",))
    assert (out[0]["op"], out[0]["id"]) == ("speak", "tom") and not it.turn.changed and it.effects.all[0][:2] == ("voice", "Arr.")


@pytest.mark.parametrize("world,text,written,new", [
    ([], "a town", [{"op": "terrain", "type": "flat"}], True),
    ([CAR], "wider", [{"op": "road", "id": "main", "points": [[0, 0], [0, 9]]}], False),
    ([CAR], "a desert", [{"op": "clear"}, {"op": "terrain", "type": "flat"}], True),
    ([CAR], "make it a game", [{"op": "road", "id": "main", "points": [[0, 0], [0, 9]]}], True),
    ([], "a car", [CAR], False),
    ([], "a town, but a place is loaded", [{"op": "terrain", "type": "flat"}, {"op": "saves", "act": "load", "name": "home"}], False),
])
def test_a_place_that_is_new_is_told_from_an_edit(monkeypatch, world, text, written, new):
    monkeypatch.setattr(config, "DEPTH", 2)
    it = lines(world=world, text=text)
    for raw in written:
        it.play(raw, True, LEAD)
    assert it.turn.enriching() is new


BALL = {"op": "spawn", "id": "ball", "asset": "ball", "at": [0, 0, 1.5], "physics": True}
MEADOW = {"op": "terrain", "type": "flat", "material": "grass"}


@pytest.mark.parametrize("text, world, first, ground", [
    ("a red ball", [], [], True),
    ("a red ball", [], [{"op": "sky", "preset": "morning"}], True),
    ("a red ball", [], [MEADOW], False),                                    # there is one
    ("a red ball", [MEADOW], [], False),
    ("a ball in space", [], [], False),                                     # they want none
    ("a red ball", [], [{"op": "sky", "preset": "deep_space"}], False),
    ("a red ball", [{"op": "spawn", "id": "rock", "asset": "rock", "at": [0, 0, 5]}], [], False),       # a place that stands without
])
def test_what_is_loose_does_not_fall_out_of_an_empty_world(text, world, first, ground):
    of = lines(text=text, world=world)
    for each in first:
        of.play(each, False, LEAD)
    played = [each["op"] for each in of.play(BALL, False, LEAD) if each["op"] != "status"]
    assert played == (["terrain", "spawn"] if ground else ["spawn"])
    assert [each["op"] for each in of.play({**BALL, "id": "other"}, False, LEAD)] == ["spawn"]
