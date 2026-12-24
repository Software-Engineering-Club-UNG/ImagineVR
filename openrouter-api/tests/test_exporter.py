"""Atomic consented diagnostic archive exports, redaction, Mac-only coverage and failure safety (#309)."""

import errno
import hashlib
import json
import zipfile
from pathlib import Path

import pytest

from imagine import exporter, markers, traces
from hosting import Moved


def _write_trace(folder: Path, sid: str, role: str, proc: str, events: list[dict], *, extra: str = "") -> Path:
    folder.mkdir(parents=True, exist_ok=True)
    path = folder / f"trace-{sid}-{role}-{proc}.ndjson"
    body = "".join(json.dumps(e, separators=(",", ":")) + "\n" for e in events) + extra
    path.write_text(body, encoding="utf-8")
    return path


def _event(sid: str, role: str, proc: str, seq: int, event: str = "link", **details) -> dict:
    return {
        "schema_version": 1,
        "build_id": "1.0.0-test",
        "session_id": sid,
        "device_role": role,
        "process_id": proc,
        "sequence": seq,
        "event_id": f"{sid}-{proc}-{seq}",
        "monotonic_ms": float(seq * 100),
        "category": "health" if event == "sample" else "session",
        "event": event,
        "severity": "info",
        "details": details,
    }


def _seed_session(tmp_path: Path, sid: str, *, include_headset: bool = True) -> dict:
    secret_marker = "sk-or-test-secret-marker"
    path_marker = "/" + "Users" + "/synthetic/private.txt"
    _write_trace(tmp_path / "trace", sid, "service", "1" * 16, [
        _event(sid, "service", "1" * 16, 1, "link", what="open", leak="should be stripped"),
        _event(sid, "service", "1" * 16, 2, "sample", poses=20),
        _event(sid, "service", "1" * 16, 4, "dropped", count=1, why="busy"),   # sequence 3 missing
    ], extra='{"broken_tail":')
    _write_trace(tmp_path / "trace", sid, "host", "2" * 16, [
        _event(sid, "host", "2" * 16, 1, "acted", do="grab", code="done"),
    ])
    if include_headset:
        _write_trace(tmp_path / "trace", sid, "headset", "3" * 16, [
            _event(sid, "headset", "3" * 16, 1, "input", do="grab"),
        ])

    # Unrelated files and symlink escape attempts that must never enter the archive
    (tmp_path / "saves").mkdir(parents=True, exist_ok=True)
    (tmp_path / "saves" / "slot.json").write_text("player save marker", encoding="utf-8")
    (tmp_path / "hosted").mkdir(parents=True, exist_ok=True)
    (tmp_path / "hosted" / "host.pem").write_text("private key marker", encoding="utf-8")
    outside = tmp_path / "outside.ndjson"
    outside.write_text('{"text":"outside secret marker"}\n', encoding="utf-8")
    (tmp_path / "research").mkdir(parents=True, exist_ok=True)
    (tmp_path / "research" / f"research-{sid}.ndjson").write_text(
        json.dumps({"schema_version": 1, "session_id": sid, "device_role": "service", "epoch": 1, "grant_version": 1, "monotonic_ms": 100.0, "request_id": "a" * 16, "event": "typed", "text": f"research phrase {secret_marker} {path_marker}", "headers": {"Authorization": "Bearer bearer-secret-marker"}}) + "\n",
        encoding="utf-8",
    )

    clock = Moved()
    tracer = traces.Traces(tmp_path, "1" * 16, "1.0.0-test", clock.now)
    tracer.write(sid, "link", what="open")
    store = markers.MarkerStore(tmp_path, clock.now)
    store.record(sid, "fb-01", category="bug", rating=3, note=f"free note phrase {secret_marker} {path_marker}", revision=5, traces=tracer)
    tracer.close()
    return {"secret": secret_marker, "path": path_marker}


def test_redacted_and_consented_exports_verify_manifest_and_block_secrets(tmp_path):
    sid = "a" * 16
    bad = _seed_session(tmp_path, sid, include_headset=True)

    # Default export is redacted: excludes research text and free-text feedback notes
    info = exporter.preview(tmp_path, sid)
    assert info["export_mode"] == "redacted" and info["mac_only"] is False and info["research_available"] is True
    assert "research_transcripts" in info["excluded_categories"] and "feedback_notes" in info["excluded_categories"]

    redacted = exporter.export(tmp_path, sid, date="20261224", usage={"session": {"requests": 2, "in": 120, "out": 80, "confirmed": 0.01, "calculated": 0.0, "estimated": 0.0, "unpriced": 0, "api_key": "must-not-appear"}, "unresolved_at_most": 0.0, "ceiling": 1.0, "left": 0.99})
    assert redacted["ok"] is True and redacted["export_mode"] == "redacted"
    zip_path = Path(redacted["path"])
    assert zip_path.name == f"ImagineVR-Feedback-{sid}-20261224.zip"

    with zipfile.ZipFile(zip_path) as archive:
        names = set(archive.namelist())
        assert {"README.txt", "summary.txt", "manifest.json", "timeline.json", "feedback.json", "performance.json", "usage.json"} <= names
        assert not any(name.startswith("research/") for name in names)
        usage = json.loads(archive.read("usage.json"))
        assert usage["requests"] == 2 and usage["confirmed"] == 0.01 and usage["ceiling"] == 1.0 and "api_key" not in usage
        manifest = json.loads(archive.read("manifest.json"))
        assert manifest["consent_boundaries"] == {"research_included": False, "notes_included": False}
        assert manifest["unreadable_lines"] == 1
        by_role = {row["role"]: row for row in manifest["coverage"]}
        assert by_role["service"]["missing_sequences"] == 1
        assert by_role["host"]["events"] == 1 and by_role["headset"]["events"] == 1
        for member, meta in manifest["files"].items():
            body = archive.read(member)
            assert len(body) == meta["bytes"] and hashlib.sha256(body).hexdigest() == meta["sha256"]
        joined = b"\n".join(archive.read(name) for name in names).decode("utf-8")
        for forbidden in ("should be stripped", "research phrase", "free note phrase", "player save marker", "private key marker", "bearer-secret-marker", "must-not-appear", bad["secret"], bad["path"]):
            assert forbidden not in joined

    # Consented export includes sanitized research text and redacted note only when selected
    full = exporter.export(tmp_path, sid, include_research=True, include_notes=True, date="20261224")
    with zipfile.ZipFile(full["path"]) as archive:
        assert f"research/research-{sid}.ndjson" in archive.namelist()
        research_body = archive.read(f"research/research-{sid}.ndjson").decode("utf-8")
        feedback_body = archive.read("feedback.json").decode("utf-8")
        assert "research phrase" in research_body and "free note phrase" in feedback_body
        for forbidden in ("bearer-secret-marker", "Authorization", bad["secret"], bad["path"]):
            assert forbidden not in research_body and forbidden not in feedback_body


def test_mac_only_export_symlink_refusal_atomic_failure_and_delete(tmp_path, monkeypatch):
    sid = "b" * 16
    _seed_session(tmp_path, sid, include_headset=False)
    # Replace research file with a symlink pointing outside; exporter must ignore it
    outside = tmp_path / "outside.ndjson"
    research_path = tmp_path / "research" / f"research-{sid}.ndjson"
    research_path.unlink()
    research_path.symlink_to(outside)

    result = exporter.export(tmp_path, sid, include_research=True, date="20261224")
    assert result["mac_only"] is True
    with zipfile.ZipFile(result["path"]) as archive:
        assert "Mac-only" in archive.read("README.txt").decode("utf-8")
        assert not any(name.startswith("research/") for name in archive.namelist())
        assert "outside secret marker" not in archive.read("manifest.json").decode("utf-8")

    # Failure / low disk leaves previous archive intact and leaves no .tmp-export-* behind
    archive_path = Path(result["path"])
    before = archive_path.read_bytes()
    with pytest.raises(OSError) as exc:
        exporter.export(tmp_path, sid, date="20261224", min_free_bytes=10**18)
    assert exc.value.errno == errno.ENOSPC
    assert archive_path.read_bytes() == before
    assert not list((tmp_path / "exports").glob(".tmp-export-*"))

    def broken_verify(_path, _manifest):
        raise OSError("simulated verify failure")

    monkeypatch.setattr(exporter, "_verify_archive", broken_verify)
    with pytest.raises(OSError):
        exporter.export(tmp_path, sid, date="20261224")
    assert archive_path.read_bytes() == before
    assert not list((tmp_path / "exports").glob(".tmp-export-*"))

    # Path escapes refused on delete; valid archive deletes cleanly
    assert not exporter.delete_export(tmp_path, "../saves/slot.json")
    assert exporter.delete_export(tmp_path, archive_path.name)
    assert not archive_path.exists()
    assert (tmp_path / "saves" / "slot.json").exists()
