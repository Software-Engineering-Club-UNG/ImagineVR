"""Consent and local research text for the current hosted seat (#306).

Ordinary trace files never contain these records. Each queued record is tied to the grant that
authorized its turn. Revocation drops waiting records and can never authorize work from that grant again.
"""

from __future__ import annotations

import json
import logging
import os
import re
import stat
import threading
from collections import deque
from collections.abc import Callable
from pathlib import Path
from typing import NamedTuple

from . import private, retention

log = logging.getLogger("imagine.hosted")
PENDING, MOST_TEXT, MOST_OF_ONE = 256, 1200, retention.MOST_OF_ONE
_ID = re.compile(r"[0-9a-f]{16}")
_EVENTS = ("typed", "transcript", "say", "note")


class Grant(NamedTuple):
    trace: str
    epoch: int
    version: int


class _Record(NamedTuple):
    grant: Grant
    data: bytes


class _Deletion(NamedTuple):
    trace: str
    done: Callable[[bool], None]


class Research:
    def __init__(self, data: Path, now: Callable[[], float]):
        self.folder = data / "research"
        self._now = now
        self._trace = None
        self._version = 0
        self._grant: Grant | None = None
        self._jobs: deque[_Record | _Deletion] = deque()
        self._wake = threading.Condition()
        self._thread: threading.Thread | None = None
        self._closed = False

    @property
    def state(self) -> dict:
        return {"enabled": self._grant is not None, "version": self._version}

    def follow(self, trace: str | None, epoch: int, seated: bool) -> bool:
        """Whether a change of seat, epoch or presence revoked the grant."""
        revoked = self._grant is not None and (trace != self._trace or epoch != self._grant.epoch or not seated)
        if revoked:
            self._set(None)
        if trace != self._trace:
            self._trace, self._version = trace, 0
        elif revoked:
            self._version += 1
        return revoked

    def set(self, trace: str, epoch: int, enabled: bool) -> None:
        if trace != self._trace or self._closed or enabled == (self._grant is not None):
            return
        self._version += 1
        self._set(Grant(trace, epoch, self._version) if enabled else None)

    def grant(self, trace: str | None, epoch: int) -> Grant | None:
        return self._grant if self._grant and (trace, epoch) == self._grant[:2] else None

    def _set(self, grant: Grant | None) -> None:
        with self._wake:
            self._grant = grant
            self._jobs = deque(job for job in self._jobs if isinstance(job, _Deletion))

    def write(self, grant: Grant | None, request: str, event: str, text: str) -> None:
        if grant is None or grant != self._grant or not _ID.fullmatch(request) or event not in _EVENTS or not isinstance(text, str):
            return
        text = private.redacted(text)[:MOST_TEXT].strip()
        if not text:
            return
        data = {"schema_version": 1, "session_id": grant.trace, "device_role": "service", "epoch": grant.epoch, "grant_version": grant.version,
                "monotonic_ms": round(self._now() * 1000, 1), "request_id": request, "event": event, "text": text}
        self._enqueue(_Record(grant, json.dumps(data, separators=(",", ":")).encode() + b"\n"))

    def delete(self, trace: str, done: Callable[[bool], None]) -> None:
        if trace != self._trace or not _ID.fullmatch(trace) or not self._enqueue(_Deletion(trace, done)):
            done(False)

    def _enqueue(self, job: _Record | _Deletion) -> bool:
        with self._wake:
            if self._closed or len(self._jobs) >= PENDING:
                return False
            self._jobs.append(job)
            if self._thread is None:
                self._thread = threading.Thread(target=self._writes, name="research", daemon=True)
                self._thread.start()
            self._wake.notify()
        return True

    def close(self) -> None:
        with self._wake:
            self._closed = True
            self._grant = None
            self._jobs = deque(job for job in self._jobs if isinstance(job, _Deletion))
            self._wake.notify()
        if self._thread is not None:
            self._thread.join(0.5)

    def _writes(self) -> None:
        while True:
            with self._wake:
                self._wake.wait_for(lambda: self._jobs or self._closed)
                if not self._jobs:
                    return
                job = self._jobs.popleft()
            try:
                if isinstance(job, _Deletion):
                    job.done(self._remove(job.trace))
                elif job.grant == self._grant:
                    self._append(job)
            except OSError:
                log.warning("the research history could not be written")

    def _append(self, job: _Record) -> None:
        with self._wake:
            if job.grant != self._grant:
                return
        self.folder.mkdir(mode=0o700, exist_ok=True)
        path = self.folder / f"research-{job.grant.trace}.ndjson"
        if not path.exists():
            with self._wake:
                if job.grant != self._grant:
                    return
            retention.prune(self.folder.parent, keep=job.grant.trace, most_sessions=retention.MOST_SESSIONS, most_bytes=retention.MOST_BYTES, reserve=MOST_OF_ONE)
        directory = os.open(self.folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            with self._wake:
                if job.grant != self._grant:
                    return
            target = os.open(path.name, os.O_RDWR | os.O_CREAT | os.O_APPEND | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600, dir_fd=directory)
            with os.fdopen(target, "r+b") as stream:
                found = os.fstat(target)
                with self._wake:
                    still_granted = job.grant == self._grant
                if still_granted and stat.S_ISREG(found.st_mode) and found.st_nlink == 1:
                    torn = retention.is_torn_tail(target, found.st_size)
                    payload = (b"\n" if torn else b"") + job.data
                    if found.st_size + len(payload) <= MOST_OF_ONE:
                        stream.write(payload)
        finally:
            os.close(directory)

    def _remove(self, trace: str) -> bool:
        try:
            directory = os.open(self.folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
            try:
                os.unlink(f"research-{trace}.ndjson", dir_fd=directory)
            finally:
                os.close(directory)
        except FileNotFoundError:
            return True
        except OSError:
            return False
        return True
