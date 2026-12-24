"""The room that the Mac keeps for one headset, on a clock that the test moves (#274). The cases are in shared/hosted-room.json, for Unity as well."""

import json
from pathlib import Path

import pytest

from imagine import room
from macworld import Lease
from imagine.room import WORLD, Refused, Room

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-room.json").read_text(encoding="utf-8"))
NONE = {"l": None, "r": None}


class Moved:
    """A clock that goes when it is told to. In sleep only the one goes on."""

    def __init__(self):
        self.at, self.up = 1000.0, 50.0

    def now(self):
        return self.at

    def awake(self):
        return self.up

    def by(self, seconds, asleep=False):
        self.at += seconds
        self.up += 0 if asleep else seconds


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
            return {"ignored": not it.ready(step["g"], step["rev"], step["tick"])}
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
    assert clock.now() >= before[0] > 0 and clock.awake() >= before[1] > 0
    assert clock.now() + 0.001 >= clock.awake()       # it can only have slept


def test_nobody_is_told_a_code_that_has_no_words():
    source = Path(room.__file__).read_text(encoding="utf-8")
    import re
    assert set(re.findall(r'\b(?:no|end|Refused|bye)\((?:conn, |WORLD, |self\.conn, )?"(\w+)"', source)) <= set(room.WORDS)
