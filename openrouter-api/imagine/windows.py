"""Bounded 60 s / 15 s rolling context windows around feedback markers (#307).

Only already-sanitized routine trace events enter this buffer. Overlapping marker spans share
one deduplicated event stream while preserving every marker's own ID and interval.
"""

from __future__ import annotations

import datetime
import json
import logging
import os
import re
import stat
import time
from collections import deque
from collections.abc import Callable
from pathlib import Path
from typing import NamedTuple

from . import retention

log = logging.getLogger("imagine.hosted")

BEFORE_MS, AFTER_MS = 60_000.0, 15_000.0
MOST_EVENTS, MOST_BUFFER_BYTES = 4096, 2_000_000
_ID = re.compile(r"[0-9a-f]{16}")
_MARKER_ID = re.compile(r"[A-Za-z0-9_-]{1,64}")


class _Buffered(NamedTuple):
    session_id: str
    event: str
    event_id: str
    monotonic_ms: float
    data: bytes


class _OpenMarker:
    def __init__(self, marker_id: str, session_id: str, marked_ms: float, start_ms: float, end_ms: float, revision: int | None, request_id: str | None):
        self.marker_id = marker_id
        self.session_id = session_id
        self.marked_ms = marked_ms
        self.start_ms = start_ms
        self.end_ms = end_ms
        self.revision = revision
        self.request_id = request_id
        self.covered_until_ms = marked_ms
        self.dropped = 0


class MarkerWindows:
    """Called strictly on the trace writer thread so marker persistence never stalls the game loop."""

    def __init__(self, data: Path, now: Callable[[], float], utc: Callable[[], float] = time.time):
        self._data = data
        self._folder = data / "feedback"
        self._now = now
        self._utc = utc
        self._rings: dict[str, deque[_Buffered]] = {}
        self._ring_bytes: dict[str, int] = {}
        self._open: dict[str, list[_OpenMarker]] = {}
        self._written_ids: dict[str, set[str]] = {}
        self._dropped_samples: dict[str, int] = {}
        self._dropped_events: dict[str, int] = {}
        self._warned = False

    def observe(self, session_id: str, event: str, event_id: str, monotonic_ms: float, line: bytes) -> None:
        ring = self._rings.setdefault(session_id, deque())
        ring.append(_Buffered(session_id, event, event_id, monotonic_ms, line))
        self._ring_bytes[session_id] = self._ring_bytes.get(session_id, 0) + len(line)
        self._trim(session_id, monotonic_ms)
        if active := self._open.get(session_id):
            self._close_due(session_id, monotonic_ms)
            active = self._open.get(session_id)
            if active:
                start = min(marker.start_ms for marker in active)
                end = max(marker.end_ms for marker in active)
                if start <= monotonic_ms <= end:
                    self._write_events(session_id, [_Buffered(session_id, event, event_id, monotonic_ms, line)])
                for marker in active:
                    if monotonic_ms <= marker.end_ms and monotonic_ms > marker.covered_until_ms:
                        marker.covered_until_ms = monotonic_ms
        if len(self._rings) > 8:
            for old in list(self._rings):
                if old != session_id and not self._open.get(old):
                    self._rings.pop(old, None)
                    self._ring_bytes.pop(old, None)
                    break

    def mark(self, session_id: str, marker_id: str, *, at_ms: float | None = None, revision: int | None = None, request_id: str | None = None) -> bool:
        if _ID.fullmatch(session_id) is None or _MARKER_ID.fullmatch(marker_id) is None:
            return False
        if request_id is not None and _ID.fullmatch(request_id) is None:
            request_id = None
        if revision is not None and (type(revision) is not int or revision < 0):
            revision = None
        marked_ms = round(self._now() * 1000, 1) if at_ms is None else round(float(at_ms), 1)
        start_ms = max(0.0, round(marked_ms - BEFORE_MS, 1))
        end_ms = round(marked_ms + AFTER_MS, 1)
        self._close_due(session_id, marked_ms)
        marker = _OpenMarker(marker_id, session_id, marked_ms, start_ms, end_ms, revision, request_id)
        marker.dropped = self._dropped_samples.get(session_id, 0) + self._dropped_events.get(session_id, 0)
        self._open.setdefault(session_id, []).append(marker)
        header = {
            "kind": "marker",
            "schema_version": 1,
            "session_id": session_id,
            "marker_id": marker_id,
            "timestamp_utc": datetime.datetime.fromtimestamp(self._utc(), datetime.UTC).isoformat(timespec="milliseconds").replace("+00:00", "Z"),
            "marked_ms": marked_ms,
            "start_ms": start_ms,
            "end_ms": end_ms,
            "revision": revision,
            "request_id": request_id,
            "dropped_before": marker.dropped,
        }
        prior = [item for item in self._rings.get(session_id, ()) if start_ms <= item.monotonic_ms <= end_ms]
        ok = self._append(session_id, [json.dumps(header, separators=(",", ":")).encode() + b"\n"])
        if prior:
            ok = self._write_events(session_id, prior) and ok
        return ok

    def tick(self, now_ms: float | None = None) -> None:
        current = round(self._now() * 1000, 1) if now_ms is None else round(float(now_ms), 1)
        for session_id in list(self._open):
            self._close_due(session_id, current)

    def close(self, now_ms: float | None = None) -> None:
        """Finalize open spans on normal shutdown, marking any unfinished trailing window truncated."""
        current = round(self._now() * 1000, 1) if now_ms is None else round(float(now_ms), 1)
        for session_id in list(self._open):
            markers = self._open.pop(session_id)
            for marker in markers:
                self._write_end(marker, min(current, marker.end_ms), truncated=current < marker.end_ms)
            self._written_ids.pop(session_id, None)

    def _close_due(self, session_id: str, now_ms: float) -> None:
        markers = self._open.get(session_id)
        if not markers:
            return
        remaining: list[_OpenMarker] = []
        for marker in markers:
            if now_ms >= marker.end_ms:
                self._write_end(marker, marker.end_ms, truncated=False)
            else:
                remaining.append(marker)
        if remaining:
            self._open[session_id] = remaining
        else:
            self._open.pop(session_id, None)
            self._written_ids.pop(session_id, None)

    def _write_end(self, marker: _OpenMarker, covered_until_ms: float, *, truncated: bool) -> None:
        dropped = (self._dropped_samples.get(marker.session_id, 0) + self._dropped_events.get(marker.session_id, 0)) - marker.dropped
        record = {
            "kind": "marker_end",
            "schema_version": 1,
            "session_id": marker.session_id,
            "marker_id": marker.marker_id,
            "start_ms": marker.start_ms,
            "end_ms": marker.end_ms,
            "covered_until_ms": round(max(marker.covered_until_ms, covered_until_ms), 1),
            "truncated": truncated,
            "dropped": max(0, dropped),
        }
        self._append(marker.session_id, [json.dumps(record, separators=(",", ":")).encode() + b"\n"])

    def _write_events(self, session_id: str, items: list[_Buffered]) -> bool:
        written = self._written_ids.setdefault(session_id, set())
        fresh = [item for item in items if item.event_id not in written]
        if not fresh:
            return True
        ok = self._append(session_id, [item.data for item in fresh])
        if ok:
            written.update(item.event_id for item in fresh)
        return ok

    def _trim(self, session_id: str, now_ms: float) -> None:
        ring = self._rings[session_id]
        cutoff = now_ms - BEFORE_MS
        while ring and ring[0].monotonic_ms < cutoff:
            old = ring.popleft()
            self._ring_bytes[session_id] -= len(old.data)
        while len(ring) > MOST_EVENTS or self._ring_bytes[session_id] > MOST_BUFFER_BYTES:
            sample_index = next((idx for idx, item in enumerate(ring) if item.event == "sample"), None)
            if sample_index is not None:
                removed = ring[sample_index]
                del ring[sample_index]
                self._dropped_samples[session_id] = self._dropped_samples.get(session_id, 0) + 1
            else:
                removed = ring.popleft()
                self._dropped_events[session_id] = self._dropped_events.get(session_id, 0) + 1
            self._ring_bytes[session_id] -= len(removed.data)

    def _append(self, session_id: str, lines: list[bytes]) -> bool:
        payload = b"".join(lines)
        if not payload:
            return True
        try:
            self._folder.mkdir(parents=True, exist_ok=True, mode=0o700)
            path = self._folder / f"markers-{session_id}.ndjson"
            if not path.exists():
                retention.prune(self._data, keep=session_id, most_sessions=retention.MOST_SESSIONS, most_bytes=retention.MOST_BYTES, reserve=retention.MOST_OF_ONE)
            dir_fd = os.open(self._folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
            try:
                target = os.open(f"markers-{session_id}.ndjson", os.O_RDWR | os.O_CREAT | os.O_APPEND | os.O_NOFOLLOW, 0o600, dir_fd=dir_fd)
                try:
                    about = os.fstat(target)
                    if not stat.S_ISREG(about.st_mode) or about.st_nlink != 1:
                        return False
                    torn = retention.is_torn_tail(target, about.st_size)
                    needed = len(payload) + (1 if torn else 0)
                    if about.st_size + needed > retention.MOST_OF_ONE:
                        return False
                    if torn and os.write(target, b"\n") != 1:
                        raise OSError("short marker newline")
                    if os.write(target, payload) != len(payload):
                        raise OSError("short marker write")
                finally:
                    os.close(target)
            finally:
                os.close(dir_fd)
            return True
        except OSError as exc:
            if not self._warned:
                self._warned = True
                log.warning("a marker window could not be written: %s", type(exc).__name__)
            return False


def order(line: dict) -> tuple:
    """Where a line stands among those of its process. Since version 2 a line that was held is written late, and its number is that of the writing."""
    at = line.get("monotonic_ms") if line.get("schema_version") == 2 else None
    return (at if isinstance(at, (int, float)) else 0, line.get("sequence", 0))


def coalesce_spans(spans: list[tuple[float, float]]) -> list[list[float]]:
    """Merge overlapping or touching [start_ms, end_ms] spans into sorted intervals."""
    merged: list[list[float]] = []
    for start, end in sorted(spans):
        if merged and start <= merged[-1][1]:
            merged[-1][1] = max(merged[-1][1], end)
        else:
            merged.append([start, end])
    return merged


def read_markers(path: Path) -> dict:
    """Recover markers, coalesced spans and deduplicated events from a marker file, tolerating a torn tail."""
    records, unreadable = retention.read_ndjson(path)
    return {**recovered(records), "unreadable": unreadable}


def recovered(records: list[dict]) -> dict:
    """The same of records that have been read already."""
    markers: dict[str, dict] = {}
    events: dict[str, dict] = {}
    for record in records:
        kind = record.get("kind")
        if kind == "marker" and isinstance(record.get("marker_id"), str):
            marker_id = record["marker_id"]
            markers[marker_id] = {
                "marker_id": marker_id,
                "session_id": record.get("session_id"),
                "marked_ms": record.get("marked_ms"),
                "start_ms": record.get("start_ms"),
                "end_ms": record.get("end_ms"),
                "covered_until_ms": record.get("marked_ms"),
                "revision": record.get("revision"),
                "request_id": record.get("request_id"),
                "dropped": record.get("dropped_before", 0),
                "truncated": True,      # until a marker_end proves the span completed
            }
        elif kind == "marker_end" and record.get("marker_id") in markers:
            marker = markers[record["marker_id"]]
            marker["covered_until_ms"] = record.get("covered_until_ms", marker["covered_until_ms"])
            marker["truncated"] = bool(record.get("truncated", True))
            marker["dropped"] = marker["dropped"] + int(record.get("dropped", 0))
        elif isinstance(record.get("event_id"), str) and isinstance(record.get("monotonic_ms"), (int, float)):
            events.setdefault(record["event_id"], record)
    ordered_events = sorted(events.values(), key=lambda item: (item.get("session_id", ""), item.get("process_id", ""), order(item)))
    spans = coalesce_spans([(m["start_ms"], m["end_ms"]) for m in markers.values() if isinstance(m["start_ms"], (int, float)) and isinstance(m["end_ms"], (int, float))])
    return {"markers": list(markers.values()), "spans": spans, "events": ordered_events}
