"""Statements that cannot be played yet, in the order they were written.

A thing whose asset nobody has waits for somebody to make it. What was written about that thing waits
behind it (painted before it exists, it would appear unpainted), and so does what is said once
everything is there. All else streams past.

Something can be overtaken while it waits: cleared, removed or spawned again under the same name. It
must not turn up afterwards, so it leaves the queue then.
"""

from __future__ import annotations

import re
from typing import Callable, NamedTuple

from .fix import name_of

PLACES = frozenset(("spawn", "scatter", "give", "ride"))      # what needs an asset to exist
# what can be about a thing that is not there yet; any other statement stands by itself
_ABOUT = frozenset(("modify", "when", "stage", "joint", "zone", "fx", "speak", "arrange"))
_TIED = frozenset(("joint", "zone", "fx"))                    # and goes when that thing goes
# the fields that name a thing, in any spelling the checker reads, and the ones that may hold an expression
_NAMES = frozenset("id ids who npc target on attach a b thing from to at with zone in asset rule group".split())
_SUMS = frozenset("test when expr if to by value".split())
_WORD = re.compile(r"[a-z_][a-z0-9_]*")


def spoken_of(raw: dict) -> set[str]:
    """Every name a statement might be using, as it was written: too many costs a wait, too few would lose an order."""
    found: set[str] = set()
    left = [("", raw)]
    while left:
        key, value = left.pop()
        if isinstance(value, dict):
            left += [(str(k).strip().lower(), v) for k, v in value.items()]
        elif isinstance(value, (list, tuple)):
            left += [(key, v) for v in value]
        elif isinstance(value, str):
            if key in _NAMES:
                found.add(name_of(value))
            if key in _SUMS:
                found.update(_WORD.findall(value.lower()))
    return found - {""}


def _related(a: str, b: str) -> bool:
    """One of them, or a group and one of its members, as the headset reads names: `pins` and `pins_1`."""
    return a == b or a.startswith(b + "_") or b.startswith(a + "_")


class Entry(NamedTuple):
    source: tuple
    raw: dict
    op: str
    asset: str              # what has to be made first, or "" when it only waits for what is before it
    id: str                 # what it is, or what it changes
    speaks: frozenset       # every name in it


class Waiting:
    def __init__(self, lead: tuple):
        self.lead = lead            # the call whose world the others were shown: what waits of its things, they may speak of
        self.entries: list[Entry] = []

    def add(self, source: tuple, op: str, raw: dict, asset: str = "") -> None:
        self.entries.append(Entry(source, raw, op, asset, self._id(op, raw), frozenset(spoken_of(raw))))

    @staticmethod
    def _id(op: str, raw: dict) -> str:
        return "ride" if op == "ride" else name_of(raw.get("id") or (raw.get("asset") if op == "give" else ""))

    def needs(self) -> list[str]:
        """The assets that have to be made, in the order they were asked for."""
        return list(dict.fromkeys(e.asset for e in self.entries if e.asset))

    def ids(self) -> set[str]:
        return {e.id for e in self.entries if e.id}

    def holds(self, source: tuple, op: str, raw: dict) -> bool:
        """Whether this statement has to wait behind one that is waiting."""
        return bool(self.entries) and self._behind(Entry(source, raw, op, "", "", frozenset(spoken_of(raw))), self.entries)

    def _behind(self, entry: Entry, others: list[Entry]) -> bool:
        if entry.op == "say":
            return bool(others)      # it talks about things that are not there yet
        # (of a spawn only what it is to stand on: its own name is nobody else's)
        names = {name_of(entry.raw.get("on"))} - {""} if entry.op == "spawn" else entry.speaks if entry.op in _ABOUT else ()
        return any(other.source in (entry.source, self.lead) and _related(name, had)
                   for other in others for had in (other.id, other.asset) if had for name in names)

    def ready(self, knows: Callable[[str], bool]) -> list[Entry]:
        """Takes out what no longer has anything to wait for."""
        still: list[Entry] = []
        out: list[Entry] = []
        for entry in self.entries:
            stuck = entry.asset and not knows(entry.asset) or self._behind(entry, still)
            (still if stuck else out).append(entry)
        self.entries = still
        return out

    def rest(self) -> list[Entry]:
        """Takes out everything: nobody is going to make what is missing."""
        out, self.entries = self.entries, []
        return out

    # ---- overtaken

    def overtaken(self, source: tuple, op: str, raw: dict, structure: dict | None) -> None:
        """A statement is being played (or has begun to wait) that leaves some of what waits with nothing to be. `structure`: the interior that stood."""
        name = self._id(op, raw)
        if op in PLACES and name:
            # the same thing written again: the last of them is the one meant, and what changed the first is not about it
            self._drop(lambda e: e.source == source and e.id == name and (e.op in PLACES or e.op == "modify"))
        elif op == "remove":
            self._drop(lambda e: e.id == name or e.op in _TIED and name in e.speaks)
        if structure and (op == "structure" or op == "remove" and name == structure["id"]):
            self._drop(lambda e: bool(e.raw.get("room")))

    def cleared(self, everything: bool) -> None:
        """What is in their hands outlasts an ordinary `clear`, and what is to be said outlasts any."""
        held = {e.id for e in self.entries if e.op == "give"} if not everything else set()
        self._drop(lambda e: e.op != "say" and not (e.id in held and e.op in ("give", "modify")))

    def _drop(self, gone: Callable[[Entry], bool]) -> None:
        self.entries = [e for e in self.entries if not gone(e)]
