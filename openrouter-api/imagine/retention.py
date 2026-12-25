"""Shared diagnostic retention, deletion and torn-tail helpers (#307).

Only strictly matched session files inside known diagnostic subfolders are ever counted or removed.
Symlinks, user-exported archives and player saves are never touched.
"""

from __future__ import annotations

import json
import os
import re
import stat
from pathlib import Path

MOST_SESSIONS, MOST_BYTES, MOST_OF_ONE = 20, 250_000_000, 50_000_000
_ID = re.compile(r"[0-9a-f]{16}")
_DIAGNOSTICS = (
    ("trace", re.compile(r"trace-([0-9a-f]{16})-(?:headset|host|service)-[0-9a-f]{16}\.ndjson")),
    ("trace", re.compile(r"held-([0-9a-f]{16})-(?:headset|host|service)-[0-9a-f]{16}-[ab]\.ndjson")),       # what a killed process leaves (#323)
    ("research", re.compile(r"research-([0-9a-f]{16})\.ndjson")),
    ("feedback", re.compile(r"(?:markers|notes)-([0-9a-f]{16})\.ndjson")),
    ("notes", re.compile(r"notes-([0-9a-f]{16})\.(?:json|md)")),                                            # the page about it (#324)
)


def _open_dir(folder: Path) -> int | None:
    try:
        return os.open(folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    except OSError:
        return None


def read_regular(folder: Path, name: str, most: int = MOST_OF_ONE, tail: int = 0) -> bytes | None:
    """A plain file of that folder and of no other, or None: there is none, it is something else, or it is longer than `most`.
    `tail`: only so much of its beginning and of its end, whatever its length."""
    dir_fd = _open_dir(folder)
    if dir_fd is None:
        return None
    try:
        fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=dir_fd)
        try:
            about = os.fstat(fd)
            if not stat.S_ISREG(about.st_mode) or about.st_nlink != 1:
                return None
            if tail:
                return os.pread(fd, tail, 0) + b"\n" + os.pread(fd, tail, max(about.st_size - tail, 0))
            chunks, read = [], 0
            while read <= most:
                chunk = os.read(fd, 65536)
                if not chunk:
                    return b"".join(chunks)
                chunks.append(chunk)
                read += len(chunk)
            return None
        finally:
            os.close(fd)
    except OSError:
        return None
    finally:
        os.close(dir_fd)


def session_files(data: Path) -> list[tuple[str, str, str, float, int]]:
    """(folder_name, file_name, session_id, mtime, size) for regular diagnostic files only."""
    found: list[tuple[str, str, str, float, int]] = []
    for folder_name, pattern in _DIAGNOSTICS:
        folder = data / folder_name
        dir_fd = _open_dir(folder)
        if dir_fd is None:
            continue
        try:
            with os.scandir(dir_fd) as entries:
                for entry in entries:
                    match = pattern.fullmatch(entry.name)
                    if match is None:
                        continue
                    try:
                        about = entry.stat(follow_symlinks=False)
                    except OSError:
                        continue
                    if stat.S_ISREG(about.st_mode):
                        found.append((folder_name, entry.name, match[1], about.st_mtime, about.st_size))
        except OSError:
            continue
        finally:
            os.close(dir_fd)
    return found


def total_bytes(data: Path) -> int:
    """Bytes currently held across all diagnostic session files."""
    return sum(item[4] for item in session_files(data))


def prune(data: Path, *, keep: str | None = None, most_sessions: int = MOST_SESSIONS, most_bytes: int = MOST_BYTES, reserve: int = 0) -> list[str]:
    """Remove oldest diagnostic sessions whole across trace, research and feedback windows."""
    games: dict[str, list[tuple[str, str, float, int]]] = {}
    for folder_name, name, session_id, mtime, size in session_files(data):
        games.setdefault(session_id, []).append((folder_name, name, mtime, size))
    kept_bytes = sum(item[3] for item in games.pop(keep, ())) if keep is not None else 0
    old = sorted(games.items(), key=lambda pair: max(item[2] for item in pair[1]))
    size = kept_bytes + sum(item[3] for _, items in old for item in items)
    limit = most_sessions if keep is None else max(0, most_sessions - 1)
    budget = most_bytes - reserve
    removed: list[str] = []
    while old and (len(old) > limit or size > budget):
        session_id, items = old.pop(0)
        deleted_any = False
        for folder_name, name, _, bytes_ in items:
            dir_fd = _open_dir(data / folder_name)
            if dir_fd is None:
                continue
            try:
                os.unlink(name, dir_fd=dir_fd)
                size -= bytes_
                deleted_any = True
            except FileNotFoundError:
                size -= bytes_
            except OSError:
                pass
            finally:
                os.close(dir_fd)
        if deleted_any:
            removed.append(session_id)
    return removed


def delete_session(data: Path, session_id: str) -> bool:
    """Remove all diagnostic files belonging to one validated session ID. Exports and saves are untouched."""
    if not isinstance(session_id, str) or _ID.fullmatch(session_id) is None:
        return False
    ok = True
    for folder_name, pattern in _DIAGNOSTICS:
        dir_fd = _open_dir(data / folder_name)
        if dir_fd is None:
            continue
        try:
            with os.scandir(dir_fd) as entries:
                names = [entry.name for entry in entries if (match := pattern.fullmatch(entry.name)) and match[1] == session_id]
            for name in names:
                try:
                    about = os.stat(name, dir_fd=dir_fd, follow_symlinks=False)
                    if not stat.S_ISREG(about.st_mode):
                        ok = False
                        continue
                    os.unlink(name, dir_fd=dir_fd)
                except FileNotFoundError:
                    continue
                except OSError:
                    ok = False
        except OSError:
            ok = False
        finally:
            os.close(dir_fd)
    return ok


def is_torn_tail(fd: int, size: int) -> bool:
    """Whether a non-empty file lacks a trailing newline (requires a readable fd)."""
    if size <= 0:
        return False
    return os.pread(fd, 1, size - 1) != b"\n"


def ensure_newline(fd: int, size: int) -> int:
    """Start the next append on a clean line if a crash left a torn final record."""
    if is_torn_tail(fd, size):
        return size + os.write(fd, b"\n")
    return size


def read_ndjson(path: Path) -> tuple[list[dict], int]:
    """Read every valid JSON object line, counting torn or invalid lines without hiding earlier records."""
    records: list[dict] = []
    unreadable = 0
    for raw in path.read_text(encoding="utf-8", errors="replace").splitlines():
        if not raw.strip():
            continue
        try:
            item = json.loads(raw)
        except (ValueError, RecursionError):
            unreadable += 1
            continue
        if isinstance(item, dict):
            records.append(item)
        else:
            unreadable += 1
    return records, unreadable
