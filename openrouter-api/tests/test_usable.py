"""What they want to do comes first, and works while the scenery is still being written (usable.py)."""

import asyncio
import json

import pytest

from imagine import brief, delivered, usable
from imagine.language import Checker, WorldState
from imagine.session import Session
from imagine.statements import Turn
from imagine.turn import Caps

from test_delivered import spawn
from test_fanout import CATALOG, NEW, run

WITH = NEW + ",ready-v1"
GROUND = [{"op": "terrain", "type": "flat"}, {"op": "sky", "preset": "golden_hour"}]
SCENERY = [spawn(f"tower_{n}", "castle_tower", at=[n * 9, 0, 40]) for n in range(1, 5)]
DRESSING = [spawn(f"d_{asset}", asset) for asset in ("bench", "street_lamp", "barrel", "crate")]
SAY = {"op": "say", "text": "Have fun."}


def when(id, event, target, *do, **more):
    return {"op": "when", "id": id, "event": event, "target": target, "do": [*do], **more}


KIT = {"op": "make", "name": "drum_kit", "kind": "thing", "parts": [{"shape": "cylinder"}] * 4, "refine": "a jazz kit"}
DRUMS = [KIT, spawn("drum_kit", "drum_kit"), {"op": "give", "id": "sticks", "asset": "drumstick"}, when("boom", "strike", "drum_kit", {"act": "sound", "name": "drum"})]
LEVER = [spawn("lever", "lever"), spawn("vault", "chest"), when("opens", "press", "lever", {"act": "remove", "target": "vault"}, once=True)]
TARGETS = [{"op": "give", "id": "gun", "asset": "blaster"}, spawn("targets", "target", repeat=3, step=[2, 0, 0]), {"op": "var", "name": "score", "value": 0, "label": "Score"},
           when("bullseye", "hit", "targets", {"act": "add", "var": "score", "by": 1})]
THREE = [("a stage where I can play a drum kit", DRUMS, "use the drum kit", {"thing:drum_kit", "made:drum_kit", "when:boom", "thing:sticks"}),
         ("an escape room with a lever that opens the vault", LEVER, "use the lever", {"thing:lever", "when:opens"}),
         ("a target practice game", TARGETS, "start playing", {"thing:gun", "thing:targets", "when:bullseye", "var:score"})]


def places(out):
    return [s.get("id") or s["op"] for s in out if s["op"] not in ("status", "note", "say", "think", "done")]


def play(monkeypatch, text, director, play=(), detail=DRESSING, capabilities=WITH, **kwargs):
    out, calls, session = run(monkeypatch, {"director": director, "craft": [], "detail": list(detail), "play": list(play)}, text=text, capabilities=capabilities, **kwargs)
    return out, {call["who"]: call["content"] for call in calls}, session


# ---------------------------------------------------------------------------- it can be done first

@pytest.mark.parametrize("text, action, can, needs", THREE, ids=["drums", "lever", "targets"])
def test_it_can_be_done_before_any_of_the_dressing_is_there(monkeypatch, text, action, can, needs):
    """The dressing is let go only when the headset has been told; and nothing is wanting then of what it hangs on."""
    gate = asyncio.Event()

    async def fake(system, content, model=None):
        who = "detail" if "follow THE DETAIL PASS" in content else "other" if "MODEL THIS" in content or "follow THE PLAY PASS" in content else "director"
        if who == "detail":
            await asyncio.wait_for(gate.wait(), 5)
        for line in {"director": [*GROUND, *action, *SCENERY, SAY], "detail": DRESSING}.get(who, []):
            await asyncio.sleep(0)
            yield json.dumps(line)

    from imagine import config, llm, turn
    from test_fanout import PLAYBOOK, PROMPTS
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(llm, "stream_lines", fake)

    async def go():
        out = []
        async for stmt in turn.run_turn(Session("t"), CATALOG, PROMPTS, text=text, capabilities=WITH, playbook=PLAYBOOK):
            out.append(stmt)
            if stmt["op"] == "ready":
                gate.set()
        return out

    out = asyncio.run(go())
    cue = next(s for s in out if s["op"] == "ready")
    assert set(cue["needs"]) == needs and cue["text"] == f"You can {can} already, while the rest is being built."
    before = out[:out.index(cue)]
    assert {f"thing:{s['id']}" for s in before if s["op"] in ("spawn", "give")} >= {key for key in needs if key.startswith("thing:")}
    assert not {s["id"] for s in SCENERY + DRESSING} & set(places(before)) and {s["id"] for s in DRESSING} <= set(places(out)), "and it all comes in the end"
    assert sum(s["op"] == "ready" for s in out) == 1


@pytest.mark.parametrize("text, action, can, needs", THREE, ids=["drums", "lever", "targets"])
def test_a_director_who_leaves_it_to_the_next_writer_holds_up_the_dressing_and_not_the_game(monkeypatch, text, action, can, needs):
    out, _, _ = play(monkeypatch, text, [*GROUND, *SCENERY, *action[:-1], SAY], [{"op": "hud", "objective": "Begin"}, *[{"op": "music", "mood": "calm"}], action[-1], spawn("p_flag", "flag"), SAY])
    cue = next(n for n, s in enumerate(out) if s["op"] == "ready")
    dressing = [n for n, s in enumerate(out) if str(s.get("id")).startswith("d_")]
    assert len(dressing) == len(DRESSING) and min(dressing) > cue


def test_what_never_comes_holds_up_nothing_for_good(monkeypatch):
    out, _, _ = play(monkeypatch, THREE[1][0], [*GROUND, *SCENERY, LEVER[0], SAY], [spawn("p_flag", "flag")], [*DRESSING, spawn("d_thing", "zzzqqq")])
    assert not any(s["op"] == "ready" for s in out) and {s["id"] for s in DRESSING} | {"d_thing"} <= set(places(out)), "what is not in the library is asked for as ever"


def test_whoever_writes_it_is_told_to_begin_with_it(monkeypatch):
    _, told, _ = play(monkeypatch, THREE[0][0], [*GROUND, *SCENERY, SAY])
    assert "FIRST WHAT THEY WANT TO DO: use the drum kit. Right after the ground" in told["director"]
    assert "What they want to do (use the drum kit) may work already" in told["play"] and "WANT TO DO" not in told["detail"].upper()


# ---------------------------------------------------------------------------- where there is nothing to do first

@pytest.mark.parametrize("text", ["a quiet mountain lake at dawn", "a medieval village with a market", "a forest with a drum circle of stones and no games", "Paris in the rain"])
def test_a_place_to_be_in_gets_no_goal_and_no_cue(monkeypatch, text):
    out, told, _ = play(monkeypatch, text, [*GROUND, *SCENERY, SAY], [when("p_ping", "press", "tower_1", {"act": "score", "add": 1})])
    assert not any(s["op"] == "ready" for s in out)
    assert "WANT TO DO" not in told["director"].upper() and "want to do" not in told["play"]
    ids = places(out)
    assert ids.index("d_bench") < ids.index("p_ping") + 3, "and nothing is held up for it"


def test_in_a_place_that_stands_what_is_added_needs_no_cue(monkeypatch):
    out, _, session = play(monkeypatch, "a quiet mountain lake", [*GROUND, *SCENERY, SAY])
    out, _, _ = play(monkeypatch, "add a lever that opens the vault", [*LEVER, SAY], session=session)
    assert "opens" in places(out) and not any(s["op"] == "ready" for s in out)


def test_an_older_headset_is_told_nothing_and_has_the_order_all_the_same(monkeypatch):
    out, _, _ = play(monkeypatch, THREE[2][0], [*GROUND, *SCENERY, *TARGETS[:-1], SAY], TARGETS[-1:], capabilities=NEW)
    ids = places(out)
    assert not any(s["op"] == "ready" for s in out) and ids.index("bullseye") < ids.index("d_bench")


class Built:
    def __init__(self, text, *stmts):
        self.world = WorldState(CATALOG)
        facts = brief.Brief(text, self.world)
        wanted = delivered.needs(text, facts.facts, self.world, CATALOG)
        session = Session("t")
        session.world = self.world
        self.usable = usable.Usable(text, facts, wanted, Turn.begun(session, "user", text, Caps(WITH)), self.world, CATALOG)
        for stmt in stmts:
            assert Checker(CATALOG, self.world, play=True).check(dict(stmt)), stmt


@pytest.mark.parametrize("text, stmts", [
    (THREE[0][0], DRUMS[:3]), (THREE[0][0], [KIT, DRUMS[1], DRUMS[3]]),                    # no rule; nothing to strike it with
    (THREE[1][0], LEVER[:2]), (THREE[1][0], LEVER[2:]), (THREE[1][0], [spawn("lever", "lever"), when("a", "press", "vault", {"act": "win"})]),
    (THREE[2][0], TARGETS[1:]), (THREE[2][0], TARGETS[:3]), (THREE[2][0], [TARGETS[0], *TARGETS[2:]]),
    (THREE[2][0], [*TARGETS[:3], when("bullseye", "hit", "targets", {"act": "sound", "name": "coin"})]),        # nothing comes of it
    (THREE[2][0], [TARGETS[0], TARGETS[2], when("up", "every", "any", {"act": "spawn", "id": "targets", "asset": "target"}, seconds=5), TARGETS[3]]),
    (THREE[1][0], [*LEVER[:2], {"op": "var", "name": "keys", "value": 0}, {**LEVER[2], "if": "keys >= 3"}]),      # and nothing ever finds a key
    ("play the drums", [spawn("snare", "drum", physics=True)]), (THREE[0][0], [*DRUMS[:2], spawn("sticks", "drumstick"), DRUMS[3]]),       # and sticks that are fixed to the floor
    ("play the drums", [spawn("snare", "drum"), DRUMS[2]]),               # it is the loose ones that sound by themselves
    (THREE[0][0], [*DRUMS[:3], when("boom", "tip", "drum_kit", {"act": "sound", "name": "drum"})]),         # what is fixed never tips over
    ("a dock with a boat I can drive", [spawn("boat", "boat")])])
def test_as_long_as_something_is_wanting_it_cannot_be_done(text, stmts):
    built = Built(text, *GROUND, *stmts)
    assert built.usable.waits and built.usable.ready() is None


@pytest.mark.parametrize("text, stmts, needs", [
    ("play the drums on a big stage", [spawn("tom", "drum"), spawn("snare", "drum", physics=True), {"op": "give", "id": "sticks", "asset": "drumstick"}], ["thing:snare", "thing:sticks"]),
    ("a campfire where I can play the guitar", [{"op": "give", "id": "guitar", "asset": "guitar"}], ["thing:guitar"]),
    ("a dock with a boat I can drive", [spawn("boat", "boat"), spawn("launch", "speedboat")], ["thing:launch"]),
    ("a racing game", [{"op": "ride", "asset": "sports_car"}, {"op": "zone", "id": "finish", "at": [0, 0, 60], "radius": 5}, when("home", "enter", "player", {"act": "win"}, zone="finish")], ["when:home", "zone:finish"]),
    ("a market with a shopkeeper I can talk to", [spawn("greta", "person", name="Greta", persona="A shopkeeper who sells maps")], ["thing:greta"])])
def test_what_it_takes(text, stmts, needs):
    built = Built(text, *GROUND, *stmts)
    assert built.usable.ready()["needs"] == needs
    assert built.usable.ready() is None, "it is said once"


@pytest.mark.parametrize("text, action", [
    ("an escape room", "game"), ("a shooting range with moving targets", "game"), ("bowling with my friends", "game"), ("make a zombie game", "game"), ("a lever that opens a gate", "lever"), ("let me play the piano", "piano"),
    ("a hall with a grand piano", "piano"), ("a castle with a dragon", ""), ("a green field", ""), ("a street with a guitar shop", ""), ("a museum of guitars that nobody may touch", ""), ("a golf course at dusk", "game"), ("a village with a bowling green", ""),
    ('a sign that says "play the drums"', ""), ("a harbour at night with no games", "")])
def test_what_they_want_to_do(text, action):
    one = Built(text).usable
    assert ("game" if one.game else one.need.what.split()[-1] if one.need else "") == action


# ---------------------------------------------------------------------------- and it goes on

def test_a_later_writer_neither_sets_the_score_back_nor_counts_a_hit_twice(monkeypatch):
    again = [{"op": "var", "name": "score", "value": 0, "label": "Points"}, when("p_hit", "hit", "targets", {"act": "add", "var": "score", "by": 1}, {"act": "burst", "kind": "confetti"}),
             when("p_same", "hit", "targets", {"act": "add", "var": "score", "by": 1}), {"op": "var", "name": "shots", "value": 0}, when("p_win", "becomes", "any", {"act": "win"}, test="score >= 3")]
    out, _, session = play(monkeypatch, THREE[2][0], [*GROUND, *TARGETS, *SCENERY, SAY], again)
    assert [s["name"] for s in out if s["op"] == "var"] == ["score", "shots"]
    rules = {s["id"]: [a["act"] for a in s["do"]] for s in out if s["op"] == "when"}
    assert rules == {"bullseye": ["add"], "p_hit": ["burst"], "p_win": ["win"]} and set(session.world.rules) == set(rules)


def test_what_is_only_put_right_does_not_begin_again(monkeypatch):
    """The end waits for more than the counter may come to, and that is mended when all is written: by then they may have two of the three."""
    for first, op in ((0, "when"), (1, "var")):         # shown "of 3" they are three: from 0 it is the rule that is wrong, and from 1 the stop
        counted = [{**TARGETS[2], "value": first, "max": 3}, TARGETS[3], when("won", "becomes", "any", {"act": "win"}, test="score > 3", once=True)]
        for capabilities in (WITH, NEW):
            out, _, session = play(monkeypatch, THREE[2][0], [*GROUND, *TARGETS[:2], *counted, *SCENERY, SAY], capabilities=capabilities)
            mended = [s for s in out if s.get("id") == "won" or s.get("name") == "score"][2:]
            assert [s["op"] for s in mended] == [op] and mended[0].get("keep", False) is (capabilities == WITH)
        assert "keep" not in json.dumps([*session.world.rules.values(), *session.world.extras.values()])
