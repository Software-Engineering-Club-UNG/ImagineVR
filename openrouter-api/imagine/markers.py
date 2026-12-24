"""Durable feedback markers and optional notes, completely separate from generation turns (#308).

Submitting a marker or note never starts a provider call, changes prompts, alters the world or
touches player saves. Duplicate event IDs return the existing receipt (including across restarts).
"""

from __future__ import annotations

import datetime
import json
import os
import re
import stat
import threading
import time
from collections.abc import Callable
from pathlib import Path

from . import private, retention

CATEGORIES = (
    "bug",
    "performance",
    "incorrect_generation",
    "voice_recognition",
    "difficult_interaction",
    "confusing_instructions",
    "comfort",
    "idea",
    "liked",
    "other",
)
SOURCES = ("headset", "host")
MOST_NOTE = 1200
_ID = re.compile(r"[0-9a-f]{16}")
_EVENT_ID = re.compile(r"[A-Za-z0-9_-]{1,80}")
_MARKER_ID = re.compile(r"[A-Za-z0-9_-]{1,64}")


class MarkerStore:
    def __init__(self, data: Path, now: Callable[[], float], utc: Callable[[], float] = time.time):
        self._data = data
        self.folder = data / "feedback"
        self._now = now
        self._utc = utc
        self._lock = threading.Lock()
        self._loaded: dict[str, dict[str, dict]] = {}

    def _path(self, session_id: str) -> Path:
        return self.folder / f"notes-{session_id}.ndjson"

    def _entries(self, session_id: str) -> dict[str, dict]:
        if session_id in self._loaded:
            return self._loaded[session_id]
        found: dict[str, dict] = {}
        try:
            dir_fd = os.open(self.folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        except OSError:
            dir_fd = None
        if dir_fd is not None:
            try:
                fd = os.open(f"notes-{session_id}.ndjson", os.O_RDONLY | os.O_NOFOLLOW, dir_fd=dir_fd)
                try:
                    about = os.fstat(fd)
                    if stat.S_ISREG(about.st_mode) and about.st_nlink == 1:
                        chunks, total = [], 0
                        while total <= retention.MOST_OF_ONE:
                            chunk = os.read(fd, 65536)
                            if not chunk:
                                break
                            chunks.append(chunk)
                            total += len(chunk)
                        for raw in b"".join(chunks).decode("utf-8", errors="replace").splitlines():
                            if not raw.strip():
                                continue
                            try:
                                record = json.loads(raw)
                            except (ValueError, RecursionError):
                                continue
                            if not isinstance(record, dict):
                                continue
                            event_id = record.get("event_id")
                            if isinstance(event_id, str) and _EVENT_ID.fullmatch(event_id):
                                found.setdefault(event_id, record)
                finally:
                    os.close(fd)
            except OSError:
                pass
            finally:
                os.close(dir_fd)
        if len(self._loaded) >= 16:
            del self._loaded[next(iter(self._loaded))]
        self._loaded[session_id] = found
        return found

    def record(
        self,
        session_id: str,
        event_id: str,
        *,
        marker_id: str | None = None,
        category: str = "other",
        rating: int | None = None,
        note: str | None = None,
        request_id: str | None = None,
        revision: int | None = None,
        source: str = "headset",
        traces=None,
    ) -> dict:
        if not isinstance(session_id, str) or _ID.fullmatch(session_id) is None:
            raise ValueError("bad_session")
        if not isinstance(event_id, str) or _EVENT_ID.fullmatch(event_id) is None:
            raise ValueError("bad_event_id")
        if marker_id is None:
            marker_id = event_id[:64]
        if not isinstance(marker_id, str) or _MARKER_ID.fullmatch(marker_id) is None:
            raise ValueError("bad_marker_id")
        if category not in CATEGORIES:
            category = "other"
        if rating is not None and (type(rating) is not int or not 1 <= rating <= 5):
            raise ValueError("bad_rating")
        if source not in SOURCES:
            raise ValueError("bad_source")
        if request_id is not None and (not isinstance(request_id, str) or _ID.fullmatch(request_id) is None):
            request_id = None
        if revision is not None and (type(revision) is not int or revision < 0):
            revision = None
        clean_note: str | None = None
        if note is not None:
            if not isinstance(note, str):
                raise ValueError("bad_note")
            stripped = private.redacted(note)[:MOST_NOTE].strip()
            clean_note = stripped or None

        with self._lock:
            seen = self._entries(session_id)
            if event_id in seen:
                return _receipt(seen[event_id], duplicate=True)
            monotonic_ms = round(self._now() * 1000, 1)
            entry = {
                "schema_version": 1,
                "session_id": session_id,
                "event_id": event_id,
                "marker_id": marker_id,
                "source": source,
                "timestamp_utc": datetime.datetime.fromtimestamp(self._utc(), datetime.UTC).isoformat(timespec="milliseconds").replace("+00:00", "Z"),
                "monotonic_ms": monotonic_ms,
                "category": category,
                "rating": rating,
                "note": clean_note,
                "request_id": request_id,
                "revision": revision,
            }
            payload = json.dumps(entry, separators=(",", ":")).encode("utf-8") + b"\n"
            self._append(session_id, payload)
            seen[event_id] = entry

        if traces is not None:
            traces.mark(session_id, marker_id, at_ms=monotonic_ms, revision=revision, request=request_id)
        return _receipt(entry, duplicate=False)

    def list(self, session_id: str | None) -> list[dict]:
        if not isinstance(session_id, str) or _ID.fullmatch(session_id) is None:
            return []
        with self._lock:
            return [dict(item) for item in self._entries(session_id).values()]

    def _append(self, session_id: str, payload: bytes) -> None:
        self.folder.mkdir(parents=True, exist_ok=True, mode=0o700)
        path = self._path(session_id)
        if not path.exists():
            retention.prune(self._data, keep=session_id, most_sessions=retention.MOST_SESSIONS, most_bytes=retention.MOST_BYTES, reserve=1_000_000)
        dir_fd = os.open(self.folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            target = os.open(path.name, os.O_RDWR | os.O_CREAT | os.O_APPEND | os.O_NOFOLLOW, 0o600, dir_fd=dir_fd)
            try:
                about = os.fstat(target)
                if not stat.S_ISREG(about.st_mode) or about.st_nlink != 1:
                    raise OSError("not a regular feedback file")
                torn = retention.is_torn_tail(target, about.st_size)
                data = (b"\n" if torn else b"") + payload
                if about.st_size + len(data) > retention.MOST_OF_ONE:
                    raise OSError("feedback limit reached")
                if os.write(target, data) != len(data):
                    raise OSError("short feedback write")
                os.fsync(target)
            finally:
                os.close(target)
        finally:
            os.close(dir_fd)


def _receipt(entry: dict, *, duplicate: bool) -> dict:
    return {
        "ok": True,
        "duplicate": duplicate,
        "session_id": entry["session_id"],
        "event_id": entry["event_id"],
        "marker_id": entry["marker_id"],
        "category": entry["category"],
        "revision": entry["revision"],
        "request_id": entry["request_id"],
    }
