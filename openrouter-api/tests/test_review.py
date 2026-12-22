"""Failing tests from the hostile review of PR #19: each comment says what is wrong."""

import json

from imagine import saves
from imagine.session import Session


def _restore(session, *statements):
    return saves.restore(session, "\n".join(json.dumps(s) for s in statements).encode())


# BUG: saves.KEPT has no "joint", so after a load the model does not know of any rope or hinge
# (and the router no longer picks the joints section for that world).
def test_a_restored_session_remembers_joints():
    session = Session("s")
    _restore(session, {"op": "spawn", "id": "ball", "asset": "sphere"},
             {"op": "joint", "id": "r", "kind": "rope", "a": "ball", "to": [0, 5, 6]})
    assert "joint:r" in session.world.extras


# BUG: restore() replaces the world and the talk but keeps session.history, so the next turn shows the
# model the exchanges about the place that was just left as what was last said about this one.
def test_a_restored_session_forgets_what_was_said_about_the_place_left():
    session = Session("s")
    session.history.append(("add a dragon", "Here is your dragon."))
    _restore(session, {"op": "sky", "preset": "night"})
    assert not session.history
