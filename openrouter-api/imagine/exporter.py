"""Atomic, consented diagnostic archive export without cables or developer tools (#309).

Defaults to redacted export. Research text and free-text feedback notes are excluded unless
explicitly selected. Staged archives are verified before replacing any previous copy, and
symlinks, path escapes, saves, raw audio and unrelated files are never read or packaged.
"""

from __future__ import annotations

import datetime
import errno
import hashlib
import json
import math
import os
import re
import shutil
import stat
import tempfile
import zipfile
from collections import Counter
from pathlib import Path

from . import private, retention

_ID = re.compile(r"[0-9a-f]{16}")
_CODE = re.compile(r"[a-z0-9_]{1,24}")
_DATE = re.compile(r"[0-9]{8}")
_PRESSURE = {f"{category}_{measure}" for category in ("ordered", "presence", "motion") for measure in ("bytes", "ms")}
_TRACE_FILE = re.compile(r"trace-([0-9a-f]{16})-(headset|host|service)-[0-9a-f]{16}\.ndjson")
_ARCHIVE = re.compile(r"ImagineVR-Feedback-[0-9a-f]{16}-[0-9]{8}\.zip")
_USAGE_KEYS = ("requests", "in", "out", "confirmed", "calculated", "estimated", "unpriced")
_USAGE_TOP_KEYS = ("unresolved_at_most", "ceiling", "left")
_TRACE_KEYS = {
    "schema_version", "build_id", "session_id", "device_role", "process_id", "sequence", "event_id",
    "timestamp_utc", "monotonic_ms", "epoch", "world_generation", "revision", "action", "request_id",
    "attempt", "object_id", "category", "event", "severity", "details",
}
_MARKER_KEYS = {
    "kind", "schema_version", "session_id", "marker_id", "timestamp_utc", "marked_ms",
    "start_ms", "end_ms", "covered_until_ms", "revision", "request_id", "dropped_before",
    "dropped", "truncated",
} | _TRACE_KEYS
_RESEARCH_KEYS = {"schema_version", "session_id", "device_role", "epoch", "grant_version", "monotonic_ms", "request_id", "event", "text"}
_FEEDBACK_KEYS = {"schema_version", "session_id", "event_id", "marker_id", "source", "timestamp_utc", "monotonic_ms", "category", "rating", "request_id", "revision"}
_MIN_FREE = 1_048_576


def _open_dir(folder: Path) -> int | None:
    try:
        return os.open(folder, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
    except OSError:
        return None


def _read_regular(folder: Path, filename: str) -> bytes | None:
    dir_fd = _open_dir(folder)
    if dir_fd is None:
        return None
    try:
        fd = os.open(filename, os.O_RDONLY | os.O_NOFOLLOW, dir_fd=dir_fd)
        try:
            about = os.fstat(fd)
            if not stat.S_ISREG(about.st_mode) or about.st_nlink != 1:
                return None
            chunks: list[bytes] = []
            read_so_far = 0
            while read_so_far <= retention.MOST_OF_ONE:
                chunk = os.read(fd, 65536)
                if not chunk:
                    break
                chunks.append(chunk)
                read_so_far += len(chunk)
            if read_so_far > retention.MOST_OF_ONE:
                return None
            return b"".join(chunks)
        finally:
            os.close(fd)
    except OSError:
        return None
    finally:
        os.close(dir_fd)


def _discover(data: Path, session_id: str) -> dict:
    traces: list[tuple[str, str, int]] = []
    dir_fd = _open_dir(data / "trace")
    if dir_fd is not None:
        try:
            with os.scandir(dir_fd) as entries:
                for entry in entries:
                    match = _TRACE_FILE.fullmatch(entry.name)
                    if match is None or match[1] != session_id:
                        continue
                    try:
                        about = entry.stat(follow_symlinks=False)
                    except OSError:
                        continue
                    if stat.S_ISREG(about.st_mode) and about.st_nlink == 1:
                        traces.append((match[2], entry.name, about.st_size))
        finally:
            os.close(dir_fd)

    def single(folder_name: str, filename: str) -> int | None:
        fd = _open_dir(data / folder_name)
        if fd is None:
            return None
        try:
            about = os.stat(filename, dir_fd=fd, follow_symlinks=False)
            return about.st_size if stat.S_ISREG(about.st_mode) and about.st_nlink == 1 else None
        except OSError:
            return None
        finally:
            os.close(fd)

    return {
        "traces": sorted(traces),
        "markers": single("feedback", f"markers-{session_id}.ndjson"),
        "notes": single("feedback", f"notes-{session_id}.ndjson"),
        "research": single("research", f"research-{session_id}.ndjson"),
    }


def _clean_details(details) -> dict:
    if not isinstance(details, dict):
        return {}
    clean = {}
    for key, value in details.items():
        if not isinstance(key, str) or _CODE.fullmatch(key) is None:
            continue
        if value is None or type(value) is bool:
            clean[key] = value
        elif type(value) in (int, float) and math.isfinite(value):
            clean[key] = value
        elif isinstance(value, str) and (_CODE.fullmatch(value) or (key == "to" and _ID.fullmatch(value))):
            clean[key] = value
        elif key in ("headset_queue", "world_queue") and isinstance(value, dict) and set(value) == _PRESSURE and all(type(v) in (int, float) and math.isfinite(v) and v >= 0 for v in value.values()):
            clean[key] = dict(value)
    return clean


def _parse_lines(raw: bytes, allowed_keys: set[str], text_key: str | None = None, *, sanitize_details: bool = False) -> tuple[list[dict], int]:
    rows: list[dict] = []
    unreadable = 0
    for line in raw.decode("utf-8", errors="replace").splitlines():
        if not line.strip():
            continue
        try:
            item = json.loads(line)
        except (ValueError, RecursionError):
            unreadable += 1
            continue
        if not isinstance(item, dict):
            unreadable += 1
            continue
        clean = {}
        for key, value in item.items():
            if key not in allowed_keys:
                continue
            if key in ("session_id", "process_id", "request_id"):
                if not isinstance(value, str) or _ID.fullmatch(value) is None:
                    continue
            if key == "details" and sanitize_details:
                clean[key] = _clean_details(value)
                continue
            clean[key] = value
        if text_key is not None and isinstance(item.get(text_key), str):
            clean[text_key] = private.redacted(item[text_key])[:1200]
        rows.append(clean)
    return rows, unreadable


def _ndjson_bytes(rows: list[dict]) -> bytes:
    return "".join(json.dumps(row, separators=(",", ":"), sort_keys=True) + "\n" for row in rows).encode("utf-8")


def _export_mode(include_research: bool, include_notes: bool) -> str:
    if include_research and include_notes:
        return "research_and_notes"
    if include_research:
        return "research"
    if include_notes:
        return "notes"
    return "redacted"


def preview(data: Path, session_id: str, *, include_research: bool = False, include_notes: bool = False) -> dict:
    if not isinstance(session_id, str) or _ID.fullmatch(session_id) is None:
        raise ValueError("bad_session")
    found = _discover(data, session_id)
    roles = Counter(role for role, _, _ in found["traces"])
    included = ["README.txt", "summary.txt", "manifest.json", "timeline.json", "performance.json", "usage.json", "feedback.json"]
    included += [f"diagnostics/{role}/{name}" for role, name, _ in found["traces"]]
    estimated = sum(size for _, _, size in found["traces"])
    if found["markers"] is not None:
        included.append(f"diagnostics/markers/markers-{session_id}.ndjson")
        estimated += found["markers"]
    if found["notes"] is not None:
        estimated += found["notes"]
    excluded = ["raw_audio", "camera_frames", "saves", "credentials", "pairing_invitations", "unrelated_folders"]
    if include_research and found["research"] is not None:
        included.append(f"research/research-{session_id}.ndjson")
        estimated += found["research"]
    else:
        excluded.append("research_transcripts")
    if not include_notes:
        excluded.append("feedback_notes")
    return {
        "session_id": session_id,
        "export_mode": _export_mode(include_research, include_notes),
        "mac_only": roles["headset"] == 0,
        "sources": {"service": roles["service"], "host": roles["host"], "headset": roles["headset"]},
        "included_files": included,
        "excluded_categories": excluded,
        "estimated_bytes": estimated,
        "research_available": found["research"] is not None,
    }


def _clean_usage(usage: dict | None) -> dict:
    if not isinstance(usage, dict):
        return {"available": False}
    session = usage.get("session") if isinstance(usage.get("session"), dict) else usage
    out = {key: session[key] for key in _USAGE_KEYS if key in session and (session[key] is None or type(session[key]) in (int, float))}
    for key in _USAGE_TOP_KEYS:
        if key in usage and (usage[key] is None or type(usage[key]) in (int, float)):
            out[key] = usage[key]
    return {"available": True, **out} if out else {"available": False}


def _process_coverage(events: list[dict]) -> list[dict]:
    grouped: dict[str, list[dict]] = {}
    for event in events:
        proc = event.get("process_id")
        if isinstance(proc, str):
            grouped.setdefault(proc, []).append(event)
    coverage: list[dict] = []
    for proc, items in sorted(grouped.items()):
        items.sort(key=lambda e: e.get("sequence", 0) if type(e.get("sequence")) is int else 0)
        seqs = [e["sequence"] for e in items if type(e.get("sequence")) is int and e["sequence"] > 0]
        missing = (seqs[-1] - len(set(seqs))) if seqs else 0
        dropped: Counter = Counter()
        for item in items:
            if item.get("event") == "dropped" and isinstance(item.get("details"), dict):
                count = item["details"].get("count")
                why = item["details"].get("why")
                if type(count) is int and isinstance(why, str):
                    dropped[why] += count
        builds = sorted({str(item["build_id"])[:64] for item in items if isinstance(item.get("build_id"), str)})
        coverage.append({
            "process_id": proc,
            "role": items[0].get("device_role"),
            "events": len(items),
            "missing_sequences": max(0, missing),
            "dropped": dict(dropped),
            "builds": builds,
        })
    return coverage


def export(
    data: Path,
    session_id: str,
    *,
    include_research: bool = False,
    include_notes: bool = False,
    date: str | None = None,
    usage: dict | None = None,
    out_dir: Path | None = None,
    min_free_bytes: int | None = None,
) -> dict:
    if not isinstance(session_id, str) or _ID.fullmatch(session_id) is None:
        raise ValueError("bad_session")
    stamp = date or datetime.datetime.now(datetime.UTC).strftime("%Y%m%d")
    if _DATE.fullmatch(stamp) is None:
        raise ValueError("bad_date")

    found = _discover(data, session_id)
    dest_dir = out_dir if out_dir is not None else (data / "exports")
    dest_dir.mkdir(parents=True, exist_ok=True, mode=0o700)
    dest_fd = _open_dir(dest_dir)
    if dest_fd is None:
        raise OSError("export directory is not safe")
    os.close(dest_fd)

    info = preview(data, session_id, include_research=include_research, include_notes=include_notes)
    required = _MIN_FREE if min_free_bytes is None else min_free_bytes
    if shutil.disk_usage(dest_dir).free < max(required, info["estimated_bytes"] * 2):
        raise OSError(errno.ENOSPC, "Not enough free disk space for the diagnostic export.")

    members: dict[str, bytes] = {}
    all_events: dict[str, dict] = {}
    skipped_oversized: list[str] = []
    unreadable_total = 0

    for role, name, _ in found["traces"]:
        raw = _read_regular(data / "trace", name)
        if raw is None:
            skipped_oversized.append(f"diagnostics/{role}/{name}")
            continue
        rows, unreadable = _parse_lines(raw, _TRACE_KEYS, sanitize_details=True)
        rows = [row for row in rows if row.get("session_id") == session_id]
        unreadable_total += unreadable
        members[f"diagnostics/{role}/{name}"] = _ndjson_bytes(rows)
        for row in rows:
            eid = row.get("event_id")
            if isinstance(eid, str):
                all_events.setdefault(eid, row)

    if found["markers"] is not None:
        raw = _read_regular(data / "feedback", f"markers-{session_id}.ndjson")
        if raw is None:
            skipped_oversized.append(f"diagnostics/markers/markers-{session_id}.ndjson")
        else:
            rows, unreadable = _parse_lines(raw, _MARKER_KEYS, sanitize_details=True)
            rows = [row for row in rows if row.get("session_id") == session_id]
            unreadable_total += unreadable
            members[f"diagnostics/markers/markers-{session_id}.ndjson"] = _ndjson_bytes(rows)

    feedback_items: list[dict] = []
    if found["notes"] is not None:
        raw = _read_regular(data / "feedback", f"notes-{session_id}.ndjson")
        if raw is None:
            skipped_oversized.append("feedback.json")
        else:
            rows, unreadable = _parse_lines(raw, _FEEDBACK_KEYS | ({"note"} if include_notes else set()), text_key="note" if include_notes else None)
            unreadable_total += unreadable
            for row in rows:
                if row.get("session_id") != session_id:
                    continue
                if not include_notes:
                    row["note_excluded"] = True
                feedback_items.append(row)

    research_included = False
    if include_research and found["research"] is not None:
        raw = _read_regular(data / "research", f"research-{session_id}.ndjson")
        if raw is None:
            skipped_oversized.append(f"research/research-{session_id}.ndjson")
        else:
            rows, unreadable = _parse_lines(raw, _RESEARCH_KEYS, text_key="text")
            rows = [row for row in rows if row.get("session_id") == session_id]
            unreadable_total += unreadable
            members[f"research/research-{session_id}.ndjson"] = _ndjson_bytes(rows)
            research_included = True

    ordered = sorted(all_events.values(), key=lambda e: (e.get("session_id", ""), e.get("process_id", ""), e.get("sequence", 0) if type(e.get("sequence")) is int else 0))
    samples = [event for event in ordered if event.get("event") == "sample"]
    coverage = _process_coverage(ordered)
    usage_data = _clean_usage(usage)

    members["timeline.json"] = json.dumps({"session_id": session_id, "events": ordered, "unreadable_lines": unreadable_total}, indent=2).encode("utf-8")
    members["feedback.json"] = json.dumps({"session_id": session_id, "notes_included": include_notes, "markers": feedback_items}, indent=2).encode("utf-8")
    members["performance.json"] = json.dumps({"session_id": session_id, "samples": samples}, indent=2).encode("utf-8")
    members["usage.json"] = json.dumps(usage_data, indent=2).encode("utf-8")

    summary_lines = [
        f"ImagineVR diagnostic archive for session {session_id}",
        f"Export mode: {info['export_mode']}",
        f"Coverage: {'Mac-only (no headset trace included)' if info['mac_only'] else 'Includes headset and Mac traces'}",
        f"Sources: service={info['sources']['service']} host={info['sources']['host']} headset={info['sources']['headset']}",
        f"Events: {len(ordered)} (unreadable lines skipped: {unreadable_total})",
        f"Performance samples: {len(samples)}",
        f"Feedback markers: {len(feedback_items)} (notes included: {include_notes})",
        f"Research text included: {research_included}",
    ]
    for item in coverage:
        summary_lines.append(f"- {item['role']} {item['process_id'][:6]}: {item['events']} events, {item['missing_sequences']} missing, dropped={item['dropped']}")
    members["summary.txt"] = ("\n".join(summary_lines) + "\n").encode("utf-8")

    readme = [
        "ImagineVR Feedback Diagnostic Package",
        "",
        f"Session: {session_id}",
        f"Mode: {info['export_mode']}",
        "No raw microphone audio, camera frames, saves, credentials or pairing invitations are included.",
    ]
    if info["mac_only"]:
        readme.append("Note: This is a Mac-only export. Headset logs were not available or not included.")
    if research_included or include_notes:
        readme.append("Warning: Optional user-approved content is included. Review before sharing.")
    members["README.txt"] = ("\n".join(readme) + "\n").encode("utf-8")

    manifest = {
        "schema_version": 1,
        "session_id": session_id,
        "date": stamp,
        "export_mode": info["export_mode"],
        "mac_only": info["mac_only"],
        "consent_boundaries": {"research_included": research_included, "notes_included": include_notes},
        "sources": info["sources"],
        "coverage": coverage,
        "skipped_oversized": skipped_oversized,
        "unreadable_lines": unreadable_total,
        "excluded_categories": info["excluded_categories"],
        "files": {name: {"bytes": len(body), "sha256": hashlib.sha256(body).hexdigest()} for name, body in sorted(members.items())},
    }
    members["manifest.json"] = json.dumps(manifest, indent=2, sort_keys=True).encode("utf-8")
    payload_bytes = sum(len(body) for body in members.values())
    if shutil.disk_usage(dest_dir).free < max(required, payload_bytes + _MIN_FREE):
        raise OSError(errno.ENOSPC, "Not enough free disk space for the diagnostic export.")

    filename = f"ImagineVR-Feedback-{session_id}-{stamp}.zip"
    final_path = dest_dir / filename
    tmp_path: Path | None = None
    dest_fd = _open_dir(dest_dir)
    if dest_fd is None:
        raise OSError("export directory is not safe")
    try:
        with tempfile.NamedTemporaryFile(dir=dest_dir, prefix=".tmp-export-", suffix=".zip", delete=False) as tmp:
            tmp_path = Path(tmp.name)
            with zipfile.ZipFile(tmp, mode="w", compression=zipfile.ZIP_DEFLATED) as archive:
                for name, body in sorted(members.items()):
                    archive.writestr(name, body)
            tmp.flush()
            os.fchmod(tmp.fileno(), 0o600)
            os.fsync(tmp.fileno())
        _verify_archive(tmp_path, manifest)
        os.replace(tmp_path.name, filename, src_dir_fd=dest_fd, dst_dir_fd=dest_fd)
        tmp_path = None
    finally:
        os.close(dest_fd)
        if tmp_path is not None:
            try:
                tmp_path.unlink(missing_ok=True)
            except OSError:
                pass

    digest = hashlib.sha256()
    size = 0
    fd = _open_dir(dest_dir)
    if fd is None:
        raise OSError("export directory is not safe")
    try:
        target_fd = os.open(filename, os.O_RDONLY | os.O_NOFOLLOW, dir_fd=fd)
        try:
            while chunk := os.read(target_fd, 65536):
                digest.update(chunk)
                size += len(chunk)
        finally:
            os.close(target_fd)
    finally:
        os.close(fd)
    return {
        "ok": True,
        "filename": filename,
        "path": str(final_path),
        "bytes": size,
        "sha256": digest.hexdigest(),
        "mac_only": info["mac_only"],
        "export_mode": info["export_mode"],
        "manifest": manifest,
    }


def _verify_archive(path: Path, manifest: dict) -> None:
    with zipfile.ZipFile(path, mode="r") as archive:
        if archive.testzip() is not None:
            raise OSError("archive verification failed")
        names = set(archive.namelist())
        expected = set(manifest["files"]) | {"manifest.json"}
        if names != expected:
            raise OSError("archive contents did not match manifest")
        for member, meta in manifest["files"].items():
            body = archive.read(member)
            if len(body) != meta["bytes"] or hashlib.sha256(body).hexdigest() != meta["sha256"]:
                raise OSError(f"checksum mismatch for {member}")


def delete_export(data: Path, filename: str, *, out_dir: Path | None = None) -> bool:
    if not isinstance(filename, str) or _ARCHIVE.fullmatch(filename) is None:
        return False
    dest_dir = out_dir if out_dir is not None else (data / "exports")
    dir_fd = _open_dir(dest_dir)
    if dir_fd is None:
        return False
    try:
        about = os.stat(filename, dir_fd=dir_fd, follow_symlinks=False)
        if not stat.S_ISREG(about.st_mode):
            return False
        os.unlink(filename, dir_fd=dir_fd)
        return True
    except FileNotFoundError:
        return True
    except OSError:
        return False
    finally:
        os.close(dir_fd)
