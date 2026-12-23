"""What the server remembers once the headset has loaded a saved place."""

import json

from imagine import saves
from imagine.session import Session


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
