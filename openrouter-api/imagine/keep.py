"""
What of a trace is worth writing (#323): docs/hosted-play.md, "What is written". A writer tells a `Keeper` every line of one game, and writes
what it gives back. The headset and the Mac's world do the same, and shared/hosted-trace.json ("keeping") holds all three to it.

It has no clock and no file: what time it is, is what the lines say, or what whoever calls it says.
"""

from __future__ import annotations

import json
from collections import deque

# what took long, in ms (review.py marks the same in a timeline)
SLOW_ACTION, SLOW_FIRST_TOKEN, SLOW_SHOWN, SLOW_USABLE, SLOW_SAVE = 250, 5_000, 10_000, 30_000, 2_000
SLOW_TURN_SECONDS = 30
SLOW_LATE_MS, SLOW_WAITED_MS, SLOW_FRAMES = 100, 250, 8          # of the second that a sample tells of

BEFORE_MS, AFTER_MS = 60_000.0, 15_000.0        # what is kept from before trouble, and for how long after it all is written
SAME_MS = 10_000.0          # within it the same trouble again is only counted
HEALTH_MS = 60_000.0
UNANSWERED_MS, UNENDED_MS = 5_000.0, 10_000.0
CLOCK_MS, CLOCK_STALE_MS, CLOCK_MOVED = 60_000.0, 10_000.0, 20
MOST_HELD, MOST_HELD_BYTES = 600, 500_000       # in memory
BUDGET = 600                # held lines that a game's trouble brings out in full; after that it is sparing
ONE_BEFORE, ONE_TROUBLE = 150, 200          # of them, what one trouble takes from before it, and in all
SPARE_BEFORE_MS, SPARE_LINES, SPARE_EVERY_MS = 5_000.0, 20, 60_000.0
MOST_OPEN = 256

HELD = ("sample", "input", "acted", "confirmed", "committed", "applied", "dispatched", "first_token")
MANY = ("craft", "voice", "picture")        # of which one turn asks for several, each another
_TIMED = ("asked", "first_placed", "first_shown", "usable")
_SUMS = ("frames", "slow_frames", "poses", "motions", "commits", "acts")
_SPREADS = ("waiting", "waited_ms", "late_ms")
_QUEUES = ("headset_queue", "world_queue")


def _number(value) -> bool:
    return type(value) in (int, float)


def _middle(found: list) -> tuple:
    """The middle one, the earlier of two, and the worst."""
    found = sorted(found)
    return found[(len(found) - 1) // 2], found[-1]


def refused(event: str, details: dict) -> bool:
    return details.get("code") is not None and (event in ("acted", "confirmed") and details["code"] != "done" or event == "effect")


def bad(event: str, details: dict) -> bool:
    """Whether the line by itself tells of trouble. What took long between two lines is for whoever holds both."""
    def over(name: str, least: float) -> bool:
        return _number(details.get(name)) and details[name] >= least

    return (refused(event, details) or event == "dropped"
            or event == "turn_over" and (details.get("outcome") == "failed" or _number(details.get("seconds")) and details["seconds"] > SLOW_TURN_SECONDS)
            or event == "transcribed" and details.get("outcome") == "not_heard"
            or event == "saved" and details.get("what") == "failed"
            or event == "link" and details.get("what") == "closed" and details.get("code") is None
            or event == "room" and details.get("state") == "suspended" and details.get("why") != "not_ready"      # a lifted headset is play
            or event == "sample" and (over("late_ms", SLOW_LATE_MS) or over("waited_ms", SLOW_WAITED_MS) or over("slow_frames", SLOW_FRAMES)))


class Keeper:
    """Of one game of one process. A line is a dict with `event`, `details` and `monotonic_ms`, and what else it has."""

    def __init__(self):
        self.troubled = False                   # there has been trouble or a mark since whoever asked last
        self._out: list[dict] = []
        self._held: deque[tuple[dict, int]] = deque()       # each with its length as it would be written
        self._bytes = 0
        self._until = None                      # until then nothing is held
        self._left = BUDGET
        self._one = 0                           # what the trouble that is being told may still take
        self._spared: float | None = None       # sparing, and when something was last brought out
        self._stash: deque[dict] = deque(maxlen=SPARE_LINES)        # of trouble since, to be told at the end
        self._own_at: dict[tuple, float] = {}   # sparing: when the line of such a trouble was last written
        self._samples: list[dict] = []
        self._did: dict[str, int] = {}
        self._last_did: dict | None = None
        self._answered: list[float] = []
        self._folds: dict[tuple, list] = {}     # what: [since, how many since, the last of them]
        self._inputs: dict[int, list] = {}      # action: [line, whether it is written, whether that it had no answer has been seen]
        self._saves: deque[list] = deque()      # begun, and not ended: [line, written]
        self._requests: dict[str, dict] = {}
        self._clock: dict | None = None         # the last one written
        self._clock_held: dict | None = None
        self._begun = False                     # an input has been written

    # ---- what comes

    def takes(self, line: dict) -> list[dict]:
        event, details, ms = line["event"], line["details"], line["monotonic_ms"]
        self._due(ms)
        if event == "clock":
            self._clocked(line)
        elif event == "sample":
            self._samples.append(line)
            self._hold(line, bad(event, details), ms)
        elif refused(event, details):
            self._refused(line, ms)
        else:
            {"input": self._input, "confirmed": self._confirmed, "acted": self._acted, "saved": self._saved, "dispatched": self._dispatched,
             "first_token": self._first_token}.get(event, self._other)(line, ms)
        return self._given()

    def keep(self, ms: float) -> list[dict]:
        """A mark, or trouble that another has seen."""
        self._due(ms)
        self._trouble(ms)
        return self._given()

    def tick(self, ms: float) -> list[dict]:
        self._due(ms)
        return self._given()

    def close(self, ms: float) -> list[dict]:
        """There is no more to come: what is counted and not told is told."""
        self._due(ms)
        for key in list(self._folds):
            self._unfold(key)
        for entry in (*self._inputs.values(), *self._saves):
            if not entry[1]:
                self._write(entry[0])
                entry[1] = True
        while self._stash:
            self._write(self._stash.popleft())
        self._health()
        return self._given()

    def _given(self) -> list[dict]:
        out, self._out = self._out, []
        return out

    # ---- writing and holding

    def _write(self, line: dict) -> None:
        self._out.append(line)
        if line["event"] == "input" and (entry := self._inputs.get(line.get("action"))):
            entry[1] = True
        elif line["event"] == "saved":
            for entry in self._saves:
                if entry[0] is line:
                    entry[1] = True

    def _takes_out(self, since: float) -> list[dict]:
        """What is held from then on, which is held no longer. What is older goes too."""
        found = [line for line, _ in self._held if line["monotonic_ms"] >= since]
        self._held.clear()
        self._bytes = 0
        return found

    def _now_sparing(self, ms: float, like: dict) -> None:
        self._spared, self._until = ms, None
        line = {name: value for name, value in like.items() if name not in ("action", "request_id", "attempt")}
        self._write({**line, "monotonic_ms": ms, "category": "health", "event": "sparing", "severity": "info", "details": {"lines": BUDGET}})

    def _trouble(self, ms: float) -> None:
        self.troubled = True
        if self._spared is None:
            if self._until is None or ms > self._until:        # else it is the same trouble going on
                self._one, most = ONE_TROUBLE, ONE_BEFORE
            else:
                most = self._one
            found = self._takes_out(ms - BEFORE_MS)
            found = found[max(0, len(found) - min(most, self._one)):]
            if len(found) <= self._left:
                self._until = max(self._until or 0.0, ms + AFTER_MS)
            else:
                self._now_sparing(ms, found[-1])
                found = found[len(found) - self._left:]
            self._left -= len(found)
            self._one -= len(found)
            for line in found:
                self._write(line)
            return
        before = list(self._held)
        found = self._takes_out(ms - SPARE_BEFORE_MS)[-SPARE_LINES:]
        for line, size in before:                       # the rest stays where it was
            if line["monotonic_ms"] < ms - SPARE_BEFORE_MS:
                self._held.append((line, size))
                self._bytes += size
        if ms - self._spared >= SPARE_EVERY_MS:
            self._spared = ms
            self._stash.clear()
            for line in found:
                self._write(line)
        else:
            self._stash.extend(found)

    def _own(self, line: dict, ms: float) -> None:
        """The line of a trouble, of a kind that is else held. Sparing, or when this trouble has had its share, one of a kind in ten seconds."""
        if self._spared is not None or not self._one:
            kind = (line["event"], line["details"].get("do"), line["details"].get("code"))
            if ms - self._own_at.get(kind, -SAME_MS) < SAME_MS:
                self._stash.append(line)
                return
            self._own_at[kind] = ms
        self._write(line)

    def _hold(self, line: dict, trouble: bool, ms: float) -> None:
        if trouble:
            self._trouble(ms)
            self._own(line, ms)
            return
        if self._until is not None and ms <= self._until:
            if not self._left:
                self._now_sparing(ms, line)
            elif self._one:
                self._left -= 1
                self._one -= 1
                self._write(line)
                return
        size = len(json.dumps(line, separators=(",", ":")))
        self._held.append((line, size))
        self._bytes += size
        while self._held and (self._held[0][0]["monotonic_ms"] < ms - BEFORE_MS or len(self._held) > MOST_HELD or self._bytes > MOST_HELD_BYTES):
            self._bytes -= self._held.popleft()[1]

    def _now(self, line: dict, trouble: bool, ms: float) -> None:
        """One that is written whatever happens."""
        if trouble:
            self._trouble(ms)
        self._write(line)

    # ---- by event

    def _other(self, line: dict, ms: float) -> None:
        event, request = line["event"], line.get("request_id")
        if event in HELD:
            self._hold(line, bad(event, line["details"]), ms)
            return
        slow = False
        if request is not None and event in ("asked", "first_shown", "usable"):
            its = self._request(request)
            if event == "asked":
                its.setdefault("asked", ms)
            elif "asked" in its:
                slow = ms - its["asked"] > (SLOW_SHOWN if event == "first_shown" else SLOW_USABLE)
        if event in _TIMED and self._clock_held is not None and ms - self._clock["monotonic_ms"] > CLOCK_STALE_MS:
            self._tells_clock(self._clock_held)
        self._now(line, slow or bad(event, line["details"]), ms)

    def _clocked(self, line: dict) -> None:
        said, last = line["details"], self._clock
        if (last is None or line["monotonic_ms"] - last["monotonic_ms"] >= CLOCK_MS
                or any(_number(said.get(name)) and _number(last["details"].get(name)) and abs(said[name] - last["details"][name]) >= CLOCK_MOVED for name in ("low_ms", "high_ms"))):
            self._tells_clock(line)
        else:
            self._clock_held = line

    def _tells_clock(self, line: dict) -> None:
        self._clock, self._clock_held = line, None
        self._write(line)

    def _count(self, line: dict) -> None:
        if isinstance(do := line["details"].get("do"), str):
            self._did[do] = self._did.get(do, 0) + 1
            self._last_did = line

    def _input(self, line: dict, ms: float) -> None:
        self._count(line)
        action = line.get("action")
        first, self._begun = not self._begun, True
        if type(action) is int:
            self._inputs[action] = [line, False, False]
            while len(self._inputs) > MOST_OPEN:
                del self._inputs[next(iter(self._inputs))]
        if first or line["details"].get("do") in ("undo", "redo", "reset"):
            self._write(line)
        else:
            self._hold(line, False, ms)

    def _acted(self, line: dict, ms: float) -> None:
        self._count(line)
        self._hold(line, False, ms)

    def _answers(self, line: dict, ms: float) -> list | None:
        entry = self._inputs.pop(line.get("action"), None)
        if entry is not None:
            self._answered.append(round(ms - entry[0]["monotonic_ms"], 1))
        return entry

    def _confirmed(self, line: dict, ms: float) -> None:
        entry = self._answers(line, ms)
        if entry is not None and ms - entry[0]["monotonic_ms"] > SLOW_ACTION:
            self._trouble(ms)
            self._own(line, ms)
        elif entry is not None and entry[1]:        # what was written has its answer written too
            self._write(line)
        else:
            self._hold(line, False, ms)

    def _refused(self, line: dict, ms: float) -> None:
        event, details = line["event"], line["details"]
        if event == "confirmed":
            self._answers(line, ms)
        elif event == "acted":
            self._count(line)
        key = (event, details.get("do") or details.get("what"), details["code"])
        if (fold := self._folds.get(key)) is not None:
            self._trouble(ms)
            fold[1] += 1
            fold[2] = line
            return
        self._folds[key] = [ms, 0, None]
        self._now(line, True, ms)

    def _unfold(self, key: tuple) -> None:
        _, times, line = self._folds.pop(key)
        if times:
            self._write({**line, "details": {**line["details"], "times": times}} if times > 1 else line)

    def _saved(self, line: dict, ms: float) -> None:
        if line["details"].get("what") == "begun":
            self._saves.append([line, False])
            while len(self._saves) > MOST_OPEN:
                self._saves.popleft()
            self._hold(line, False, ms)
            return
        began = self._saves.popleft() if self._saves else None
        took = None if began is None else round(ms - began[0]["monotonic_ms"], 1)
        if took is not None:
            line = {**line, "details": {**line["details"], "ms": took}}
        self._now(line, bad("saved", line["details"]) or took is not None and took > SLOW_SAVE, ms)

    def _request(self, request: str) -> dict:
        its = self._requests.setdefault(request, {})
        while len(self._requests) > MOST_OPEN:
            del self._requests[next(iter(self._requests))]
        return its

    def _dispatched(self, line: dict, ms: float) -> None:
        request, who, call = line.get("request_id"), line["details"].get("who"), line["details"].get("call")
        if request is None:
            self._write(line)
            return
        its = self._request(request)
        its.setdefault(("call", call), ms)
        if ("who", who) in its and who in MANY:
            self._hold(line, False, ms)
            return
        its[("who", who)] = True
        self._write(line)

    def _first_token(self, line: dict, ms: float) -> None:
        request = line.get("request_id")
        its = self._request(request) if request is not None else {}
        began = its.get(("call", line["details"].get("call")))
        slow = began is not None and ms - began > SLOW_FIRST_TOKEN
        if "token" not in its:
            its["token"] = True
            self._now(line, slow, ms)
        else:
            self._hold(line, slow, ms)

    # ---- what time does: folds, answers that don't come, saves that don't end, the minute, in that order

    def _due(self, ms: float) -> None:
        for key, fold in list(self._folds.items()):
            if ms - fold[0] >= SAME_MS:
                self._unfold(key)
        for entry in [*self._inputs.values()]:
            if not entry[2] and ms - entry[0]["monotonic_ms"] >= UNANSWERED_MS:
                entry[2] = True
                self._trouble(ms)
                if not entry[1]:
                    self._own(entry[0], ms)
                    entry[1] = True
        for entry in [*self._saves]:
            if not entry[1] and ms - entry[0]["monotonic_ms"] >= UNENDED_MS:
                self._trouble(ms)
                if not entry[1]:
                    self._write(entry[0])
        if self._samples and ms - self._samples[0]["monotonic_ms"] >= HEALTH_MS:
            self._health()

    def _health(self) -> None:
        samples, self._samples = self._samples, []
        did, self._did = self._did, {}
        answered, self._answered = self._answered, []
        if line := health(samples, did, answered, self._last_did):
            self._write(line)


def health(samples: list[dict], did: dict, answered: list[float], last_did: dict | None) -> dict | None:
    """One line of so many samples, of what was done and of how fast it was answered. None: there is nothing to tell."""
    last = samples[-1] if samples else last_did if did else None
    if last is None:
        return None
    said: dict = {"seconds": len(samples)}
    for name in _SUMS:
        if found := [each["details"][name] for each in samples if _number(each["details"].get(name))]:
            said[name] = sum(found)
    for name in _SPREADS:
        if found := [each["details"][name] for each in samples if _number(each["details"].get(name))]:
            said[name], said[name + "_worst"] = _middle(found)
    for name in _QUEUES:
        if found := [each["details"][name] for each in samples if isinstance(each["details"].get(name), dict)]:
            said[name] = {key: max(each[key] for each in found) for key in found[0]}
    if did:
        said["did"] = did
    if answered:
        said["answered_ms"], said["answered_ms_worst"] = _middle(answered)
    line = {name: value for name, value in last.items() if name not in ("action", "request_id", "attempt")}
    return {**line, "category": "health", "event": "health", "severity": "info", "details": said}
