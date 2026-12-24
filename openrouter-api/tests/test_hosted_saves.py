"""
Worlds between the Mac and the headset (#283 #284 #300): the cases of shared/hosted-saves.json, by the service's own state machine and by the
stand-ins for the two Unity sides.
"""

import hashlib
import json
from pathlib import Path

import pytest

from headset import Shelf
from hosting import Moved
from imagine import keeping
from imagine.keeping import Keeping, Snapshot
from imagine.room import WORLD, Refused, Room
from macworld import Keeps
from test_hosted_turns import like, names, plays

SHARED = Path(__file__).resolve().parents[2] / "shared"
SAID = json.loads((SHARED / "hosted-saves.json").read_text(encoding="utf-8"))
OF_THE_ROOM = ("room", "prepare", "resync", "world", "no")
WHAT = {"thing": [{"c": "set", "i": 1007}], "score": [{"c": "game", "elapsed": 3.5, "vars": {"score": 1}}], "clock": [{"c": "game", "elapsed": 3.5, "hour": 12.1}], "event": []}


def digest(data) -> str:
    return hashlib.sha256(str(data).encode()).hexdigest()


# ---------------------------------------------------------------------------- the service

class Played:
    """One case: a wearer, and what comes to the service."""

    def __init__(self, after="active", can=("headset", "world")):
        self.clock, self.can = Moved(), can
        self.room = Room(self.clock)
        self.keeping = Keeping(self.room, self.clock)
        self.begun, self.conn, self.beats, self.worn = self.clock.at, None, 0, True
        self.last = None                        # the id of the one that the service has asked for by itself
        self.room.world("w", 1, 40)
        self.keeping.world_can = "world" in can
        self.room.open()
        self.lets_in()
        if after == "active":
            self.back()
        self.said()

    def lets_in(self):
        self.conn, self.beats = object(), 0
        self.room.admit(self.conn, "A")
        self.keeping.can = "headset" in self.can
        self.heard()

    def said(self) -> tuple[list, list]:
        self.keeping.look()
        out, self.room.out = [(to, what) for to, what in self.room.out if what["k"] not in OF_THE_ROOM], []
        known = {each["id"] for to, each in out if to is WORLD and each["k"] == "save"} & {save.id for save in self.keeping._all.values() if save.by == "end"}
        self.last = next(iter(known), self.last)
        return [what for to, what in out if to is not WORLD], [what for to, what in out if to is WORLD]

    def heard(self):
        self.beats += 1
        self.room.beat(self.conn, self.beats, self.worn)
        self.room.pose(self.conn, True)

    def back(self):
        """All the way in."""
        if self.conn is None:
            before = self.room.participant
            self.lets_in()
            if self.room.participant != before:         # the Mac's app has emptied its world of who was here
                self.room.new_world(self.room.g + 1, "reset")
                self.keeping.new_world("reset", None)
        self.worn = True
        self.heard()
        self.room.enter(self.conn, 0, 0, {})
        self.room.ready(self.room.g, self.room.rev, 1)
        self.room.applied(self.conn, self.room.g, self.room.rev)
        assert self.room.state == "active"

    def until(self, at):
        for tenth in range(round((self.clock.at - self.begun) * 10) + 1, round(at * 10) + 1):
            self.clock.at, self.clock.up = self.begun + tenth / 10, self.clock.up + 0.1
            if tenth % 10 == 0 and self.conn is not None:
                self.heard()
            self.keeping.look()

    def id(self, step):
        return self.last if step["id"] == "*" else step["id"] * 16

    def do(self, step) -> dict:
        what, room, it = step.get("do"), self.room, self.keeping
        g, rev = step.get("g", room.g), step.get("rev")
        if what == "save":
            it.save(self.id(step), g)
        elif what == "saved":
            it.saved(self.id(step), g, rev, digest(step.get("sha256", (g, rev))), step.get("code"))
        elif what == "bring":
            data = step["content"].encode()
            return {"answer": it.bring(self.id(step), data, digest(step["content"]), step["request"] * 16 if "request" in step else None)}
        elif what == "commit":
            assert room.take(room.g, rev - 1, rev, rev) is None
            it.commit({"rev": rev, "changes": WHAT[step["what"]]})
        elif what == "saving":
            first = {"g": g, "rev": rev, "tick": rev, **step.get("first", {})}
            it.put_down(self.id(step), room.e, g, rev, rev, step.get("begun", False), Snapshot("5" * 16, first["g"], first["rev"], first["tick"], str((g, rev)).encode(), digest((g, rev))))
        elif what == "cannot":
            it.cannot(self.id(step), step["code"])
        elif what == "world":
            assert room.new_world(room.g + 1, step["why"])
            it.new_world(step["why"], self.id(step) if "id" in step else None)
        elif what == "world_lost":
            room.world_lost()
        elif what in ("world_back", "another_world"):
            room.world("w" if what == "world_back" else "x", room.g, room.rev)
            it.here()
        elif what == "lost":
            room.lost(self.conn)
            self.conn = None
        elif what == "off":
            self.worn = False
            self.heard()
        elif what == "back":
            self.back()
        elif what == "leaves":
            room.leave(self.conn)
        elif what in ("again", "other"):
            room.admit(object(), "A" if what == "again" else "B")
        elif what in ("end", "close", "stopping", "forget"):
            {"end": lambda: room.end("ended"), "close": room.close, "stopping": lambda: room.close("stopping"), "forget": lambda: room.end("forgotten")}[what]()
        else:
            assert what is None, what
        return {}

    def step(self, step):
        if step.get("do") == "sleep":
            self.clock.by(step["at"] - (self.clock.at - self.begun), asleep=True)
            self.clock.at = self.begun + step["at"]
            self.keeping.look()
            self.heard()                        # what lay there unread
        else:
            self.until(step["at"])
        try:
            found = self.do(step) if step.get("do") != "sleep" else {}
        except Refused as exc:
            found = {"refused": exc.code}
        (to_h, to_w), want = self.said(), dict(step.get("want", {}))
        if self.room.device is None:
            self.conn = None
        assert found.get("refused") == want.pop("refused", None), found
        for key, got in (("to_h", to_h), ("to_w", to_w)):
            if key in want:
                like([{**each, **({"id": self.last if each["id"] == "*" else each["id"] * 16} if "id" in each else {}), **({"request": each["request"] * 16} if "request" in each else {})} for each in want.pop(key)], got, key)
        for each in to_h:
            if each["k"] == "saving":
                assert (each["bytes"], each["sha256"]) == (len(str((each["g"], each["rev"]))), digest((each["g"], each["rev"]))) and self.keeping.fetch(each["snapshot"]) is not None
            if each.get("code") and each["k"] == "safe":
                assert each["message"] == keeping.WORDS[each["code"]]
        if "answer" in want:
            answer = want.pop("answer")
            assert found["answer"].items() >= ({**answer, "id": answer["id"] * 16} if "id" in answer else answer).items(), found
        if "safe" in want:
            newest, safe = self.keeping.newest, want.pop("safe")
            assert (list(newest[:2]) if newest else None) == safe, "safe"
        if "mac" in want:
            mac = self.keeping.status()
            assert mac.items() >= want.pop("mac").items(), mac
        if "room" in want:
            assert self.room.state == want.pop("room")
        assert not want, want


@pytest.mark.parametrize("case", **names(SAID["service"]))
def test_what_becomes_of_a_save(case):
    played = Played(case.get("after", "active"), case.get("can", ("headset", "world")))
    plays(case["steps"], played.step)


# ---------------------------------------------------------------------------- the headset, and the world

@pytest.mark.parametrize("case", **names(SAID["headset"]["cases"]))
def test_what_a_headset_does_with_its_saves(case):
    it = Shelf(case["has"], g=case.get("world", 1))

    def step(each):
        nonlocal it
        what = next(name for name in ("saves", "saving", "safe", "fetched", "room", "lost", "world", "stranger", "restarted", "alone", "brings", "answer") if name in each)
        if what == "saves":
            it.saves(each["saves"], each["id"], each.get("over", False))
        elif what in ("saving", "safe", "room", "world"):
            getattr(it, what)(each[what])
        elif what == "fetched":
            it.fetched(each["id"], each["fetched"] == "whole", each.get("disk"))
        elif what == "lost":
            it.lost()
        elif what == "stranger":
            it.stranger("q")
        elif what == "restarted":
            it = Shelf(it.files, it.point, it.participant, it.g)
        elif what == "alone":
            it.files[each["alone"]] = each["sha256"]
        elif what == "brings":
            it.brings(each["brings"], each["id"])
        else:
            it.answered(each["id"], **(each["answer"] or {}))
        did, shown, it.does, it.shows = it.does, it.shows, [], []
        if "does" in each:
            assert len(did) == len(each["does"]) and all(got.items() >= want.items() for want, got in zip(each["does"], did)), did
        assert shown == each.get("shows", shown), shown
        assert it.files == each.get("files", it.files), it.files
        if "point" in each:
            assert ({key: it.point[key] for key in ("file", "g", "rev")} if it.point else None) == each["point"], it.point
    plays(case["steps"], step)


@pytest.mark.parametrize("case", **names(SAID["world"]["cases"]))
def test_when_the_world_is_put_down(case):
    it, tenth = Keeps(), 0

    def step(each):
        nonlocal tenth
        while tenth < round(each["at"] * 10):
            tenth += 1
            it.look(tenth / 10)
        now, code = each["at"], each.get("code")
        if "changes" in each:
            it.changes()
        for name in ("wish", "half", "goes"):
            if name in each:
                setattr(it, name, each[name])
        if "lands" in each:
            it.lands(now)
        if "save" in each:
            it.save(each["save"], now)
        if "safe" in each:
            it.safe(it._own if each["safe"] == "*" else each["safe"], code, now)
        if "load" in each:
            it.load(each["load"], each["is"] == "good")
        if "participant" in each:
            it.seat(each["participant"])
        did, it.does = [{**one, "saving": "*"} if str(one.get("saving")).startswith("own") else one for one in it.does], []
        if "does" in each:
            assert len(did) == len(each["does"]) and all(got.items() >= want.items() for want, got in zip(each["does"], did)), did
        assert it.stands == each.get("stands", it.stands)
    plays(case["steps"], step)
