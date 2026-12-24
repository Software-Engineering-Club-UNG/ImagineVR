"""The room that the Mac keeps for one headset, on a clock that the test moves (#274). The cases are in shared/hosted-room.json, for Unity as well."""

import json
import time
from pathlib import Path

import pytest

from hosting import Moved
from imagine import room
from macworld import Lease
from imagine.room import WORLD, Refused, Room

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-room.json").read_text(encoding="utf-8"))
NONE = {"l": None, "r": None}


class Played:
    """One case: what comes is given to the room, and what it says is kept until the next step."""

    def __init__(self):
        self.clock = Moved()
        self.room = Room(self.clock)
        self.lines: dict[str, list] = {}        # device -> its connections, the last one last
        self.wearing: dict[str, int] = {}       # device -> the n of its last beat, while it is worn
        self.seat, self.passes = None, {""}
        self.begun = self.clock.at

    def line(self, by, old=False):
        return self.lines.get(by, [None])[-2 if old else -1]

    def until(self, at):
        """The service looks ten times a second, and whoever wears a headset is heard every second."""
        for tenth in range(round((self.clock.at - self.begun) * 10) + 1, round(at * 10) + 1):
            self.clock.at, self.clock.up = self.begun + tenth / 10, self.clock.up + 0.1
            if tenth % 10 == 0:
                self.heard()
            self.room.look()

    def heard(self):
        for by in self.wearing:
            self.wearing[by] += 1
            self.room.beat(self.line(by), self.wearing[by], True)
            self.room.pose(self.line(by), True)

    def do(self, step):
        it, what, by = self.room, step.get("do"), step.get("by", "A")
        line = self.line(by, step.get("old", False))
        if what in ("sleep", "busy"):
            self.clock.by(step["at"] - (self.clock.at - self.begun), asleep=what == "sleep")
            self.clock.at = self.begun + step["at"]
            it.look()
        elif what in ("open", "close", "show", "hide", "world_lost"):
            getattr(it, what)()
        elif what == "end":
            it.end("ended")
        elif what == "world":
            return {"has": list(it.world(step["authority"], step["g"], step["rev"]))}
        elif what == "admit":
            line = object()
            it.admit(line, by)
            assert it.passes not in self.passes and len(it.passes) == 43
            self.passes.add(it.passes)
            self.lines.setdefault(by, []).append(line)
            self.wearing.pop(by, None)
        elif what == "wears":
            if step["on"]:
                self.wearing[by] = 1000 + round(step["at"] * 10)
                self.heard()
            else:
                self.wearing.pop(by, None)
        elif what == "beat":
            return {"ignored": not it.beat(line, 100_000 + step["n"], step["ready"])}
        elif what == "pose":
            it.pose(line, step["tracked"])
        elif what == "enter":
            it.enter(line, step["g"], step["rev"], step.get("holding", NONE))
        elif what == "ready":
            return {"ignored": it.ready(step["g"], step["rev"], step["tick"]) is None}
        elif what == "applied":
            it.applied(line, step["g"], step["rev"])
        elif what in ("leave", "lost"):
            getattr(it, what)(line)
        elif what == "commit":
            return {"no": it.take(step["g"], step["prev"], step["rev"], step["tick"])}
        elif what == "new_world":
            it.new_world(step["g"], step["for"])
        else:
            assert what is None, what
        return {}

    def step(self, step):
        if step.get("do") not in ("sleep", "busy"):
            self.until(step["at"])
        try:
            found = self.do(step)
        except Refused as exc:
            found = {"refused": exc.code}
        want, it = dict(step.get("want", {})), self.room
        said, it.out = it.out, []
        for key, mine in (("to_w", lambda to: to is WORLD), ("to_h", lambda to: to is not WORLD)):
            if key in want:
                self.like(want.pop(key), [what for to, what in said if mine(to)], key)
        if "seat" in want:
            assert (it.participant == self.seat[0] and it.trace == self.seat[1] if want.pop("seat") == "same" else it.participant and it.trace and (it.participant, it.trace) != self.seat)
            self.seat = (it.participant, it.trace)
        if "lease" in want:
            given = it.lease(7, 123)
            assert (given is not None) == want.pop("lease")
            assert given is None or given == {"k": "lease", "e": it.epoch, "n": 7, "t": 123, "at": round(self.clock.at * 1000), "for_ms": 1000, "g": it.g, "rev": it.rev}
        if "refused" not in want:
            assert "refused" not in found
        for key, value in want.items():
            got = found[key] if key in found else it.left_ms() if key == "left_ms" else getattr(it, key)
            assert got == value, key

    def like(self, want, got, which):
        assert [each["k"] for each in got] == [each["k"] for each in want], (which, got)
        for one, other in zip(want, got):
            for key, value in one.items():
                if key == "pass":
                    assert other["pass"] == self.room.passes not in self.passes
                    self.passes.add(other["pass"])
                else:
                    assert other[key] == value, (which, key, other)


@pytest.mark.parametrize("case", SAID["cases"], ids=lambda case: case["why"][:60])
def test_what_becomes_of_a_room(case):
    played = Played()
    for step in SAID["starts"][case["after"]] + case["steps"]:
        try:
            played.step(step)
        except AssertionError as exc:
            raise AssertionError(f"at {step['at']}: {step}\n{exc}") from exc


@pytest.mark.parametrize("case", SAID["leases"], ids=lambda case: case["why"][:60])
def test_when_the_world_may_step(case):
    """The world's side, played by the stand-in for it: so the cases are right before Unity has them."""
    happens = [(each["sent"], 0, lambda each=each: lease.renew(each["n"], each["sent"])) for each in case["renewals"]]
    happens += [(each["came"], 1, lambda each=each: lease.came({"n": each["n"], "for_ms": each["for_ms"]})) for each in case["renewals"]]
    happens += [(at, 2, lambda: lease.over()) for at in case.get("stands", [])] + [(each["at"], 2, lambda: lease.over()) for each in case.get("slept", [])]
    for at, may in [(at, True) for at in case["may"]] + [(at, False) for at in case["may_not"]]:
        lease = Lease()
        for when, _, it in sorted(happens, key=lambda each: each[:2]):
            if when <= at:
                it()
        assert lease.holds(at) == may, at


def test_the_cases_have_every_state_and_every_reason_there_is():
    wants = [step.get("want", {}) for steps in [*SAID["starts"].values(), *(case["steps"] for case in SAID["cases"])] for step in steps]
    states = {want.get("state") for want in wants} | {said.get("state") for want in wants for said in want.get("to_h", []) + want.get("to_w", [])}
    assert states >= {"closed", "waiting", "pairing", "connected", "active", "suspended", "recovering", "ending"}
    assert {want.get("why") for want in wants} >= {"silent", "closed", "not_ready", "slept", "world_lost", "new_world", "left", "ended", "too_late", "world_gone"}


def test_the_two_clocks_of_this_machine_go_on():
    clock = room.Clock()
    before = clock.now(), clock.awake()
    time.sleep(0.01)
    after = clock.now(), clock.awake()
    assert after[0] > before[0] >= 0 and after[1] > before[1]
    assert after[0] - before[0] == pytest.approx(after[1] - before[1], abs=0.01)
    assert before[0] < 1, "from when it was made: a Mac may have been on for fifty days, and what is sent has 32 bits"


def test_nobody_is_told_a_code_that_has_no_words():
    source = Path(room.__file__).read_text(encoding="utf-8")
    import re
    assert set(re.findall(r'\b(?:no|end|Refused|bye)\((?:conn, |WORLD, |self\.conn, )?"(\w+)"', source)) <= set(room.WORDS)


def _entering(rev, had=0):
    """A room to which a headset comes back with `had` of the `rev` commits that the world has said."""
    it, line = Room(Moved()), object()
    it.open()
    it.world("a" * 16, 1, 0)
    it.admit(line, "A")
    it.beat(line, 1, True)
    it.pose(line, True)
    it.enter(line, 1, had, NONE)
    _says(it, 1, rev)
    it.enter(line, 1, had, NONE)
    return it


def _says(it, first, last):
    for each in range(first, last + 1):
        assert it.take(1, each - 1, each, each, f"commit {each}") is None


def test_what_the_headset_lacks_is_told_one_by_one_or_all_at_once():
    assert _entering(5, 3).ready(1, 5, 5) == ["commit 4", "commit 5"]
    it = _entering(100)
    assert it.wants_snapshot is False
    _says(it, 101, 199)                     # the world had kept more of them than can be told one by one
    it.out.clear()
    assert it.ready(1, 199, 199) is None and it.wants_snapshot
    assert [said["k"] for _to, said in it.out] == ["prepare"] and it.out[0][1]["snapshot"] is True
    assert it.ready(1, 199, 199) == []


def test_nothing_of_another_world_is_told_as_if_it_were_of_this_one():
    it = _entering(5)
    it.world_lost()
    it.world("b" * 16, 1, 5)                # another run of the app, whose world has the same numbers by chance
    assert it.history.after(3, 5) is None
    it = _entering(5)
    it.new_world(2, "load")
    assert it.history.after(3, 5) is None


def test_nobody_is_let_into_what_somebody_else_has_left_there():
    """The Mac's app is to empty its world when its wearer goes. If it does not, the next one waits outside, and sees nothing of theirs (#283)."""
    clock, now = Moved(), 0
    it = Room(clock)
    it.open()
    it.world("w" * 16, 1, 0)

    def comes(device, enters=True):
        nonlocal now
        now, line = now + 1, object()
        it.show()
        it.admit(line, device)
        assert it.beat(line, now, True)
        it.pose(line, True)
        if enters:
            asks(line)
        return line

    def asks(line):
        it.out.clear()
        it.enter(line, 0, 0, dict(NONE))
        return [said.get("code") or said["k"] for _, said in it.out]

    # one who has played
    a = comes("A")
    assert it.ready(1, 0, 0) == [] and (it.applied(a, 1, 0), it.state)[1] == "active"
    it.leave(a)
    b = comes("B", enters=False)
    assert asks(b) == ["world_not_ready"] and asks(b) == ["world_not_ready"]
    assert it.new_world(2, "reset") and asks(b) == ["prepare"]
    it.leave(b)

    # one who has only brought a world, and has never gone in
    assert it.new_world(3, "reset")
    c = comes("C", enters=False)
    assert it.new_world(4, "load")
    it.leave(c)
    d = comes("D", enters=False)
    assert asks(d) == ["world_not_ready"]
    assert it.new_world(5, "history") and asks(d) == ["prepare"]        # it is theirs from now on, whatever it is
    it.lost(d)

    # and an app that was started again has nothing of anybody's
    it.world_lost()
    it.end("ended")
    it.world("v" * 16, 1, 0)
    assert asks(comes("E", enters=False)) == ["prepare"]
