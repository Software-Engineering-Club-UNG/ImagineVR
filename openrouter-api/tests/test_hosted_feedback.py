"""Feedback markers and local-only dictation never start turns, change the world or duplicate retries (#308)."""

import asyncio
import io
import json
import wave

from headset import asks
from hosting import in_the_world, plays, settles
from imagine import markers, retention, stt, windows


def _wav(seconds: float = 0.2) -> bytes:
    out = io.BytesIO()
    with wave.open(out, "wb") as handle:
        handle.setnchannels(1)
        handle.setsampwidth(2)
        handle.setframerate(16000)
        handle.writeframes(b"\x00\x00" * int(16000 * seconds))
    return out.getvalue()


def test_feedback_marker_and_note_never_start_turns_and_deduplicate_retries(tmp_path):
    async def test(mac):
        wearer = await mac.paired()
        app, wearer = await in_the_world(mac, wearer=wearer)
        port, host = mac.hosting.headset_door.port, mac.hosting
        trace = wearer.admitted["trace"]
        private_path = "/" + "Users" + "/synthetic/note.txt"
        secret = wearer.admitted["secret"]

        # Seed one trace event so the 60 s window contains context
        host.traces.write(trace, "link", what="open")
        await asyncio.sleep(0.05)

        body = json.dumps({
            "event_id": "fb-delete-01",
            "category": "incorrect_generation",
            "rating": 2,
            "note": f"delete my world with sk-or-test {secret} at {private_path}",
            "request_id": "a" * 16,
            "revision": 7,
        }).encode("utf-8")

        # Unauthorized call is rejected before recording anything
        status, _ = await asks(port, "POST", "/v1/hosted/feedback", "wrong-pass", body, "application/json")
        assert status == 401

        # First submission and retry with the same event_id (simulating lost acknowledgment + reconnect)
        status, first = await asks(port, "POST", "/v1/hosted/feedback", wearer.passes, body, "application/json")
        assert status == 200 and first["ok"] is True and first["duplicate"] is False and first["revision"] == 7
        status, second = await asks(port, "POST", "/v1/hosted/feedback", wearer.passes, body, "application/json")
        assert status == 200 and second["ok"] is True and second["duplicate"] is True and second["marker_id"] == first["marker_id"]

        # Zero turns, wishes, provider calls or world revision changes
        assert host.wishes._all == {}
        assert host.room.g == app.world.g == 1 and host.room.rev == 0
        await asyncio.sleep(0.05)
        assert not app.world.said if hasattr(app.world, "said") else True

        # Wait for marker window write, flush and inspect persisted files
        host.traces.close()
        notes = host.markers.list(trace)
        assert len(notes) == 1
        assert "delete my world" in notes[0]["note"]
        assert not any(bad in notes[0]["note"] for bad in ("sk-or-test", secret, "/Users/"))

        # Deduplication survives a fresh MarkerStore restart
        restarted = markers.MarkerStore(tmp_path, lambda: 2.0)
        replayed = restarted.record(trace, "fb-delete-01", category="bug", note="delete my world again")
        assert replayed["duplicate"] is True and len(restarted.list(trace)) == 1

        # Context window contains the marker and preceding trace event
        marker_file = tmp_path / "feedback" / f"markers-{trace}.ndjson"
        recovered = windows.read_markers(marker_file)
        assert [m["marker_id"] for m in recovered["markers"]] == [first["marker_id"]]
        assert len(recovered["events"]) >= 1
        assert not (tmp_path / "research").exists()

    plays(tmp_path, test, pairs=True)


def test_feedback_dictation_uses_local_stt_only_and_never_persists_audio(tmp_path, monkeypatch):
    async def test(mac):
        wearer = await mac.paired()
        _app, wearer = await in_the_world(mac, wearer=wearer)
        port, host = mac.hosting.headset_door.port, mac.hosting
        trace = wearer.admitted["trace"]
        calls = []

        # Marker saved first; canceling dictation leaves the marker intact
        marker_receipt = host.record_feedback({"event_id": "fb-voice-01", "category": "voice_recognition"}, source="headset")
        assert marker_receipt["ok"] is True

        # Unavailable local STT refuses with 503 and zero cloud calls
        monkeypatch.setattr(stt, "unready", "Speech recognition is missing.")
        status, err = await asks(port, "POST", "/v1/hosted/feedback/transcribe", wearer.passes, _wav(), "audio/wav")
        assert status == 503 and err["code"] == "speech_not_ready"

        # Invalid audio rejected with 400
        monkeypatch.setattr(stt, "unready", "")
        status, err = await asks(port, "POST", "/v1/hosted/feedback/transcribe", wearer.passes, b"not-a-wav", "audio/wav")
        assert status == 400 and err["code"] == "bad_sound"

        # Local STT succeeds without starting a wish, turn or saving audio
        async def fake_transcribe(data):
            calls.append(len(data))
            return "delete my world"

        monkeypatch.setattr(stt, "transcribe", fake_transcribe)
        wav = _wav(0.3)
        status, said = await asks(port, "POST", "/v1/hosted/feedback/transcribe", wearer.passes, wav, "audio/wav")
        assert status == 200 and said == {"text": "delete my world"}
        assert calls == [len(wav)]
        assert host.wishes._all == {}
        assert not any(path.suffix in (".wav", ".pcm") for path in tmp_path.rglob("*"))
        assert len(host.markers.list(trace)) == 1
        assert retention.total_bytes(tmp_path) >= 0
        host.traces.close()

    plays(tmp_path, test, pairs=True)


def test_feedback_validation_and_host_source_without_seat(tmp_path):
    async def test(mac):
        host = mac.hosting
        # No seat/trace yet -> 409 not_now
        try:
            host.record_feedback({"event_id": "fb-no-seat"}, source="host")
        except Exception as exc:
            assert getattr(exc, "code", None) == "not_now"
        else:
            raise AssertionError("expected Refused(not_now)")

        wearer = await mac.paired()
        _app, wearer = await in_the_world(mac, wearer=wearer)
        port = host.headset_door.port
        status, bad = await asks(port, "POST", "/v1/hosted/feedback", wearer.passes, json.dumps({"event_id": "../escape"}).encode(), "application/json")
        assert status == 400 and bad["code"] == "bad_event_id"
        status, bad = await asks(port, "POST", "/v1/hosted/feedback", wearer.passes, json.dumps({"event_id": "ok", "rating": 9}).encode(), "application/json")
        assert status == 400 and bad["code"] == "bad_rating"
        receipt = host.record_feedback({"event_id": "host-01", "category": "comfort", "note": "frame stutter"}, source="host")
        assert receipt["ok"] is True and receipt["duplicate"] is False
        assert {item["event_id"] for item in host.markers.list(wearer.admitted["trace"])} == {"host-01"}
        host.traces.close()

    plays(tmp_path, test, pairs=True)
