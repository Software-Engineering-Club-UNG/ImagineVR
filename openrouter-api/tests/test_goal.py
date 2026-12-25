"""Where the goal is (#262): what is written for it, what a headset is sent, what follows a name about, and what the model hears of one that is nowhere."""

import json
from pathlib import Path

import pytest

from imagine import names, playable
from imagine.catalog import Catalog
from imagine.language import Checker, WorldState
from imagine.turn import Caps

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "goal-cases.json").read_text(encoding="utf-8"))
CATALOG = Catalog.load(Path(__file__).resolve().parents[2] / "shared" / "catalog.json")
MARKS = "play-v1,goal-v1"


def why(cases):
    return {"argvalues": cases, "ids": [case["why"][:60] for case in cases]}


def played(world: WorldState, stmt: dict, caps: str = MARKS) -> tuple[dict | None, str | None]:
    checker = Caps(caps).checker(CATALOG, world)
    return checker.check(json.loads(json.dumps(stmt))), checker.remark


def unmarked(stmt: dict) -> dict:
    out = {key: value for key, value in stmt.items() if key != "at" or stmt["op"] not in ("hud", "stage")}
    for key in ("do", "enter"):
        if key in out:
            out[key] = [{k: v for k, v in action.items() if k != "at" or action["act"] != "objective"} for action in out[key]]
    return out


@pytest.mark.parametrize("case", **why(SAID["cases"]))
def test_a_headset_is_sent_what_the_fixture_says_and_an_older_one_no_mark(case):
    for caps, sent_as in ((MARKS, lambda stmt: stmt), ("play-v1", unmarked)):
        world = WorldState()
        for step in case["steps"]:
            sent, _ = played(world, step["send"], caps)
            assert {key: value for key, value in sent.items() if key not in ("frame", "t")} == sent_as(step["send"])


@pytest.mark.parametrize("case", **why(SAID["repairs"]))
def test_what_is_written_for_a_mark_is_put_right_and_never_refused(case):
    sent, remark = played(WorldState(), case["written"])
    assert sent == case["played"] and bool(remark) == case["remark"]


def test_a_rule_s_objective_is_repaired_the_same_way():
    rule = lambda at, text="Go": {"op": "when", "id": "r", "event": "drop", "do": [{"act": "objective", "text": text, "at": at}]}
    for written, want in (("cup", "cup"), (["cup"], "cup"), ([0, 0, 4], None)):
        assert played(WorldState(), rule(written))[0]["do"][0].get("at") == want
    assert "at" not in played(WorldState(), rule("cup", ""))[0]["do"][0]


def test_the_board_stands_where_it_is_said_to():
    sent, remark = played(WorldState(), {"op": "scoreboard", "at": [0, 3, 9], "show": ["score"], "objective": "Win"})
    assert sent["board"]["at"] == [0.0, 3.0, 9.0] and "at" not in sent and remark is None


def test_only_a_headset_of_the_third_language_that_says_so_marks():
    assert Caps(MARKS).goal and not Caps("play-v1").goal and not Caps("goal-v1").goal


def test_the_world_keeps_the_mark_with_its_own_objective():
    world = WorldState()
    played(world, {"op": "hud", "objective": "Reach it", "at": "lighthouse"})
    played(world, {"op": "hud", "banner": "Halfway"})
    assert world.globals["hud"]["at"] == "lighthouse" and '"at":"lighthouse"' in world.render()
    played(world, {"op": "hud", "objective": "Find the key"})
    assert world.globals["hud"] == {"op": "hud", "objective": "Find the key"}


def test_a_name_that_is_changed_takes_the_mark_with_it():
    ref = lambda name: {"tower": "tower_2"}.get(name, name)
    for stmt in ({"op": "hud", "objective": "Go", "at": "tower"}, {"op": "stage", "id": "one", "goal": "Go", "at": "tower"}):
        assert names.renamed(stmt, str, ref, str, str)["at"] == "tower_2"
    rule = {"op": "when", "id": "r", "do": [{"act": "objective", "text": "Go", "at": "tower"}]}
    assert names.renamed(rule, str, ref, str, str)["do"][0]["at"] == "tower_2"
    world = WorldState()
    played(world, {"op": "hud", "objective": "Go", "at": "tower"})
    assert "tower" in names.in_world(world)[1], "and it is spoken of, so nothing else is given the name"


# ---- what the model hears of a mark on nothing, and the wearer does not

def game(*statements, before=()) -> tuple[playable.Playable, WorldState]:
    world = WorldState()
    checker = Caps(MARKS).checker(CATALOG, world)
    for stmt in before:
        checker.check(json.loads(json.dumps(stmt)))
    turn = playable.Playable(checker, "", watching=True, limits=())
    for stmt in statements:
        checker.check(json.loads(json.dumps(stmt)))
    return turn, world


HUD = {"op": "hud", "objective": "Reach it", "at": "lighthouse"}
STAGE = {"op": "stage", "id": "one", "goal": "Reach it", "at": "lighthouse", "first": True}
RULE = {"op": "when", "id": "r", "event": "drop", "do": [{"act": "objective", "text": "Reach it", "at": "lighthouse"}]}
THERE = {"op": "spawn", "id": "lighthouse", "asset": "tower", "at": [0, 0, 20]}


@pytest.mark.parametrize("stmt", [HUD, STAGE, RULE], ids=["hud", "stage", "rule"])
def test_a_mark_on_nothing_is_no_request_of_its_own_and_is_never_said_to_the_wearer(stmt):
    turn, world = game(stmt)
    [fault] = turn.faults()
    assert (fault.kind, fault.name) == ("mark", "lighthouse") and turn.ask() == ""
    closing = {"op": "say", "text": "There you are."}
    assert turn.told(closing) is closing and turn.told(None) is None and turn.held(None, closing) is None
    assert turn.mend() == [] and (world.rules or world.extras or world.globals), "nothing is taken out to put it right"


def test_it_is_told_with_what_else_has_to_be_put_right():
    turn, _ = game(HUD, {"op": "when", "id": "home", "event": "drop", "do": [{"act": "teleport", "who": "player", "to": "nowhere"}]})
    assert {fault.kind for fault in turn.faults()} == {"mark", "target"} and "lighthouse" in turn.ask() and "nowhere" in turn.ask()


@pytest.mark.parametrize("there", [THERE, {"op": "zone", "id": "lighthouse", "at": [0, 0, 20], "radius": 2}], ids=["thing", "zone"])
@pytest.mark.parametrize("stmt", [HUD, STAGE, RULE], ids=["hud", "stage", "rule"])
def test_a_mark_on_what_is_there_or_comes_later_in_the_turn_is_no_fault(stmt, there):
    assert game(stmt, there)[0].faults() == []


def test_a_mark_goes_by_the_name_a_thing_was_given_and_only_what_has_none_by_what_it_is():
    """As the headset looks for it (`Rules.Marks`): what would show no mark there is said here, to whoever wrote it."""
    tower, coins = {**HUD, "at": "tower"}, {**HUD, "at": "coins"}
    comes = {"op": "when", "id": "comes", "event": "start", "do": [{"act": "spawn", "asset": "tower", "at": [0, 0, 12]}]}
    named = {**comes, "do": [{**comes["do"][0], "id": "keep"}]}
    assert [fault.name for fault in game(THERE, tower)[0].faults()] == ["tower"] == [fault.name for fault in game(named, tower)[0].faults()]
    assert game(comes, tower)[0].faults() == [] == game({**THERE, "id": "coins_1", "asset": "coin"}, coins)[0].faults()


def test_what_was_taken_away_on_purpose_or_was_wrong_before_is_not_asked_about_again():
    assert game({"op": "remove", "id": "lighthouse"}, before=[THERE, HUD])[0].faults() == []
    assert game(STAGE, {"op": "remove", "id": "lighthouse"}, before=[THERE])[0].faults() == [], "marked and then taken away, in one turn"
    assert game({"op": "sky", "preset": "night"}, before=[HUD])[0].faults() == []
