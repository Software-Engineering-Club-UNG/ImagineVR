"""What a build is held to (brief.py): read from the words of the request, and told alike to everyone who writes a part of it."""

import json

import pytest

from imagine import config, llm, saves
from imagine.brief import HEADING, read, still
from imagine.session import Session

from test_fanout import PROMPTS, asked, run

GARDEN = "a quiet moon garden with three playable bells and no enemies"
BELL = {"op": "make", "name": "moon_bell", "kind": "thing", "parts": [{"shape": "lathe", "profile": [[0.3, 0], [0.1, 0.5]], "color": "#C0C8E0"}],
        "refine": "a silver bell on a crescent stand"}
STONE = {"op": "make", "name": "moon_stone", "kind": "thing", "parts": [{"shape": "blob", "scale": [1, 1, 1], "color": "#808080"}], "refine": "a pale standing stone"}
BELLS = [{"op": "spawn", "id": f"bell_{n}", "asset": "moon_bell", "at": [2 * n, 0, 8]} for n in range(3)]
LAID_OUT = [{"op": "sky", "preset": "night_stars"}, {"op": "terrain", "type": "hills", "material": "grass"}, BELL, STONE, *BELLS,
            {"op": "spawn", "id": "stone", "asset": "moon_stone", "at": [0, 0, 12]}, {"op": "say", "text": "A garden with ten lanterns, a fox and no birds."}]
# a game with no way to win it, so that somebody is asked to put it right
UNWINNABLE = [{"op": "var", "name": "rung", "max": 5}, {"op": "when", "id": "p_won", "event": "becomes", "test": "rung >= 50", "do": [{"act": "win"}]},
              {"op": "when", "id": "p_ring", "event": "press", "target": "moon_bell", "do": [{"act": "add", "var": "rung"}]}, {"op": "say", "text": "Ring them."}]
DONE = [{"op": "say", "text": "Done."}]


def told(call) -> str:
    """The brief as this call was told it, or "" when it was told none."""
    return call["content"].partition(HEADING)[2].partition("\n\n")[0]


def build(monkeypatch, text=GARDEN, lines=LAID_OUT, session=None, **others):
    replies = {"director": lines, "craft": [{**BELL, "parts": BELL["parts"] * 14}], "play": UNWINNABLE, **others}
    _, calls, session = run(monkeypatch, replies, text=text, session=session)
    return calls, session


def by(calls) -> dict:
    return {call["who"] if call["who"] != "craft" else call["content"].split('"')[1]: call for call in calls}


# ---------------------------------------------------------------------------- everyone who writes one build

def test_every_writer_of_the_moon_garden_hears_of_the_three_bells_and_that_there_are_to_be_no_enemies(monkeypatch):
    calls, _ = build(monkeypatch)
    assert asked(calls) == ["craft", "craft", "detail", "director", "play", "repair"], "and nobody is asked just to write the brief"
    who = by(calls)
    for name in ("director", "detail", "play", "repair"):
        assert "three playable bells" in told(who[name]) and "Not there in any form: enemies" in told(who[name]), name
        assert "This is a new place" in told(who[name])
    assert "with what already stands above counted in" in told(who["detail"]) and "counted in" not in told(who["director"]), "the bells are there: no second three"


def test_a_modeller_is_told_only_what_is_about_the_thing_it_models(monkeypatch):
    who = by(build(monkeypatch)[0])
    bell, stone = who["moon_bell"]["content"], who["moon_stone"]["content"]
    assert "THEY ASKED FOR: three playable bells. You model one" in bell and "THEY ASKED FOR" not in stone and "three playable bells" not in stone
    assert all("NO PART OF IT, IN ANY FORM: enemies." in content for content in (bell, stone))
    assert "garden" not in bell


def test_a_playground_keeps_each_of_its_limits_word_for_word(monkeypatch):
    calls, _ = build(monkeypatch, "a playground with exactly two swings, at least 5 benches and no more than ten trees, without any water, sand or loud music")
    for name in ("director", "detail", "play"):
        said = told(by(calls)[name])
        assert "exactly two swings; at least 5 benches; no more than ten trees" in said and "any form: water; sand; loud music." in said, name


# ---------------------------------------------------------------------------- a new place, or a change to the one there is

def test_an_addition_is_told_from_a_new_place(monkeypatch):
    _, session = build(monkeypatch)
    houses = [{"op": "road", "id": "lane", "points": [[-40, 60], [40, 60]]}, *({"op": "spawn", "id": f"house_{n}", "asset": "house", "at": [12 * n, 0, 70]} for n in range(6))]
    who = by(build(monkeypatch, "add a village of six houses to the north", houses, session)[0])
    assert "Something stands here" in told(who["director"]) and "new place" not in told(who["director"])
    assert "addition to a place that stood already" in told(who["detail"]) and "six houses" in told(who["detail"])
    who = by(build(monkeypatch, "take me to a harbour with four boats", [{"op": "clear"}, *LAID_OUT], session)[0])
    assert "This is a new place" in told(who["detail"]) and "four boats" in told(who["detail"])


def test_what_they_name_to_be_kept_is_told_by_its_id(monkeypatch):
    session = Session("s")
    for stmt in ({"op": "spawn", "id": "oak_1", "asset": "oak_tree", "at": [0, 0, 9], "label": "Old oak"}, {"op": "spawn", "id": "oak_2", "asset": "oak_tree", "at": [9, 0, 9]},
                 {"op": "spawn", "id": "well", "asset": "well", "at": [3, 0, 4]}):
        session.world.apply(stmt)
    who = by(build(monkeypatch, "keep the old oak and turn everything else into a harbour", [{"op": "clear"}, session.world.things["oak_1"], *LAID_OUT], session)[0])
    assert "Stays as it is: the old oak (oak_1)." in told(who["director"]) and "If you `clear`, write it again" in told(who["director"])
    assert "Stays as it is: the old oak (oak_1)." in told(who["detail"]) and "If you `clear`" not in told(who["detail"])
    who = by(build(monkeypatch, "build a pier and keep the zeppelin", DONE, session)[0])
    assert "zeppelin" not in told(who["director"]), "there is none here to keep"
    assert "keep the old oak" in told(who["director"]), "and what was to stay still is"


# ---------------------------------------------------------------------------- what goes on holding

def test_five_bells_take_the_place_of_three_and_the_rest_still_holds(monkeypatch):
    _, session = build(monkeypatch)
    who = by(build(monkeypatch, "change the three bells to five", DONE, session)[0])
    assert "five bells" in told(who["director"]) and "three" not in told(who["director"]) and "Said before" in told(who["director"]) and "no enemies" in told(who["director"])
    for _ in range(session.history.maxlen + 1):
        build(monkeypatch, "make it a little darker", DONE, session)
    assert GARDEN not in str(session.history), "it is long since they said so"
    calls, _ = build(monkeypatch, "build a big maze with lanterns, and make it a game", LAID_OUT, session)
    for name in ("director", "detail", "play"):
        said = told(by(calls)[name])
        assert "Said before" in said and "no enemies; five bells" in said and "three" not in said, name
    assert "enemies" in by(calls)["moon_bell"]["content"]


def test_only_their_own_words_are_ever_required(monkeypatch):
    calls, session = build(monkeypatch)
    assert {fact.said for fact in session.asked} == {"three playable bells", "enemies"}
    who = by(build(monkeypatch, "add a wooden bridge", DONE, session)[0])
    assert not {"lantern", "fox", "bird", "quiet"} & set(told(who["director"]).replace(";", " ").split()), "nor is what the builder said it made"
    assert "your own choice" in told(who["director"])
    assert {fact.said for fact in session.asked} == {"three playable bells", "enemies"}, "a bridge asked for once may be taken away again"


def test_what_was_said_of_a_place_goes_with_it(monkeypatch):
    _, session = build(monkeypatch)
    calls, _ = build(monkeypatch, "a harbour with four boats", [{"op": "clear"}, *LAID_OUT], session)
    assert "Said before" in told(by(calls)["director"]), "until it is gone it is not known that it goes"
    assert "enemies" not in told(by(calls)["detail"]) and [fact.said for fact in session.asked] == ["four boats"]
    session.reset()
    assert session.asked == ()


def test_a_turn_undone_or_stopped_leaves_no_count_behind(monkeypatch):
    _, session = build(monkeypatch)
    after = Session("after")
    saves.restore(after, json.dumps({"op": "spawn", "id": "bell_1", "asset": "bell", "at": [0, 0, 5]}).encode(), before=session)
    assert [fact.said for fact in after.asked] == ["enemies"], "how many was said of what may have been taken back"
    saves.restore(after, b"")
    assert after.asked == (), "and a place that was loaded was never spoken of"


def test_the_story_is_held_to_what_was_said_before(monkeypatch):
    _, session = build(monkeypatch)
    _, calls, _ = run(monkeypatch, {"event": DONE}, text=None, event="the third bell rang", session=session)
    assert "no enemies" in told(calls[0]) and "Something stands here" not in told(calls[0])


# ---------------------------------------------------------------------------- what costs nothing

def test_a_small_edit_costs_what_it_did(monkeypatch):
    _, session = build(monkeypatch)
    before = [fact for fact in session.asked]
    calls, _ = build(monkeypatch, "make the stone red", [{"op": "modify", "id": "stone", "tint": "#FF0000"}, *DONE], session)
    assert asked(calls) == ["director"] and told(calls[0]) == "" and calls[0]["content"].endswith('USER SAYS: "make the stone red"')
    assert len(calls[0]["system"]) + len(calls[0]["content"]) < config.PROMPT_LETTERS and len(calls[0]["system"].split(llm.SPLIT)[0]) == len(PROMPTS.sections["core"])
    assert list(session.asked) == before


def test_a_place_with_nothing_more_to_say_of_it_is_asked_for_as_before(monkeypatch):
    calls, _ = build(monkeypatch, "a harbour town")
    assert not any(HEADING in call["content"] for call in calls) and "NO PART OF IT" not in by(calls)["moon_bell"]["content"]


def test_what_there_is_to_be_none_of_does_not_choose_the_example(monkeypatch):
    shown = [by(build(monkeypatch, text)[0])["play"]["content"] for text in ("a moon garden with enemies", GARDEN)]
    assert ["Bandits ahead" in content for content in shown] == [True, False], "a dogfight is no example of a garden with no enemies"
    assert "a peaceful beach" in shown[1]


def test_the_brief_stays_brief(monkeypatch):
    long = "a place with " + ", ".join(f"{n} round tables" for n in range(2, 60)) + " and no chairs"
    who = by(build(monkeypatch, long)[0])
    assert len(told(who["director"])) < 1500


@pytest.mark.parametrize("capabilities", ["", "structures-v1"])
def test_an_older_headset_is_asked_for_as_it_was(monkeypatch, capabilities):
    _, calls, _ = run(monkeypatch, {"director": DONE}, text=GARDEN, capabilities=capabilities)
    assert HEADING not in calls[0]["content"]


# ---------------------------------------------------------------------------- what the words say

@pytest.mark.parametrize("text, count, never, keep", [
    (GARDEN, ["three playable bells"], ["enemies"], []),
    ("change the three bells to five", ["five bells"], [], []),
    ("change the bells from three to five", ["five bells"], [], []),
    ("turn the three bells into five bells", ["five bells"], [], []),
    ("three red bells and five blue bells", ["three red bells", "five blue bells"], [], []),
    ("build a village of 12 houses, a dozen sheep and a pair of swans", ["12 houses", "a dozen sheep", "a pair of swans"], [], []),
    ("just one bell", ["just one bell"], [], []),
    ("I don't want any zombies, guns, or blood", [], ["zombies", "guns", "blood"], []),
    ("there should be no enemies and no more fog", [], ["enemies", "fog"], []),
    ("a castle without a roof", [], ["roof"], []),
    ("clear everything except the fountain and the old oak", [], [], ["the fountain", "the old oak"]),
    ("don't touch the bells", [], [], ["the bells"]),
    ("paint it gold without moving the lamps", [], [], ["the lamps"]),
    ("leave the castle alone", [], [], ["the castle"]),
    # and what is not plainly one of these is not taken for it
    ("make it five", [], [], []), ("2 or 3 trees", [], [], []), ("a two player game", [], [], []), ("10 metres wide in 5 minutes", [], [], []),
    ("three times bigger", [], [], []), ("set the speed to 5", [], [], []), ("paint level 3 red", [], [], []), ("the two bells should be louder", [], [], []),
    ("a three-headed dragon", [], [], []), ("no problem, make it bigger", [], [], []), ("no build it there", [], [], []), ("no the red one", [], [], []),
    ("there is no bridge", [], [], []), ("I see no bells", [], [], []), ("why are there no doors", [], [], []), ("it has no wheels", [], [], []),
    ("let's leave the castle", [], [], []), ("", [], [], []),
])
def test_what_is_read_from_the_words(text, count, never, keep):
    facts, _ = read(text)
    assert [[fact.said for fact in facts if fact.kind == kind] for kind in ("count", "never", "keep")] == [count, never, keep]


@pytest.mark.parametrize("text, holds", [
    ("make it night", ["three bells", "enemies", "the oak"]), ("paint the bells gold", ["three bells", "enemies", "the oak"]),
    ("change the three bells to five", ["enemies", "the oak"]), ("make it five", ["enemies", "the oak"]), ("add another bell", ["enemies", "the oak"]),
    ("remove one bell", ["enemies", "the oak"]), ("add some enemies", ["three bells", "the oak"]), ("send zombies after me", ["three bells", "the oak"]),
    ("remove the enemies", ["three bells", "enemies", "the oak"]), ("remove the oak", ["three bells", "enemies"]),
])
def test_what_they_say_now_is_what_they_mean(text, holds):
    asked = tuple(fact for fact in read("a garden with three bells and no enemies, and keep the oak")[0] if fact.kind != "one")
    assert [fact.said for fact in still(asked, text, *read(text))] == holds


@pytest.mark.parametrize("text, never", [
    # what is ruled out in one part of the place is not ruled out in all of it
    ("a forest with a castle, and no trees in the courtyard", ["trees in the courtyard"]),
    ("a castle without windows or doors on the ground floor", ["windows on the ground floor", "doors on the ground floor"]),
    ("a garden with no enemies at all", ["enemies"]),
    ("it is for my kid, so no enemies please", ["enemies"]),
    # nor is what there is to be some of, or none of only for a while
    ("a room with no windows and no doors except one", ["windows"]),
    ("a room with no doors but one", []),
    ("a park with no enemies but lots of birds", ["enemies"]),
    ("a boss with no weak spots until you break two crystals", []),
    ("no rain while I am outside", []),
    # a sign says no to something, and is what they ask for
    ("a no entry sign and two no smoking signs", []),
    ("a gate with a sign that says no trespassing", []),
    ('a guard who says "I want no trouble, no weapons"', []),
    # what somebody has not got may be the very thing they need
    ("I don't have a hammer, and we do not have any nails", []),
    ("I don't want a hammer", ["hammer"]),
    ("don't have any traffic", ["traffic"]),
    # a clause is not a list of things, and some words are only words
    ("a dark cave where no light gets in", []),
    ("no wait, make the house blue", []),
    ("a castle, without making it scary", []),
    ("add a red door and don't add anything else", []),
    ("a desert with no end, a town with no name, and I don't have a clue what else", []),
])
def test_only_what_is_ruled_out_everywhere_and_for_good_is_read_as_that(text, never):
    assert [fact.said for fact in read(text)[0] if fact.kind == "never"] == never


def test_what_is_written_on_a_thing_is_not_counted():
    assert [fact.said for fact in read('three stalls with a sign that says "two apples for 5 coins"')[0] if fact.kind == "count"] == ["three stalls"]
