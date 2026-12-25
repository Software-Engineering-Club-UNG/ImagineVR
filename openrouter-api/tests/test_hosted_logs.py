"""The Mac's service and what reads its traces, with logs worth reading (#323). What is kept is tested by test_keep.py."""

import asyncio
import json
import logging
import zipfile

import pytest

import hosted_log_size
from hosting import Moved, in_the_world, plays, settles
from imagine import exporter, joined, review, service, traces
from test_hosted_play_along import allowed, asked

GAME = "0123456789abcdef"
H, W, S = "a" * 16, "b" * 16, "c" * 16


def written(tmp_path) -> list[dict]:
    return [json.loads(each) for path in (tmp_path / "trace").glob("trace-*-service-*.ndjson") for each in path.read_text().splitlines()]


def made(tmp_path) -> tuple[traces.Traces, Moved]:
    clock = Moved()
    return traces.Traces(tmp_path, S, "1.0.0-test", clock.now), clock


def test_a_quiet_minute_is_one_line_and_trouble_brings_out_what_came_before(tmp_path):
    it, clock = made(tmp_path)
    it.write(GAME, "link", what="open")
    for _ in range(30):
        clock.by(1)
        it.write(GAME, "sample", poses=2, late_ms=1)
        it.tick()
    assert it.troubled(GAME) is False
    it.close()
    assert [(each["event"], each["sequence"]) for each in written(tmp_path)] == [("link", 1), ("health", 2)]
    assert written(tmp_path)[1]["details"] == {"seconds": 30, "poses": 60, "late_ms": 1, "late_ms_worst": 1}

    it, clock = made(tmp_path / "2")            # once closed it is closed
    other = "f" * 16
    for n in range(3):
        it.write(other, "sample", poses=n)
        clock.by(1)
    it.write(other, "room", state="suspended", why="silent")
    assert it.troubled(other) is True and it.troubled(other) is False
    it.close()
    found = written(tmp_path / "2")
    assert [(each["event"], each["sequence"]) for each in found][:4] == [("sample", 1), ("sample", 2), ("sample", 3), ("room", 4)]


def test_a_mark_and_trouble_elsewhere_bring_out_what_is_held(tmp_path):
    for n, brings in enumerate((lambda it: it.mark(GAME, "m1"), lambda it: it.keep(GAME))):
        it, clock = made(tmp_path / str(n))
        it.write(GAME, "sample", poses=7)
        clock.by(1)
        brings(it)
        it.close()
        assert [each["event"] for each in written(tmp_path / str(n))] == ["sample", "health"]


def test_the_other_two_are_told_to_keep_and_not_again_at_once(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        mac.hosting.traces.troubled(mac.room.trace)       # whatever there was in coming in
        mac.hosting._kept = -100

        def told(peer):
            return sum(said.get("k") == "keep" for said in peer.told)

        async def a_second():
            mac.passes(1)
            await wearer.beat()
            await wearer.pose()
            await app.renew()
            mac.hosting.look()
        mac.hosting.traces.keep(mac.room.trace)
        await a_second()
        await wearer.hears("keep")
        await app.hears("keep")
        for _ in range(3):
            mac.hosting.traces.keep(mac.room.trace)
            await a_second()
        await asyncio.sleep(0.05)
        assert not wearer.line.transport.is_closing()
        assert mac.hosting.traces._games[mac.room.trace][0].troubled, "not yet told again: five seconds have not passed"
        for _ in range(3):
            await a_second()
        await wearer.hears("keep")
    plays(tmp_path, test)


def test_an_action_that_the_world_refuses_brings_out_what_the_service_holds(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        for code, troubled in (("done", False), ("too_far", True)):
            mac.hosting.traces.troubled(mac.room.trace)
            await wearer.act("grab", i=1007, hand="r", at=[0, 1, 0, 0, 0, 0, 1])
            outcome = app.world.act(await app.hears("act"))
            await app.send_commits()
            await app.say({**outcome, "code": code, "rev": outcome["rev"] if code == "done" else None})
            await wearer.hears("outcome")
            assert mac.hosting.traces.troubled(mac.room.trace) is troubled, code
    plays(tmp_path, test)


def test_an_effect_that_should_not_have_been_asked_for_is_traced_and_a_refusal_of_play_is_not(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        grant = await allowed(app, wearer)
        await app.say({**asked(app, wearer, grant, "a"), "ms": 0})
        assert (await app.hears("effect_no"))["code"] == "bad_effect"
        await app.say(asked(app, wearer, grant, "b"))
        await app.hears("effect")
        await app.say(asked(app, wearer, grant, "c"))
        assert (await app.hears("effect_no"))["code"] == "cooldown"
        mac.hosting.traces.close()
        assert [each["details"] for each in written(tmp_path) if each["event"] == "effect"] == [{"what": "ducks", "code": "bad_effect"}, {"what": "ducks"}]
    plays(tmp_path, test)


def test_the_log_of_the_packed_service_has_what_is_wrong_and_what_starts_and_stops():
    def kept(name, level):
        return service._worth_keeping(logging.LogRecord(name, level, "", 0, "", (), None))
    assert kept("imagine.turn", logging.WARNING) and kept("uvicorn.error", logging.ERROR) and kept("imagine.service", logging.INFO) and kept("imagine.host", logging.INFO)
    assert not kept("imagine.turn", logging.INFO) and not kept("imagine.budget", logging.INFO)


# ---------------------------------------------------------------------------- reading what is written

def line(process, role, sequence, at, event, details, version=2, **about):
    return {"schema_version": version, "build_id": "t", "session_id": GAME, "device_role": role, "process_id": process, "sequence": sequence, "event_id": f"{process}-{sequence}",
            "timestamp_utc": "2026-12-24T10:00:00.000Z", "monotonic_ms": at, "epoch": 1, **about, "category": "action", "event": event, "severity": "info", "details": details}


def laid_out(tmp_path, *files):
    (tmp_path / "trace").mkdir(parents=True, exist_ok=True)
    for n, lines in enumerate(files):
        path = tmp_path / "trace" / f"trace-{GAME}-{lines[0]['device_role']}-{lines[0]['process_id']}.ndjson"
        path.write_text("".join(json.dumps(each, separators=(",", ":")) + "\n" for each in lines))
    return tmp_path


# the headset's file as it would be: the grab that was held is written after its answer's trouble, with a higher number than what came later
HEADSET = [line(H, "headset", 1, 1000, "input", {"do": "grab"}, action=1), line(H, "headset", 2, 1100, "confirmed", {"do": "grab", "code": "done"}, action=1),
           line(H, "headset", 4, 5000, "input", {"do": "grab"}, action=2), line(H, "headset", 5, 5100, "confirmed", {"do": "grab", "code": "too_far"}, action=2),
           line(H, "headset", 6, 9000, "confirmed", {"do": "grab", "code": "too_far", "times": 3}, action=5),
           line(H, "headset", 7, 8000, "saved", {"what": "durable", "ms": 2500.0}), line(H, "headset", 3, 500, "sample", {"frames": 72}),           # held, and so numbered after what came later
           line(H, "headset", 9, 60000, "health", {"seconds": 60, "did": {"grab": 40, "undo": 1}, "answered_ms": 90, "answered_ms_worst": 400}),
           line(H, "headset", 8, 120000, "health", {"seconds": 60, "did": {"grab": 2}, "answered_ms": 110, "answered_ms_worst": 120})]


def test_review_counts_from_what_is_written_around_trouble(tmp_path):
    said = review.overview(laid_out(tmp_path, HEADSET), GAME)
    assert said["actions"] == {"total": 43, "by_do": {"grab": 42, "undo": 1}}
    assert said["refused_actions"] == {"n": 4, "of": 43, "unavailable": 0, "by_code": {"too_far": 4}}
    assert said["answered"] == {"median_ms": 100.0, "worst_ms": 400}
    assert said["saves"]["durable"] == 1 and said["saves"]["durable_ms"]["median_ms"] == [2500.0, 2500.0]
    assert said["missing"]["lost"] == {} and said["missing"]["unknown_versions"] == {}
    items = review.timeline(tmp_path, GAME)["items"]
    assert [each["details"].get("frames") or each["event"] for each in items][:3] == [72, "input", "confirmed"], "in the order of when it was, not of when it was written"
    assert [each["event"] for each in items if each["slow"]] == ["saved"]
    assert next(each for each in items if each["event"] == "health")["details"]["did"] == {"grab": 40, "undo": 1}


def test_a_line_that_is_lost_still_counts_as_lost(tmp_path):
    lost = laid_out(tmp_path, [each for each in HEADSET if each["sequence"] != 4])
    assert review.overview(lost, GAME)["missing"]["lost"] == {"headset": 1}
    with zipfile.ZipFile(exporter.export(lost, GAME, include_research=False, include_notes=False)["path"]) as archive:
        assert "\"missing_sequences\": 1" in json.dumps(json.loads(archive.read("manifest.json")))


def test_the_script_joins_both_versions(tmp_path):
    old = [line(W, "host", 1, 100, "acted", {"do": "grab", "code": "done"}, version=1, action=1)]
    [game] = joined.join(["".join(json.dumps(each) + "\n" for each in files) for files in (HEADSET, old)])["games"]
    assert [one["missing"] for one in game["processes"]] == [0, 0] and [one["events"] for one in game["processes"]] == [9, 1]
    assert game["saves"] == [{"outcome": "durable", "ms": 2500.0}]


def test_the_archive_has_both_and_the_minutes_with_the_performance(tmp_path):
    made_ = exporter.export(laid_out(tmp_path, HEADSET), GAME, include_research=False, include_notes=False)
    with zipfile.ZipFile(made_["path"]) as archive:
        performance = json.loads(archive.read("performance.json"))
        manifest = json.loads(archive.read("manifest.json"))
    assert [each["event"] for each in performance["samples"]] == ["sample", "health", "health"]
    assert performance["samples"][1]["details"]["did"] == {"grab": 40, "undo": 1}
    assert "\"missing_sequences\": 0" in json.dumps(manifest)


@pytest.mark.parametrize("bad", [False, True])
def test_a_played_game_is_reviewed_the_same_from_far_less(bad):
    found = hosted_log_size.measured(180, bad)
    old, new = found["figures"]["old"], found["figures"]["new"]
    assert set(hosted_log_size.different(found["figures"])) <= {"events", "first_use"}
    assert old["actions"]["total"] == new["actions"]["total"] > 60 and old["refused_actions"] == new["refused_actions"]
    for when in ("first_action_ms", "first_usable_ms"):         # a clock that is told more seldom bounds a little less well
        for name in ("median_ms", "worst_ms"):
            assert new["first_use"][when][name] == old["first_use"][when][name] or new["first_use"][when][name] == pytest.approx(old["first_use"][when][name], abs=2)
    sizes = {way: (sum(one["lines"] for one in roles.values()), sum(one["bytes"] for one in roles.values())) for way, roles in found["sizes"].items()}
    if bad:
        assert sizes["new"][1] < 2_000_000
    else:       # half an hour is at most 500 lines and 200 KB: a tenth of it, and the start
        assert sizes["new"][0] <= 100 and sizes["new"][1] <= 50_000, sizes
