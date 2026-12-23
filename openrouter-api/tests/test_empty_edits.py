"""An edit that comes to nothing is not sent: the headset would let go of the undo it has for it."""

import pytest

from imagine.session import Session

from test_fanout import run

BARN = {"op": "spawn", "id": "barn", "asset": "barn", "at": [0, 0, 9]}
SAY = {"op": "say", "text": "There, all red now."}


def edited(monkeypatch, *lines, capabilities=None):
    session = Session("s")
    session.world.apply(BARN)
    how = {} if capabilities is None else {"capabilities": capabilities}
    out, _, _ = run(monkeypatch, {"director": [*lines, SAY]}, text="paint the barn", session=session, **how)
    return out, session


@pytest.mark.parametrize("capabilities", [None, ""])
@pytest.mark.parametrize("edit", [{"tint": "reddish-ish", "t": 2}, {"at": [3, 0, 3]}, {"t": 1}, {}, {"scale": "bigger", "wobble": 4}])
def test_an_edit_of_nothing_is_a_note_and_no_change(monkeypatch, edit, capabilities):
    out, session = edited(monkeypatch, {"op": "modify", "id": "barn", **edit}, capabilities=capabilities)
    assert [s["op"] for s in out if s["op"] not in ("status", "think")] == ["note", "done"]
    assert any(s["op"] == "note" and "barn" in s["text"] for s in out) and out[-1]["outcome"] == "answered"
    assert session.world.things["barn"] == {k: v for k, v in session.world.things["barn"].items() if k not in ("tint", "scale")}


def test_what_can_be_done_of_an_edit_is_done_once(monkeypatch):
    out, session = edited(monkeypatch, {"op": "modify", "id": "barn", "tint": "#FF0000", "wobble": 4, "t": 1})
    assert [s for s in out if s["op"] == "modify"] == [{"op": "modify", "id": "barn", "tint": "#FF0000", "t": 1}]
    assert session.world.things["barn"]["tint"] == "#FF0000" and out[-1]["outcome"] == "world_changed"
    assert SAY["text"] in [s.get("text") for s in out] and not any(s["op"] == "note" for s in out)


def test_the_rest_of_the_turn_goes_on(monkeypatch):
    out, _ = edited(monkeypatch, {"op": "modify", "id": "barn", "at": [1, 0, 1]}, {"op": "spawn", "id": "cow", "asset": "cow", "at": [2, 0, 5]})
    assert [s["op"] for s in out if s["op"] in ("note", "spawn", "say")] == ["note", "spawn", "say"] and out[-1]["outcome"] == "world_changed"
