"""A change that is to be made to one part of the place, and to nothing else of it (area.py)."""

import copy
import json

import pytest

from imagine import area, saves
from imagine.language import Checker
from imagine.session import Session

from test_fanout import CATALOG, NEW, asked, run

EXACT = NEW + ",edits-v1"
LAMP = {"op": "make", "name": "oil_lamp", "kind": "thing", "parts": [{"shape": "cylinder", "scale": [0.2, 0.5, 0.2], "color": "#C08020"}]}
# two rooms, with the same made lamp in both, a button in one that opens the door of the other, and a town outside
PLACE = [
    {"op": "sky", "preset": "day"},
    {"op": "structure", "id": "house", "rooms": [{"id": "kitchen", "size": [6, 6]}, {"id": "hall", "size": [6, 6]}]},
    LAMP,
    {"op": "spawn", "id": "lamp_1", "asset": "oil_lamp", "room": "kitchen", "at": [1, 0, 0]},
    {"op": "spawn", "id": "lamp_2", "asset": "oil_lamp", "room": "hall", "at": [1, 0, 0]},
    {"op": "spawn", "id": "stove", "asset": "cube", "room": "kitchen", "at": [-2, 0, 2]},
    {"op": "spawn", "id": "button", "asset": "push_button", "room": "kitchen", "at": [2, 1, 2]},
    {"op": "spawn", "id": "portrait", "asset": "cube", "room": "hall", "at": [0, 1, 2]},
    {"op": "var", "name": "coins", "value": 3},
    {"op": "when", "id": "way_in", "event": "press", "target": "button", "do": [{"act": "door", "id": "house_door_1_hall", "state": "open"}]},
    {"op": "when", "id": "hot", "event": "grab", "target": "stove", "do": [{"act": "sound", "name": "fire"}]},
    {"op": "when", "id": "stare", "event": "near", "target": "portrait", "do": [{"act": "add", "var": "coins"}]},
    {"op": "spawn", "id": "market_stall_1", "asset": "cube", "at": [-20, 0, 25]},
    {"op": "spawn", "id": "market_stall_2", "asset": "cube", "at": [-24, 0, 25]},
    {"op": "zone", "id": "garden", "at": [25, 0, 25], "size": [10, 4, 10]},
    {"op": "spawn", "id": "rose", "asset": "flower", "at": [24, 0, 25]},
    {"op": "spawn", "id": "oak", "asset": "oak_tree", "at": [40, 0, 25]},
]
IN = "on foot; structure house; room kitchen; doors house_exit closed"
# what a writer does who was not listening: to the room, and to all the rest
LOCAL = [{"op": "spawn", "id": "vase", "asset": "cube", "room": "kitchen", "at": [0, 0, 0]}, {"op": "modify", "id": "stove", "tint": "#FF0000"}]
GLOBAL = [
    {"op": "sky", "preset": "night_stars"}, {"op": "terrain", "type": "dunes", "material": "sand"}, {"op": "clear"}, {"op": "fog", "density": 0.5}, {"op": "ambience", "preset": "rain"},
    {"op": "structure", "id": "house", "rooms": [{"id": "kitchen", "size": [9, 9]}]},
    {**LAMP, "parts": LAMP["parts"] * 2},
    {"op": "remove", "id": "lamp_2"}, {"op": "remove", "id": "portrait"}, {"op": "remove", "id": "way_in"}, {"op": "remove", "id": "button"}, {"op": "remove", "id": "house"},
    {"op": "modify", "id": "oil_lamp", "tint": "#00FF00"}, {"op": "modify", "id": "portrait", "scale": 3},
    {"op": "spawn", "id": "portrait", "asset": "barrel", "room": "kitchen", "at": [0, 0, 1]}, {"op": "spawn", "id": "rug", "asset": "cube", "room": "hall", "at": [0, 0, 1]},
    {"op": "spawn", "id": "tower", "asset": "tower", "at": [40, 0, 5]}, {"op": "scatter", "id": "pines", "asset": "pine_tree", "count": 20, "area": "around"},
    {"op": "var", "name": "coins", "value": 0}, {"op": "door", "id": "house_door_1_hall", "state": "open"},
    {"op": "when", "id": "way_in", "event": "press", "target": "button", "do": [{"act": "win", "text": "Done"}]},
    {"op": "when", "id": "new", "event": "grab", "target": "any", "do": [{"act": "remove"}]},
]


def place(*more, session=None):
    session = session or Session("t")
    checker = Checker(CATALOG, session.world, None, structures=True, wide=True, play=True, gen=True, exactly=True)
    session.told = [stmt for stmt in (checker.check(copy.deepcopy(each)) for each in (*PLACE, *more)) if stmt]
    assert len(session.told) == len(PLACE) + len(more)
    return session


def told(out):
    return " ".join(s["text"] for s in out if s["op"] == "note")


def says(monkeypatch, session, text, lines=(), **kwargs):
    kwargs.setdefault("capabilities", EXACT)
    replies = lines if isinstance(lines, dict) else {"director": list(lines)}
    out, calls, _ = run(monkeypatch, copy.deepcopy(replies), text=text, session=session, **{"user_state": IN, **kwargs})
    return [s for s in out if s["op"] not in ("status", "think")], calls


def outside(world, room="hall"):
    """All of a world that is not in the kitchen."""
    return copy.deepcopy({
        "things": {key: thing for key, thing in world.things.items() if thing.get("room") == room or not thing.get("room")}, "globals": world.globals, "structure": world.structure,
        "made": world.models["oil_lamp"]["parts"], "rules": {key: world.rules.get(key) for key in ("way_in", "stare")}, "extras": world.extras, "button": world.things.get("button")})


def replayed(session, out):
    """The world of a headset that is told the place and then what was sent, from nothing."""
    other = Session("replay")
    saves.restore(other, "\n".join(json.dumps(s) for s in (*session.told, *out)).encode(), CATALOG)
    return other.world


# ---------------------------------------------------------------------------- one room of two

def test_a_room_is_changed_and_the_one_beside_it_is_as_it_was(monkeypatch):
    session = place()
    before = outside(session.world)
    out, calls = says(monkeypatch, session, "redecorate the kitchen", [*GLOBAL, *LOCAL, {"op": "say", "text": "It has a vase now."}])
    assert outside(session.world) == before
    assert session.world.things["vase"]["room"] == "kitchen" and session.world.things["stove"]["tint"] == "#FF0000"
    assert "ONLY THE KITCHEN" in calls[0]["content"] and "the room `kitchen`" in calls[0]["content"]
    after = replayed(session, out)
    assert outside(after) == before and after.things == session.world.things and after.rules == session.world.rules, "and so it is for who plays it back"


def test_whoever_writes_is_held_to_it(monkeypatch):
    """The director, a modeller, and who is asked to put the game right."""
    session = place()
    before = outside(session.world)
    many = [{"op": "spawn", "id": f"jar_{n}", "asset": "cube", "room": "kitchen", "at": [n / 4, 0, 1]} for n in range(8)]
    jug = {"op": "make", "name": "jug", "kind": "thing", "parts": LAMP["parts"], "refine": "a blue jug with a handle"}
    broken = {"op": "when", "id": "never", "event": "grab", "target": "zeppelin", "do": [{"act": "sound", "name": "pop"}]}
    worse = [*GLOBAL, {"op": "when", "id": "stare", "event": "near", "target": "jug", "do": [{"act": "lose"}]}, {"op": "spawn", "id": "ghost", "asset": "cube", "room": "hall", "at": [0, 0, 0]}]
    replies = {"director": [jug, {"op": "spawn", "id": "jug", "asset": "jug", "room": "kitchen", "at": [0, 0, 2]}, *many, *GLOBAL, broken, {"op": "say", "text": "Jugs."}],
               "craft": [{**LAMP, "name": "oil_lamp", "parts": LAMP["parts"] * 9}], "repair": [{**broken, "target": "jug"}, *worse]}
    out, calls = says(monkeypatch, session, "redecorate only the kitchen as a game", replies)
    assert set(asked(calls)) == {"director", "craft", "repair"}
    assert outside(session.world) == before and outside(replayed(session, out)) == before
    assert len(session.world.models["jug"]["parts"]) == 9 and session.world.rules["never"]["target"] == "jug" and "ghost" not in session.world.things
    assert all("ONLY THE KITCHEN" in call["content"] for call in calls if call["who"] != "craft")


def test_so_are_the_passes_that_dress_a_place_and_give_it_a_game(monkeypatch):
    session = place()
    before = outside(session.world)
    path = {"op": "road", "id": "path", "points": [[22, 0, 22], [28, 0, 28]], "width": 1}
    beds = [{"op": "spawn", "id": f"bed_{n}", "asset": "flower", "at": [22 + n / 2, 0, 27]} for n in range(8)]
    inside = {"op": "spawn", "id": "gnome", "asset": "cube", "at": [26, 0, 24]}
    out, calls = says(monkeypatch, session, "redecorate only the garden", {
        "director": [path, *beds, {"op": "say", "text": "Beds."}], "detail": [*GLOBAL, inside, {"op": "scatter", "id": "weeds", "asset": "flower", "count": 40, "area": "everywhere"}],
        "play": [*GLOBAL, {"op": "when", "id": "find", "event": "grab", "target": "bed_1", "do": [{"act": "sound", "name": "coin"}]}, {"op": "say", "text": "Find the bed."}]})
    assert set(asked(calls)) == {"director", "detail", "play"} and all("ONLY THE GARDEN" in call["content"] for call in calls)
    after = outside(session.world)
    new = {"path", "gnome", *(bed["id"] for bed in beds)}
    assert {key for key in after["things"] if key not in before["things"]} == new - {"path"} and "find" in session.world.rules
    assert after["extras"].pop("road:path") and {**after, "things": {key: thing for key, thing in after["things"].items() if key not in new}} == before
    assert not told(out), "what somebody thought of adding, nobody misses"


def test_more_detail_in_one_room_is_for_that_room(monkeypatch):
    session = place()
    before = outside(session.world)
    out, calls = says(monkeypatch, session, "add more detail to the kitchen", [LOCAL[0], *GLOBAL])
    assert outside(session.world) == before and "vase" in session.world.things and all("ONLY THE KITCHEN" in call["content"] for call in calls)


def test_a_group_that_is_in_both_is_changed_in_the_one(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "repaint the kitchen", [{"op": "modify", "id": "oil_lamp", "tint": "#00FF00"}])
    assert [s["id"] for s in out if s["op"] == "modify"] == ["lamp_1"]
    assert session.world.things["lamp_1"]["tint"] == "#00FF00" and "tint" not in session.world.things["lamp_2"]
    assert "the oil lamp outside it" in told(out)


def test_and_taken_away_from_the_one(monkeypatch):
    crumbs = [{"op": "scatter", "id": f"crumbs_{n}", "asset": "coin", "count": 5, "room": room} for n, room in ((1, "kitchen"), (2, "hall"))]
    for line, one in (({"op": "remove", "id": "oil_lamp"}, "lamp_1"), ({"op": "modify", "id": "crumbs", "count": 0}, "crumbs_1")):
        session = place(*crumbs)
        before = outside(session.world)
        out, _ = says(monkeypatch, session, "clear out the kitchen", [line])
        assert one not in session.world.things and outside(session.world) == before and outside(replayed(session, out)) == before, line
        assert [s["id"] for s in out if s["op"] == line["op"]] == [one]


def test_how_a_thing_is_made_that_the_next_room_has_too_is_not_changed_on_the_side(monkeypatch):
    session = place()
    other = {**LAMP, "parts": LAMP["parts"] * 3}
    out, _ = says(monkeypatch, session, "redecorate the kitchen", [other, {**other, "name": "kitchen_lamp"}, {"op": "spawn", "id": "lamp_1", "asset": "kitchen_lamp", "room": "kitchen", "at": [1, 0, 0]}])
    assert len(session.world.models["oil_lamp"]["parts"]) == 1 and "didn't change how every oil lamp is made." in told(out)
    assert session.world.things["lamp_1"]["asset"] == "kitchen_lamp" and session.world.things["lamp_2"]["asset"] == "oil_lamp"


def test_what_only_this_room_has_can_be_made_another_way(monkeypatch):
    session = place({**LAMP, "name": "kettle"}, {"op": "spawn", "id": "kettle", "asset": "kettle", "room": "kitchen", "at": [0, 0, 2]})
    out, _ = says(monkeypatch, session, "redecorate the kitchen", [{**LAMP, "name": "kettle", "parts": LAMP["parts"] * 4}])
    assert len(session.world.models["kettle"]["parts"]) == 4 and not told(out)


def test_a_rule_that_reaches_out_of_the_room_stays_and_one_of_its_own_can_be_changed(monkeypatch):
    session = place()
    mine = {"op": "when", "id": "hot", "event": "grab", "target": "stove", "do": [{"act": "sound", "name": "pop"}]}
    out, _ = says(monkeypatch, session, "redecorate the kitchen", [{"op": "remove", "id": "way_in"}, {**mine, "id": "way_in"}, {"op": "remove", "id": "button"}, mine, {"op": "remove", "id": "lamp_1"}])
    assert session.world.rules["way_in"]["do"][0]["act"] == "door" and "button" in session.world.things and session.world.rules["hot"]["do"][0]["name"] == "pop" and "lamp_1" not in session.world.things
    assert "the rule way in" in told(out) and "the button (something outside it needs that)" in told(out)
    says(monkeypatch, session, "redecorate the kitchen", [{"op": "remove", "id": "hot"}])
    assert "hot" not in session.world.rules


def test_a_thing_is_not_carried_out_of_it(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "rearrange the kitchen", [{"op": "modify", "id": "stove", "move": [0, 0, 20]}, {"op": "modify", "id": "lamp_1", "move": [-1, 0, 0]}])
    assert "didn't put the stove outside it" in told(out) and session.world.things["stove"]["at"][2] == 2
    assert session.world.things["lamp_1"]["at"][0] == 0


# ---------------------------------------------------------------------------- what they are told

def test_what_was_left_is_told_once_and_plainly(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "redecorate the kitchen", [GLOBAL[0], GLOBAL[0], GLOBAL[1], GLOBAL[15], *LOCAL, {"op": "say", "text": "Done."}])
    assert [s["text"] for s in out if s["op"] == "note"] == ["I kept to the kitchen, so I didn't change the sky or the ground and didn't put the rug outside it. Ask for that by itself if you want it."]
    assert session.history[-1][1].startswith("Done.") and "I kept to the kitchen" in session.history[-1][1], "so that they can go on from it"


def test_nothing_is_said_of_it_when_nothing_was_left(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "redecorate the kitchen", LOCAL)
    assert not told(out)


def test_what_was_not_done_is_not_said_to_be(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "redecorate the kitchen", [GLOBAL[0], {"op": "say", "text": "It is night now."}])
    assert [s["op"] for s in out] == ["note", "done"] and out[-1]["outcome"] == "answered"


def test_asked_for_by_itself_it_is_done(monkeypatch):
    session = place()
    says(monkeypatch, session, "redecorate only the kitchen", GLOBAL)
    out, calls = says(monkeypatch, session, "make it night and take the lamps away everywhere", [GLOBAL[0], {"op": "remove", "id": "lamp_2"}, {"op": "remove", "id": "lamp_1"}])
    assert session.world.globals["sky"]["preset"] == "night_stars" and not {"lamp_1", "lamp_2"} & set(session.world.things) and not told(out) and "ONLY THE" not in calls[0]["content"]


# ---------------------------------------------------------------------------- out of doors

def test_a_zone_is_a_part_and_the_ground_round_it_is_not(monkeypatch):
    session = place()
    out, calls = says(monkeypatch, session, "add flowers only in the garden", [
        {"op": "spawn", "id": "tulip", "asset": "flower", "at": [27, 0, 27]}, {"op": "spawn", "id": "weed", "asset": "flower", "at": [33, 0, 27]}, {"op": "spawn", "id": "row", "asset": "flower", "at": [22, 0, 25], "repeat": 9, "step": [2, 0, 0]},
        {"op": "remove", "id": "rose"}, {"op": "remove", "id": "oak"}, {"op": "remove", "id": "garden"}])
    things = session.world.things
    assert "tulip" in things and "rose" not in things and "oak" in things and not {"weed", "row"} & set(things)
    assert "didn't put the weed or the row outside it" in told(out) and "10 by 10 m round [25,0,25]" in calls[0]["content"]


def test_it_is_that_ground_wherever_they_stand(monkeypatch):
    session = place()
    says(monkeypatch, session, "add flowers only in the garden", [{"op": "spawn", "id": "tulip", "asset": "flower", "at": [0, 0, 2]}, {"op": "spawn", "id": "weed", "asset": "flower", "at": [25, 0, 25]}], frame=[25.0, 25.0, 90.0])
    assert "tulip" in session.world.things and "weed" not in session.world.things


def test_so_are_the_things_that_have_a_name_in_common(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "redecorate only the market", [
        {"op": "modify", "id": "market_stall_1", "tint": "#FF0000"}, {"op": "modify", "id": "cube", "scale": 2}, {"op": "spawn", "id": "crate", "asset": "cube", "at": [-22, 0, 26]}, {"op": "spawn", "id": "far", "asset": "cube", "at": [0, 0, 26]}])
    things = session.world.things
    assert things["market_stall_1"]["tint"] == "#FF0000" and things["market_stall_2"]["scale"] == 2 and "scale" not in things["stove"] and "crate" in things and "far" not in things


def test_a_thing_with_the_name_of_the_zone_belongs_to_it(monkeypatch):
    session = place({"op": "spawn", "id": "garden", "asset": "cube", "at": [35, 0, 25]})
    says(monkeypatch, session, "paint only the garden red", [{"op": "modify", "id": "garden", "tint": "#FF0000"}, {"op": "modify", "id": "oak", "tint": "#FF0000"}])
    assert session.world.things["garden"]["tint"] == "#FF0000" and "tint" not in session.world.things["oak"]


def test_what_hangs_on_something_elsewhere_or_on_them_is_not_of_it(monkeypatch):
    session = place()
    says(monkeypatch, session, "redecorate the kitchen", [{"op": "fx", "id": f"on_{who}", "kind": "fire", "on": who} for who in ("stove", "portrait", "player")])
    assert "fx:on_stove" in session.world.extras and not {"fx:on_portrait", "fx:on_player"} & set(session.world.extras)


def test_what_is_under_a_room_that_is_high_in_the_air_is_not_in_it(monkeypatch):
    session = Session("t")
    checker = Checker(CATALOG, session.world, None, structures=True, wide=True, play=True)
    for stmt in ({"op": "structure", "id": "ship", "altitude": 60, "halls": False, "rooms": [{"id": "bridge", "size": [8, 8]}]}, {"op": "spawn", "id": "house", "asset": "cube", "at": [0, 0, 0]}, {"op": "spawn", "id": "seat", "asset": "chair", "room": "bridge", "at": [0, 0, 0]}):
        assert checker.check(stmt)
    says(monkeypatch, session, "clear the bridge", [{"op": "remove", "id": "house"}, {"op": "remove", "id": "seat"}])
    assert set(session.world.things) == {"house"}


# ---------------------------------------------------------------------------- which part

@pytest.mark.parametrize("text", ["change only the sky", "only change the lighting", "change only the colour of the roof"])
def test_what_is_no_part_of_a_place_is_no_limit(text):
    assert area.read(text, place().world, IN, CATALOG) is None


def test_a_place_with_no_parts_is_changed_as_before():
    session = Session("t")
    session.world.apply({"op": "spawn", "id": "rose", "asset": "flower", "at": [1, 0, 5]})
    assert area.read("only change the garden", session.world, "", CATALOG) is None


@pytest.mark.parametrize("text", ["redecorate only the bathroom", "tidy up only the attic", "add chairs only in the cellar", "only change the attic", "change only the guest bedroom"])
def test_a_part_that_is_not_known_changes_nothing(monkeypatch, text):
    session = place()
    before = outside(session.world), dict(session.world.things)
    out, calls = says(monkeypatch, session, text, [*LOCAL, *GLOBAL])
    assert not calls and [s["op"] for s in out] == ["say", "done"] and out[-1]["outcome"] == "answered" and (outside(session.world), session.world.things) == before
    assert out[0]["text"].startswith("I don't know which part of this place the ") and "I know the kitchen, the hall, the garden." in out[0]["text"]


def test_nor_does_one_that_could_be_two(monkeypatch):
    session = Session("t")
    Checker(CATALOG, session.world, None, structures=True, wide=True, play=True).check({"op": "structure", "id": "inn", "rooms": [{"id": "bedroom_1", "size": [6, 6]}, {"id": "bedroom_2", "size": [6, 6]}]})
    out, calls = says(monkeypatch, session, "redecorate the bedroom", LOCAL, user_state="on foot; outside")
    assert not calls and "the bedroom 1 or the bedroom 2" in out[0]["text"]
    assert isinstance(area.read("redecorate the bedroom 2", session.world), area.Area) and area.read("redecorate the bedroom", session.world, "on foot; structure inn; room bedroom_1").rooms == {"bedroom_1"}
    assert area.read("redecorate the bedrooms", session.world).rooms == {"bedroom_1", "bedroom_2"}


@pytest.mark.parametrize("text,rooms,zones", [
    ("redecorate this room", {"kitchen"}, set()), ("just repaint the kitchen, please", {"kitchen"}, set()), ("make the kitchen cozy", {"kitchen"}, set()), ("put a table in the kitchen and leave everything else alone", {"kitchen"}, set()),
    ("change the hall only", {"hall"}, set()), ("add lamps, but only in the hall", {"hall"}, set()), ("redecorate the kitchen and the hall", {"kitchen", "hall"}, set()), ("change only the kitchen and the garden", {"kitchen"}, {"garden"}),
    ("redecorate only the house", {"kitchen", "hall"}, set()), ("make the garden spooky without touching anything else", set(), {"garden"}), ("fill the kitchen with balloons", {"kitchen"}, set())])
def test_which_part_it_is(text, rooms, zones):
    found = area.read(text, place().world, IN, CATALOG)
    assert found.rooms == rooms and found.zones == zones


@pytest.mark.parametrize("text", [
    "add a lamp in the kitchen", "make the kitchen bigger", "make the kitchen brighter", "paint the kitchen walls blue", "redecorate the kitchen and make it night", "redecorate the kitchen and add a tower outside", "make the garden spooky",
    "build a castle with ghosts only in the kitchen", "add a ghost that appears only in the kitchen", "make the ghost appear only in the kitchen", "add ghosts only in the dark", "add fish only in the pond", "add birds only in the oak",
    "change only the sky", "when I enter only the kitchen turn on the light", 'a sign that says "redecorate only the kitchen"', "don't change only the kitchen", "why did you change only the kitchen", "build a kitchen", "just add a kitchen",
    "fix the kitchen", "fix the kitchen door", "change the kitchen's lamp", "clear the way", "decorate the tree", "decorate the house", "redecorate the whole place", "turn the kitchen into a library", "what is in the kitchen"])
def test_what_only_sounds_like_it_is_no_limit(monkeypatch, text):
    session = place()
    assert area.read(text, session.world, IN, CATALOG) is None


def test_and_goes_on_as_it_came(monkeypatch):
    session = place()
    out, calls = says(monkeypatch, session, "make the kitchen brighter", [GLOBAL[0], {"op": "say", "text": "Brighter."}])
    assert session.world.globals["sky"]["preset"] == "night_stars" and "ONLY THE" not in calls[0]["content"] and not told(out)


def test_an_older_headset_is_held_to_it_too(monkeypatch):
    session = place()
    says(monkeypatch, session, "change only the oak", [{"op": "remove", "id": "rose"}, {"op": "modify", "id": "oak", "scale": 2}], capabilities="structures-v1,structures-v2")
    assert "rose" in session.world.things and session.world.things["oak"]["scale"] == 2
