"""Unit tests for session-scoped Watch and Play-along permissions (#286)."""

from __future__ import annotations

import pathlib

from imagine import hosted, watch
from imagine.devices import Devices
from imagine.identity import own
from imagine.pairing import About
from imagine.room import Clock


class _Clock(Clock):
    def __init__(self) -> None:
        self._t = 1.0

    def now(self) -> float:
        return self._t

    def awake(self) -> float:
        return self._t


def test_defaults_to_host_only_and_independent_revocation():
    w = watch.Watch()
    assert w.state == {"watch": False, "help": False, "mischief": False, "rover": False, "version": 0, "g": 0}
    assert w.follow("a" * 16, 1, 1, True) is False

    # Cannot grant Help or Mischief while Watch is off.
    assert w.set("a" * 16, 1, 1, watch=False, help_=True, mischief=True) is False
    assert w.state["help"] is False and w.state["mischief"] is False

    # Enable Watch alone.
    assert w.set("a" * 16, 1, 1, watch=True) is True
    assert w.state == {"watch": True, "help": False, "mischief": False, "rover": False, "version": 1, "g": 1}

    # Enable Help & Mischief, then revoke only Help -> Watch stays on.
    assert w.set("a" * 16, 1, 1, watch=True, help_=True, mischief=True) is True
    assert w.state["version"] == 2
    assert w.set("a" * 16, 1, 1, watch=True, help_=False, mischief=True) is True
    assert w.state == {"watch": True, "help": False, "mischief": True, "rover": False, "version": 3, "g": 1}

    # One action returning to Host only clears all three and bumps version.
    assert w.set("a" * 16, 1, 1, watch=False, help_=True, mischief=True) is True
    assert w.state == {"watch": False, "help": False, "mischief": False, "rover": False, "version": 4, "g": 1}


def test_stale_grant_scope_expiry_replay_and_forbidden_categories():
    w = watch.Watch()
    trace = "a" * 16
    w.follow(trace, 1, 2, True)
    w.set(trace, 1, 2, watch=True, help_=True, mischief=False)
    v1 = w.state["version"]

    # Forbidden categories never pass.
    for bad in ("command", "turn", "save", "terminal", "mic", "headset"):
        ok, code = w.allows_action(category=bad, trace=trace, epoch=1, g=2, version=v1, event_id="e0", expires_ms=5000, now_ms=1000)
        assert not ok and code == "forbidden_category"

    # Mischief not granted.
    ok, code = w.allows_action(category="mischief", trace=trace, epoch=1, g=2, version=v1, event_id="e1", expires_ms=5000, now_ms=1000)
    assert not ok and code == "mischief_off"

    # Valid help passes queue check and execution check once, then rejects replay.
    assert w.allows_action(category="help", trace=trace, epoch=1, g=2, version=v1, event_id="e1", expires_ms=5000, now_ms=1000, consume=False) == (True, None)
    assert w.allows_action(category="help", trace=trace, epoch=1, g=2, version=v1, event_id="e1", expires_ms=5000, now_ms=1000, consume=True) == (True, None)
    assert w.allows_action(category="help", trace=trace, epoch=1, g=2, version=v1, event_id="e1", expires_ms=5000, now_ms=1000, consume=True) == (False, "replayed")

    # Revoke and re-enable -> old packet with v1 fails.
    w.set(trace, 1, 2, watch=False)
    w.set(trace, 1, 2, watch=True, help_=True)
    ok, code = w.allows_action(category="help", trace=trace, epoch=1, g=2, version=v1, event_id="e2", expires_ms=5000, now_ms=1000)
    assert not ok and code == "stale_grant"

    # Expired, wrong world generation, wrong trace, wrong epoch.
    v_now = w.state["version"]
    assert w.allows_action(category="help", trace=trace, epoch=1, g=2, version=v_now, event_id="e3", expires_ms=999, now_ms=1000) == (False, "expired")
    assert w.allows_action(category="help", trace=trace, epoch=1, g=9, version=v_now, event_id="e4", expires_ms=5000, now_ms=1000) == (False, "wrong_scope")
    assert w.allows_action(category="help", trace="b" * 16, epoch=1, g=2, version=v_now, event_id="e5", expires_ms=5000, now_ms=1000) == (False, "wrong_scope")
    assert w.allows_action(category="help", trace=trace, epoch=2, g=2, version=v_now, event_id="e6", expires_ms=5000, now_ms=1000) == (False, "wrong_scope")


def test_revoked_on_disconnect_world_change_and_new_seat():
    w = watch.Watch()
    trace = "a" * 16
    w.follow(trace, 1, 1, True)
    w.set(trace, 1, 1, watch=True, help_=True)
    assert w.follow(trace, 1, 2, True) is True  # world replacement
    assert w.state["watch"] is False and w.state["help"] is False

    w.set(trace, 1, 2, watch=True, mischief=True)
    assert w.follow(trace, 1, 2, False) is True  # disconnect / unseated
    assert w.state["watch"] is False and w.state["mischief"] is False

    w.follow(trace, 2, 2, True)
    w.set(trace, 2, 2, watch=True)
    assert w.follow("b" * 16, 1, 1, True) is True  # new seat/identity resets version to 0
    assert w.state == {"watch": False, "help": False, "mischief": False, "rover": False, "version": 0, "g": 1}


def test_hosting_only_allows_wearer_to_grant_and_never_desktop_control(tmp_path: pathlib.Path):
    clock = _Clock()
    ident = own(tmp_path)
    hosting = hosted.Hosting("s", "i", ident, Devices(tmp_path, ident.new), About("1.0", "c", 1, "Mac"), tmp_path, clock)
    room = hosting.room
    room.open()
    headset = hosted.End(None, ("127.0.0.1", 1), headset=True)  # type: ignore[arg-type]
    world = hosted.End(None, ("127.0.0.1", 2), headset=False)  # type: ignore[arg-type]
    hosting.world = world
    room.here = True
    room.admit(headset, "dev1")
    hosting.flush()

    assert hosting.watch.state["watch"] is False
    # Headset enables Watch.
    hosting._said_headset(headset, {"k": "watch", "e": room.e, "n": 1, "watch": True, "help": False, "mischief": False})
    assert hosting.watch.state["watch"] is True
    assert hosting.watch.state["version"] == 1

    # World replacement immediately revokes and notifies both peers.
    room.new_world(room.g + 1, "reset")
    hosting.flush()
    assert hosting.watch.state["watch"] is False
    assert hosting.watch.state["version"] == 2
    assert any('"k":"watch_state"' in m.text and '"watch":false' in m.text for m in headset.line.waiting)
    assert any('"k":"watch_state"' in m.text and '"watch":false' in m.text for m in world.line.waiting)

    # Desktop HTTP control surface must never expose a route to grant watch.
    from imagine import service
    routes = {r.path for r in service.control.routes}
    assert not any("watch" in path for path in routes)
