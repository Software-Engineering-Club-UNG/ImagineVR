"""What they asked for outright is held against what was sent and what the headset said became of it, and no model is asked (delivered.py)."""

import json

import pytest

from imagine import brief, delivered, feedback, saves
from imagine.delivered import MET, MISSING, UNKNOWN, Wanted
from imagine.language import Checker, WorldState
from imagine.session import Session

from test_fanout import CATALOG, NEW, run


def spawn(id, asset, **more):
    return {"op": "spawn", "id": id, "asset": asset, "at": [0, 0, 6], **more}


def header(turn, *of, played=(1, 99)):
    return json.dumps({"turn": turn, "played": list(played), "of": [*of]})


def came(id, line, did, turn=1, **more):
    return {"k": f"thing:{id}", "by": [turn, line], "did": did, **more}


class Place:
    """A place built for one request by statements, and what the headset has to say of it."""

    def __init__(self, text, *stmts, before=()):
        self.session = Session("t")
        world = self.world = self.session.world
        for stmt in before:
            Checker(CATALOG, world, play=True).check(dict(stmt))
        world.source = dict.fromkeys(world.source, feedback.AS_TOLD)
        facts, loose = brief.read(text)
        self.wanted = Wanted().asked(text, facts, loose, world, CATALOG)
        world.unsent = feedback.UNSENT
        for line, stmt in enumerate(stmts, 1):
            stmt = Checker(CATALOG, world, play=True).check(dict(stmt))
            feedback.sent(world, stmt, (1, line))

    def hears(self, *of, turn=2, **more):
        feedback.take(self.session, feedback.read(header(turn, *of, **more)))
        return self

    def states(self):
        first = self.wanted.look(self.world, CATALOG)
        out = {one.need.said: one for one in first}
        again = [one for one in self.wanted.look(self.world, CATALOG)]
        assert again == [one for one in first if one.state != MET or one.need.kind in ("never", "keep")], "asked again it says the same, but for what is known to be there"
        return out

    def state(self, said):
        return self.states()[said].state


DOCK = [{"op": "terrain", "type": "beach"}, spawn("dock", "pier"), spawn("boat", "boat")]


# ---------------------------------------------------------------------------- what they can do with it

@pytest.mark.parametrize("text", ["a dock with a rideable boat", "a dock with a boat I can drive", "a dock with a boat to sail", "a dock with a boat I can ride", "a dock, and let me drive a boat"])
def test_a_boat_to_look_at_is_no_boat_they_can_drive(text):
    said = "a rideable boat" if "rideable" in text else "a boat"
    place = Place(text, *DOCK)
    one = place.states()[said]
    assert (one.state, one.ids, one.need.does) == (MISSING, ("boat",), "ride")
    assert delivered.sentence([one]) == "What you asked for is not all here: I find no boat you can ride."

    vessel = {"op": "make", "name": "fishing_boat", "kind": "vehicle", "parts": [{"shape": "cube"}]}
    for more in ([spawn("launch", "speedboat")], [vessel, spawn("trawler", "fishing_boat")], [{"op": "ride", "asset": "boat"}]):
        place = Place(text, *DOCK, *more)
        assert place.state(said) == UNKNOWN, "nobody has heard yet that it stands"
        place.hears()
        assert place.state(said) == MET


def test_something_to_drive_that_is_called_otherwise_may_be_it():
    vessel = {"op": "make", "name": "sea_witch", "kind": "vehicle", "parts": [{"shape": "cube"}]}
    assert Place("a dock with a boat I can drive", *DOCK, vessel, spawn("mine", "sea_witch")).hears().state("a boat") == UNKNOWN
    assert Place("a dock with a boat I can drive", *DOCK, spawn("cow", "cow")).hears().state("a boat") == MISSING
    assert Place("a rollercoaster I can ride", {**vessel, "name": "coaster_car"}, {"op": "ride", "asset": "coaster_car"}).hears().state("a rollercoaster") == UNKNOWN


def test_somebody_to_talk_to_has_something_to_say():
    text = "a market with a shopkeeper I can talk to"
    assert Place(text, spawn("shopkeeper", "person")).state("a shopkeeper") == MISSING
    assert Place(text, spawn("greta", "person", name="Greta", persona="The shopkeeper, who knows everyone")).hears().state("a shopkeeper") == MET


def test_whether_a_bell_can_be_rung_is_only_said_where_it_is_known():
    rule = {"op": "when", "event": "hit", "target": "bells", "do": [{"act": "sound", "name": "bell"}]}
    made = {"op": "make", "name": "tower_bell", "kind": "thing", "parts": [{"shape": "cube"}]}
    bells = {"op": "scatter", "id": "bells", "asset": "tower_bell", "count": 3}
    assert Place("three playable bells", made, bells).hears().state("three playable bells") == UNKNOWN
    assert Place("three playable bells", made, bells, rule).hears().state("three playable bells") == MET


# ---------------------------------------------------------------------------- how many

def test_a_scatter_of_which_seven_stand_is_seven():
    place = Place("a shelf with ten lanterns", {"op": "scatter", "id": "lights", "asset": "lantern", "count": 10})
    one = place.states()["ten lanterns"]
    assert (one.state, one.have, one.ids) == (UNKNOWN, 10, ("lights",)), "no word from the headset"
    one = place.hears(came("lights", 1, "placed", stand=7)).states()["ten lanterns"]
    assert (one.state, one.have, one.ids) == (MISSING, 7, ("lights",))
    assert "only 7 of the ten lanterns" in delivered.sentence([one])


def test_an_older_headset_says_nothing_and_so_it_is_never_known():
    place = Place("ten lanterns", {"op": "scatter", "id": "lights", "asset": "lantern", "count": 10})
    place.world.source["thing:lights"] = None
    for turn in (2, 3):
        assert place.state("ten lanterns") == UNKNOWN


def test_the_same_request_complete_substituted_interrupted_and_partly_placed():
    text, cans = "a greenhouse with four gnomes", [spawn(f"gnome_{n}", "garden_gnome") for n in (1, 2, 3, 4)]
    made = {"op": "make", "name": "garden_gnome", "kind": "thing", "parts": [{"shape": "cube"}]}

    def after(*of, **more):
        place = Place(text, made, *cans)
        assert place.state("four gnomes") == UNKNOWN
        one = place.hears(*of, **more).states()["four gnomes"]
        return one.state, one.have
    assert after() == (MET, 4)
    assert after(came("gnome_2", 3, "instead", used="cube")) == (MISSING, 3)
    assert after(played=(1, 3)) == (MISSING, 2)
    assert after(came("gnome_4", 5, "skipped", why="no room"), came("gnome_1", 2, "failed", why="oops")) == (MISSING, 2)
    # told twice, or late, it is what it was
    assert Place(text, made, *cans).hears().hears(came("gnome_4", 5, "skipped")).state("four gnomes") == MET


@pytest.mark.parametrize("said,least", [("four cans", 4), ("exactly three bells", 3), ("a dozen eggs", 12), ("half a dozen eggs", 6), ("about ten trees", 7), ("at least five tents", 5),
                                        ("at most five tents", 0), ("more than two dogs", 3), ("no fewer than two dogs", 2), ("a pair of boots", 2), ("two hundred sheep", 200), ("only one door", 1), ("a single rose", 1), ("12 crates", 12)])
def test_how_many_that_comes_to(said, least):
    assert delivered._number(said) == least


def test_more_of_them_is_more_than_there_were():
    stood = [spawn("oak_1", "oak_tree"), spawn("oak_2", "oak_tree")]
    assert Place("add two more trees", spawn("oak_3", "oak_tree"), before=stood).hears().state("two more trees") == MISSING
    assert Place("add two more trees", spawn("oak_3", "oak_tree"), spawn("pine", "pine_tree"), before=stood).hears().state("two more trees") == MET


@pytest.mark.parametrize("text", ["turn three of the trees into rocks", "replace the two trees with a well", "remove two trees", "paint two of them blue"])
def test_a_number_in_a_change_is_nothing_to_look_for(text):
    assert not [item for item in Place(text, before=[spawn("oak_1", "oak_tree")]).wanted.items if item.need.kind == "count"]


@pytest.mark.parametrize("text", ["a cart with three wheels", "a game to five points", "a story about two knights", "a painting of three dogs", "three yurts", "a house with six windows", "a round table for four people",
                                  "a statue of a wizard", "make me a wizard", "a wizard hat", "dress me as a pirate", "a story about a wizard", "a spooky forest", "a nice view and a warm breeze", "a sign that says \"a dog\"",
                                  "when I ring the bell a dog comes", "a house like a castle", "I'm a knight rescuing a princess from a dragon"])
def test_what_is_not_plainly_asked_for_is_never_called_missing(text):
    place = Place(text, {"op": "terrain", "type": "flat"}, spawn("thing_1", "cube"), spawn("campfire", "campfire"))
    assert MISSING not in {one.state for one in place.hears().states().values()}


@pytest.mark.parametrize("stmt", [spawn("mast_house", "cube"), {"op": "when", "event": "every", "seconds": 9, "target": "any", "do": [{"act": "spawn", "asset": "tent"}]},
                                  {"op": "make", "name": "camp", "parts": [{"shape": "cube", "id": "tent_1"}]}, spawn("camp_1", "camping_tent")])
def test_what_may_be_here_as_something_else_is_not_called_missing(stmt):
    one = Place("a camp with five tents", stmt).states()["five tents"]
    assert one.state == (MISSING if stmt.get("id") in ("mast_house", "camp_1") else UNKNOWN), "and what is plainly not there is"


# ---------------------------------------------------------------------------- who, and what not

def test_a_character_who_is_not_there():
    text = "a zombie game with a wizard who sells potions"
    horde = {"op": "scatter", "id": "horde", "asset": "zombie", "count": 5, "behavior": "attack"}
    one = Place(text, horde, spawn("wizard_tower", "tower")).states()["a wizard"]
    assert one.state == MISSING and delivered.sentence([one]).endswith("I find no wizard.")
    assert Place(text, horde, spawn("merlin", "wizard")).hears().state("a wizard") == MET
    assert Place(text, horde, spawn("old_man", "person", name="Merlin")).state("a wizard") == UNKNOWN, "he may be"
    assert Place(text, horde, spawn("smith", "person", persona="The village blacksmith")).state("a wizard") == MISSING


def test_what_there_was_to_be_none_of():
    text = "a courtyard with no trees and no enemies"
    states = Place(text, spawn("oak", "oak_tree"), spawn("dog", "dog", behavior="chase")).states()
    assert {said: (one.state, one.ids) for said, one in states.items() if one.need.kind == "never"} == {"trees": (MISSING, ("oak",)), "enemies": (MISSING, ("dog",))}
    assert Place(text, spawn("well", "well")).state("trees") == MET
    failed = Place(text, spawn("oak", "oak_tree")).hears(came("oak", 1, "failed"))
    assert failed.state("trees") == MET, "it is not there"
    assert Place("no trees in the courtyard", spawn("oak", "oak_tree")).states()["trees in the courtyard"].state == UNKNOWN


def test_what_was_to_stay():
    oak = spawn("old_oak", "oak_tree")
    place = Place("a beach, but keep the old oak", {"op": "terrain", "type": "beach"}, before=[oak])
    assert place.state("the old oak") == MET
    place = Place("a beach, but keep the old oak", {"op": "clear"}, spawn("palm", "palm_tree"), before=[oak])
    assert place.states()["the old oak"][1:3] == (MISSING, ("old_oak",))


# ---------------------------------------------------------------------------- from one turn to the next

def test_what_was_there_and_was_taken_away_is_not_missed():
    place = Place("a camp with four tents", {"op": "scatter", "id": "tents", "asset": "tent", "count": 4}, spawn("fifth", "campfire"))
    assert place.hears().state("four tents") == MET
    place.world.apply({"op": "remove", "id": "tents"})
    assert place.states() == {} or "four tents" not in place.states()
    # nor when the headset had not said that they stood, or never says
    place = Place("a camp with four tents", {"op": "scatter", "id": "tents", "asset": "tent", "count": 4})
    place.states()
    place.world.apply({"op": "modify", "id": "tents", "count": 1})
    assert place.state("four tents") == UNKNOWN
    place.world.apply({"op": "remove", "id": "tents"})
    assert place.state("four tents") == MET, "as good as there: it is no gap"


def turn(monkeypatch, session, text, lines, **kwargs):
    out, calls, _ = run(monkeypatch, {"director": lines, **kwargs.pop("others", {})}, text=text, session=session, **kwargs)
    return [s["text"] for s in out if s["op"] in ("say", "note")], [call["who"] for call in calls]


GAME = [{"op": "terrain", "type": "flat"}, {"op": "var", "name": "score", "label": "Score"}, spawn("horde_1", "zombie", behavior="attack"), spawn("horde_2", "zombie", behavior="attack"),
        {"op": "when", "event": "die", "target": "zombie", "do": [{"act": "add", "var": "score"}, {"act": "win", "if": "score >= 2"}]}]


@pytest.mark.parametrize("capabilities", [NEW, ""])
def test_a_game_that_can_be_won_and_lacks_somebody(monkeypatch, capabilities):
    session = Session("t")
    told, asked = turn(monkeypatch, session, "a zombie game with a wizard", [*GAME, {"op": "say", "text": "Beat them."}], capabilities=capabilities,
                       others={"play": [{"op": "say", "text": "Knock both down."}], "detail": [], "repair": AssertionError("nobody is asked to put anything right")})
    assert "repair" not in asked and set(asked) <= {"director", "play", "detail"}
    assert "I find no wizard" in told[-1] and sum("wizard" in text for text in told) == 1
    assert capabilities == "" or told[-1].startswith("Knock both down. What you asked for is not all here"), "in the same breath as the rest"
    assert "I find no wizard" in session.history[-1][1]
    told, _ = turn(monkeypatch, session, "make it night", [{"op": "sky", "preset": "night_stars"}, {"op": "say", "text": "Dark now."}], capabilities=capabilities)
    assert told == ["Dark now."], "each thing once"


def test_what_the_headset_says_later_is_told_after_the_next_turn_and_once(monkeypatch):
    session = Session("t")
    cans = [{"op": "make", "name": "watering_can", "kind": "thing", "parts": [{"shape": "cube"}] * 3}, {"op": "scatter", "id": "cans", "asset": "watering_can", "count": 4}]
    told, _ = turn(monkeypatch, session, "a shed with four watering cans", [spawn("shed", "barn"), *cans, {"op": "say", "text": "Here."}], outcomes=header(1, played=(0, 0)))
    assert told == ["Here."], "they were sent, and nothing else is known of them"
    line = session.world.source["thing:cans"][1]
    night = [{"op": "sky", "preset": "night_stars"}, {"op": "say", "text": "Dark."}]
    told, _ = turn(monkeypatch, session, "make it night", night, outcomes=header(2, came("cans", line, "placed", stand=2)))
    assert told == ["Dark.", "What you asked for is not all here: I find only 2 of the four watering cans." + delivered.OFFER]
    told, _ = turn(monkeypatch, session, "make it day", night, outcomes=header(3, came("cans", line, "placed", stand=2)))
    assert told == ["Dark."]


@pytest.mark.parametrize("text,lines,left", [
    ("forget the watering cans", [{"op": "remove", "id": "cans"}], []), ("a desert", [{"op": "clear"}, {"op": "terrain", "type": "dunes"}], []),
    ("only two cans, please", [{"op": "modify", "id": "cans", "count": 2}], ["only two cans"]), ("make it night", [{"op": "sky", "preset": "night_stars"}], ["four watering cans"])])
def test_what_they_say_since_goes_before_it(monkeypatch, text, lines, left):
    session = Session("t")
    cans = [{"op": "make", "name": "watering_can", "kind": "thing", "parts": [{"shape": "cube"}] * 3}, {"op": "scatter", "id": "cans", "asset": "watering_can", "count": 4}]
    turn(monkeypatch, session, "four watering cans", cans)
    turn(monkeypatch, session, text, lines)
    assert [item.need.said for item in session.wanted.items if item.need.kind == "count"] == left


def test_starting_over_or_loading_a_place_leaves_nothing_to_miss():
    for how in (lambda s: s.reset(), lambda s: saves.restore(s, b"", CATALOG)):
        session = Session("t")
        facts, loose = brief.read("five tents")
        session.wanted = Wanted().asked("five tents", facts, loose, session.world, CATALOG)
        how(session)
        assert not session.wanted.items


def test_after_a_stop_what_never_came_is_missing_and_what_they_took_away_is_not():
    place = Place("a camp with four tents and two lanterns", *[spawn(f"tent_{n}", "tent") for n in (1, 2, 3, 4)], spawn("lantern_1", "lantern"), spawn("lantern_2", "lantern"))
    place.session.wanted = place.wanted
    place.states()
    stands = "\n".join(json.dumps(spawn(f"tent_{n}", "tent")) for n in (1, 2)).encode()
    after = Session("u")
    saves.restore(after, stands, CATALOG, place.session)
    found = {one.need.said: (one.state, one.have) for one in after.wanted.look(after.world, CATALOG)}
    assert found["four tents"] == (MISSING, 2) and found["two lanterns"] == (MISSING, 0)


# ---------------------------------------------------------------------------- called otherwise

RIVAL = {"op": "make", "name": "rival", "kind": "vehicle", "parts": [{"shape": "cube", "scale": [2, 1, 4], "color": "#C02020"}]}


@pytest.mark.parametrize("text, said, stmts", [
    ("build a castle with four towers", "four towers", [spawn(f"turret_{n}", "cube") for n in range(4)]),
    ("a race against two cars", "two cars", [RIVAL, spawn("rival_1", "rival"), spawn("rival_2", "rival")]),
    ("a table with six chairs", "six chairs", [spawn("table", "table"), spawn("stools", "cube", repeat=6, step=[1, 0, 0])]),
])
def test_as_many_of_something_with_a_name_of_its_own_may_be_what_they_asked_for(text, said, stmts):
    place = Place(text, *stmts).hears(*(came(s["id"], n, "placed") for n, s in enumerate(stmts, 1) if s["op"] == "spawn"))
    assert place.state(said) == UNKNOWN


@pytest.mark.parametrize("stmts", [
    [spawn("wall", "cube")],                                            # too few of them
    [spawn(f"{name}", "cube") for name in ("wall", "gate", "well", "moat")],     # four, and each is another thing
    [spawn(f"horse_{n}", "horse") for n in range(4)],                   # four of what everybody knows
    [spawn(f"stall_{n}", "cube") for n in range(4)],                    # four of the other thing they asked for
])
def test_but_not_just_anything_is(stmts):
    place = Place("build a castle with four towers and four stalls", *stmts).hears(*(came(s["id"], n, "placed") for n, s in enumerate(stmts, 1)))
    assert place.state("four towers") == MISSING


@pytest.mark.parametrize("kind", ["animal", "creature", "monster"])
def test_a_dragon_they_call_a_wyrm_is_not_said_to_be_missing(kind):
    wyrm = {"op": "make", "name": "wyrm", "kind": kind, "parts": [{"shape": "cube", "scale": [2, 1, 4], "color": "#207020"}]}
    assert Place("give me a dragon to fight", wyrm, spawn("wyrm", "wyrm")).hears(came("wyrm", 2, "placed")).state("a dragon") == UNKNOWN
