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
