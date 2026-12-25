"""
What a killed process leaves (#323): docs/hosted-play.md, "If a process ends without closing". While a game runs, all that a writer is told
is in two files beside its trace; closed, it removes them. Whoever reads the traces and finds them left behind takes their lines in.
"""

from __future__ import annotations

import contextlib
import json
import os
import re
import threading
import time
from collections import Counter
from collections.abc import Callable
from pathlib import Path

from . import keep

NAME = re.compile(r"held-([0-9a-f]{16})-(headset|host|service)-([0-9a-f]{16})-[ab]\.ndjson")
ROTATE_MS, MOST_OF_ONE = 60_000.0, 1_000_000
LEFT_AFTER = 30.0           # seconds that nothing has changed them: whoever wrote them is gone


def _json(value: dict) -> bytes:
    return json.dumps(value, separators=(",", ":")).encode() + b"\n"


class Held:
    """One writer's two files of one game. Told on the game's thread; `flush` and `remove` on whichever thread writes."""

    def __init__(self, folder: Path, game: str, role: str, process: str):
        self._folder, self._stem = folder, f"held-{game}-{role}-{process}-"
        self._coming: list[tuple[str, bool, bytes]] = []        # which file, whether it is emptied first, what is added
        self._lock = threading.Lock()
        self._h, self._file, self._first, self._size = 0, "a", None, 0
        self._made: set[str] = set()

    def _add(self, what: dict, empties: bool = False) -> None:
        self._h += 1
        data = _json({"h": self._h, **what})
        self._size += len(data)
        with self._lock:
            self._coming.append((self._file, empties, data))

    def told(self, line: dict) -> None:
        at, empties = line["monotonic_ms"], False
        if self._first is not None and (at - self._first >= ROTATE_MS or self._size >= MOST_OF_ONE):
            self._file, self._first, self._size, empties = "b" if self._file == "a" else "a", None, 0, True
        if self._first is None:
            self._first = at
        self._add({"line": {name: value for name, value in line.items() if name not in ("sequence", "event_id")}}, empties)

    def summed(self) -> None:
        self._add({"summed": True})

    def away(self) -> None:
        self._add({"away": True})

    def flush(self) -> None:
        """What there is to add is added; with nothing to add the current file is still touched, so that it is seen to be alive."""
        with self._lock:
            coming, self._coming = self._coming, []
        whole: list[list] = []
        for file, empties, data in coming:      # one call to the system for each file, not for each line
            if whole and whole[-1][0] == file and not empties:
                whole[-1][2].append(data)
            else:
                whole.append([file, empties, [data]])
        try:
            for file, empties, parts in whole:
                self._folder.mkdir(parents=True, exist_ok=True, mode=0o700)
                fd = os.open(self._folder / f"{self._stem}{file}.ndjson", os.O_WRONLY | os.O_CREAT | os.O_APPEND | os.O_NOFOLLOW | (os.O_TRUNC if empties else 0), 0o600)
                try:
                    os.write(fd, b"".join(parts))
                finally:
                    os.close(fd)
                self._made.add(file)
            if not coming and self._made:
                os.utime(self._folder / f"{self._stem}{self._file}.ndjson")
        except OSError:
            pass            # it costs these, and never the game or the trace

    def remove(self) -> None:
        with self._lock:
            self._coming = []
        for file in ("a", "b"):
            with contextlib.suppress(OSError):
                os.unlink(self._folder / f"{self._stem}{file}.ndjson")


# ---------------------------------------------------------------------------- reading

_OF_A_LINE = ("event", "monotonic_ms", "session_id", "process_id", "device_role")


def _entries(text: str) -> list[dict]:
    found = []
    for raw in text.splitlines():
        try:
            entry = json.loads(raw)
            line = entry.get("line")
            if type(entry["h"]) is int and (entry.get("summed") or entry.get("away") or all(name in line for name in _OF_A_LINE) and isinstance(line["details"], dict)
                                            and type(line["monotonic_ms"]) in (int, float) and isinstance(line["event"], str)):
                found.append(entry)
        except (ValueError, KeyError, TypeError, AttributeError, RecursionError):
            pass            # a torn end is what a killed process leaves
    return found


def _key(line: dict) -> str:
    """Of the same line, whether it is in the trace or held: `times` and `ms` are added to it as it is written."""
    details = {name: value for name, value in line["details"].items() if name not in ("times", "ms")}
    return json.dumps([line["event"], line["monotonic_ms"], line.get("action"), line.get("request_id"), details], sort_keys=True)


def _kind(line: dict) -> tuple:
    details = line["details"]
    return line["event"], details.get("do") or details.get("what"), details.get("code")


def _not_written(told: list[tuple[int, dict]], written: list[dict]) -> list[tuple[int, dict]]:
    have = Counter(_key(line) for line in written)
    counted: set[int] = set()
    for line in written:            # a line that says `times` stands for so many refusals that were told: those before it are counted
        times = line["details"].get("times")
        if type(times) is int and times > 1:
            before = [h for h, each in told if each["monotonic_ms"] < line["monotonic_ms"] and h not in counted and _kind(each) == _kind(line)]
            counted.update(before[-(times - 1):])
    left = []
    for h, line in told:
        key = _key(line)
        if have[key]:
            have[key] -= 1
        elif h not in counted:
            left.append((h, line))
    return left


def _summed(lines: list[dict]) -> dict | None:
    """One `health` of what was told after the last one that was made."""
    samples = [line for line in lines if line["event"] == "sample"]
    did, answered, sent, last = Counter(), [], {}, None
    for line in lines:
        event, do, action = line["event"], line["details"].get("do"), line.get("action")
        if event in ("input", "acted") and isinstance(do, str):
            did[do] += 1
            last = line
        if event == "input" and type(action) is int:
            sent[action] = line["monotonic_ms"]
        elif event == "confirmed" and action in sent:
            answered.append(round(line["monotonic_ms"] - sent.pop(action), 1))
    return keep.health(samples, dict(did), answered, last)


def taken_in(traces: list[str], files: list[tuple[str, str, float]], now: float | None = None) -> dict[str, str]:
    """
    `files`: of each held file its name, its text and when it was last changed. By role and process (`headset-<id>`) the lines to read with
    the traces, for each that left its files behind. `now` None: all of them are.
    """
    owners: dict[tuple, list[tuple[str, float]]] = {}
    for name, text, changed in files:
        if found := NAME.fullmatch(name):
            owners.setdefault(found.groups(), []).append((text, changed))
    written: dict[tuple, list[dict]] = {}
    for text in traces:
        for raw in text.splitlines():
            try:
                line = json.loads(raw)
                if isinstance(line["details"], dict) and type(line["sequence"]) is int and type(line["monotonic_ms"]) in (int, float) and isinstance(line["event"], str):
                    written.setdefault((line["session_id"], line["process_id"]), []).append(line)
            except (ValueError, KeyError, TypeError, RecursionError):
                pass
    out: dict[str, str] = {}
    for (game, role, process), its in owners.items():
        if now is not None and now - max(changed for _, changed in its) < LEFT_AFTER:
            continue
        entries = sorted((entry for text, _ in its for entry in _entries(text)), key=lambda entry: entry["h"])
        told = [(entry["h"], entry["line"]) for entry in entries if "line" in entry and (entry["line"]["session_id"], entry["line"]["process_id"]) == (game, process)]
        theirs = written.get((game, process), [])
        every = [line for _, line in told] + theirs
        if not every:
            continue
        lines = [line for _, line in _not_written(told, theirs)]
        since = max((entry["h"] for entry in entries if entry.get("summed")), default=0)
        if health := _summed([line for h, line in told if h > since]):
            lines.append(health)
        last = max(every, key=lambda line: line["monotonic_ms"])
        away = bool(entries) and bool(entries[-1].get("away"))
        lines.append({**{name: value for name, value in last.items() if name not in ("action", "request_id", "attempt")},
                      "category": "session", "event": "unclosed", "severity": "warning", "details": {"code": "away"} if away else {}})
        first = max((line["sequence"] for line in theirs), default=0) + 1
        out[f"{role}-{process}"] = "".join(_json({**line, "sequence": n, "event_id": f"{game}-{process}-{n}"}).decode()
                                           for n, line in enumerate(sorted(lines, key=lambda line: line["monotonic_ms"]), first))
    return out


def of_folder(folder: Path, names: list[str], read: Callable[[Path, str], bytes | None], traces: list[str]) -> dict[str, str]:
    """`taken_in` of those of the folder that are held files, as the time is now."""
    files = []
    for name in names:
        if NAME.fullmatch(name) is None or (raw := read(folder, name)) is None:
            continue
        with contextlib.suppress(OSError):
            files.append((name, raw.decode("utf-8", errors="replace"), os.stat(folder / name, follow_symlinks=False).st_mtime))
    return taken_in(traces, files, time.time())
