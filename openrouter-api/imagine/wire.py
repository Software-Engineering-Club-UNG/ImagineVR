"""
What the headset, the service and the Mac's world say to each other, whatever carries it: docs/hosted-play.md, "Messages" and "Commits".

`Heard` counts what comes from one end and says what of it is to be read, `Line` keeps what is to go to one end and says what is next, and
`History` has the commits that a headset may still ask for.
"""

from __future__ import annotations

import asyncio
import json
import math
import struct
import time
from collections import deque
from typing import NamedTuple

LONGEST = 65_536            # of a message
LONGEST_BEFORE = 4096       # of one before it is known who speaks
DEEPEST, DEEPEST_OF_WORLD = 8, 16        # a rule in a statement in a commit is a good way down
ORDERED_A_SECOND = 100
LATEST = ("beat", "renew", "lease", "pose", "motion")       # only the newest of these matters
FIRST = ("beat", "lease")                                   # and these go before all else
MOST = 2 ** 32 - 1

_POSE = struct.Struct("<BBH5IHH4f3f4h3f8h3f8h4B4b")
_MOTION = struct.Struct("<BBH5IHH")
_THING = struct.Struct("<I3f4h3hH")


def _size(data: str | bytes) -> int:
    return len(data.encode("utf-8", "surrogatepass")) if isinstance(data, str) else len(data)


class Fault(Exception):
    """What came cannot go on like this: the connection ends with this code."""

    def __init__(self, code: str):
        super().__init__(code)
        self.code = code


# ---------------------------------------------------------------------------- reading

def _finite(said: str) -> float:
    if not math.isfinite(value := float(said)):
        raise ValueError
    return value


def _nothing(_said: str):
    raise ValueError


def _deep(value, left: int) -> bool:
    return isinstance(value, (dict, list)) and (left == 0 or any(_deep(each, left - 1) for each in (value.values() if isinstance(value, dict) else value)))


def read(text: str, longest: int = LONGEST, deepest: int = DEEPEST) -> dict:
    """A message, or a Fault. Nothing of it is repeated in that."""
    if len(text) > longest or _size(text) > longest:
        raise Fault("too_long")
    try:
        said = readable(text, deepest)
    except ValueError:
        said = {}
    if not isinstance(said.get("k"), str):
        raise Fault("not_understood")
    return said


def readable(text: str, deepest: int) -> dict:
    """An object of finite numbers that is not too deep; or a ValueError."""
    try:
        said = json.loads(text, parse_float=_finite, parse_constant=_nothing)
        good = isinstance(said, dict) and not _deep(said, deepest)
    except RecursionError:
        good = False
    if not good:
        raise ValueError
    return said


def whole(said: dict, name: str, least: int = 0) -> int:
    """A whole number that has to be there, and that both ends can hold."""
    value = said.get(name)
    if type(value) is not int or not least <= value <= MOST:
        raise Fault("not_understood")
    return value


class Pose(NamedTuple):
    bits: int
    e: int
    g: int
    n: int
    t: int

    @property
    def tracked(self) -> bool:
        return bool(self.bits & 1)


def pose(data: bytes) -> Pose:
    if len(data) != _POSE.size or data[:2] != b"\x01\x01":
        raise Fault("not_understood")
    said = _POSE.unpack(data)
    if not all(map(math.isfinite, (each for each in said if isinstance(each, float)))):
        raise Fault("not_understood")
    return Pose(*said[2:7])


class Motion(NamedTuple):
    count: int
    e: int
    g: int
    n: int
    tick: int
    rev: int


def motion(data: bytes) -> Motion:
    if len(data) < _MOTION.size or data[:2] != b"\x02\x01" or len(data) != _MOTION.size + _THING.size * (said := Motion(*_MOTION.unpack_from(data)[2:8])).count or len(data) > 16_384:
        raise Fault("not_understood")
    return said


class Heard:
    """What has been had from one end. It knows no more of it than the counting: a headset's begins anew with each epoch, the world's never does."""

    def __init__(self, by_epoch: bool):
        self.e = 0
        self._by_epoch = by_epoch
        self._n, self._latest = 0, {}
        self._second, self._many = 0, 0

    def anew(self, e: int) -> None:
        """An epoch begins, and the counting with it."""
        self.e, self._n, self._latest = e, 0, {}

    def newer(self, kind: str, n: int) -> bool:
        """Of what only the newest matters: whether this is."""
        if n <= self._latest.get(kind, 0):
            return False
        self._latest[kind] = n
        return True

    def reads(self, said: dict, now: float = 0.0) -> bool:
        """Whether it is to be read, or was had already. A Fault if something before it is missing."""
        if self._by_epoch and said.get("e") != self.e:
            return False
        kind, n = said["k"], whole(said, "n", 1)
        if kind in LATEST:
            return self.newer(kind, n)
        if n <= self._n:
            return False
        if n != self._n + 1:
            raise Fault("out_of_order")
        self._n = n
        if not self._by_epoch:
            return True
        if int(now) != self._second:
            self._second, self._many = int(now), 0
        self._many += 1
        if self._many > ORDERED_A_SECOND:
            raise Fault("too_fast")
        return True


# ---------------------------------------------------------------------------- saying

def body(said: dict) -> str:
    """All of it but the epoch and the number, which it gets when it goes."""
    return json.dumps({key: value for key, value in said.items() if key not in ("e", "n")}, separators=(",", ":"), ensure_ascii=False)


class _Said(NamedTuple):
    kind: str
    e: int | None   # None: it is said as it is, with no number
    text: str       # as `body` makes it
    since: float
    size: int


class _Latest(NamedTuple):
    data: str | bytes
    since: float
    size: int


class Line:
    """
    What is to be said to one end, in the order in which it goes. What is ordered waits for its turn; of the rest the newest takes the place
    of the one before it. The number comes when it goes, so there is no gap where something was thrown away.
    """

    def __init__(self, by_epoch: bool):
        self.wake = asyncio.Event()
        self.waiting: deque[_Said] = deque()
        self.bytes = 0
        self.over = False                       # the last thing has been said
        self.code: str | None = None            # and why it was
        self._waited = 0.0
        self._by_epoch = by_epoch               # to a headset the numbers begin anew with each epoch, to the world never
        self._e, self._n = 0, 0
        self._newest: dict[str, _Latest] = {}
        self._last: str | None = None

    def say(self, said: dict, e: int) -> None:
        if said["k"] == "bye":
            return self.last(said)
        self.pass_on(said["k"], body(said), said.get("e", e))

    def plain(self, said: dict) -> None:
        """Before anybody has the seat there are no numbers."""
        self.pass_on(said["k"], json.dumps(said, separators=(",", ":"), ensure_ascii=False), None)

    def pass_on(self, kind: str, text: str, e: int | None) -> None:
        if self._last is not None:
            return
        size = _size(text)
        self.waiting.append(_Said(kind, e, text, time.monotonic(), size))
        self.bytes += size
        self.wake.set()

    def newest(self, kind: str, what: str | bytes) -> None:
        self._newest[kind] = _Latest(what, time.monotonic(), _size(what))
        self.wake.set()

    def drop(self, *kinds: str) -> None:
        for kind in kinds:
            self._newest.pop(kind, None)

    def drop_ordered(self, *kinds: str) -> None:
        self.waiting = deque(each for each in self.waiting if each.kind not in kinds)
        self.bytes = sum(each.size for each in self.waiting)

    def last(self, said: dict) -> None:
        """After this nothing is said any more. What was waiting before it still goes, but for what is only of use as long as it is new."""
        if self._last is None:
            self.code = said.get("code")
            self._last = json.dumps(said, separators=(",", ":"), ensure_ascii=False)
            self.wake.set()

    def waited(self) -> float:
        """How many seconds the one has waited that waited longest since this was last asked."""
        longest, self._waited = self._waited, 0.0
        return max(longest, time.monotonic() - self.waiting[0].since) if self.waiting else longest

    def pressure(self) -> dict[str, int | float]:
        """Queued payload bytes and oldest age by traffic class, before framing or transport buffers."""
        now = time.monotonic()
        sample = {"ordered_bytes": self.bytes, "ordered_ms": round((now - self.waiting[0].since) * 1000, 1) if self.waiting else 0}
        for category, kinds in (("presence", ("beat", "renew", "lease")), ("motion", ("pose", "motion"))):
            waiting = [self._newest[kind] for kind in kinds if kind in self._newest]
            sample[category + "_bytes"] = sum(each.size for each in waiting)
            sample[category + "_ms"] = round((now - min(each.since for each in waiting)) * 1000, 1) if waiting else 0
        return sample

    @property
    def ending(self) -> bool:
        return self._last is not None

    def next(self) -> str | bytes | None:
        for kind in FIRST if self._last is None else ():
            if kind in self._newest:
                return self._newest.pop(kind).data
        if self.waiting:
            said = self.waiting.popleft()
            self.bytes -= said.size
            self._waited = max(self._waited, time.monotonic() - said.since)
            if said.e is None:
                return said.text
            self._n = 1 if self._by_epoch and said.e != self._e else self._n + 1
            self._e = said.e
            return f'{{"e":{said.e},"n":{self._n},{said.text[1:]}'
        if self._last is not None:
            self.over = True
            return self._last
        for kind in self._newest:
            return self._newest.pop(kind).data
        self.wake.clear()
        return None


# ---------------------------------------------------------------------------- what was accepted

class History:
    """The last commits of this generation, for a headset that lacks some."""

    MOST, MOST_BYTES = 1024, 4_194_304
    AT_ONCE, AT_ONCE_BYTES = 128, 524_288       # with more than that a snapshot is there sooner

    def __init__(self):
        self._kept: deque[tuple[int, str, int]] = deque()
        self._bytes = 0

    def clear(self) -> None:
        self._kept.clear()
        self._bytes = 0

    def add(self, rev: int, text: str) -> None:
        size = _size(text)
        self._kept.append((rev, text, size))
        self._bytes += size
        while len(self._kept) > self.MOST or self._bytes > self.MOST_BYTES:
            self._bytes -= self._kept.popleft()[2]

    def after(self, rev: int, last: int) -> list[str] | None:
        """All from the one after `rev` to `last`, or None: it is not all there any more, or too much."""
        if rev == last:
            return []
        if rev > last or not self._kept or self._kept[0][0] > rev + 1:
            return None
        lacking = [(text, size) for each, text, size in self._kept if each > rev]
        if len(lacking) > self.AT_ONCE or sum(size for _, size in lacking) > self.AT_ONCE_BYTES:
            return None
        return [text for text, _ in lacking]

