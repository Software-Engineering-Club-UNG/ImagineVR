"""Shared retention, protected exports, torn-tail recovery, marker context windows and abnormal-exit detection (#307)."""

import asyncio
import json
import os
import threading
import time
from pathlib import Path

from hosting import Moved, settles
from imagine import research, retention, service, traces, windows


def _session(n: int) -> str:
    return f"{n:016x}"


def _write_dated(path: Path, body: bytes | str, mtime: float) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    if isinstance(body, str):
        path.write_text(body, encoding="utf-8")
    else:
        path.write_bytes(body)
    os.utime(path, (mtime, mtime))


# ---------------------------------------------------------------------------- shared retention

def test_shared_retention_counts_sessions_and_bytes_across_diagnostics_only(tmp_path):
    for i in range(22):
        sid = _session(i)
        _write_dated(tmp_path / "trace" / f"trace-{sid}-service-{'a' * 16}.ndjson", "t" * 50, 1000 + i)
        if i % 2 == 0:
            _write_dated(tmp_path / "research" / f"research-{sid}.ndjson", "r" * 50, 1000 + i)
        if i == 0:
            _write_dated(tmp_path / "feedback" / f"markers-{sid}.ndjson", "m" * 50, 5000)

    # Protected items that retention must never delete
    export_file = tmp_path / "exports" / "ImagineVR-Feedback-test.zip"
    save_file = tmp_path / "saves" / "slot-1.ndjson"
    unknown_trace = tmp_path / "trace" / "trace-notes.ndjson"
    _write_dated(export_file, b"zip", 1)
    _write_dated(save_file, "save", 1)
    _write_dated(unknown_trace, "mine", 1)
    target = tmp_path / "outside.txt"
    target.write_text("keep", encoding="utf-8")
    link = tmp_path / "trace" / f"trace-{_session(99)}-service-{'a' * 16}.ndjson"
    link.symlink_to(target)

    keep = _session(200)
    _write_dated(tmp_path / "trace" / f"trace-{keep}-service-{'a' * 16}.ndjson", "k", 6000)
    removed = retention.prune(tmp_path, keep=keep, most_sessions=20, most_bytes=250_000_000, reserve=0)
    assert set(removed) == {_session(1), _session(2), _session(3)}
    assert not (tmp_path / "research" / f"research-{_session(2)}.ndjson").exists()
    assert (tmp_path / "feedback" / f"markers-{_session(0)}.ndjson").exists()
    assert (tmp_path / "trace" / f"trace-{_session(0)}-service-{'a' * 16}.ndjson").exists()
    assert export_file.exists() and save_file.exists() and unknown_trace.exists() and target.exists() and link.is_symlink()

    # Now byte cap binds before session count
    removed_bytes = retention.prune(tmp_path, keep=keep, most_sessions=20, most_bytes=1200, reserve=0)
    assert removed_bytes
    assert retention.total_bytes(tmp_path) <= 1200
    assert export_file.exists() and save_file.exists() and unknown_trace.exists()


def test_delete_session_removes_only_matching_diagnostic_files(tmp_path):
    target_id, other_id = _session(10), _session(11)
    for sid in (target_id, other_id):
        _write_dated(tmp_path / "trace" / f"trace-{sid}-service-{'b' * 16}.ndjson", "t", 10)
        _write_dated(tmp_path / "research" / f"research-{sid}.ndjson", "r", 10)
        _write_dated(tmp_path / "feedback" / f"markers-{sid}.ndjson", "m", 10)
    export_file = tmp_path / "exports" / f"research-{target_id}.ndjson"
    _write_dated(export_file, "exported", 10)

    assert not retention.delete_session(tmp_path, "../" + target_id)
    assert retention.delete_session(tmp_path, target_id)
    for folder, name in (("trace", f"trace-{target_id}-service-{'b' * 16}.ndjson"), ("research", f"research-{target_id}.ndjson"), ("feedback", f"markers-{target_id}.ndjson")):
        assert not (tmp_path / folder / name).exists()
    for folder, name in (("trace", f"trace-{other_id}-service-{'b' * 16}.ndjson"), ("research", f"research-{other_id}.ndjson"), ("feedback", f"markers-{other_id}.ndjson")):
        assert (tmp_path / folder / name).exists()
    assert export_file.exists()


def test_research_recovers_from_a_torn_tail_and_shares_retention(tmp_path, monkeypatch):
    sid, old_sid, req = _session(1), _session(2), _session(3)
    old_trace = tmp_path / "trace" / f"trace-{old_sid}-service-{'c' * 16}.ndjson"
    _write_dated(old_trace, "x" * 200, 10)
    path = tmp_path / "research" / f"research-{sid}.ndjson"
    first = json.dumps({"schema_version": 1, "session_id": sid, "event": "typed", "text": "first"}) + "\n"
    _write_dated(path, first + '{"schema_version":1,"text":"cut off', 20)

    store = research.Research(tmp_path, lambda: 1.0)
    store.follow(sid, 1, True)
    store.set(sid, 1, True)
    store.write(store.grant(sid, 1), req, "typed", "after torn tail")
    asyncio.run(settles(lambda: "after torn tail" in path.read_text(encoding="utf-8")))
    store.close()

    records, unreadable = retention.read_ndjson(path)
    assert unreadable == 1
    assert [row["text"] for row in records] == ["first", "after torn tail"]

    monkeypatch.setattr(retention, "MOST_BYTES", 500)
    monkeypatch.setattr(research, "MOST_OF_ONE", 150)
    new_sid = _session(4)
    store2 = research.Research(tmp_path, lambda: 2.0)
    store2.follow(new_sid, 1, True)
    store2.set(new_sid, 1, True)
    store2.write(store2.grant(new_sid, 1), req, "typed", "prunes old")
    asyncio.run(settles(lambda: (tmp_path / "research" / f"research-{new_sid}.ndjson").exists()))
    store2.close()
    assert not old_trace.exists()


# ---------------------------------------------------------------------------- marker windows

def test_marker_windows_capture_60s_before_and_15s_after_coalesced_and_truncated(tmp_path):
    clock = Moved()
    sid = _session(7)
    proc = "d" * 16
    tracer = traces.Traces(tmp_path, proc, "1.0.0-test", clock.now)

    # Events at 0 s (outside 60s window for marker at 100s), 50 s, 90 s
    tracer.write(sid, "link", what="open")
    clock.by(50)
    tracer.write(sid, "room", state="active")
    clock.by(40)
    tracer.write(sid, "sample", poses=30)
    clock.by(10)          # now 100 s
    tracer.mark(sid, "marker-a", revision=12, request=_session(99))
    clock.by(5)           # now 105 s -> overlapping window [45, 120]
    tracer.write(sid, "room", state="suspended", why="closed")
    tracer.mark(sid, "marker-b", revision=13)
    clock.by(12)          # now 117 s -> marker-a (ends 115) completes; marker-b (ends 120) still open
    tracer.write(sid, "room", state="active")
    tracer.close()

    marker_path = tmp_path / "feedback" / f"markers-{sid}.ndjson"
    # Inject a torn tail record simulating a crash write
    with marker_path.open("a", encoding="utf-8") as handle:
        handle.write('{"kind":"marker_end","marker_id":"torn')

    recovered = windows.read_markers(marker_path)
    assert recovered["unreadable"] == 1
    by_id = {m["marker_id"]: m for m in recovered["markers"]}
    assert set(by_id) == {"marker-a", "marker-b"}
    assert by_id["marker-a"]["truncated"] is False
    assert by_id["marker-b"]["truncated"] is True
    assert by_id["marker-a"]["revision"] == 12 and by_id["marker-a"]["request_id"] == _session(99)
    assert len(recovered["spans"]) == 1
    assert recovered["spans"][0][0] == by_id["marker-a"]["start_ms"]
    assert recovered["spans"][0][1] == by_id["marker-b"]["end_ms"]

    # Every event stored at most once; event at 0 s excluded
    ids = [event["event_id"] for event in recovered["events"]]
    assert len(ids) == len(set(ids))
    assert [event["sequence"] for event in recovered["events"] if event["event"] != "health"] == [2, 3, 4, 5]


def test_forced_termination_in_trailing_window_marks_marker_truncated(tmp_path):
    buf = windows.MarkerWindows(tmp_path, lambda: 100.0)
    sid = _session(8)
    line = json.dumps({"event_id": f"{sid}-{'e' * 16}-1", "session_id": sid, "process_id": "e" * 16, "sequence": 1, "monotonic_ms": 95_000.0, "event": "room"}).encode() + b"\n"
    buf.observe(sid, "room", f"{sid}-{'e' * 16}-1", 95_000.0, line)
    assert buf.mark(sid, "crash-marker", at_ms=100_000.0)
    # Deliberately do NOT call buf.close() to simulate forced termination within trailing 15 s
    marker_path = tmp_path / "feedback" / f"markers-{sid}.ndjson"
    recovered = windows.read_markers(marker_path)
    [marker] = recovered["markers"]
    assert marker["marker_id"] == "crash-marker" and marker["truncated"] is True
    assert len(recovered["events"]) == 1


def test_marker_buffer_sheds_samples_first_and_slow_sink_does_not_block(tmp_path, monkeypatch):
    monkeypatch.setattr(windows, "MOST_EVENTS", 5)
    buf = windows.MarkerWindows(tmp_path, lambda: 100.0)
    sid = _session(9)
    for seq in range(1, 5):
        eid = f"{sid}-{'f' * 16}-{seq}"
        line = json.dumps({"event_id": eid, "session_id": sid, "process_id": "f" * 16, "sequence": seq, "monotonic_ms": 90_000.0 + seq * 100, "event": "sample" if seq <= 2 else "room"}).encode() + b"\n"
        buf.observe(sid, "sample" if seq <= 2 else "room", eid, 90_000.0 + seq * 100, line)
    for seq in range(5, 9):
        eid = f"{sid}-{'f' * 16}-{seq}"
        line = json.dumps({"event_id": eid, "session_id": sid, "process_id": "f" * 16, "sequence": seq, "monotonic_ms": 90_000.0 + seq * 100, "event": "room"}).encode() + b"\n"
        buf.observe(sid, "room", eid, 90_000.0 + seq * 100, line)

    assert buf.mark(sid, "pressure-marker", at_ms=100_000.0)
    recovered = windows.read_markers(tmp_path / "feedback" / f"markers-{sid}.ndjson")
    assert recovered["markers"][0]["dropped"] == 3
    assert [e["sequence"] for e in recovered["events"]] == [4, 5, 6, 7, 8]

    # Slow marker writer cannot block Traces.write on caller thread
    original = windows.MarkerWindows._append
    gate = threading.Event()
    monkeypatch.setattr(windows.MarkerWindows, "_append", lambda self, *args, **kwargs: (gate.wait(1), original(self, *args, **kwargs))[1])
    tracer = traces.Traces(tmp_path, "f" * 16, "1.0.0-test", lambda: 100.0)
    started = time.monotonic()
    tracer.mark(sid, "slow-marker", at_ms=100_000.0)
    for _ in range(10):
        tracer.write(sid, "link", what="open")
    assert time.monotonic() - started < 0.2
    gate.set()
    tracer.close()


# ---------------------------------------------------------------------------- abnormal exit detection

def test_folder_distinguishes_clean_exit_from_unfinished_session(tmp_path):
    first = service.Folder(tmp_path)
    first.take("1" * 16)
    assert first.previous_exit == {"clean": True}
    assert not (tmp_path / "logs" / "crash-previous.log").exists()
    first.leave()
    first._lock.close()

    # Clean restart
    second = service.Folder(tmp_path)
    second.take("2" * 16)
    assert second.previous_exit == {"clean": True}
    (tmp_path / "logs" / "crash.log").write_text("boom trace\n", encoding="utf-8")
    second._lock.close()              # simulates crash: service.json still exists with leaving=False

    third = service.Folder(tmp_path)
    third.take("3" * 16)
    assert third.previous_exit == {"clean": False, "reason": "unfinished", "instance": "2" * 16}
    assert (tmp_path / "logs" / "crash-previous.log").read_text(encoding="utf-8") == "boom trace\n"
    third.say("3" * 16, leaving=True)
    third._lock.close()               # killed after leaving=True before unlink

    fourth = service.Folder(tmp_path)
    fourth.take("4" * 16)
    assert fourth.previous_exit == {"clean": False, "reason": "interrupted_exit", "instance": "3" * 16}
    fourth.leave()
    fourth._lock.close()

    # Corrupt service.json still reports abnormal exit without leaking text
    (tmp_path / "service.json").write_text("{corrupt", encoding="utf-8")
    fifth = service.Folder(tmp_path)
    fifth.take("5" * 16)
    assert fifth.previous_exit == {"clean": False, "reason": "unfinished", "instance": None}
    fifth.leave()
    fifth._lock.close()
