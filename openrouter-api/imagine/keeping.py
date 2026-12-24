"""
What becomes of a world on its way to the headset's disk, and of one that the wearer brings from there. docs/hosted-play.md, "Saves".

Only the headset can say that something is safe. Here is what it has said, what is under way, and whether anything has changed since. Like the
room and the wishes this listens to nothing and waits for nothing: whoever has the connections says what has come and calls `look` ten times a
second, and what is to be said goes into the room's `out`. All of it is in memory only, and gone when the wearer is.
"""

from __future__ import annotations

import secrets
from typing import NamedTuple

from .room import WORLD, Clock, Refused, Room
from .wire import DEEPEST_OF_WORLD, readable

CAPABILITY = "hosted-saves-v1"      # among the `caps` of a headset that can do its part
OPEN = 4                    # that the wearer asked for and that are not over
REMEMBERED = 64             # of one participant
TAKES = 10.0                # so long the world may take to put itself down
LOADS = 30.0                # or to become another
WRITES = 60.0               # and the headset to fetch and write it
THEIRS = ("no_space", "not_whole", "cannot_write", "old_world")      # why the headset has it not
CLOCKS = {"c", "elapsed", "down", "hour"}               # a `game` with nothing else is a clock that goes on

WORDS = {
    "no_space": "The headset is out of space, so this wasn't saved. Free some space there, then save again.", "not_whole": "The world didn't arrive whole on the headset, so this wasn't saved. Try again.",
    "cannot_write": "The headset couldn't write the save. What was saved before is still there.",
    "not_now": "That can't be saved just now.", "old_world": "Another world has taken the place of the one you wanted to save.", "full": "Other saves are still on their way. Try again in a moment.",
    "lacks": "Install the matching app and headset build.", "too_slow": "The save took too long. What was saved before is still there; try again.", "too_big": "This world is too big to be saved.",
    "broke": "Something went wrong on the Mac, so this wasn't saved. What was saved before is still there.", "cannot_load": "This world can't be opened on the Mac.",
    "reused": "Something went wrong between the headset and the Mac.", "unknown": "The Mac knows nothing of that save.",
    "wrong_catalog": "Install the matching app and headset build.", "world_not_ready": "The world on the Mac isn't ready yet.",
}


class Snapshot(NamedTuple):
    """A world as it was at one tick, as the Mac's app has put it down."""
    id: str
    g: int
    rev: int
    tick: int
    data: bytes
    sha256: str


class Newest(NamedTuple):
    """That is safe, and when the headset said so."""
    g: int
    rev: int
    at: float


class Save:
    """One state of the world on its way to the headset; or, `brought`, on its way from there."""

    def __init__(self, id: str, by: str, g: int):
        self.id, self.by, self.g = id, by, g        # by: "wearer", "world" or "end"
        self.rev, self.tick, self.sha256, self.begun = 0, 0, "", False
        self.snapshot: Snapshot | None = None       # when the world has put it down, until it is over
        self.brought: bytes | None = None
        self.request: str | None = None             # the wish that brought it
        self.epoch = 0                              # in which the headset was told of it
        self.waited = 0.0                           # for whoever has to do something about it now
        self.over, self.safe, self.code = False, False, None

    @property
    def what(self) -> tuple[int, int, str]:
        return self.g, self.rev, self.sha256


def changes(said: dict) -> bool:
    """Whether a commit changes what a save would hold."""
    return any(not isinstance(each, dict) or each.get("c") != "game" or not each.keys() <= CLOCKS for each in said.get("changes") or [])


def whole(data: bytes, catalog: str, language: int) -> str | None:
    """Why this is no world that can be loaded, as far as that can be told without knowing the language; or None. It may take a while: not for a loop that others wait for."""
    try:
        first, *lines = data.decode("utf-8").removesuffix("\n").split("\n")
        head = readable(first, DEEPEST_OF_WORLD)
        if head.get("op") != "snapshot" or head.get("v") != 1 or type(head.get("lines")) is not int or head["lines"] != len(lines):
            return "not_whole"
        if (head.get("catalog"), head.get("language")) != (catalog, language):
            return "wrong_catalog"
        if not all(isinstance(readable(line, DEEPEST_OF_WORLD).get("op"), str) for line in lines):
            return "not_whole"
    except ValueError:
        return "not_whole"
    return None


class Keeping:
    def __init__(self, room: Room, clock: Clock):
        self.room, self._clock = room, clock
        self.past: list[dict] = []              # for the trace
        self.can = self.world_can = False       # whether the headset can do its part, and the world
        self._looked = clock.now()
        room.last, room.parting = self._last, self._parting
        self._anew()

    def _anew(self) -> None:
        self.participant, self._trace = self.room.participant, self.room.trace
        self._all: dict[str, Save] = {}
        self.newest: Newest | None = None
        self.changed: int | None = None         # the last commit of this world that changed something. 0: it was different from the start
        self.code: str | None = None            # why the last save of this world came to nothing

    def _open(self) -> list[Save]:
        return [save for save in self._all.values() if not save.over]

    @property
    def unsaved(self) -> bool:
        """Something has changed since the newest that is safe, and it is theirs: of the workshop nothing is kept unless they ask."""
        return self.room.stands != "workshop" and self.changed is not None and (self.newest is None or self.newest.g != self.room.g or self.changed > self.newest.rev)

    # ---- time

    def look(self) -> None:
        """Whose saves these are, and what has become of them. Every other method begins with this."""
        self.room.look()
        now = self._clock.now()
        passed, self._looked = min(now - self._looked, 1.0), now        # who was late cannot say that nothing has come
        if self.room.participant != self.participant:
            self._anew()
        room = self.room
        for save in self._open():
            if save.snapshot is None:
                save.waited += passed
                if save.waited >= (TAKES if save.brought is None else LOADS):
                    self._over(save, "too_slow")
            elif room.conn is not None and save.epoch == room.e:
                save.waited += passed
                if save.waited >= WRITES:
                    self._over(save, "too_slow")
            elif room.conn is not None and room.state in ("active", "suspended", "ending"):
                self._tell(save)
        if room.state == "ending" and not self._waits():
            room.over()
            self._anew()

    # ---- saying

    def _to_world(self, said: dict) -> None:
        if self.room.here and self.world_can:
            self.room.out.append((WORLD, said))

    def _asks_the_world(self, save: Save) -> None:
        save.waited = 0.0
        if save.brought is None:
            self._to_world({"k": "save", "id": save.id, "g": save.g})
        else:
            self._to_world({"k": "load", "id": save.id, "bytes": len(save.brought), "sha256": save.sha256, "request": save.request})

    def _tell(self, save: Save) -> None:
        """The headset, that it is there to be fetched."""
        first, save.epoch, save.waited = not save.epoch, self.room.e, 0.0
        if first:
            self._mark(save, "begun")
        self.room.out.append((self.room.conn, {"k": "saving", "id": save.id, "g": save.g, "rev": save.rev, "tick": save.tick, "snapshot": save.snapshot.id, "begun": save.begun,
                                              "bytes": len(save.snapshot.data), "sha256": save.sha256}))

    def _said(self, code: str | None) -> dict:
        return {"code": code, "message": WORDS[code] if code else None, "g": self.newest.g if self.newest else None, "rev": self.newest.rev if self.newest else None}

    def _say(self, id: str, code: str | None) -> None:
        """How it is with this one, and what is safe. It belongs to this epoch, also if the seat is free by the time it goes: what is of another is dropped unread."""
        said = {"k": "safe", "e": self.room.e, "id": id, **self._said(code)}
        if self.room.conn is not None:
            self.room.out.append((self.room.conn, said))
        self._to_world(said)

    def _mark(self, save: Save, what: str, code: str | None = None) -> None:
        self.past.append({"trace": self._trace, "event": "saved", "epoch": self.room.epoch, "g": save.g, "rev": save.rev, "what": what, "code": code})

    def _over(self, save: Save, code: str | None) -> None:
        save.over, save.code, save.snapshot = True, code, None
        if save.brought is None:
            self._mark(save, "failed" if code else "durable", code)
            if code and save.g == self.room.g:
                self.code = code
        else:
            save.brought = b""          # that it was brought is still known
        self._say(save.id, code)

    def _new(self, save: Save) -> Save:
        for old in [each for each in self._all.values() if each.over][:max(0, len(self._all) + 1 - REMEMBERED)]:
            del self._all[old.id]
        self._all[save.id] = save
        return save

    # ---- what the headset says

    def save(self, id: str, g: int) -> None:
        """The wearer wants the world saved as it is; or asks once more, since nothing came of it that they know of."""
        self.look()
        save = self._all.get(id)
        if save is not None:
            if save.over:
                self._say(id, save.code)
            elif save.snapshot is not None:
                self._tell(save)
            return
        if not (self.can and self.world_can):
            code = "lacks"
        elif self.room.state != "active":
            code = "not_now"
        elif g != self.room.g:
            code = "old_world"
        else:
            code = "full" if len([each for each in self._open() if each.by == "wearer" and each.brought is None]) >= OPEN else None
        if code:
            self._say(id, code)
        else:
            self._asks_the_world(self._new(Save(id, "wearer", g)))

    def saved(self, id: str, g: int, rev: int, sha256: str, code: str | None) -> None:
        """It is on the headset's disk, or why it is not. Nothing else makes a world safe."""
        self.look()
        save = self._all.get(id)
        if save is None or save.brought is not None:
            self._say(id, "unknown")
        elif save.what != (g, rev, sha256):
            self._say(id, "reused")
        elif save.safe:
            self._say(id, None)
        elif code is not None:
            self._over(save, code if code in THEIRS else "cannot_write")
        else:
            save.safe = True
            if g == self.room.g and not save.begun and (self.newest is None or (g, rev) > self.newest[:2]):
                self.newest, self.code = Newest(g, rev, self._clock.now()), None
            self._over(save, None)

    def bring(self, id: str, data: bytes, sha256: str, request: str | None = None) -> dict:
        """A world that has come whole. How it is with it now, the first time and every other."""
        self.look()
        save = self._all.get(id)
        if save is None:
            if not self.room.here:
                raise Refused("world_not_ready")
            if not (self.can and self.world_can):
                raise Refused("lacks")
            if self.room.state not in ("connected", "active") or any(each.brought is not None for each in self._open()):
                raise Refused("not_now")
            save = self._new(Save(id, "wearer", self.room.g))
            save.brought, save.sha256, save.request = data, sha256, request
            self._asks_the_world(save)
        elif save.brought is None or save.sha256 != sha256:
            raise Refused("reused")
        return {"id": id, "over": save.over, **self._said(save.code)}

    # ---- what the world says

    def commit(self, said: dict) -> None:
        """It was taken."""
        if changes(said):
            self.changed = said["rev"]

    def put_down(self, id: str, e: int, g: int, rev: int, tick: int, begun: bool, snapshot: Snapshot | None) -> None:
        """The world as it was at one tick is there to be fetched: because it was asked for, or because the world has seen to that itself."""
        self.look()
        room, save = self.room, self._all.get(id)
        if save is None:
            code = "lacks" if not self.can else "not_now" if room.conn is None or room.state not in ("active", "suspended") or (e, g) != (room.e, room.g) or room.stands == "workshop" else \
                "full" if any(each.by == "world" for each in self._open()) else None
            if code:
                self._to_world({"k": "safe", "id": id, **self._said(code)})
                return
            save = self._new(Save(id, "world", g))
        elif save.over or save.snapshot is not None or save.brought is not None:
            return
        if snapshot is None or (g, rev, tick) != (snapshot.g, snapshot.rev, snapshot.tick) or g != save.g:
            self._over(save, "broke")
            return
        save.rev, save.tick, save.begun, save.snapshot, save.sha256 = rev, tick, begun, snapshot, snapshot.sha256

    def cannot(self, id: str, code: str) -> None:
        self.look()
        save = self._all.get(id)
        if save is not None and not save.over and save.snapshot is None:
            self._over(save, "cannot_load" if save.brought is not None else code if code == "too_big" else "broke")

    def new_world(self, why: str, id: str | None) -> None:
        """Another has taken the place of the one there was, maybe the one that was brought as `id`."""
        self.look()
        loaded = self._all.get(id) if why == "load" and id else None
        if loaded is not None and loaded.brought is None:
            loaded = None
        for save in self._open():
            if save.snapshot is None and save is not loaded:
                self._over(save, "old_world")
        self.changed, self.code = None, None
        if loaded is not None:                  # the headset has that one on its disk
            loaded.safe = True
            self.newest = Newest(self.room.g, 0, self._clock.now())
            self._over(loaded, None)
        elif why != "reset":
            self.changed = 0

    def here(self) -> None:
        """The world is here again, and may have missed something."""
        self.look()
        for save in self._open():
            if save.snapshot is None:
                self._asks_the_world(save)

    # ---- what can be fetched

    def fetch(self, snapshot: str) -> bytes | None:
        """By the headset, a snapshot that it was told of."""
        return next((save.snapshot.data for save in self._open() if save.snapshot is not None and save.snapshot.id == snapshot and save.epoch), None)

    def fetch_brought(self, id: str) -> bytes | None:
        """By the world."""
        save = self._all.get(id)
        return save.brought if save is not None and not save.over else None

    # ---- the end

    def _waits(self) -> bool:
        """Something is still to go over to the headset."""
        return self.room.conn is not None and any(save.snapshot is not None or save.brought is None and self.room.here for save in self._open())

    def _last(self) -> bool:
        """The room ends. What has changed is asked for one last time, unless it is on its way."""
        if self.participant != self.room.participant or not self.can:
            return False
        on_its_way = any(save.g == self.room.g and save.brought is None and (save.snapshot is None or not save.begun and save.rev >= (self.changed or 0)) for save in self._open())
        if self.unsaved and self.room.conn is not None and self.room.here and self.world_can and not on_its_way:
            self._asks_the_world(self._new(Save(secrets.token_hex(8), "end", self.room.g)))
        return self._waits()

    def _parting(self) -> dict:
        """What whoever leaves is told of it."""
        if self.participant != self.room.participant or not self.room.entered:
            return {}
        return {"safe": {"g": self.newest.g, "rev": self.newest.rev} if self.newest else None, "last": {"g": self.room.g, "rev": self.room.rev}, "unsaved": self.unsaved}

    # ---- for the Mac's screen

    def status(self) -> dict:
        room, newest = self.room, self.newest
        mine = [save for save in self._open() if save.brought is None and save.g == room.g]
        if room.participant is None or room.participant != self.participant:
            return {"state": "none", "g": None, "rev": None, "ago_ms": None, "code": None}
        if mine:
            state = "interrupted" if room.conn is None or any(save.epoch != room.e for save in mine if save.epoch) else "pending"
        else:
            state = "unsaved" if self.unsaved else "saved" if newest is not None and newest.g == room.g else "none"
        return {"state": state, "g": newest.g if newest else None, "rev": newest.rev if newest else None, "ago_ms": max(0, round((self._clock.now() - newest.at) * 1000)) if newest else None, "code": self.code}
