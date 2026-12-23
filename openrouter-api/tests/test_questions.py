"""Whoever asks how something is done is told, and it is not done for them."""

import pytest

from imagine import config, gen
from imagine.playbook import only_asks
from imagine.session import Session

from test_fanout import asked, ops, run

ROOM = [{"op": "spawn", "id": "vault_door", "asset": "door", "at": [0, 0, 6]}, {"op": "spawn", "id": "brass_key", "asset": "key", "at": [3, 1, 2]},
        {"op": "var", "name": "score"},
        {"op": "when", "id": "win", "event": "press", "target": "vault_door", "do": [{"act": "win"}]}]
HINT = {"op": "say", "text": "Something brass on the shelf fits that lock. Grip it, then press the door."}
MEDDLING = [{"op": "think", "text": "I'll just open it."}, {"op": "door", "id": "vault_door", "open": True, "locked": False}, {"op": "delete", "id": "vault_door"}, {"op": "clear"},
            {"op": "rule", "id": "easy", "event": "start", "do": [{"act": "win"}]}, {"op": "sky", "image": "a bright dawn"}, {"op": "make", "name": "lockpick", "refine": "a pick", "parts": []},
            {"op": "terrain", "type": "flat"}, {"op": "road"}, {"op": "spawn", "asset": "jetpack_9000"}, {"op": "saves", "act": "load", "name": "last"}, "not json", {"op": 7}]


def in_room(monkeypatch, text, director, **kwargs):
    session = Session("t")
    for stmt in ROOM:
        session.world.apply(stmt)
    before = session.world.render()
    out, calls, _ = run(monkeypatch, {"director": director, "detail": MEDDLING, "play": MEDDLING, "craft": MEDDLING, "repair": MEDDLING}, text=text, session=session, **kwargs)
    return out, calls, session, before


@pytest.mark.parametrize("capabilities", [None, ""])
def test_only_the_answer_comes_of_a_question(monkeypatch, capabilities):
    monkeypatch.setattr(config, "IMAGES", "on", raising=False)
    monkeypatch.setattr(gen, "enabled", lambda: True)
    monkeypatch.setattr(gen, "start", lambda *_: pytest.fail("no picture is asked for"))
    how = {} if capabilities is None else {"capabilities": capabilities}
    out, calls, session, before = in_room(monkeypatch, "How do I open the locked door?", [*MEDDLING, HINT, *MEDDLING], **how)
    assert [op for op in ops(out) if op != "status"] == ["say", "done"] and out[-1]["outcome"] == "answered"
    assert asked(calls) == ["director"] and session.world.render() == before
    assert session.history[-1] == ("How do I open the locked door?", HINT["text"])
    _, later, _ = run(monkeypatch, {"director": [HINT]}, text="make it night", session=session)
    assert "jetpack" not in later[0]["content"] and "easy" not in later[0]["content"] and "THIS IS A QUESTION" not in later[0]["content"]


def test_it_is_answered_from_how_the_game_stands(monkeypatch):
    _, calls, _, _ = in_room(monkeypatch, "what's my score?", [HINT], play_state="score 7; stage vault")
    assert "score 7; stage vault" in calls[0]["content"] and "THIS IS A QUESTION" in calls[0]["content"] and "vault_door" in calls[0]["content"]


@pytest.mark.parametrize("reply", [[], MEDDLING, [{"op": "say"}, {"op": "say", "text": "  "}], [{"op": "ignore"}], [{"op": "speak", "text": 3}]])
def test_there_is_always_an_answer(monkeypatch, reply):
    out, _, session, before = in_room(monkeypatch, "how do I get out of here?", reply)
    assert [op for op in ops(out) if op != "status"] == ["say", "done"] and out[-1]["outcome"] == "answered" and session.world.render() == before


def test_the_door_is_opened_when_that_is_what_they_ask(monkeypatch):
    out, _, session, _ = in_room(monkeypatch, "open the door", [{"op": "remove", "id": "vault_door"}, {"op": "say", "text": "There."}])
    assert "remove" in ops(out) and out[-1]["outcome"] == "world_changed" and "vault_door" not in session.world.things


@pytest.mark.parametrize("text,asks", [
    ("help", True), ("give me a hint", True), ("How do I open the locked door?", True), ("ok, how do I fly this and land it?", True), ("what's my score", True),
    ("What can I do here?", True), ("what do I do next?", True), ("how many points do I need", True), ("can you tell me how to drive", True), ("who is that", True),
    ("where is the brass key?", True), ("Where's the key? I can't find it.", True),
    ("where is the castle?", False),                                    # there is none: they do not see what they asked for
    ("open the door", False), ("how do I open the door? Just open it.", False), ("how do I win, and make it night", False),
    ("how do I get a sword? give me one", False), ("show me how to open it and then open it for me", False), ("tell me how it works then build a tower", False),
    ("can you open the door", False), ("what about a dragon", False), ("how about a castle", False), ("a help desk", False), ("build a house of clues", False),
    ("make the sky pink", False), ("why is it so dark", False), ("help me build a castle", False), ("what if it snowed", False), ("", False),
])
def test_what_is_only_a_question(text, asks):
    session = Session("t")
    for stmt in ROOM:
        session.world.apply(stmt)
    assert only_asks(text, session.world) is asks
