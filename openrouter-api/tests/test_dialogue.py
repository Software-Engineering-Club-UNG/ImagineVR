"""What was said with a character is theirs: it stays while they do, and whoever has their id next has not heard it."""

import pytest
from test_fanout import run

from imagine.session import Session

JOHN = {"op": "spawn", "id": "guide", "asset": "pirate", "name": "John", "persona": "An old sailor. Kind."}
JENNY = {"op": "spawn", "id": "guide", "asset": "robot", "name": "Jenny", "persona": "A museum robot. Brisk."}
SECRET = "the treasure is under the red rock"


def tell(monkeypatch, session, *lines):
    run(monkeypatch, {"director": [*lines, {"op": "say", "text": "Done."}]}, session=session, text="go on")


def ask(monkeypatch, session, answer="Aye.", *more, text="what do you know?"):
    """Speaks to the guide, and gives back the prompt they were asked with."""
    _, calls, _ = run(monkeypatch, {"npc": [{"op": "say", "text": answer}, *more]}, session=session, text=text, talk_to="guide")
    assert [c["who"] for c in calls] == ["npc"]
    return calls[0]["content"]


@pytest.fixture
def session(monkeypatch):
    """A world whose guide has let the secret out."""
    session = Session("t")
    tell(monkeypatch, session, JOHN, {"op": "spawn", "id": "rock", "asset": "rock", "at": [3, 0, 3]})
    ask(monkeypatch, session, f"Listen: {SECRET}.")
    assert SECRET in ask(monkeypatch, session), "he remembers it himself"
    return session


@pytest.mark.parametrize("between", [
    [{"op": "clear", "everything": True}],
    [{"op": "clear"}],
    [{"op": "clear", "keep": ["sky", "terrain"]}],
    [{"op": "remove", "id": "guide"}],
    [],
], ids=["a full clear", "a clear", "a clear that keeps the ground", "removed", "replaced"])
def test_someone_new_with_the_id_has_not_heard_it(monkeypatch, session, between):
    tell(monkeypatch, session, *between, JENNY)
    asked = ask(monkeypatch, session, "Welcome.")
    assert "Jenny" in asked and SECRET not in asked
    assert "you: Welcome." in ask(monkeypatch, session), "and remembers what she is told"


@pytest.mark.parametrize("gone", [{"op": "clear", "everything": True}, {"op": "clear"}, {"op": "remove", "id": "guide"}], ids=["full clear", "clear", "remove"])
def test_leaving_ends_it_even_for_the_same_character(monkeypatch, session, gone):
    tell(monkeypatch, session, gone)
    assert not session.talk
    tell(monkeypatch, session, JOHN)
    assert SECRET not in ask(monkeypatch, session)


@pytest.mark.parametrize("change", [
    {"op": "modify", "id": "guide", "tint": "#FF0000"},
    {"op": "modify", "id": "guide", "scale": 2, "label": "The guide"},
    {"op": "modify", "id": "pirate", "tint": "#FF0000"},
    {"op": "remove", "id": "rock"},
    {**JOHN, "at": [2, 0, 6], "tint": "#FF0000"},
], ids=["tint", "size and label", "tint by asset", "something else removed", "moved by a spawn"])
def test_he_is_still_himself_after_an_ordinary_change(monkeypatch, session, change):
    tell(monkeypatch, session, change)
    assert SECRET in ask(monkeypatch, session)


def test_one_who_leaves_as_they_speak_leaves_nothing_behind(monkeypatch):
    session = Session("t")
    tell(monkeypatch, session, JOHN)
    ask(monkeypatch, session, f"Listen: {SECRET}. Farewell.", {"op": "remove", "id": "guide"})
    assert "guide" not in session.world.things, "a character may walk off"
    tell(monkeypatch, session, JENNY)
    assert SECRET not in ask(monkeypatch, session)


def test_others_keep_their_own(monkeypatch, session):
    tell(monkeypatch, session, {**JENNY, "id": "clerk"}, {"op": "remove", "id": "clerk"}, {**JENNY, "id": "clerk"})
    assert SECRET in ask(monkeypatch, session)


def test_a_reset_forgets_everyone(session):
    session.reset()
    assert not session.talk and not session.world.things
