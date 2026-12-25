"""
Playing along from the Mac (#288): docs/hosted-play.md, "Play along". What is on show, and how long ago the last one began.

The Mac's world says where a thing goes; here is the leave for it, the wait and the count, and no more. Nothing of it is kept: not in a
save, not in a commit, not for later.
"""

from __future__ import annotations

import math
from typing import NamedTuple

from .watch import Watch

KINDS = {"fireflies": "help", "ducks": "mischief", "hat": "mischief"}       # and the leave that each needs
POINTS = {"fireflies": (1, 16), "ducks": (2, 2)}                            # how many places say where it goes; a hat says on what
MOST_MS, AT_ONCE = 15_000, 2
BETWEEN = 5.0               # seconds from the start of one to the start of the next
FAR = 10_000.0
ITS_OWN = ("gone", "held", "blocked")       # why the Mac's world may end one itself


class Effect(NamedTuple):
    kind: str
    g: int
    until: float


def _whole(value, least: int = 0, most: int = 2 ** 32 - 1) -> bool:
    return type(value) is int and least <= value <= most


def _place(value) -> bool:
    return isinstance(value, list) and len(value) == 3 and all(type(each) in (int, float) and math.isfinite(each) and abs(each) <= FAR for each in value)


def what_of(said: dict) -> dict | None:
    """The kind, where it goes, its seed and its length, as both ends are told them; or None, if that is not to be had from it."""
    kind, seed, ms = said.get("kind"), said.get("seed"), said.get("ms")
    if not isinstance(kind, str) or kind not in KINDS or not _whole(seed) or type(ms) is not int or ms < 1:
        return None
    if kind == "hat":
        where = {"i": said.get("i")} if _whole(said.get("i"), 1) else None
    else:
        least, most = POINTS[kind]
        points = said.get("points")
        where = {"points": points} if isinstance(points, list) and least <= len(points) <= most and all(map(_place, points)) else None
    return None if where is None else {"kind": kind, **where, "seed": seed, "ms": min(ms, MOST_MS)}


class Effects:
    def __init__(self, watch: Watch):
        self._watch = watch
        self.on: dict[str, Effect] = {}
        self._began = -BETWEEN

    def ask(self, id: str, said: dict, *, trace: str | None, g: int, playing: bool, now: float) -> dict:
        """What is to be said of it: `effect`, to both ends, or `effect_no`, to the Mac."""
        no = {"k": "effect_no", "id": id}
        if not playing:
            return {**no, "code": "not_playing"}
        what = what_of(said)
        kind = said.get("kind")
        leave = dict(category=KINDS.get(kind, "help") if isinstance(kind, str) else "help", trace=trace, epoch=said.get("e"), g=said.get("g"), version=said.get("v"),
                     event_id=id, expires_ms=None, now_ms=0.0)
        allowed, code = self._watch.allows_action(**leave)
        if not allowed:
            return {**no, "code": code}
        if what is None:
            return {**no, "code": "bad_effect"}
        if now - self._began < BETWEEN:
            return {**no, "code": "cooldown", "wait_ms": math.ceil(round((BETWEEN - (now - self._began)) * 1000, 3))}
        if len(self.on) >= AT_ONCE:
            return {**no, "code": "too_many"}
        self._watch.allows_action(**leave, consume=True)
        self._began = now
        self.on[id] = Effect(what["kind"], g, now + what["ms"] / 1000)
        return {"k": "effect", "id": id, "g": g, **what, "start": round(now * 1000)}

    def look(self, *, g: int, playing: bool, now: float) -> list[dict]:
        """Those that are over since the last look, each with why."""
        leave, over = self._watch.state, []
        for id, effect in list(self.on.items()):
            why = ("new_world" if effect.g != g else "not_playing" if not playing else "revoked" if not leave[KINDS[effect.kind]]
                   else "expired" if now >= effect.until - 1e-6 else None)
            if why:
                over.append(self._ends(id, why))
        return over

    def dismiss(self) -> list[dict]:
        return [self._ends(id, "dismissed") for id in list(self.on)]

    def end(self, id: str, why: str) -> list[dict]:
        """The Mac's world ends one of them."""
        return [self._ends(id, why if why in ITS_OWN else "gone")] if id in self.on else []

    def _ends(self, id: str, why: str) -> dict:
        del self.on[id]
        return {"k": "effect_over", "id": id, "why": why}
