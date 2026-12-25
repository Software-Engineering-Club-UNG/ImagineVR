"""
What became of a hosted game, one event a line, so that the three processes' stories can be joined by scripts/hosted_trace.py:
docs/hosted-play.md, "Traces" (#305).

Only what is named here is written: no words, no places, nothing that lets anybody in. What is not is counted. The writing has a thread
of its own, so that a disk that is slow or full costs a line and never the game.

Not all that is told is written: keep.py says what is, for each game (#323).
"""

from __future__ import annotations

import contextlib
import datetime
import json
import logging
import math
import os
import queue
import re
import stat
import threading
import time
from collections import Counter, deque
from collections.abc import Callable
from pathlib import Path

from . import retention
from .held import Held
from .keep import Keeper
from .windows import MarkerWindows

log = logging.getLogger("imagine.hosted")

MOST_SESSIONS, MOST_BYTES = retention.MOST_SESSIONS, retention.MOST_BYTES
MOST_OF_ONE = retention.MOST_OF_ONE        # a day and more of it
WAITING, WAITING_SAMPLES = 1024, 512        # a sample goes first when the disk does not keep up
_WAKE, _TICK = object(), object()
_CODE, _ID = re.compile(r"[a-z0-9_]{1,24}"), re.compile(r"[0-9a-f]{16}")
_FILE = re.compile(r"trace-([0-9a-f]{16})-(?:headset|host|service)-[0-9a-f]{16}\.ndjson")

# what a turn cost, in US dollars by how that is known, and how many requests that was (docs/hosted-play.md, "Traces")
SPENT = ("requests", "confirmed", "calculated", "estimated", "unpriced", "beside")
# the service's events, by their category, and what each may say
EVENTS = {
    "room": ("session", ("state", "why")), "link": ("session", ("what", "code")), "paired": ("session", ("way",)),
    "effect": ("session", ("what", "code", "times")),
    "transcribed": ("turn", ("seconds", "outcome")), "dispatched": ("turn", ("call", "who")), "first_token": ("turn", ("call", "who")), "turn_over": ("turn", ("seconds", "outcome", "code", "calls", *SPENT)),
    "spent": ("turn", SPENT),
    "saved": ("save", ("what", "code", "ms")),
    "sample": ("health", ("poses", "motions", "commits", "acts", "waiting", "waited_ms", "late_ms", "headset_queue", "world_queue")), "dropped": ("health", ("count", "why")),
    # what the keeper makes: nobody tells it these
    "health": ("health", ("seconds", "poses", "motions", "commits", "acts", "waiting", "waiting_worst", "waited_ms", "waited_ms_worst", "late_ms", "late_ms_worst", "headset_queue", "world_queue")),
    "sparing": ("health", ("lines",)),
}
NUMBERS = ("seconds", "call", "calls", *SPENT, "poses", "motions", "commits", "acts", "waiting", "waited_ms", "late_ms", "count",
           "times", "ms", "lines", "waiting_worst", "waited_ms_worst", "late_ms_worst")       # the others are codes
_PRESSURE = {f"{category}_{measure}" for category in ("ordered", "presence", "motion") for measure in ("bytes", "ms")}


def _fits(name: str, value) -> bool:
    if value is None:
        return True
    if name in ("headset_queue", "world_queue"):
        return isinstance(value, dict) and value.keys() == _PRESSURE and all(type(number) in (int, float) and math.isfinite(number) and number >= 0 for number in value.values())
    if name in NUMBERS:
        return type(value) in (int, float) and math.isfinite(value)
    return isinstance(value, str) and _CODE.fullmatch(value) is not None


class Traces:
    def __init__(self, data: Path, process: str, build: str, now: Callable[[], float], utc: Callable[[], float] = time.time):
        """`now`: the clock whose time goes out as `at`."""
        self._data, self._folder, self._process, self._build, self._now, self._utc = data, data / "trace", process, build, now, utc
        self.windows = MarkerWindows(data, now, utc)
        self._games: dict[str, list] = {}       # by trace: what keeps its lines, the last number written, and what a kill would leave. Only the last few can still come
        self._lost: Counter = Counter()
        self._counting = threading.Lock()
        self._markers: deque = deque()
        self._queue: queue.Queue = queue.Queue(WAITING)
        self._thread: threading.Thread | None = None
        self._warned = False
        self._open: tuple[str, int, int] | None = None          # which trace, its file, how long that is

    # ---- from the loop

    def write(self, trace: str | None, event: str, *, epoch: int = 0, g: int = 0, rev: int | None = None, action: int | None = None, request: str | None = None, attempt: int | None = None, **details) -> None:
        """Never waits and never raises. Without a trace nobody has the seat, and there is nothing to be told."""
        if trace is None:
            return
        if event not in EVENTS:
            return self._loses("unknown_event")
        category, names = EVENTS[event]
        for name, value in list(details.items()):
            if name not in names or not _fits(name, value):
                del details[name]
                self._loses("unknown_field" if name not in names else "bad_value")
        if request is not None and not (isinstance(request, str) and _ID.fullmatch(request)):
            request = None
            self._loses("bad_value")
        monotonic_ms = round(self._now() * 1000, 1)
        said = {
            "schema_version": 2, "build_id": self._build, "session_id": trace, "device_role": "service", "process_id": self._process, "sequence": 0, "event_id": "",
            "timestamp_utc": datetime.datetime.fromtimestamp(self._utc(), datetime.UTC).isoformat(timespec="milliseconds").replace("+00:00", "Z"), "monotonic_ms": monotonic_ms,
            "epoch": epoch or None, "world_generation": g or None, "revision": rev if g else None, "action": action, "request_id": request, "attempt": attempt,
            "category": category, "event": event, "severity": "warning" if event == "dropped" or details.get("code") or details.get("why") else "info",
        }
        line = {name: value for name, value in said.items() if value is not None} | {"details": details}
        game = self._game(trace)
        lines = game[0].takes(line)
        self._summed(game, lines)
        game[2].told(line)
        self._start()
        self._send(trace, lines)

    def keep(self, trace: str | None) -> None:
        """Trouble that is not a line of this process: what is held is written."""
        if trace is not None:
            self._send(trace, self._game(trace)[0].keep(self._ms()))

    def troubled(self, trace: str | None) -> bool:
        """Whether there has been trouble or a mark in this game since this was last asked."""
        game = self._games.get(trace)
        if game is None or not game[0].troubled:
            return False
        game[0].troubled = False
        return True

    def _game(self, trace: str) -> list:
        game = self._games.pop(trace, None) or [Keeper(), 0, Held(self._folder, trace, "service", self._process)]
        self._games[trace] = game
        while len(self._games) > 8:
            old = next(iter(self._games))
            self._ends(old)
            del self._games[old]
        return game

    def _summed(self, game: list, lines: list[dict]) -> None:
        if any(line["event"] == "health" for line in lines):
            game[2].summed()

    def _ends(self, trace: str) -> None:
        """The game is closed: all it had is written, and then what a kill would have left is not wanted."""
        game = self._games[trace]
        self._send(trace, game[0].close(self._ms()))
        if self._thread is not None:
            with contextlib.suppress(queue.Full):
                self._queue.put(game[2], timeout=0.5)

    def _ms(self) -> float:
        return round(self._now() * 1000, 1)

    def _start(self) -> None:
        if self._thread is None:
            self._thread = threading.Thread(target=self._writes, name="traces", daemon=True)
            self._thread.start()

    def _send(self, trace: str, lines: list[dict]) -> None:
        """What the keeper gave back goes to the thread, each with its number."""
        for line in lines:
            self._start()
            game = self._games[trace]
            game[1] += 1
            event_id = f"{trace}-{self._process}-{game[1]}"
            line = {**line, "sequence": game[1], "event_id": event_id}
            event, details = line["event"], line["details"]
            try:
                if event == "sample" and self._queue.qsize() >= WAITING_SAMPLES:
                    raise queue.Full
                self._queue.put_nowait((trace, event, details, json.dumps(line, separators=(",", ":")).encode() + b"\n", line["monotonic_ms"], event_id))
            except queue.Full:
                self._not_written(event, details, "busy")

    def mark(self, trace: str | None, marker_id: str, *, at_ms: float | None = None, revision: int | None = None, request: str | None = None) -> None:
        """Capture the rolling 60 s / 15 s context around a marker without blocking the caller."""
        if trace is None:
            return
        stamp = self._ms() if at_ms is None else round(float(at_ms), 1)
        if trace in self._games:            # what is held goes to the file first, so that the window has it
            self._send(trace, self._games[trace][0].keep(stamp))
        with self._counting:
            self._markers.append((trace, marker_id, stamp, revision, request))
        self._start()
        try:
            self._queue.put_nowait(_WAKE)
        except queue.Full:
            pass

    def tick(self) -> None:
        """About once a second: what is due by now is written, and expired marker windows are closed on the writer thread."""
        for trace, game in list(self._games.items()):
            lines = game[0].tick(self._ms())
            self._summed(game, lines)
            self._send(trace, lines)
        if self._thread is None:
            return
        try:
            self._queue.put_nowait(_TICK)
        except queue.Full:
            pass

    def _loses(self, why: str, many: int = 1) -> None:
        with self._counting:
            self._lost[why] += many

    def _not_written(self, event: str, details: dict, why: str) -> None:
        self._loses(why)
        if event == "dropped":          # what it would have told is still to be told
            self._loses(details["why"], details["count"])

    def tell_lost(self, trace: str | None) -> None:
        if trace is None:
            return
        with self._counting:
            lost, self._lost = self._lost, Counter()
        for why, count in lost.items():
            self.write(trace, "dropped", count=count, why=why)

    def close(self) -> None:
        """All that waits is written, if that takes no more than a second."""
        for trace in list(self._games):
            self._ends(trace)
        self._games.clear()
        if self._thread is not None:
            try:
                self._queue.put(None, timeout=0.5)
                self._thread.join(0.5)
            except queue.Full:
                log.warning("the end of a trace could not be written")

    # ---- the thread

    def _drain_markers(self) -> None:
        while True:
            with self._counting:
                if not self._markers:
                    return
                trace, marker_id, stamp, revision, request = self._markers.popleft()
            self.windows.mark(trace, marker_id, at_ms=stamp, revision=revision, request_id=request)

    def _writes(self) -> None:
        while (said := self._queue.get()) is not None:
            if said is _WAKE:
                self._drain_markers()
                continue
            if said is _TICK:
                for game in list(self._games.values()):
                    game[2].flush()
                self._drain_markers()
                self.windows.tick()
                continue
            if isinstance(said, Held):
                said.remove()
                continue
            trace, event, details, line, monotonic_ms, event_id = said
            self.windows.observe(trace, event, event_id, monotonic_ms, line)
            self._drain_markers()
            try:
                file, size = self._file(trace)
                if size + len(line) > MOST_OF_ONE:
                    self._not_written(event, details, "full")
                    continue
                if os.write(file, line) != len(line):
                    raise OSError("not all of it")
                self._open = (trace, file, size + len(line))
            except OSError as exc:
                if not self._warned:
                    self._warned = True
                    log.warning("a trace cannot be written: %s", type(exc).__name__)
                self._shut()
                self._not_written(event, details, "storage")
        self._drain_markers()
        self.windows.close()
        self._shut()

    def _shut(self) -> None:
        if self._open is not None:
            os.close(self._open[1])
            self._open = None

    def _file(self, trace: str) -> tuple[int, int]:
        if self._open is not None and self._open[0] == trace:
            return self._open[1:]
        self._shut()
        self._folder.mkdir(parents=True, exist_ok=True, mode=0o700)
        path = self._folder / f"trace-{trace}-service-{self._process}.ndjson"
        if not path.exists():
            self._make_room(trace)
        dir_fd = os.open(self._folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            file = os.open(path.name, os.O_RDWR | os.O_CREAT | os.O_APPEND | os.O_NOFOLLOW, 0o600, dir_fd=dir_fd)
        finally:
            os.close(dir_fd)
        about = os.fstat(file)
        if not stat.S_ISREG(about.st_mode) or about.st_nlink != 1:
            os.close(file)
            raise OSError("trace path is not a regular file")
        self._open = (trace, file, size := about.st_size)
        if size:
            size = retention.ensure_newline(file, size)
            self._open = (trace, file, size)
        return file, size

    def _make_room(self, but: str) -> None:
        """The oldest games go first across trace, research and feedback windows. Nothing else is touched."""
        retention.prune(self._data, keep=but, most_sessions=MOST_SESSIONS, most_bytes=MOST_BYTES, reserve=MOST_OF_ONE)
