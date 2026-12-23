"""What the server remembers once the headset has loaded a saved place."""

import json

import pytest
from fastapi.testclient import TestClient

from imagine import config, main, saves
from imagine.session import Session, SessionStore


def _restore(session, *statements):
    return saves.restore(session, "\n".join(json.dumps(s) for s in statements).encode())


def test_a_restored_session_remembers_joints():
    session = Session("s")
    _restore(session, {"op": "spawn", "id": "ball", "asset": "sphere"},
             {"op": "joint", "id": "r", "kind": "rope", "a": "ball", "to": [0, 5, 6]})
    assert "joint:r" in session.world.extras


def test_a_restored_session_forgets_what_was_said_about_the_place_left():
    session = Session("s")
    session.history.append(("add a dragon", "Here is your dragon."))
    _restore(session, {"op": "sky", "preset": "night"})
    assert not session.history


def test_what_happened_since_is_the_headsets_alone():
    session = Session("s")
    assert _restore(session, {"op": "sky", "preset": "night"}, {"op": "state", "k": "game"}) == 1


def test_a_thing_whose_name_is_not_text_is_left_out():
    """Every later `modify` looks through the names there are, and would have failed the turn on this one."""
    session = Session("s")
    assert _restore(session, {"op": "spawn", "id": 5, "asset": "crate"}, {"op": "spawn", "id": "ball", "asset": "sphere"}) == 1
    session.world.apply({"op": "modify", "id": "balls", "tint": "#FF0000"})
    assert set(session.world.things) == {"ball"}


def test_a_place_told_again_after_a_stop_goes_on_with_what_was_said():
    """The headset stopped a turn: some of what was sent never appeared, and all that was said before still holds."""
    before, bob = Session("a"), {"op": "spawn", "id": "bob", "asset": "knight", "name": "Bob"}
    for stmt in (bob, {**bob, "id": "ann", "name": "Ann"}):
        before.world.apply(stmt)
        before.spoken_with(stmt["id"]).append(("hello", "Hail."))
    before.history.append(("a village", "Here it is."))
    before.world.apply({"op": "spawn", "id": "ghost", "asset": "house"})      # sent, and never played
    after = Session("b")
    lines = "\n".join(json.dumps(s) for s in (bob, {**bob, "id": "ann", "name": "Zoe"})).encode()
    assert saves.restore(after, lines, None, before) == 2
    assert set(after.world.things) == {"bob", "ann"} and list(after.history) == [("a village", "Here it is.")]
    assert {who: list(talk) for who, talk in after.talk.items()} == {"bob": [("hello", "Hail.")]}, "and Zoe has not met them"
    after.history.append(("a well", "Done."))
    assert len(before.history) == 1, "the two are apart"


BOB = {"op": "spawn", "id": "bob", "asset": "knight", "name": "Bob"}
ANN = {**BOB, "id": "ann", "name": "Ann"}
CAT = {**BOB, "id": "cat", "name": "Cat"}
# Bob is as he was, another stands where Ann did, and Cat is gone
LATER = (BOB, {**ANN, "name": "Zoe"})


def lived_in():
    session = Session("a")
    for stmt in (BOB, ANN, CAT):
        session.world.apply(stmt)
        session.spoken_with(stmt["id"]).append(("hello", "Hail."))
    session.history.append(("a village", "Here it is."))
    return session


def remembered(session):
    return list(session.history), {who: list(talk) for who, talk in session.talk.items()}


@pytest.mark.parametrize("same", [True, False], ids=["into itself", "into another"])
def test_a_place_that_goes_on_keeps_what_was_said_once_however_often_it_is_told(same):
    session = lived_in()
    for _ in range(3):
        after = session if same else Session("b")
        lines = "\n".join(map(json.dumps, LATER)).encode()
        assert saves.restore(after, lines, None, session) == 2
        assert remembered(after) == ([("a village", "Here it is.")], {"bob": [("hello", "Hail.")]})
        session = after


def test_a_place_loaded_over_itself_with_no_word_of_going_on_starts_with_nothing_said():
    session = lived_in()
    _restore(session, *LATER)
    assert remembered(session) == ([], {})


def test_the_route_told_to_go_on_from_the_session_it_is_in_keeps_the_conversation(monkeypatch):
    monkeypatch.setattr(config, "APP_TOKEN", "")
    monkeypatch.setattr(main.state, "sessions", SessionStore())
    main.load_files()
    session = main.state.sessions.get("one")
    session.world.apply(BOB)
    session.spoken_with("bob").append(("hello", "Hail."))
    session.history.append(("a village", "Here it is."))
    reply = TestClient(main.app).post("/v1/session/restore", content=json.dumps(BOB),
                                      headers={"X-Session-Id": "one", "X-Continues-Session": "one"})
    assert reply.status_code == 204
    assert remembered(session) == ([("a village", "Here it is.")], {"bob": [("hello", "Hail.")]})
