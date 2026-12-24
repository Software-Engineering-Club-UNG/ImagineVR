"""Undo and redo asked for in words (history.py): told from a request to build, and handed to the headset without a model."""

import pytest
from fastapi.testclient import TestClient

from imagine import config, main
from imagine.history import ALL, Kept, kept, read
from imagine.session import Session

from test_fanout import DIRECTOR, NEW, ops, run

BOTH = Kept(5, 3)


@pytest.mark.parametrize("text, steps", [
    ("undo", 1), ("Undo that.", 1), ("undo it please", 1), ("can you undo that?", 1), ("no, undo that", 1), ("oops, undo", 1), ("please undo the last change", 1),
    ("undo the last thing you did", 1), ("undo the last thing I asked for", 1), ("undo what you just did", 1), ("undo my last edit", 1), ("revert the last change", 1),
    ("undo the last one", 1), ("Undo the last three.", 3), ("undo the last three changes", 3), ("undo the last 2 things you made", 2), ("undo three changes", 3),
    ("undo two", 2), ("undo twice", 2), ("undo that twice", 2), ("undo 4 times", 4), ("undo undo undo", 3), ("undo the last couple of changes", 2), ("undo my last two edits", 2),
    ("undo everything", ALL), ("undo all of it", ALL), ("undo all my changes", ALL), ("undo everything you did", ALL), ("undo that again", 1), ("roll back the last change", 1),
])
def test_undoing_is_read(text, steps):
    assert read(text, BOTH) == {"op": "history", "act": "undo", **({"steps": steps} if steps > 1 else {})}


@pytest.mark.parametrize("text, steps", [
    ("redo", 1), ("redo that", 1), ("redo it please", 1), ("redo the last change", 1), ("redo the last two", 2), ("redo two changes", 2), ("redo everything", ALL),
    ("undo the undo", 1), ("undo that undo", 1), ("undo my last undo", 1), ("bring back what you just undid", 1), ("bring back everything you undid", ALL),
])
def test_redoing_is_read_when_something_was_undone(text, steps):
    assert read(text, BOTH) == {"op": "history", "act": "redo", **({"steps": steps} if steps > 1 else {})}


@pytest.mark.parametrize("text", ["redo", "redo that", "redo it", "redo the last one", "redo everything"])
def test_with_nothing_undone_doing_it_again_is_for_the_builder(text):
    assert read(text, Kept(5, 0)) is None


@pytest.mark.parametrize("text", [
    "", "undo the last tower", "undo the tower", "undo the red paint", "undo that and make it night", "undo the last change to the castle", "don't undo that", "do not undo anything",
    "how do i undo", "make a sign that says undo", 'write "undo that" on the wall', "an undo button", "give me an undo lever", "undo the button on my coat", "undo the knot",
    "undo my shoelaces", "undo the lock", "undo the spell on the princess", "redo the castle", "redo the roof in red", "redo that but bigger", "redo the last house", "redo it with stone",
    "redo the last two towers in marble", "when i pull it undo the spell", "undone", "the undoing of the king", "go back", "take me back", "step back", "bring back the castle",
    "bring back my last world", "bring back everything", "take that back to the shop", "undo the last few", "undo zero changes", "undo 0", "revert to stone walls", "roll back the car", "undo three towers",
    "undo all the towers", "undo everything but the tower", "undo the last three houses", "twice",
])
def test_what_only_sounds_like_it_goes_on_as_it_came(text):
    assert read(text, BOTH) is None


def test_the_header_says_who_knows_of_it():
    assert kept("3,1") == Kept(3, 1) and kept(" 20 , 0 ") == Kept(20, 0)
    for header in (None, "", "3", "a,b", "-1,2", "3,1,2", "9999,1"):
        assert kept(header) is None
    assert read("undo that", None) is None


def test_it_is_answered_without_a_model_and_changes_nothing_here(monkeypatch):
    session = Session("s")
    run(monkeypatch, {"director": DIRECTOR}, session=session)
    before = (session.world.render(), list(session.history), session.asked, session.wanted)
    out, calls, _ = run(monkeypatch, {"director": DIRECTOR}, text="undo the last two", session=session, history_kept="2,0")
    assert not calls and [s for s in out if s["op"] not in ("status",)] == [{"op": "history", "act": "undo", "steps": 2}, {"op": "done", "outcome": "answered"}]
    assert (session.world.render(), list(session.history), session.asked, session.wanted) == before
    out, calls, _ = run(monkeypatch, {"director": [{"op": "say", "text": "Hm."}]}, text="undo the last two", session=session)
    assert calls and "history" not in ops(out), "a headset that does not know the statement is not sent it"


def test_a_character_and_a_story_are_not_the_ones_to_ask(monkeypatch):
    session = Session("s")
    run(monkeypatch, {"director": [{"op": "spawn", "id": "ann", "asset": "villager", "name": "Ann", "persona": "a smith"}]}, session=session)
    out, _, _ = run(monkeypatch, {"npc": [{"op": "speak", "id": "ann", "text": "Undo what?"}]}, text="undo that", session=session, talk_to="ann", history_kept="2,0")
    assert "history" not in ops(out) and "speak" in ops(out)
    out, _, _ = run(monkeypatch, {"event": [{"op": "narrate", "text": "It is done."}]}, text=None, session=session, event="undo that", history_kept="2,0")
    assert "history" not in ops(out)


def test_over_the_wire_it_needs_no_model(monkeypatch):
    monkeypatch.setattr(config, "OFFLINE", True)
    monkeypatch.setattr(config, "APP_TOKEN", "t")
    with TestClient(main.app) as client:
        headers = {"X-App-Token": "t", "X-Session-Id": "history", "X-Client-Capabilities": NEW, "X-History": "1,0"}
        lines = client.post("/v1/turn", json={"text": "undo that"}, headers=headers).text
    assert '{"op":"history","act":"undo"}' in lines and '"outcome":"answered"' in lines and "no AI model" not in lines
