"""A quick sketch, and more detail on what stands (quality.py): of one request, whatever another player asks for at the same time."""

import asyncio
import json

import pytest

from imagine import budget, config, gen, llm, turn
from imagine.prompts import MODULES
from imagine.quality import FINER, SKETCH, read
from imagine.session import Session
from imagine.structures import PROMPT

from test_fanout import CATALOG, NEW, PLAYBOOK, PROMPTS, asked, ops, run, who_is_asked

ASK = "a playground with a slide, a loose crate and a coin game"
SLIDE = {"op": "make", "name": "big_slide", "kind": "thing", "climb": True, "parts": [{"shape": "wedge", "scale": [1, 2, 4], "color": "#C02020"}] * 4, "refine": "a tall steel slide"}
CANNON = {"op": "make", "name": "confetti_cannon", "kind": "tool", "fires": {"sound": "boom", "every": 2}, "parts": [{"shape": "cylinder", "scale": [0.1, 0.4, 0.1], "color": "#404040"}] * 3,
          "refine": "a brass cannon"}
GROUND = [{"op": "sky", "preset": "morning", "image": "a town beyond the fence"}, {"op": "terrain", "type": "flat", "material": "grass"}, SLIDE, CANNON]
THINGS = [{"op": "spawn", "id": "slide", "asset": "big_slide", "at": [0, 0, 8]}, {"op": "spawn", "id": "crate", "asset": "cube", "at": [2, 0, 5], "image": "a painted star"},
          {"op": "spawn", "id": "cannon", "asset": "confetti_cannon", "at": [-2, 0, 5]}]
GAME = [{"op": "var", "name": "coins", "label": "Coins"}, {"op": "when", "id": "slid", "event": "press", "target": "slide", "do": [{"act": "add", "var": "coins"}]}]
PLACE = [*GROUND, *THINGS, *GAME, {"op": "say", "text": "Try the slide."}]
FINE = {"op": "make", "name": "x", "parts": [{"shape": "cube", "scale": [1, 2, 4], "color": "#C02020"}] * 20}
DRESSING = [{"op": "scatter", "id": "d_flowers", "asset": "flower_patch", "count": 20, "area": "around"}]
FULL = {"director": PLACE, "craft": [FINE], "detail": DRESSING, "play": [{"op": "say", "text": "Slide for coins."}]}


@pytest.fixture
def pictures(monkeypatch):
    begun = []
    monkeypatch.setattr(gen, "enabled", lambda: True)
    monkeypatch.setattr(gen, "start", lambda kind, prompt: begun.append((kind, prompt)) or f"picture{len(begun)}")
    return begun


def both(monkeypatch, *texts, replies=FULL):
    """Requests of as many sessions, all at work at the same time: what each was sent, whom it asked, and its session."""
    calls, out = {text: [] for text in texts}, {}
    sessions = {text: Session(text) for text in texts}

    async def model(system, content, model=None):
        text = whose.get()
        calls[text].append({"who": who_is_asked(content), "system": system, "content": content})
        for line in replies.get(who_is_asked(content), []):
            await asyncio.sleep(0.001)
            yield json.dumps(line)

    async def one(text):
        whose.set(text)
        out[text] = [s async for s in turn.run_turn(sessions[text], CATALOG, PROMPTS, text=text, capabilities=NEW, playbook=PLAYBOOK)]

    async def everyone():
        await asyncio.gather(*map(one, texts))

    from contextvars import ContextVar
    whose = ContextVar("whose")
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(llm, "stream_lines", model)
    asyncio.run(everyone())
    return [(out[text], calls[text], sessions[text]) for text in texts]


# ---------------------------------------------------------------------------- two at once, each as it was asked for

def test_a_sketch_and_a_full_build_at_the_same_time_leave_each_other_alone(monkeypatch, pictures):
    (sketch, few, one), (full, many, other) = both(monkeypatch, f"a quick sketch of {ASK}", ASK)
    assert asked(few) == ["director"] and asked(many) == ["craft", "craft", "detail", "director", "play"]
    assert "This one is a quick sketch" in few[0]["system"] and "refine" not in few[0]["system"] + few[0]["content"] and "You are not alone" not in few[0]["system"]
    assert "quick sketch" not in many[0]["system"] and "You are not alone" in many[0]["system"]
    assert config.DEPTH == 2 and "d_flowers" in other.world.things and "d_flowers" not in one.world.things
    assert [kind for kind, _ in pictures] == ["sky", "picture"], "and those are of the full one"
    assert not any("image" in s or "image_url" in s for s in sketch) and any("image_url" in s for s in full)


def test_a_sketch_can_be_played(monkeypatch, pictures):
    [(out, _, session)] = both(monkeypatch, f"a rough layout of {ASK}")
    assert [s["op"] for s in out if s["op"] in ("make", "spawn", "var", "when", "say")] == ["make", "make", "spawn", "spawn", "spawn", "var", "when", "say"]
    assert set(session.world.rules) == {"slid"} and "var:coins" in session.world.extras and out[-1]["outcome"] == "world_changed" and not pictures


def test_a_game_that_cannot_be_won_is_put_right_in_a_sketch_too(monkeypatch):
    broken = [*PLACE[:-1], {"op": "when", "id": "won", "event": "becomes", "test": "coins >= 5", "do": [{"act": "win"}]}, {"op": "when", "id": "slid", "event": "press", "target": "nobody_here", "do": [{"act": "add", "var": "coins"}]}]
    _, calls, _ = run(monkeypatch, {"director": broken}, text=f"a quick sketch of {ASK}")
    assert asked(calls) == ["director", "repair"]


def test_a_request_can_say_it_beside_the_words_and_nobody_has_to(monkeypatch):
    assert asked(run(monkeypatch, FULL, text=ASK, wanted="sketch")[1]) == ["director"]
    for said in ("", "detailed", "nonsense"):
        assert asked(run(monkeypatch, FULL, text=ASK, wanted=said)[1]) == ["craft", "craft", "detail", "director", "play"]


def test_the_header_reaches_the_turn(monkeypatch):
    from fastapi.testclient import TestClient

    from imagine import main

    heard = []

    async def turned(*_args, **kwargs):
        heard.append(kwargs["wanted"])
        yield {"op": "done", "outcome": "answered"}

    monkeypatch.setattr(main, "run_turn", turned)
    monkeypatch.setattr(config, "APP_TOKEN", "")
    monkeypatch.setattr(main.stt, "warm_up", lambda: None)
    with TestClient(main.app) as client:
        for extra in ({}, {"X-Quality": "sketch"}):
            assert client.post("/v1/turn", json={"text": ASK}, headers={"X-Session-Id": "q", **extra}).status_code == 200
    assert heard == ["", "sketch"]


# ---------------------------------------------------------------------------- and then more detail

def sketched(monkeypatch):
    session = run(monkeypatch, {"director": PLACE}, text=f"a quick sketch of {ASK}")[2]
    # they move a prop, and score
    run(monkeypatch, {"director": [{"op": "modify", "id": "crate", "move": [3, 0, 0]}]}, text="move the crate to the right", session=session, capabilities=NEW + ",edits-v1")
    assert session.world.things["crate"]["at"] == [5, 0, 5]
    return session


# what the director should write, and then all that it should not
FINER_LINES = [{"op": "make", "name": "big_slide", "refine": "a tall steel slide with a ladder and rivets"}, {"op": "modify", "id": "crate", "tint": "#B08040"},
               {"op": "spawn", "id": "bench", "asset": "bench", "at": [4, 0, 9]}]
SPOILS = [{"op": "clear"}, {"op": "spawn", "id": "crate", "asset": "barrel", "at": [2, 0, 5]}, {"op": "remove", "id": "slide"}, {"op": "modify", "id": "cannon", "count": 0}, {"op": "var", "name": "coins"},
          {"op": "when", "id": "slid", "event": "press", "target": "bench", "do": [{"act": "win"}]}, {"op": "structure", "id": "hut", "rooms": [{"id": "a"}]}, {"op": "terrain", "type": "dunes"},
          {"op": "say", "text": "Look at the slide."}]


def test_detail_is_added_to_what_stands(monkeypatch):
    session = sketched(monkeypatch)
    before = {key: dict(thing) for key, thing in session.world.things.items()}
    rules = dict(session.world.rules)
    out, calls, _ = run(monkeypatch, {"director": [*FINER_LINES, *SPOILS], "craft": [FINE], "detail": DRESSING}, text="now add detail", session=session, play_state="coins 3")
    assert asked(calls) == ["craft", "detail", "director"], "it has its game: nobody writes it another"
    assert "More detail on what stands" in calls[0]["system"] and "WORKED EXAMPLES" not in calls[0]["content"]
    world = session.world
    assert world.made["big_slide"]["parts"] == 20 and world.models["big_slide"]["climb"], "finer, and climbed as it was"
    assert world.things["crate"] == {**before["crate"], "tint": "#B08040"}, "where they moved it"
    assert world.things["slide"] == before["slide"] and world.things["cannon"] == before["cannon"] and world.rules == rules
    assert {"bench", "d_flowers"} <= set(world.things) and world.globals["terrain"]["type"] == "flat" and world.structure is None
    assert not {"clear", "remove", "var", "when", "structure", "terrain"} & set(ops(out)) and [s["text"] for s in out if s["op"] == "say"] == ["Look at the slide."]
    assert '"scale":[1,2,4]' in next(c for c in calls if c["who"] == "craft")["content"].replace(".0", ""), "the modeller has the rough one, though the director did not write it again"


def test_what_was_made_goes_on_doing_what_it_did(monkeypatch):
    session = sketched(monkeypatch)
    run(monkeypatch, {"director": [{"op": "make", "name": "confetti_cannon", "kind": "thing", "parts": FINE["parts"], "refine": "brass"}], "craft": [FINE]}, text="give the cannon more detail", session=session)
    assert session.world.models["confetti_cannon"]["fires"]["every"] == 2 and session.world.models["confetti_cannon"]["kind"] == "tool"


def test_detail_on_one_thing_is_that_and_no_dressing(monkeypatch):
    session = sketched(monkeypatch)
    _, calls, _ = run(monkeypatch, {"director": FINER_LINES[:1], "craft": [FINE], "detail": DRESSING}, text="add more detail to the slide", session=session)
    assert asked(calls) == ["craft", "director"]


def test_what_they_ask_to_have_taken_away_in_the_same_breath_goes(monkeypatch):
    session = sketched(monkeypatch)
    run(monkeypatch, {"director": [*FINER_LINES, {"op": "remove", "id": "cannon"}]}, text="add detail and remove the cannon", session=session)
    assert "cannon" not in session.world.things


def test_what_is_new_in_the_same_turn_can_be_written_again(monkeypatch):
    session = sketched(monkeypatch)
    run(monkeypatch, {"director": [*FINER_LINES, {**FINER_LINES[2], "at": [6, 0, 9]}]}, text="add some detail", session=session)
    assert session.world.things["bench"]["at"] == [6, 0, 9]


# ---------------------------------------------------------------------------- the operator has the last word

@pytest.mark.parametrize("depth,crafts,callers", [(0, 4, ["director"]), (1, 4, ["craft", "director"]), (2, 4, ["craft", "detail", "director"]), (2, 0, ["detail", "director"])])
def test_more_detail_is_never_more_than_the_operator_allows(monkeypatch, depth, crafts, callers):
    session = sketched(monkeypatch)
    monkeypatch.setattr(config, "DEPTH", depth)
    monkeypatch.setattr(config, "CRAFTS", crafts)
    _, calls, _ = run(monkeypatch, {"director": FINER_LINES, "craft": [FINE], "detail": DRESSING}, text="add detail", session=session, wanted="detailed")
    assert asked(calls) == callers
    assert session.world.models["big_slide"]["parts"][0]["shape"] == ("cube" if "craft" in callers else "wedge")
    if not depth:
        assert "refine" not in calls[0]["system"] and "Silhouette first" in calls[0]["system"], "told how to make it finer itself"


def test_with_no_modellers_the_director_makes_it_finer_itself(monkeypatch):
    session = sketched(monkeypatch)
    monkeypatch.setattr(config, "DEPTH", 0)
    run(monkeypatch, {"director": [{**FINE, "name": "big_slide"}]}, text="add detail", session=session)
    assert session.world.made["big_slide"]["parts"] == 20 and session.world.models["big_slide"]["climb"]


def test_nor_more_than_it_may_cost(monkeypatch):
    session = sketched(monkeypatch)
    monkeypatch.setattr(config, "TURN_COST", 0.0001)
    monkeypatch.setattr(budget, "PRICES", {config.MODEL: budget.Price(1, 5, 1)})
    _, calls, _ = run(monkeypatch, {"director": FINER_LINES, "craft": [FINE], "detail": DRESSING}, text="add detail", session=session)
    assert asked(calls) == ["director"]


def test_a_sketch_on_a_server_of_no_depth_is_still_a_sketch(monkeypatch):
    monkeypatch.setattr(config, "DEPTH", 0)
    _, calls, _ = run(monkeypatch, FULL, text=f"a quick sketch of {ASK}")
    assert "This one is a quick sketch" in calls[0]["system"] and "You do all of it yourself" not in calls[0]["system"]


def test_the_longest_a_sketch_can_be_told():
    few = PROMPTS.at(0)
    for last in ("sketch", "finer"):
        assert len(few.director([*MODULES, "style", last], PROMPT)) < 40_000
        assert len(PROMPTS.director([*MODULES, "style", last], PROMPT)) < 40_000


# ---------------------------------------------------------------------------- what they say

HERE = Session("here").world
for stmt in [{"op": "spawn", "id": "castle", "asset": "castle"}, {"op": "spawn", "id": "slide", "asset": "wedge"}, {"op": "spawn", "id": "sign", "asset": "sign"}]:
    HERE.apply(stmt)


@pytest.mark.parametrize("text", [
    "a quick sketch of a harbour", "give me a rough layout of a racetrack", "make a quick and rough sketch of a park", "sketch out a castle", "please sketch me a village", "block out a skate park",
    "just the layout of a temple", "build a theme park, no details yet", "no, sketch out a park", "can you do a really quick mock-up of a shop", "a simple draft of a maze with walls",
])
def test_a_sketch_is_heard(text):
    assert read(text, HERE).kind == SKETCH


@pytest.mark.parametrize("text", [
    "hang a rough sketch of a horse on the wall", "a quick sketch of my dog on the easel", "draw a quick sketch of a tree", "a room full of sketches", "a sketch artist in a park", "a comedy sketch on a stage",
    "a sketchy alley", "make the sketch bigger", "you made a rough sketch of a park, paint it red", "not a quick sketch, build the whole thing", "I don't want a rough sketch of a town", "a quick game of tennis",
    'a sign that says "a quick sketch of a dog"', "more than a rough layout", "no details on the door", "a simple house", "rough seas", "a quick draft of cold air", "sketch a dragon", "block the road", "sketch the castle", "make it rough", "a city block out in the desert",
])
def test_and_what_only_sounds_like_one_is_not(text):
    assert read(text, HERE).kind != SKETCH


@pytest.mark.parametrize("text,of", [
    ("add detail", ""), ("now add detail", ""), ("add some more details", ""), ("can you add a bit more detail", ""), ("add more detail to it", ""), ("give this place more detail", ""), ("make it more detailed", ""),
    ("flesh it out", ""), ("finish the sketch", ""), ("turn the sketch into a real playground", ""), ("I like it. now detail it", ""), ("add detail everywhere", ""), ("more detail please", ""), ("I want more detail", ""), ("it needs more detail", ""), ("the castle needs some detail", "the castle"), ("put some detail in", ""), ("make it night and add more detail", ""),
    ("add more detail to the playground", ""), ("add more detail to the castle", "the castle"), ("make the slide much more detailed", "the slide"), ("give the castle a lot more detail", "the castle"), ("flesh out the castle", "the castle"),
])
def test_more_detail_is_heard_and_of_what(text, of):
    assert read(text, HERE)[:2] == (FINER, of)


@pytest.mark.parametrize("text", [
    "give me more details", "I want more details", "tell me more details about the castle", "add details about the murder", "add more detail to the story", "don't add more detail", "stop adding detail", "no more detail", "less detail please",
    "add a detailed castle", "build a detailed village", "make a more detailed castle", "before you add detail make the gate wider", "add detail when I clap", "add a retail store", "what details did you add",
    "add a detail cop", "finish the race", "polish the table", "give the guard more detailed instructions", 'write "add detail" on the sign', "make it bigger",
])
def test_and_what_only_sounds_like_it_is_not(text):
    assert read(text, HERE).kind == ""


def test_where_nothing_stands_there_is_nothing_to_add_detail_to():
    assert read("add more detail", Session("empty").world).kind == ""


def test_the_words_go_before_what_is_said_beside_them():
    assert read("add detail", HERE, "sketch").kind == FINER and read("a harbour", HERE, " Sketch ").kind == SKETCH and read("a quick sketch of a harbour", HERE, "detailed").kind == SKETCH
