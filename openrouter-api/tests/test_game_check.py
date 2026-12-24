"""Whether the game a turn has written can be played (playable.py), and what is done when it cannot.

First the check by itself, on worlds the checker has let through; then whole turns, with a script for the model as in
test_writers.py. `faulty/` holds two worked examples as they once were: both ended when a counter passed its own `max`.

One of them is played to its end in Unity (GameCheckTests.cs), from GameChecked.txt: what the checker makes of it, and what a
whole turn sends. Unity cannot run the server, so that file is held here to what it does today. To write it again:
python tests/test_game_check.py
"""

import json
import random
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))      # run by hand, the package is not on it

import pytest

from imagine import config, tts
from imagine.language import Checker, WorldState, parse_line
from imagine.playable import SPOKEN, Game, Playable
from imagine.session import Session
from test_fanout import CATALOG, ROOT, asked, ops
from test_fuzz import KEYS, NASTY, corpus
from test_writers import only, run

FAULTY = Path(__file__).with_name("faulty")
KEPT = ROOT / "client" / "Assets" / "ImagineVR" / "Tests" / "GameChecked.txt"
EXAMPLES = sorted((ROOT / "shared" / "playbook").glob("*.ndjson"))


def example(path: Path) -> list[dict]:
    return [parse_line(line) for line in path.read_text(encoding="utf-8").splitlines()[1:] if line.strip()]


def game(lines, before=(), state=""):
    """A world with these lines played into it by one turn, after others had played `before`."""
    checker = Checker(CATALOG, WorldState(), structures=True, wide=True, play=True, gen=True)
    for raw in before:
        assert checker.check(raw, strict=False), raw
    watch = Playable(checker, state)
    for raw in lines:
        assert checker.check(raw, strict=False), raw
    return watch


def found(lines, before=(), state=""):
    return [(fault.owner, fault.kind, fault.name) for fault in game(lines, before, state).faults()]


def when(id, event, *do, **more):
    return {"op": "when", "id": id, "event": event, "do": list(do) or [{"act": "win"}], **more}


def var(name, value=0, **more):
    return {"op": "var", "name": name, "value": value, **more}


def add(name, by=1):
    return {"act": "add", "var": name, "by": by}


WIN = {"act": "win"}
GATE = {"op": "spawn", "id": "gate", "asset": "castle_gate", "at": [0, 0, 9]}
CUP = {"op": "zone", "id": "cup", "at": [0, 0, 9], "radius": 1}


# ---------------------------------------------------------------------------- the worked examples

@pytest.mark.parametrize("name,rule,test,counter,most", [("bowling", "game_over", "frame > 10", "frame", 10), ("mini_golf", "done", "hole > 3", "hole", 3)])
def test_a_win_beyond_what_its_counter_can_reach_is_found_and_mended(name, rule, test, counter, most):
    watch = game(example(FAULTY / f"{name}.ndjson"))
    fault, = watch.faults()
    assert (fault.owner, fault.kind, fault.name) == ("rule:" + rule, "counter", counter)
    assert str(fault) == f'rule "{rule}": `{test}` can never be true: `{counter}` goes no lower than 1 and no higher than {most} (its `max`)'
    before = dict(watch.world.things), dict(watch.world.rules)
    sent = watch.mend()
    assert [(s["op"], s["name"], s["value"]) for s in sent] == [("var", counter, 1)] and "max" not in sent[0], "counted from one, the last is one short of the end"
    assert not watch.faults() and not watch.ask() and (watch.world.things, watch.world.rules) == before


@pytest.mark.parametrize("path", EXAMPLES, ids=[p.stem for p in EXAMPLES])
def test_no_example_has_a_fault_but_the_ones_that_are_known(path):
    faults = [str(fault) for fault in game(example(path)).faults()]
    known = {name: [str(f) for f in game(example(FAULTY / f"{name}.ndjson")).faults()] for name in ("bowling", "mini_golf")}
    assert faults == [] or faults == known.get(path.stem)


# ---------------------------------------------------------------------------- what can never happen

SWORDS = [{"op": "spawn", "id": "sword", "asset": "sword", "at": [0, 1, 3]}]
STAGES = [{"op": "stage", "id": "one", "goal": "Get in"}, {"op": "stage", "id": "two", "goal": "Get out"}]
FAULTS = {
    "a counter that stops short": ([var("n", max=5), when("tick", "every", add("n"), seconds=1), when("end", "becomes", test="n >= 6")], ("rule:end", "counter", "n")),
    "a counter that nothing changes": ([var("keys"), when("end", "becomes", test="keys >= 3")], ("rule:end", "counter", "keys")),
    "a counter nobody has": ([when("end", "becomes", test="kills >= 3")], ("rule:end", "counter", "kills")),
    "a counter that goes the other way": ([var("n", 5), when("tick", "every", add("n", -1), seconds=1), when("end", "becomes", test="n > 5")], ("rule:end", "counter", "n")),
    "a counter that is added to three times": ([var("n"), when("tick", "every", add("n"), seconds=1, times=3), when("end", "becomes", test="n >= 4")], ("rule:end", "counter", "n")),
    "less than nothing left of the time": ([{"op": "timer", "name": "left", "seconds": 30}, when("end", "becomes", {"act": "lose"}, test="left < 0 and 1 < 2")],
                                           ("rule:end", "counter", "left")),
    "conditions that exclude each other": ([var("n"), when("tick", "every", add("n"), seconds=1), when("end", "becomes", test="n >= 5", **{"if": "n < 3"})],
                                           ("rule:end", "contradiction", "`n >= 5` and `n < 3`")),
    "an action whose own condition excludes the rule's": ([var("n"), when("tick", "every", add("n"), {"act": "win", "if": "n > 9"}, seconds=1, **{"if": "n < 3"})],
                                                          ("rule:tick", "contradiction", "`n < 3` and `n > 9`")),
    "a target that is not there": ([GATE, when("end", "grab", target="crown")], ("rule:end", "target", "crown")),
    "a target in a condition": ([GATE, when("end", "becomes", test="dist(player, crown) < 2")], ("rule:end", "target", "crown")),
    "a zone that is not there": ([GATE, when("end", "enter", zone="vault")], ("rule:end", "zone", "vault")),
    "a zone fixed to nothing": ([{"op": "zone", "id": "z", "on": "cart", "radius": 2}, when("end", "enter", zone="z")], ("rule:end", "target", "cart")),
    "a zone that would have to be hit": ([CUP, when("end", "hit", target="cup")], ("rule:end", "target", "cup")),
    "a stage nothing leads to": ([*STAGES, when("end", "grab", target="sword", stage="two"), *SWORDS], ("stage:two", "stage", "two")),
    "a stage that is not there": ([*STAGES[:1], *SWORDS, when("end", "grab", {"act": "stage", "go": "vault"}, target="sword")], ("rule:end", "no_stage", "vault")),
    "a rule of a stage that is not there": ([*STAGES[:1], *SWORDS, when("end", "grab", target="sword", stage="vault")], ("rule:end", "no_stage", "vault")),
    "a user who cannot be hurt": ([when("end", "die", {"act": "lose"}, target="player")], ("rule:end", "health", "player")),
    "a day that stands still": ([{"op": "sky", "preset": "dusk"}, when("end", "dawn")], ("rule:end", "event", "dawn")),
    "laps of a road that goes nowhere": ([{"op": "road", "id": "track", "shape": "straight", "checkpoints": 4}, when("end", "lap")], ("rule:end", "event", "lap")),
    "a door that is not there": ([*SWORDS, {"op": "structure", "id": "keep", "enter": True}, when("in", "grab", {"act": "door", "id": "front", "state": "open"}, target="sword")],
                                 ("rule:in", "door", "front")),
    "what is true from the start": ([var("n", 1, min=1), when("end", "becomes", test="n >= 0")], ("rule:end", "always", "n >= 0")),
    "a thing that is only there once it is gone": ([when("again", "die", {"act": "spawn", "id": "boss", "asset": "zombie", "near": [0, 0, 9]}, target="boss")],
                                                   ("rule:again", "target", "boss")),
}


@pytest.mark.parametrize("lines,fault", FAULTS.values(), ids=FAULTS)
def test_what_can_never_happen_is_found_where_it_lies(lines, fault):
    assert found(lines) == [fault]


LONG = "number_of_dragons_that_were_slain"      # longer than a counter's name is kept


@pytest.mark.parametrize("reads", [
    [when("done", "becomes", {"act": "win"}, test=f"{LONG} >= 3")],
    [when("done", "die", {"act": "win"}, target="zombie", **{"if": f"3 <= min({LONG}, 9)"})],
    [when("done", "die", {"act": "win", "if": f"not {LONG} < 3"}, target="zombie")],
    [var("score"), when("done", "die", {"act": "set", "var": "score", "to": f"{LONG} * 2"}, target="zombie"), when("won", "becomes", {"act": "win"}, test="score >= 6")],
])
def test_a_counter_is_read_by_the_name_it_was_given_however_long_that_was(reads):
    """Its own name was cut and what asked for it was not, so nobody could win."""
    zombies = {"op": "spawn", "id": "zombies", "asset": "zombie", "count": 5, "at": [0, 0, 9]}
    lines = [zombies, var(LONG), when("slain", "die", add(LONG), target="zombie"), *reads]
    assert found(lines) == []
    assert len(Checker(CATALOG, WorldState(), play=True).check(var(LONG))["name"]) <= 24


def test_a_text_that_shows_a_counter_with_a_long_name_shows_that_counter():
    checker = Checker(CATALOG, WorldState(), None, play=True)
    kept = checker.check(var(LONG))["name"]
    said = "You slew {%s} of {all}!"
    for act in ("win", "banner", "objective", "narrate"):
        assert checker.check(when("w", "start", {"act": act, "text": said % LONG}))["do"][0]["text"] == said % kept
    assert checker.check({"op": "hud", "objective": said % LONG})["objective"] == said % kept
    assert checker.check(when("w", "start", {"act": "banner", "text": "{this is no counter at all, of course}"}))["do"][0]["text"] == "{this is no counter at all, of course}"


def test_what_a_rule_asks_the_world_about_keeps_its_long_name():
    zone = "the_very_end_of_the_long_corridor"
    lines = [{"op": "zone", "id": zone, "at": [0, 0, 9], "radius": 2}, when("done", "becomes", {"act": "win"}, test=f"inside({zone}, player) == 1")]
    assert found(lines) == []


def test_one_fault_is_not_told_as_many():
    """The win waits for a counter, which waits for a rule, which waits for a zone nobody made. Only the zone is wrong."""
    lines = [*SWORDS, var("in"), when("arrive", "enter", add("in"), zone="vault", target="sword"), when("end", "becomes", test="in >= 1")]
    assert found(lines) == [("rule:arrive", "zone", "vault")]
    # and two stages that only lead to each other are one thing to put right
    ring = [{"op": "stage", "id": "start", "goal": "x"}, {"op": "stage", "id": "a", "goal": "x", "next": "b", "timeout": 5}, {"op": "stage", "id": "b", "goal": "x", "next": "a", "timeout": 5}]
    assert found(ring) == [("stage:a", "stage", "a")]


# ---------------------------------------------------------------------------- what may well happen

FINE = {
    "a sandbox": [GATE, {"op": "scatter", "asset": "crate", "count": 5, "physics": True}, {"op": "give", "asset": "paintbrush"}],
    "a sandbox with rules and no end": [var("n"), GATE, when("knock", "hit", {"act": "burst", "kind": "sparks"}, add("n"), target="gate")],
    "an end that can come": [var("n", max=5), when("tick", "every", add("n"), seconds=1), when("end", "becomes", test="n >= 5")],
    "a target that comes later": [when("horde", "every", {"act": "spawn", "id": "wave", "asset": "zombie", "count": 3, "near": [0, 0, 9]}, seconds=9), when("hit", "die", target="wave")],
    "a target that comes later, by what it is": [when("horde", "start", {"act": "spawn", "asset": "zombie", "near": [0, 0, 9]}), when("hit", "die", target="zombies")],
    "a target a stage brings": [{"op": "stage", "id": "one", "goal": "x", "next": "two", "timeout": 5},
                                {"op": "stage", "id": "two", "goal": "x", "enter": [{"act": "spawn", "id": "boss", "asset": "zombie", "near": [0, 0, 9]}]},
                                when("end", "die", target="boss", stage="two")],
    "what they are handed": [when("arm", "start", {"act": "give", "asset": "sword"}), when("end", "grab", target="sword")],
    "a family": [{"op": "spawn", "id": "pins_1", "asset": "bowling_pin", "at": [0, 0, 5]}, when("end", "becomes", test="tipped(pins) >= 1")],
    "a piece of something": [{"op": "spawn", "id": "robot", "asset": "zombie", "at": [0, 0, 5]}, when("end", "becomes", test="dist(player, robot.head) < 1")],
    "a thing nobody has a recipe for": [{"op": "spawn", "id": "idol", "asset": "zorblax", "at": [0, 0, 5]}, when("end", "grab", target="idol")],
    "cars on a road": [{"op": "road", "id": "street", "traffic": {"count": 4}}, when("end", "hit", target="car")],
    "somebody to ask": [{"op": "spawn", "id": "smith", "asset": "person", "at": [0, 0, 4], "name": "Bron", "persona": "A smith"}, when("end", "grab", target="sword")],
    "a director who is called back": [GATE, when("go", "near", {"act": "direct", "text": "they are at the gate: bring the dragon"}, target="gate"), when("end", "die", target="dragon")],
    "a door the director may yet build": [*SWORDS, when("go", "grab", {"act": "direct", "text": "raise the keep"}, {"act": "door", "id": "keep_door"}, target="sword")],
    "stages one after another": [{**STAGES[0], "next": "two"}, STAGES[1], *SWORDS, when("on", "grab", {"act": "stage", "go": "next"}, target="sword", stage="one"),
                                 when("end", "becomes", test="time > 60", stage="two")],
    "a user who can be hurt": [{"op": "player", "health": 50}, when("end", "die", {"act": "lose"}, target="player")],
    "a user whose health is asked after": [{"op": "player", "health": 50}, when("end", "becomes", {"act": "lose"}, test="health <= 0")],
    "laps": [{"op": "road", "id": "track", "shape": "oval", "checkpoints": 4}, when("end", "becomes", test="lap >= 3")],
    "a countdown": [{"op": "timer", "name": "left", "seconds": 30}, when("end", "becomes", {"act": "lose"}, test="left <= 0")],
    "one of two ways": [var("n", max=3), when("tick", "every", add("n"), seconds=1), when("end", "becomes", test="n > 3 or n == 2")],
    "a banner that is never shown": [var("n", max=3), when("tick", "every", add("n"), {"act": "banner", "text": "Wow", "if": "n > 3"}, seconds=1)],
    "a line said wherever they are": [when("hello", "start", {"act": "narrate", "text": "Hi."}, target="nobody")],
    "a score that goes on": [when("tick", "every", {"act": "score", "add": 5}, seconds=1), when("end", "becomes", test="score >= 500")],
    "a wind that blows": [{"op": "weather", "type": "storm", "wind": 0.8}, when("end", "becomes", test="wind > 3")],
}


@pytest.mark.parametrize("lines", FINE.values(), ids=FINE)
def test_a_game_that_may_work_is_left_alone(lines):
    watch = game(lines)
    assert watch.faults() == [] and watch.mend() == [] and watch.ask() == ""
    assert watch.told({"op": "say", "text": "Ready."}) == {"op": "say", "text": "Ready."}


def test_only_what_this_turn_wrote_is_looked_at():
    broken = [var("n", max=5), when("end", "becomes", test="n >= 6")]
    assert found([{"op": "sky", "preset": "night_city"}], before=broken) == [], "it was so before, and said then"
    assert found([when("two", "grab", target="crown")], before=broken) == [("rule:two", "target", "crown")]
    assert found([{"op": "remove", "id": "gate"}], before=[GATE, when("end", "grab", target="gate")]) == [], "they wanted it gone"
    assert found([GATE, when("end", "grab", target="gate"), {"op": "remove", "id": "gate"}]) == []


def test_how_far_the_game_had_got_counts():
    old = [var("n", max=9), when("tick", "every", add("n"), seconds=1, times=2)]
    end = [when("end", "becomes", test="n >= 7")]
    assert found(end, before=old, state="n 5; stage none") == [] and found(end, before=old, state="n 4") == [("rule:end", "counter", "n")]
    assert found(end, before=old) == [], "nobody said"
    # sixteen counters is all the headset tells of: one that is missing from as many may be anything
    many = "; ".join(f"c{i} 1" for i in range(16))
    assert found([when("end", "becomes", test="kills >= 1")], before=old, state=many) == []
    # a rule that has run may have left something behind, whatever has become of it
    brought = [when("horde", "start", {"act": "spawn", "id": "wave", "asset": "zombie", "near": [0, 0, 9]})]
    assert found([when("horde", "every", {"act": "sound", "name": "bell"}, seconds=5), when("end", "die", target="wave")], before=brought) == []
    # in an emptied world everything starts again
    assert found([{"op": "clear"}, when("tick", "every", {"act": "score"}, seconds=1), when("end", "becomes", test="score == 1")], before=[GATE], state="score 5") == []


# ---------------------------------------------------------------------------- what can only be put right one way

RIGHT = {
    "a counter from nothing ends at its end": ([var("n", max=5), when("tick", "every", add("n"), seconds=1), when("end", "becomes", test="n > 5")], [("when", "end")], ("test", "n >= 5")),
    "a clock ends at nothing": ([{"op": "timer", "name": "left", "seconds": 9}, when("end", "becomes", {"act": "lose"}, test="left < 0")], [("var", "left"), ("when", "end")], ("test", "left <= 0")),
    "a bar is made longer": ([var("n", 1, max=5, **{"as": "bar"}), when("tick", "every", add("n"), seconds=1), when("end", "becomes", test="n == 6")], [("var", "n")], ("max", 6)),
    "a name that is nearly right": ([{"op": "zone", "id": "goal_zone", "at": [0, 0, 9], "radius": 1}, when("end", "enter", zone="goal")], [("when", "end")], ("zone", "goal_zone")),
    "a thing that is nearly right": ([*SWORDS, {"op": "spawn", "id": "treasure_chest", "asset": "crate", "at": [0, 0, 5]}, when("end", "grab", target="tresure_chest")],
                                     [("when", "end")], ("target", "treasure_chest")),
    "the user by another name": ([CUP, when("end", "enter", zone="cup", target="user")], [("when", "end")], ("target", "player")),
    "a user who was to be hurt": ([when("end", "die", {"act": "lose"}, target="player")], [("player", None)], ("health", 100)),
    "a stage that is nearly right": ([STAGES[0], {"op": "stage", "id": "escape_room", "goal": "x"}, *SWORDS, when("on", "grab", {"act": "stage", "go": "escape"}, target="sword")],
                                     [("when", "on")], ("do", [{"act": "stage", "go": "escape_room"}])),
    "next, where nothing said what is": ([*STAGES, *SWORDS, when("on", "grab", {"act": "stage", "go": "next"}, target="sword", stage="one")],
                                         [("when", "on")], ("do", [{"act": "stage", "go": "two"}])),
}


@pytest.mark.parametrize("lines,sent,change", RIGHT.values(), ids=RIGHT)
def test_what_has_one_right_answer_is_put_right(lines, sent, change):
    watch = game(lines)
    before = {**watch.world.rules, **watch.world.extras}
    assert watch.faults()
    out = watch.mend()
    assert [(s["op"], s.get("id") or s.get("name")) for s in out] == sent and out[-1][change[0]] == change[1]
    for stmt in out:
        was = before.get(stmt.get("id")) or before.get(f"{stmt['op']}:{stmt.get('id') or stmt.get('name')}")
        assert was is None or {k: v for k, v in was.items() if k != change[0]} == {k: v for k, v in stmt.items() if k != change[0]}, "and nothing else is changed"
    assert not watch.faults()


@pytest.mark.parametrize("lines", [
    [{"op": "zone", "id": "goal_a", "at": [0, 0, 9], "radius": 1}, {"op": "zone", "id": "goal_b", "at": [5, 0, 9], "radius": 1}, when("end", "enter", zone="goal")],
    [{"op": "zone", "id": "ledge_a", "at": [0, 0, 9], "radius": 1}, when("end", "enter", zone="ledge_b")],
    [var("n", max=5), when("tick", "every", add("n"), seconds=1), when("end", "becomes", test="n >= 50")],
    [var("n", 1, max=10), when("tick", "every", add("n", 3), seconds=1), when("end", "becomes", test="n > 10")],
    [*SWORDS, when("end", "grab", target="crown")],
], ids=["two to choose from", "another one of a set", "far beyond", "in other steps", "nothing like it"])
def test_what_has_not_is_left_for_somebody_to_decide(lines):
    watch = game(lines)
    before = dict(watch.world.rules), dict(watch.world.extras)
    assert watch.faults() and watch.mend() == [] and (watch.world.rules, watch.world.extras) == before


def test_a_count_that_has_begun_goes_on():
    old, new = [var("hole", 1, max=3), GATE, when("tick", "grab", add("hole"), target="gate")], [when("end", "becomes", test="hole > 3")]
    watch = game(new, old, "hole 2; strokes 4")
    sent, = watch.mend()
    assert (sent["op"], sent["name"], sent["value"]) == ("var", "hole", 2) and "max" not in sent and not watch.faults()
    assert game(new, old).mend() == [], "sent again it would start again, and nobody said where it is"


# ---------------------------------------------------------------------------- a whole turn

PLACE = [{"op": "terrain", "type": "flat"}, GATE]
CROWN = when("end", "grab", target="crown")
READY = {"op": "say", "text": "Find the crown and grab it."}
THE_CROWN = {"op": "spawn", "id": "crown", "asset": "crown", "at": [0, 1, 6]}
NOT_THERE = "The place is built, but the game in it can't be won yet: there is no crown here."


@pytest.fixture(autouse=True)
def one_call(monkeypatch):
    monkeypatch.setattr(config, "DEPTH", 0)       # the director writes the game too, unless a test says otherwise


def turned(monkeypatch, replies, **kwargs):
    out, calls, session = run(monkeypatch, replies, **kwargs)
    assert ops(out).count("done") == 1 and ops(out)[-1] == "done"
    return out, calls, session


@pytest.mark.parametrize("name,counter", [("bowling", "frame"), ("mini_golf", "hole")])
def test_a_game_with_one_right_answer_is_mended_without_asking(monkeypatch, name, counter):
    lines = example(FAULTY / f"{name}.ndjson")
    out, calls, session = turned(monkeypatch, {"director": lines})
    assert asked(calls) == ["director"] and out[-1]["outcome"] == "world_changed"
    assert [s.get("max") for s in only(out, "var") if s["name"] == counter] == [3 if counter == "hole" else 10, None]
    assert ops(out)[-3:] == ["var", "say", "done"] and out[-2]["text"] == lines[-1]["text"], "it is announced once it is so"
    assert not Game(session.world).faults()


def test_what_else_is_wrong_is_asked_about_once_and_looked_at_again(monkeypatch):
    out, calls, session = turned(monkeypatch, {"director": [*PLACE, CROWN, READY], "repair": [THE_CROWN]})
    assert asked(calls) == ["director", "repair"]
    assert 'rule "end": nothing in the world is called `crown`, and nothing ever brings one' in calls[1]["content"] and '"id":"end"' in calls[1]["content"]
    assert ops(out) == ["status", "status", "terrain", "spawn", "when", "note", "spawn", "say", "done"] and out[-2]["text"] == READY["text"]
    assert "crown" in session.world.things and session.history[-1][1] == READY["text"]


BAD = {
    "nothing": [],
    "nothing that helps": [{"op": "spawn", "id": "chair", "asset": "chair"}],
    "another fault for the first": [when("end", "grab", target="sceptre")],
    "a game with its end taken away": [when("end", "grab", {"act": "burst"}, target="gate")],
    "a win for nothing": [when("end", "start")],
    "what a repair may not do": [{"op": "clear"}, {"op": "remove", "id": "gate"}, {"op": "remove", "id": "end"}, {"op": "say", "text": "Fixed!"}, {**GATE, "asset": "crown"}],
    "nonsense": [{"op": "zzz"}, {"op": "when"}, {}],
}


@pytest.mark.parametrize("answer", BAD.values(), ids=BAD)
def test_a_repair_that_is_none_is_not_played_and_the_user_is_told(monkeypatch, answer):
    out, calls, session = turned(monkeypatch, {"director": [*PLACE, CROWN, READY], "repair": answer})
    assert asked(calls) == ["director", "repair"], "and it is not asked again"
    assert ops(out) == ["status", "status", "terrain", "spawn", "when", "note", "say", "done"] and out[-1]["outcome"] == "world_changed"
    assert out[-2]["text"] == NOT_THERE + " " + READY["text"] and session.history[-1][1] == out[-2]["text"]
    assert list(session.world.things) == ["gate"] and session.world.rules["end"]["target"] == "crown", "nothing is taken away for it"


def test_of_what_a_repair_wrote_the_part_that_helps_is_played(monkeypatch):
    out, _, session = turned(monkeypatch, {"director": [*PLACE, CROWN, READY], "repair": [THE_CROWN, when("two", "enter", zone="nowhere")]})
    assert "crown" in session.world.things and "two" not in session.world.rules and out[-2]["text"] == READY["text"]


def test_a_repair_that_fails_or_hangs_is_told_as_it_is(monkeypatch):
    from imagine import llm
    out, calls, _ = turned(monkeypatch, {"director": [*PLACE, CROWN, READY], "repair": [llm.LLMError("cut")]})
    assert asked(calls) == ["director", "repair"] and out[-2]["text"].startswith(NOT_THERE) and out[-1]["outcome"] == "world_changed"
    out, _, session = turned(monkeypatch, {"director": [*PLACE, CROWN, READY], "repair": [THE_CROWN, 500]})
    assert out[-2]["text"] == READY["text"] and "crown" in session.world.things, "what it had written by then is used"


@pytest.mark.parametrize("why", ["time", "room"])
def test_a_repair_there_is_no_time_or_room_for_is_told_as_it_is(monkeypatch, why):
    late = [config.TURN_SECONDS * 0.95] if why == "time" else []
    if why == "room":
        monkeypatch.setattr(config, "TURN_TOKENS", 1)
    out, calls, session = turned(monkeypatch, {"director": [*PLACE, CROWN, *late, READY], "repair": [THE_CROWN]})
    assert asked(calls) == ["director"] and out[-2]["text"] == NOT_THERE + " " + READY["text"] and out[-1]["outcome"] == "world_changed"
    assert list(session.world.things) == ["gate"]


def test_what_is_only_partly_wrong_is_said_after_the_rest(monkeypatch):
    extra = when("extra", "grab", {"act": "score"}, target="crown")
    out, _, _ = turned(monkeypatch, {"director": [*PLACE, when("end", "grab", target="gate"), extra, READY]})
    assert out[-2]["text"] == READY["text"] + " One thing here won't work yet: there is no crown here."


def test_what_was_said_too_soon_is_put_straight(monkeypatch):
    out, _, _ = turned(monkeypatch, {"director": [*PLACE, READY, CROWN]})
    assert [s["text"] for s in only(out, "say")] == [READY["text"], NOT_THERE]


def test_a_say_is_not_kept_waiting_for_nothing(monkeypatch):
    lines = [*PLACE, {"op": "say", "text": "Here is a gate."}, 5, CUP, when("end", "enter", zone="cup"), {"op": "say", "text": "Walk in."}]
    out, _, _ = turned(monkeypatch, {"director": lines})
    assert ops(out) == ["status", "status", "terrain", "spawn", "say", "zone", "when", "say", "done"]


def test_what_is_written_before_what_it_needs_is_no_fault(monkeypatch):
    late = [*PLACE, when("in", "enter", {"act": "stage", "go": "two"}, zone="cup"), READY, CUP, {"op": "say", "text": "Go."}, *STAGES,
            when("end", "grab", target="squid", stage="two"), {"op": "spawn", "id": "squid", "asset": "zorblax", "at": [0, 0, 5]}]
    out, calls, _ = turned(monkeypatch, {"director": late, "missing": [{"op": "make", "name": "zorblax", "parts": [{"shape": "cube"}]}]})
    assert asked(calls) == ["director", "missing"] and [s["text"] for s in only(out, "say")] == [READY["text"] + " Go."], "nor what had to be made first"


def test_a_long_welcome_does_not_push_out_the_truth(monkeypatch):
    long = {"op": "say", "text": "Welcome to the hall of the king. " * 9}
    out, _, _ = turned(monkeypatch, {"director": [*PLACE, CROWN, long]})
    text = out[-2]["text"]
    assert text.startswith(NOT_THERE + " Welcome") and text.endswith("the king.") and len(text) <= SPOKEN


def test_the_game_of_the_play_pass_is_looked_at_with_the_rest(monkeypatch):
    monkeypatch.setattr(config, "DEPTH", 2)
    place = [*PLACE, {"op": "spawn", "id": "hut", "asset": "log_cabin", "at": [6, 0, 9]}, {"op": "say", "text": "A gate."}]
    play = [CROWN, {"op": "say", "text": "Grab the crown."}]
    out, calls, _ = turned(monkeypatch, {"director": place, "play": play, "repair": [THE_CROWN]})
    assert asked(calls) == ["detail", "director", "play", "repair"] and only(out, "say")[-1]["text"] == "Grab the crown." and len(only(out, "say")) == 1
    out, _, _ = turned(monkeypatch, {"director": place, "play": play})
    assert [s["text"] for s in only(out, "say")] == [NOT_THERE + " Grab the crown."]


def test_a_repair_means_by_a_name_what_it_was_shown(monkeypatch):
    """The play pass had a `cup` of its own, which was given another name. The repair means the one it is shown, the director's zone."""
    monkeypatch.setattr(config, "DEPTH", 2)
    place = [*PLACE, CUP, {"op": "say", "text": "A gate."}]
    play = [CROWN, {"op": "say", "text": "Grab it."}, {"op": "spawn", "id": "cup", "asset": "goblet", "at": [1, 1, 2]}]
    out, _, session = turned(monkeypatch, {"director": place, "play": play, "repair": [when("end", "enter", target="cup")]})
    assert session.world.rules["end"]["zone"] == "cup" and out[-2]["text"] == "Grab it."


def test_a_story_that_goes_on_is_looked_at_too(monkeypatch):
    session = Session("t")
    turned(monkeypatch, {"director": PLACE}, session=session)
    out, calls, _ = turned(monkeypatch, {"event": [CROWN, READY], "repair": [THE_CROWN]}, text=None, event="the bell rang", session=session)
    assert asked(calls) == ["event", "repair"] and ops(out)[-3:] == ["spawn", "say", "done"]


def test_a_character_is_not_talked_over(monkeypatch):
    session = Session("t")
    turned(monkeypatch, {"director": [*PLACE, {"op": "spawn", "id": "smith", "asset": "person", "at": [0, 0, 4], "name": "Bron"}, {"op": "say", "text": "A smith."}]}, session=session)
    deal = [{"op": "var", "name": "n", "value": 0, "max": 3}, when("end", "becomes", test="n >= 5"), {"op": "speak", "text": "Bring me five."}]
    out, calls, _ = turned(monkeypatch, {"npc": deal}, text="hello", talk_to="smith", session=session)
    assert asked(calls) == ["npc"] and not only(out, "say") and [s["text"] for s in only(out, "speak")] == ["Bring me five."]
    assert "won't work yet" in only(out, "note")[-1]["text"] or "can't be won yet" in only(out, "note")[-1]["text"]


def test_a_later_turn_does_not_bring_up_an_old_fault(monkeypatch):
    out, _, session = turned(monkeypatch, {"director": [*PLACE, CROWN, READY]})
    out, calls, _ = turned(monkeypatch, {"director": [{"op": "sky", "preset": "night_city"}, {"op": "say", "text": "Night."}]}, text="make it night", session=session)
    assert asked(calls) == ["director"] and out[-2]["text"] == "Night."


def test_an_older_headset_is_sent_what_it_always_was(monkeypatch):
    rule = {"op": "when", "event": "hit", "target": "crown", "do": ["remove"]}
    out, calls, _ = turned(monkeypatch, {"director": [*PLACE, rule, READY]}, capabilities="structures-v1,structures-v2")
    assert asked(calls) == ["director"] and ops(out) == ["status", "status", "terrain", "spawn", "when", "say", "done"] and out[-2]["text"] == READY["text"]


def test_a_place_that_is_being_loaded_is_not_judged(monkeypatch):
    out, calls, _ = turned(monkeypatch, {"director": [*PLACE, CROWN, {"op": "saves", "act": "load", "name": "home"}, READY]})
    assert asked(calls) == ["director"] and out[-2]["text"] == READY["text"]


def test_the_voice_says_what_is_shown(monkeypatch):
    said = []
    monkeypatch.setattr(tts, "enabled", lambda: True)
    monkeypatch.setattr(tts, "start", lambda text, voice=None: said.append(text) or "id")
    out, _, _ = turned(monkeypatch, {"director": [*PLACE, CROWN, READY]})
    assert said == [out[-2]["text"]] == [NOT_THERE + " " + READY["text"]] and out[-2]["audio"]


def test_the_log_names_the_rule(monkeypatch, caplog):
    caplog.set_level("INFO", "imagine.playable")
    monkeypatch.setattr(config, "LOG_CONTENT", True)
    turned(monkeypatch, {"director": example(FAULTY / "mini_golf.ndjson")})
    assert any('put right: rule (counter): rule "done": `hole > 3` can never be true' in r.getMessage() for r in caplog.records)
    turned(monkeypatch, {"director": [*PLACE, CROWN, READY]})
    assert [r.getMessage() for r in caplog.records if r.levelname == "WARNING"][-1].startswith('left as it is: rule (target): rule "end"')
    caplog.clear()
    monkeypatch.setattr(config, "LOG_CONTENT", False)
    turned(monkeypatch, {"director": [*PLACE, CROWN, READY]})
    assert [r.getMessage() for r in caplog.records if r.levelname == "WARNING"][-1].startswith("left as it is: rule (target): (")


def for_unity(monkeypatch) -> str:
    lines = example(FAULTY / "mini_golf.ndjson")
    monkeypatch.setattr(config, "DEPTH", 0)
    out, _, _ = run(monkeypatch, {"director": lines})
    checker = Checker(CATALOG, WorldState(), structures=True, wide=True, play=True, gen=True)
    sections = {"as written": [checker.check(raw) for raw in lines], "as sent": [s for s in out if s["op"] not in ("status", "note", "done")]}
    return "".join(f"# {name}\n" + "".join(json.dumps(s, separators=(",", ":")) + "\n" for s in part if s["op"] != "think") for name, part in sections.items())


def test_unity_plays_what_the_server_sends(monkeypatch):
    assert KEPT.read_text(encoding="utf-8") == for_unity(monkeypatch), "run: python tests/test_game_check.py"


# ---------------------------------------------------------------------------- whatever it is given

def test_no_game_trips_it(monkeypatch):
    """Rules, counters, zones and stages at random, some of them mutated: it neither raises nor takes long, and what it changes is for the better."""
    rng = random.Random(91)
    pieces = [s for s in corpus() if s.get("op") in ("when", "var", "timer", "zone", "stage", "road", "spawn", "structure", "player", "sky", "joint", "ride", "remove", "clear")]
    mended = 0
    for _ in range(150):
        checker = Checker(CATALOG, WorldState(), structures=True, wide=True, play=True, gen=True)
        watch = None
        lines = rng.sample(pieces, 25)
        for i, raw in enumerate(lines):
            if i == 8:
                watch = Playable(checker, rng.choice(["", "score 3; n 2; stage one; health 5/10; objective x; y", "; ; 9; stage"]))
            if rng.random() < 0.3:
                raw = {**raw, rng.choice(KEYS): rng.choice(NASTY)}
            checker.check(raw, strict=False)
        monkeypatch.setattr("imagine.playable.log.exception", lambda *a: pytest.fail("it raised"))
        before = {f.key for f in Game(watch.world, watch.now).faults()}
        things = dict(watch.world.things)
        mended += bool(watch.mend())
        after = {f.key for f in Game(watch.world, watch.now).faults()}
        assert after <= before and watch.world.things == things
        watch.ask()
        json.dumps(watch.told({"op": "say", "text": "Go."}), allow_nan=False)
    assert mended > 10


def test_a_saved_place_that_makes_no_sense_is_not_called_broken(caplog):
    watch = game([GATE])
    watch.world.rules["odd"] = {"op": "when", "id": "odd"}
    assert watch.faults() == [] and watch.mend() == [] and watch.told(None) is None


if __name__ == "__main__":
    with pytest.MonkeyPatch.context() as patch:
        KEPT.write_text(for_unity(patch), encoding="utf-8")
