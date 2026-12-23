"""What was cut short is gone on with when they say so: what is done is not done again, and what they changed or took away stays as they left it
(parts.py, rest.py)."""

import asyncio
import json
from contextlib import aclosing

import pytest

from imagine import config, delivered, feedback, llm, parts, saves, turn, which
from imagine.session import Session

from test_delivered import came, header, spawn
from test_fanout import CATALOG, NEW, PLAYBOOK, PROMPTS, run, who_is_asked

ASK = "a village, an orchard and a market"
CART = {"op": "make", "name": "market_cart", "kind": "thing", "parts": [{"shape": "cube"}] * 3}
HUT = {"op": "make", "name": "mud_hut", "kind": "thing", "parts": [{"shape": "cube"}] * 3}
GROUND = [{"op": "terrain", "type": "flat"}, {"op": "sky", "preset": "dawn"}]
VILLAGE = [HUT, spawn("village_hut_1", "mud_hut"), spawn("village_hut_2", "mud_hut"), spawn("village_well", "well")]
ORCHARD = [spawn(f"orchard_tree_{n}", "tree") for n in (1, 2, 3, 4)]
MARKET = [CART, spawn("market_cart_1", "market_cart"), spawn("market_seller", "person", persona="Sells apples")]
SAY = {"op": "say", "text": "There you are."}
ALL = [*GROUND, *VILLAGE, *ORCHARD, *MARKET, SAY]
NIGHT = [{"op": "sky", "preset": "night_stars"}, {"op": "say", "text": "Dark."}]
OFFER = 'say "continue" and I will go on with'


class Headset:
    """One that plays what it is sent, can be told to stop, and then tells the server what there is."""

    def __init__(self, monkeypatch, reports=True):
        self.monkeypatch, self.session, self.turn, self.reports, self.here, self.stops = monkeypatch, Session("t"), 0, reports, {}, 0

    def says(self, text, lines, stop=None, played=None, hang=False, detail=()):
        """`stop`: they press stop when so many lines of the place have come, and as many of these as `played` have been put up by then."""
        self.turn += 1
        self.asked, out = [], []
        report = header(self.turn, played=getattr(self, "played", (0, 0))) if self.reports else ""

        async def fake(system, content, model=None):
            self.asked.append(who_is_asked(content))
            if self.asked[-1] == "director":
                self.told = content
            for line in lines if self.asked[-1] == "director" else detail if self.asked[-1] == "detail" else ():
                await asyncio.sleep(0)
                yield json.dumps(line)
            if hang and self.asked[-1] == "director":
                raise llm.LLMTimeout("quiet")

        async def go():
            n = 0
            async with aclosing(turn.run_turn(self.session, CATALOG, PROMPTS, outcomes=report, text=text, capabilities=NEW + ",edits-v1", playbook=PLAYBOOK)) as statements:
                async for line, stmt in _numbered(statements):
                    out.append(stmt)
                    of_the_place = stmt["op"] not in ("status", "say", "note", "think", "done", "error")
                    if of_the_place and (played is None or n < played):
                        self.plays(stmt)
                        self.played = (self.turn, line)
                    n += of_the_place
                    if stop is not None and n >= stop and self.asked:
                        return

        self.monkeypatch.setattr(config, "OFFLINE", False)
        self.monkeypatch.setattr(llm, "stream_lines", fake)
        asyncio.run(go())
        self.said = [s["text"] for s in out if s["op"] in ("say", "note")] + [s["message"] for s in out if s["op"] == "error"]
        if stop is not None:
            self.stops += 1
            self.tells()
        return [s.get("id") or s.get("name") or s["op"] for s in out if s["op"] in saves.KEPT]

    def plays(self, stmt):
        key = feedback.key_of(stmt)
        if key:
            self.here.pop(key, None)
            self.here[key] = stmt

    def loses(self, id):
        """Something that a rule of the place, and no request, takes away."""
        del self.here[f"thing:{id}"]

    def tells(self, goes_on=True):
        report = feedback.read(header(self.turn + 1, played=self.played)) if self.reports and goes_on else None
        before, self.session = self.session, Session(f"t{self.stops}")
        saves.restore(self.session, "\n".join(map(json.dumps, self.here.values())).encode(), CATALOG, before if goes_on else None, report)

    @property
    def things(self):
        return set(self.session.world.things)


async def _numbered(statements):
    line = 0
    async for stmt in statements:
        line += 1
        yield line, stmt


@pytest.fixture(params=[True, False], ids=["", "a headset that says nothing of what became of it"])
def headset(request, monkeypatch):
    """Stopped when the village stood and the orchard was begun."""
    one = Headset(monkeypatch, request.param)
    one.says(ASK, ALL, stop=len(GROUND) + len(VILLAGE) + 1)
    assert one.things == {"village_hut_1", "village_hut_2", "village_well", "orchard_tree_1"}
    return one


# ---------------------------------------------------------------------------- the three parts

def test_a_stopped_build_stays_stopped_and_they_are_told_once_what_is_still_to_come(headset):
    before = headset.things
    assert headset.says("make it night", NIGHT) == ["sky"] and headset.asked == ["director"] and headset.things == before
    assert headset.said[-1] == f"The orchard and the market are still to come: {OFFER} them."
    headset.says("make it day", NIGHT)
    assert headset.said == ["Dark."]


def test_the_rest_is_written_and_what_is_done_is_not(headset):
    headset.says("move the first hut", [{"op": "modify", "id": "village_hut_1", "move": [2, 0, 0]}])
    moved = dict(headset.session.world.things["village_hut_1"])
    out = headset.says("continue", ALL)
    assert out == ["orchard_tree_2", "orchard_tree_3", "orchard_tree_4", "market_cart", "market_cart_1", "market_seller"], "though all of it was written again"
    assert headset.session.world.things["village_hut_1"] == moved
    assert set(headset.asked) <= {"director", "craft"}, "nobody dresses the place anew"
    assert f'"{ASK}"' in headset.told and "- There, and done: a village." in headset.told
    assert "- Still to come: an orchard (ids that begin with `orchard_`), of which there is orchard_tree_1 so far." in headset.told and "- Still to come: a market (ids that begin with `market_`)." in headset.told
    assert headset.said[-1] == "There you are.", "and nothing is missing"
    headset.says("continue", [SAY])
    assert "GO ON WITH" not in headset.told, "there is nothing left to go on with"


def test_no_line_of_it_touches_what_stands(headset):
    before = {key: dict(thing) for key, thing in headset.session.world.things.items()}
    out = headset.says("continue", [{"op": "clear"}, {"op": "remove", "id": "village_well"}, {"op": "modify", "id": "village_hut_1", "tint": "#FF0000"}, {"op": "terrain", "type": "dunes"},
                                    spawn("orchard_tree_1", "ladder"), spawn("market_cart_1", "barrel"), {"op": "modify", "id": "market_cart_1", "tint": "#00FF00"}])
    assert out == ["m_orchard_tree_1", "market_cart_1", "market_cart_1"], "an id that is taken is given another, and what is new may be changed"
    assert {key: thing for key, thing in headset.session.world.things.items() if key in before} == before


def test_what_they_took_away_does_not_come_back(headset):
    headset.says("remove the well and the first tree", [{"op": "remove", "id": "village_well"}, {"op": "remove", "id": "orchard_tree_1"}])
    out = headset.says("continue", [spawn("village_well", "well"), spawn("well", "well"), *ALL, spawn("village_hut_3", "mud_hut")])
    assert "village_well" not in out and "orchard_tree_1" not in out and "village_hut_3" not in out
    assert "They took away village_well, orchard_tree_1: that is not to come back" in headset.told
    assert "orchard_tree_2" in out


def test_stopped_a_second_time_it_is_still_known_what_is_left(headset):
    assert headset.says("continue", [*ORCHARD, *MARKET], stop=2) == ["orchard_tree_2", "orchard_tree_3"]
    headset.says("make it night", NIGHT)
    assert headset.said[-1] == f"The orchard and the market are still to come: {OFFER} them."
    assert headset.says("continue", [*ORCHARD, *MARKET], stop=3) == ["orchard_tree_4", "market_cart", "market_cart_1"]
    headset.says("make it day", NIGHT)
    assert headset.said[-1] == f"The market is still to come: {OFFER} it."
    assert headset.says("continue", [*ALL, spawn("orchard_tree_5", "tree")]) == ["market_seller"]
    count = [thing["asset"] for thing in headset.session.world.things.values()]
    assert (count.count("mud_hut"), count.count("oak_tree"), count.count("market_cart")) == (2, 4, 1)


def test_each_time_is_a_request_of_its_own_with_its_own_allowance(headset, monkeypatch):
    monkeypatch.setattr(config, "TURN_TOKENS", 100)
    assert headset.says("continue", ALL) == [] and headset.asked == [] and "no room left" in headset.said[0]
    monkeypatch.setattr(config, "TURN_TOKENS", 0)
    assert "market_seller" in headset.says("continue", ALL), "and it is as open as it was"


@pytest.mark.parametrize("how", ["reset", "load", "clear"])
def test_with_another_place_there_is_nothing_to_go_on_with(headset, how):
    if how == "reset":
        headset.session.reset()
    elif how == "load":
        headset.tells(goes_on=False)
    else:
        headset.says("a desert", [{"op": "clear"}, {"op": "terrain", "type": "dunes"}, spawn("rock", "rock")])
        assert not any("still to come" in said for said in headset.said)
    headset.says("continue", [spawn("camel", "camel")])
    assert "GO ON WITH" not in headset.told and 'USER SAYS: "continue"' in headset.told


# ---------------------------------------------------------------------------- how far it had got

def test_what_was_written_and_never_put_up_is_still_to_come(monkeypatch):
    """The server is done long before the headset is: all of it was written, and the last of it never seen."""
    one = Headset(monkeypatch)
    one.says(ASK, ALL, stop=len(ALL) - 1, played=len(GROUND) + len(VILLAGE) + len(ORCHARD))
    assert [part.word for part in one.session.wanted.builds[-1].open] == ["market"]
    assert one.says("continue", MARKET) == ["market_cart", "market_cart_1", "market_seller"]


@pytest.mark.parametrize("market", [MARKET, [spawn("stall_1", "crate"), spawn("stall_2", "crate"), spawn("seller", "person")]], ids=["", "the market by another name"])
def test_stopped_while_it_was_dressed_every_part_is_there(monkeypatch, market):
    one = Headset(monkeypatch)
    one.says(ASK, [*GROUND, *VILLAGE, *ORCHARD, *market, SAY], stop=len(ALL), detail=[spawn("d_lamp", "street_lamp"), spawn("d_bench", "bench")])
    assert "d_lamp" in one.things and one.session.wanted.builds[-1].open == []
    one.says("make it night", NIGHT)
    assert one.said[-1] == "What you asked for before was cut short. Say \"continue\" and I will go on with it."
    assert one.says("continue", [*GROUND, *VILLAGE, *market, spawn("d_lamp", "street_lamp"), spawn("fence", "fence")]) == ["fence"]


def test_what_was_asked_for_by_number_is_still_to_come_and_not_missing(monkeypatch):
    one = Headset(monkeypatch)
    one.says("a hut, four lanterns and a wizard", [spawn("hut", "hut"), spawn("lanterns_1", "lantern")], stop=2)
    one.says("make it night", NIGHT)
    assert one.said[-1] == f"The four lanterns and the wizard are still to come: {OFFER} them."
    one.says("continue", [*[spawn(f"lanterns_{n}", "lantern") for n in (2, 3, 4)], SAY])
    assert one.said[-1].startswith("What you asked for is not all here: I find no wizard"), "gone on with, and it did not come"


def test_what_the_stopped_turn_does_on_its_way_out_is_nobodys_business(monkeypatch):
    one = Headset(monkeypatch)
    one.says(ASK, ALL, stop=len(GROUND) + len(VILLAGE) + 1)
    before = one.session
    one.tells()
    for build in one.session.wanted.builds:
        build.finish()
    one.session = before
    one.tells()
    assert [part.word for part in one.session.wanted.builds[-1].open] == ["orchard", "market"]


def test_what_went_before_the_stop_was_there_and_is_not_missed(monkeypatch):
    """A well that a rule blew up: the headset says how far it had got, and so it is no part of what never came."""
    for reports, still in ((True, {"market"}), (False, {"village", "market"})):
        one = Headset(monkeypatch, reports)
        real = one.tells
        one.tells = lambda: (one.loses("village_well"), real())
        one.says(ASK, ALL, stop=len(GROUND) + len(VILLAGE) + len(ORCHARD) + 1)
        assert {part.noun for part in one.session.wanted.builds[-1].open} == {parts._part(parts._FIRST.fullmatch(f"a {word}")).noun for word in still}, "an older headset cannot tell the two apart"


def test_out_of_time_they_are_told_at_once(monkeypatch):
    one = Headset(monkeypatch)
    one.says(ASK, [*GROUND, *VILLAGE, *ORCHARD[:2]], hang=True)
    assert one.said == [f"The AI took too long and stopped partway. What's built so far stays. The orchard and the market are still to come: {OFFER} them."]
    out = one.says("yes please", ALL)
    assert out[:2] == ["orchard_tree_3", "orchard_tree_4"] and out[-1] == "market_seller"


def test_what_is_no_list_is_gone_on_with_too(monkeypatch):
    one = Headset(monkeypatch)
    one.says("a zombie game in a graveyard", [*GROUND, spawn("grave_1", "tombstone"), spawn("zombie_1", "zombie"), SAY], stop=3)
    assert one.says("continue", [*GROUND, spawn("grave_1", "tombstone"), spawn("grave", "tombstone"), spawn("zombie_1", "zombie"), SAY]) == ["grave", "zombie_1"]
    assert '"a zombie game in a graveyard"' in one.told and "They took away" not in one.told


def test_only_the_part_they_name(headset):
    out = headset.says("continue with the market", ALL)
    assert out == ["market_cart", "market_cart_1", "market_seller"]
    assert headset.said[-1].endswith(f"The orchard is still to come: {OFFER} it.")
    assert headset.says("yes", ALL) == ["orchard_tree_2", "orchard_tree_3", "orchard_tree_4"]


def test_a_part_they_speak_of_themselves_is_no_longer_waited_for(headset):
    headset.says("forget the market", [SAY])
    headset.says("continue", ALL)
    assert not {"market_cart_1", "market_seller"} & headset.things and "orchard_tree_4" in headset.things


def test_when_they_have_seen_to_every_part_themselves_there_is_nothing_left(headset):
    headset.says("plant three more trees in the orchard", [spawn("tree_9", "tree"), SAY])
    headset.says("and put up the market", [*MARKET, SAY])
    headset.says("continue", ALL)
    assert "GO ON WITH" not in headset.told


# ---------------------------------------------------------------------------- only when they say so

@pytest.mark.parametrize("text", ["continue the path to the lake", "keep going north", "finish the wall", "continue the story", "go on a rollercoaster", "finish it off with a flag", "carry on my wayward son", "resume the music",
                                  "make the market bigger", "continue with the bridge", "keep building towers", "build the rest of the wall", "add the missing roof"])
def test_what_sounds_like_it_and_is_not_goes_on_as_it_came(headset, text):
    headset.says(text, NIGHT)
    assert "GO ON WITH" not in headset.told and "ONLY WHAT" not in headset.told and f'USER SAYS: "{text}"' in headset.told


@pytest.mark.parametrize("text", ["Continue.", "go on", "keep going please", "carry on building", "finish it", "build the rest", "ok, continue", "continue where you left off", "finish what you started", "add what's missing", "please go on with the rest"])
def test_what_means_it(headset, text):
    headset.says(text, ALL)
    assert "GO ON WITH" in headset.told


def test_go_on_means_it_only_while_that_is_what_they_speak_of(headset):
    headset.says("make it night", NIGHT)
    headset.session.wanted.offered -= which.SECONDS
    headset.says("finish it", NIGHT)
    assert "GO ON WITH" not in headset.told
    headset.says("continue", ALL)
    assert "GO ON WITH" in headset.told


@pytest.mark.parametrize("text", [ASK, "make the first hut bigger"])
def test_when_nothing_had_come_yet_it_is_asked_for_as_the_first_time(monkeypatch, text):
    one = Headset(monkeypatch)
    one.says("a hut", [*GROUND, spawn("first_hut", "hut"), SAY])
    one.says(text, VILLAGE, stop=0, played=0)
    one.says("continue", [])
    assert "GO ON WITH" not in one.told and 'USER SAYS: "continue"' not in one.told and text in one.told


def test_a_small_change_of_which_a_part_was_made_is_not_made_twice(headset):
    bigger = [{"op": "modify", "id": "village_hut_1", "tint": "#FF0000"}, {"op": "modify", "id": "village_hut_2", "tint": "#FF0000"}]
    headset.says("make the huts red", bigger, stop=1)
    headset.says("continue", [SAY])
    assert 'USER SAYS: "continue"' in headset.told and "GO ON WITH" not in headset.told, "that is asked for as it was said, for whoever sees what there is"


def test_the_sky_that_never_came_may_still_come_when_that_is_what_was_asked_for(monkeypatch):
    for stop, sky in ((2, True), (3, False)):
        one = Headset(monkeypatch)
        one.says("a hut", [*GROUND, spawn("first_hut", "hut"), SAY])
        lines = [spawn("moon_lamp", "street_lamp"), spawn("cat", "cat"), NIGHT[0], SAY]
        one.says("an eerie night with a cat by a lamp post", lines, stop=stop)
        assert ("sky" in one.says("continue", lines)) is sky


# ---------------------------------------------------------------------------- and how it is asked for

def test_whoever_builds_it_is_told_to_finish_one_before_the_next(monkeypatch):
    for text, told in ((ASK, True), ("a village with an orchard", False), ("make the village and the orchard bigger", False)):
        _, calls, _ = run(monkeypatch, {"director": [SAY]}, text=text)
        assert ("ASKED FOR IN PARTS: a village (`village_`); an orchard (`orchard_`); a market (`market_`)." in calls[0]["content"]) is told
        assert ("ASKED FOR IN PARTS" in calls[0]["content"]) is told


@pytest.mark.parametrize("text, listed", [
    ("Build a village, orchard and market", "village orchard market"), ("build me a village. Then an orchard, then a market please", "village orchard market"), ("a world with a village, an orchard with bees and a market", "village orchard market"),
    ("a castle with a moat, a drawbridge and a dragon", "castle drawbridge dragon"), ("three huts and a pair of swans", "huts swans"),
    ("a big, red and shiny ball", ""), ("a wall in red, blue and green", ""), ("when I press the button a door opens and a bell rings", ""), ("tell me about a dragon and a knight", ""), ("a red house and a blue house", ""),
    ("turn a tree and a rock into gold", ""), ("a knight fighting a dragon and a wizard", ""), ('a sign that says "a village, an orchard and a market"', ""), ("put the lamp and the chair by the door", "")])
def test_what_is_a_list_of_things_to_build(text, listed):
    assert " ".join(part.word for part in parts.read(text)) == listed
