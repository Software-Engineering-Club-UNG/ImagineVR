"""
The toy car that a friend drives from the Mac (#289): docs/hosted-play.md, "The rover". Whether there may be one, and that there is one at a time.

Where it stands and how it moves is the Mac's world's to know, and goes to the headset with all else that moves. Nothing of it is kept.
"""

from __future__ import annotations

from typing import NamedTuple

from .effects import _place, _whole
from .watch import Watch

ITS_OWN = ("called_back", "gone")       # why the Mac's world may end it itself


class Out(NamedTuple):
    id: str
    g: int


class Rover:
    def __init__(self, watch: Watch):
        self._watch = watch
        self.on: Out | None = None

    def ask(self, id: str, said: dict, *, trace: str | None, g: int, playing: bool) -> dict:
        """What is to be said of it: `rover`, to both ends, or `rover_no`, to the Mac."""
        no = {"k": "rover_no", "id": id}
        if not playing:
            return {**no, "code": "not_playing"}
        leave = dict(category="rover", trace=trace, epoch=said.get("e"), g=said.get("g"), version=said.get("v"), event_id=id, expires_ms=None, now_ms=0.0)
        allowed, code = self._watch.allows_action(**leave)
        if not allowed:
            return {**no, "code": code}
        at, yaw, seed = said.get("at"), said.get("yaw"), said.get("seed")
        if not _place(at) or type(yaw) not in (int, float) or not -360 <= yaw <= 360 or not _whole(seed):
            return {**no, "code": "bad_rover"}
        if self.on is not None:
            return {**no, "code": "too_many"}
        self._watch.allows_action(**leave, consume=True)
        self.on = Out(id, g)
        return {"k": "rover", "id": id, "g": g, "at": at, "yaw": yaw, "seed": seed}

    def look(self, *, g: int, playing: bool) -> list[dict]:
        """That it is over, if it is since the last look."""
        if self.on is None:
            return []
        why = "new_world" if self.on.g != g else "not_playing" if not playing else "revoked" if not self._watch.state["rover"] else None
        return self._ends(why) if why else []

    def end(self, id: str, why: str) -> list[dict]:
        """The Mac's world ends it."""
        return self._ends(why if why in ITS_OWN else "gone") if self.on is not None and self.on.id == id else []

    def _ends(self, why: str) -> list[dict]:
        id, self.on = self.on.id, None
        return [{"k": "rover_over", "id": id, "why": why}]
