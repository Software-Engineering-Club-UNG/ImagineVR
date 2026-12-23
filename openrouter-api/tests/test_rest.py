"""What is missing is brought when they ask for it: that and nothing else, once, and never by itself (rest.py)."""

import json

import pytest

from imagine import config, delivered, saves, which
from imagine.delivered import OFFER
from imagine.session import Session

from test_delivered import came, header, spawn
from test_fanout import CATALOG, NEW, run

CAN = {"op": "make", "name": "watering_can", "kind": "thing", "parts": [{"shape": "cube"}] * 3}
GREENHOUSE = [{"op": "terrain", "type": "flat"}, {"op": "make", "name": "glass_house", "kind": "thing", "parts": [{"shape": "cube"}] * 4}, spawn("greenhouse", "glass_house"), spawn("bench", "table"), CAN,
              {"op": "scatter", "id": "cans", "asset": "watering_can", "count": 4, "area": "front"}, {"op": "say", "text": "A greenhouse."}]
ASK = "a greenhouse with four watering cans"
NIGHT = [{"op": "sky", "preset": "night_stars"}, {"op": "say", "text": "Dark."}]
GOT = {"op": "scatter", "id": "cans", "asset": "watering_can", "count": 2, "area": "left"}


class Player:
    """Somebody with a headset that says, with each request, what became of the ones before it."""

    def __init__(self, monkeypatch):
        self.monkeypatch, self.session, self.turn, self.of = monkeypatch, Session("t"), 0, {}

    def says(self, text, lines, played=None, **kwargs):
        self.turn += 1
        kwargs.setdefault("capabilities", NEW + ",edits-v1")
        out, calls, _ = run(self.monkeypatch, {"director": lines, "craft": [], "detail": [], "play": [], **kwargs.pop("others", {})}, text=text, session=self.session,
                            outcomes=header(self.turn, *self.of.values(), played=played or (self.turn - 1, 999)), **kwargs)
        self.told = [s["text"] for s in out if s["op"] in ("say", "note")]
        self.asked = [call["who"] for call in calls]
        self.calls = calls
        return [s for s in out if s["op"] not in ("say", "note", "status", "done", "think")]

    def finds(self, id, did="placed", **more):
        """What the headset makes of a thing here, from now on."""
        turn, line = self.session.world.source[f"thing:{id}"]
        self.of[id] = came(id, line, did, turn, **more)


@pytest.fixture
def player(monkeypatch):
    """Four cans were asked for, two found room, and they have been told."""
    one = Player(monkeypatch)
    one.says(ASK, GREENHOUSE)
    one.finds("cans", stand=2)
    one.says("make it night", NIGHT)
    assert one.told[-1].endswith("only 2 of the four watering cans." + OFFER)
    return one


# ---------------------------------------------------------------------------- that and nothing else

@pytest.mark.parametrize("text", ["add what is missing", "Yes please.", "add the missing cans", "add the other two watering cans", "put in the missing ones, please"])
def test_only_the_two_that_are_missing_are_asked_for_and_nothing_else_is_touched(player, text):
    before = {key: dict(thing) for key, thing in player.session.world.things.items()}
    out = player.says(text, [
        {"op": "clear"}, {"op": "terrain", "type": "dunes"}, NIGHT[0], CAN, {"op": "remove", "id": "bench"}, {"op": "modify", "id": "cans", "tint": "#FF0000"}, {"op": "modify", "id": "bench", "move": [1, 0, 0]},
        {**GOT, "count": 4}, {**GOT, "id": "more_cans"}, spawn("lamp", "street_lamp"), {"op": "when", "event": "start", "target": "any", "do": [{"act": "remove", "target": "bench"}]}, {"op": "say", "text": "Two more."}])
    assert player.asked == ["director"], "one call, and nobody dresses the place"
    assert [(s["op"], s["id"], s["count"]) for s in out] == [("scatter", "m_cans", 2)]
    assert {key: thing for key, thing in player.session.world.things.items() if key != "m_cans"} == before
    told = player.calls[0]["content"]
    assert "You are not alone on this one" not in player.calls[0]["system"]
    assert "ONLY WHAT IS MISSING" in told and "- four watering cans: 2 more, beside cans (there was room for no more)" in told
    assert player.told == ["Two more."]
    player.says("make it day", NIGHT)
    assert player.told == ["Dark."] and [item for item in player.session.wanted.items if item.need.noun == "can"] == [], "four stand, and that is the end of it"


def test_a_can_they_have_moved_stays_where_they_put_it(player):
    world = player.session.world
    player.of["cans"].update(at=[3, 0, 3], rot=20)
    was = dict(world.things["cans"])
    player.says("add what is missing", [GOT, {"op": "scatter", "id": "cans", "asset": "watering_can", "count": 4}])
    assert world.things["cans"] == was and world.came["thing:cans"].at == (3, 0, 3)
    assert sum(delivered.many(thing) for thing in world.things.values() if thing["asset"] == "watering_can") == 6, "of the four written two stand, and two were added"


def test_what_is_there_by_now_is_not_brought_again(player):
    player.says("make the bench look used", [{"op": "spawn", "id": f"extra_{n}", "asset": "watering_can", "at": [n, 1, 2]} for n in (1, 2)])
    out = player.says("add what is missing", [GOT])
    assert out == [] and player.asked == []
    assert player.told == ["Nothing is missing any more, as far as I can tell."]


def test_a_new_place_owes_nothing_to_the_one_before(player):
    player.says("a desert", [{"op": "clear"}, {"op": "terrain", "type": "dunes"}, spawn("rock", "rock")])
    player.of.clear()
    player.says("add what is missing", [spawn("tent", "tent")])
    assert "ONLY WHAT IS MISSING" not in player.calls[0]["content"], "it is a request like any other"


# ---------------------------------------------------------------------------- once

def test_a_second_failure_says_why_and_that_is_the_end_of_it(player):
    player.says("add what is missing", [GOT])
    player.finds("m_cans", "skipped", why="nowhere to stand")
    player.says("make it day", NIGHT)
    assert player.told == ["Dark.", "I tried once more and still find only 2 of the four watering cans (nowhere to stand). I leave it at that: ask for it somewhere else, or in another way."]
    player.says("make it night", NIGHT)
    assert player.told == ["Dark."]
    out = player.says("add what is missing", [GOT])
    assert out == [] and player.asked == [] and player.told[0].startswith("I tried once more")
    player.says("add two watering cans by the door", [{**GOT, "id": "by_door"}])
    assert player.asked == ["director"], "what they ask for in so many words is asked for"


@pytest.mark.parametrize("lines", [[], [{"op": "say", "text": "Here they are!"}], [spawn("lamp", "street_lamp")]])
def test_when_nothing_of_it_is_written_they_are_told_at_once(player, lines):
    out = player.says("yes", lines)
    assert out == [] and len(player.told) == 1 and player.told[0].startswith("I tried once more and still find only 2 of the four watering cans")


def test_with_no_room_left_nobody_is_asked(player, monkeypatch):
    monkeypatch.setattr(config, "TURN_TOKENS", 100)
    out = player.says("add what is missing", [GOT])
    assert out == [] and player.asked == [] and player.told == ["There is no room left in this request for what is missing, so I changed nothing."]
    monkeypatch.setattr(config, "TURN_TOKENS", 0)
    assert player.says("add what is missing", [GOT]) and player.asked == ["director"], "that was no try"


def test_one_that_was_stopped_was_no_try_either_and_took_nothing_away(player):
    player.says("add what is missing", [GOT])
    was, after = player.session, Session("u")
    kept = [stmt for key, stmt in was.world.things.items() if key != "m_cans"]
    saves.restore(after, "\n".join(map(json.dumps, [was.world.models["watering_can"], *kept])).encode(), CATALOG, was)
    player.session, player.turn = after, 0
    player.of = {"cans": came("cans", 0, "placed", 0, stand=2)}
    out = player.says("add what is missing", [GOT])
    assert [(s["id"], s["count"]) for s in out] == [("m_cans", 2)] and after.world.things["cans"]["count"] == 4


# ---------------------------------------------------------------------------- other things than cans

def test_somebody_who_was_forgotten(monkeypatch):
    one = Player(monkeypatch)
    one.says("a zombie game with a wizard", [{"op": "terrain", "type": "flat"}, spawn("horde", "zombie"), {"op": "say", "text": "Run."}])
    out = one.says("yes please", [spawn("horde", "zombie"), spawn("merlin", "person", name="Merlin", persona="An old wizard", repeat=3, step=[1, 0, 0]), spawn("second", "wizard")])
    assert [(s["id"], s.get("repeat")) for s in out] == [("merlin", None)], "one, and no other"


def test_a_boat_to_drive_beside_the_one_to_look_at(monkeypatch):
    one = Player(monkeypatch)
    one.says("a dock with a boat I can drive", [{"op": "terrain", "type": "beach"}, spawn("dock", "pier"), spawn("boat", "boat"), {"op": "say", "text": "Ahoy."}])
    assert "no boat you can ride" in one.told[-1]
    out = one.says("add what is missing", [{"op": "modify", "id": "boat", "tint": "#FFFFFF"}, spawn("boat", "boat"), spawn("launch", "speedboat")])
    assert [(s["id"], s["asset"]) for s in out] == [("launch", "speedboat")] and "boat cannot be driven, and stays" in one.calls[0]["content"]


def test_a_shopkeeper_with_nothing_to_say_is_given_something(monkeypatch):
    one = Player(monkeypatch)
    one.says("a market with a shopkeeper I can talk to", [{"op": "terrain", "type": "flat"}, spawn("shopkeeper", "person"), {"op": "say", "text": "Hello."}])
    out = one.says("add what is missing", [{"op": "modify", "id": "shopkeeper", "name": "Greta", "persona": "Sells maps", "tint": "#FF0000", "scale": 3}])
    assert out == [{"op": "modify", "id": "shopkeeper", "name": "Greta", "persona": "Sells maps"}]


# ---------------------------------------------------------------------------- only when they say so

@pytest.mark.parametrize("text", ["add the missing puzzle piece", "add the other three lamps", "the wizard is missing", "add what is missing to the story", "add the rest of the furniture", "yes, and make it bigger",
                                  "finish the wall", "fix the door", "add a missing person poster", "make the cans red", "try the other door", "build the missing bridge", "add the other five cans"])
def test_what_sounds_like_it_and_is_not_goes_on_as_it_came(player, text):
    player.says(text, [{"op": "sky", "preset": "dusk"}])
    assert player.asked == ["director"] and "ONLY WHAT IS MISSING" not in player.calls[0]["content"] and f'USER SAYS: "{text}"' in player.calls[0]["content"]


def test_a_yes_is_an_answer_only_to_what_was_just_offered(player, monkeypatch):
    offered = player.session.wanted.offered
    player.says("make it dusk", NIGHT)
    player.says("yes", [])
    assert "ONLY WHAT IS MISSING" not in player.calls[0]["content"], "they have spoken of something else since"
    player.session.wanted.offered = offered - which.SECONDS
    player.says("yes", [])
    assert "ONLY WHAT IS MISSING" not in player.calls[0]["content"], "it was long ago"
    player.session.wanted.offered = offered
    player.says("add what is missing", [GOT])
    player.says("yes", [])
    assert player.asked == ["director"] and "ONLY WHAT IS MISSING" not in player.calls[0]["content"], "and that offer has been taken up"

def test_it_is_only_offered(player):
    """Every request so far was made for what they said, and for nothing else."""
    assert player.asked == ["director"] and 'USER SAYS: "make it night"' in player.calls[0]["content"]
    assert all(delivered.many(thing) == 1 for key, thing in player.session.world.things.items() if key != "cans")
