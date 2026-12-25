"""
A review of what the service itself wrote (#310): the real host and the server's own turn, with the stand-ins of building.py. What a turn cost
gets into the trace, also when it is only known later, and reading a long one holds up nothing.
"""

import asyncio
import json
import time

from building import BALL, SAID, Apart, built
from headset import asks
from hosting import in_the_world, plays, settles
from imagine import retention, review, tts

A, B, C = "a" * 16, "b" * 16, "c" * 16
DONE = {"op": "done"}
COST = {"requests": 1, "confirmed": 0.25, "calculated": 0, "estimated": 0, "unpriced": 0, "beside": 0}


def ended(data, trace: str) -> list[str]:
    """The requests whose end is on the disk."""
    return [json.loads(line)["request_id"] for path in (data / "trace").glob(f"trace-{trace}-service-*") for line in path.read_text().splitlines() if '"turn_over"' in line]


def test_a_game_of_the_real_service_is_reviewed(tmp_path, monkeypatch):
    monkeypatch.setattr(tts, "enabled", lambda: True)
    monkeypatch.setattr(tts, "paid", lambda: True)

    async def test(it):
        trace = it.player.wearer.admitted["trace"]
        await it.player.says(A, "put a marmalade ball there")
        await (await it.provider.call(1)).ends(BALL, SAID, DONE)
        await settles(lambda: it.wishes._all[A].over)
        await it.player.says(B, "and a marmalade boat")
        call = await it.provider.call(2)
        await call.writes(BALL)
        call.breaks()
        await settles(lambda: it.wishes._all[B].over)
        await it.player.says(C, "a marmalade tower")
        call = await it.provider.call(3)
        await call.writes(BALL)
        await it.player.wearer.say("stop", request=C)
        await settles(lambda: it.wishes._all[C].over and call.gone)
        await it.lost()
        await it.player.back()
        said = json.dumps({"event_id": "liked-1", "category": "liked", "rating": 4, "note": "the marmalade was lovely", "request_id": A}).encode()
        assert (await asks(it.mac.hosting.headset_door.port, "POST", "/v1/hosted/feedback", it.player.wearer.passes, said))[0] == 200
        await it.host.ask(it.host.record_feedback({"event_id": "seen-2", "category": "bug", "rating": 1}))            # by who sits at the Mac: no rating of the wearer's
        await settles(lambda: set(ended(tmp_path, trace)) == {A, B, C})
        await settles(lambda: any('"what":"closed"' in path.read_text() for path in (tmp_path / "trace").glob("*")) and '"recovering"' in next((tmp_path / "trace").glob("*")).read_text())
        await asyncio.sleep(0.5)        # the stopped turn says what it cost when it is over

        shown = await it.host.ask(it.host.review(None))
        assert shown["session_id"] == trace and shown["wishes"]["attempted"] == 3
        assert shown["wishes"]["outcomes"] == {"done": 1, "stopped": 1, "failed": 1, "unknown": 0}
        assert shown["failures"]["n"] == 1 and shown["stops"]["by_code"] == {"no_code": 1}
        costs = shown["costs"]
        assert costs["wishes"] == {"n": 3, "of": 3, "unavailable": 0} and costs["requests"] == 3
        assert costs["by_outcome"]["done"]["confirmed"] == 0.001 and costs["by_outcome"]["done"]["beside"] == 1, "what it said is voiced, for a price that nobody has written"
        cut_off = [costs["by_outcome"][outcome] for outcome in ("failed", "stopped")]
        assert costs["confirmed"] == 0.001 and [(each["requests"], each["unpriced_requests"]) for each in cut_off] == [(1, 1), (1, 1)], "what was cut off has no known price, and is not free"
        assert shown["generation"]["dispatched_to_first_token_ms"]["n"] == 3 and shown["generation"]["turn_ms"]["n"] == 3
        assert shown["setup"]["paired"] == 2 and shown["setup"]["entered_ms"]["n"] == 2 and shown["breaks"]["n"] == 1 and shown["breaks"]["recovered"] == 1
        assert shown["feedback"]["ratings"] == {"4": 1} and shown["feedback"]["markers"] == 2 and shown["feedback"]["notes"] == 1 and shown["missing"]["sources"] == ["headset", "host"]
        assert shown["wishes"]["usable"]["n"] is None

        errors = await it.host.ask(it.host.review_events(trace, show="errors"))
        assert [(item["event"], item["request"]) for item in errors["items"] if item["event"] == "turn_over"] == [("turn_over", B)]
        [listed] = (await it.host.ask(it.host.reviews()))["sessions"]
        assert (listed["session_id"], listed["now"], listed["markers"], listed["sources"]["service"]) == (trace, True, 2, 1)
        everything = json.dumps([shown, errors, listed, await it.host.ask(it.host.review_events(None, marker="liked-1"))])
        assert "marmalade" not in everything and "lovely" not in everything
    built(tmp_path, monkeypatch, test, kind=Apart)


# ---------------------------------------------------------------------------- when the cost is known

def written(tmp_path) -> list[dict]:
    return [json.loads(line) for path in sorted((tmp_path / "trace").glob("*service*")) for line in path.read_text().splitlines()]


async def begun(mac, wearer, request: str, asks: int = 1) -> None:
    port, wishes = mac.hosting.headset_door.port, mac.hosting.wishes
    await wearer.wishes(port, request, "a boat")
    wishes.begins(request, lambda *_: None)
    wishes.goes(request)
    for _ in range(asks):
        wishes.asks(request, mac.room.participant, "director")
    mac.hosting.flush()


def ends(written: list[dict], event: str) -> dict:
    return {each["request_id"]: {name: value for name, value in each["details"].items() if name in review.SPENT} for each in written if each["event"] == event}


def test_the_cost_is_written_at_the_end_or_as_soon_as_it_is_known(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        hosting, wishes, trace = mac.hosting, mac.hosting.wishes, wearer.admitted["trace"]
        in_time, late, unasked, turned, gone = ("1" * 16, "2" * 16, "3" * 16, "4" * 16, "5" * 16)
        await begun(mac, wearer, in_time)
        hosting.spent(in_time, COST)
        wishes.written(in_time)
        wishes.played(in_time, 0, 0, False, "done", None, 1, 0)
        await begun(mac, wearer, late)
        wishes.stop(late)
        wishes.played(late, 0, 0, False, "stopped", None, 1, 0)
        hosting.spent(late, COST)
        hosting.spent(late, COST)                       # said twice it is still once
        await begun(mac, wearer, unasked, asks=0)
        wishes.stop(unasked)
        wishes.played(unasked, 0, 0, False, "stopped", None, 1, 0)
        await begun(mac, wearer, turned, asks=0)
        wishes.turned_down(turned, 500)
        assert turned not in wishes._out
        await begun(mac, wearer, gone)
        await wearer.say("leave")
        await wearer.hears("bye")
        hosting.spent(gone, COST)
        assert set(wishes._out) == {unasked}, "its turn has not said anything yet"
        hosting.spent(unasked, dict.fromkeys(review.SPENT, 0))
        assert not wishes._out
        hosting.traces.close()
        lines = written(tmp_path)
        nothing = dict.fromkeys(review.SPENT, 0)
        assert ends(lines, "turn_over") == {in_time: COST, late: {}, unasked: nothing, turned: nothing, gone: {}}
        assert ends(lines, "spent") == {late: COST, gone: COST}
        assert [each["session_id"] for each in lines if each["event"] == "spent"] == [trace, trace]
        assert sum(1 for each in lines if each["event"] == "spent") == 2
    plays(tmp_path, test)


# ---------------------------------------------------------------------------- a long one

def test_a_trace_of_the_largest_size_holds_up_nobody(tmp_path, monkeypatch):
    """A lease runs out after 5 s. Whatever hosts goes on answering while the longest trace that there can be is read."""
    trace, service, headset = "9" * 16, "c" * 16, "e" * 16

    def line(process, role, n, event, **more):
        return json.dumps({"schema_version": 1, "session_id": trace, "device_role": role, "process_id": process, "sequence": n, "event_id": f"{trace}-{process}-{n}", "monotonic_ms": n * 10.0,
                           "timestamp_utc": "2026-12-20T10:00:00.000Z", "category": "health", "event": event, "details": {}, **more}, separators=(",", ":"))

    lines, size, n = [], 0, 0
    while size < retention.MOST_OF_ONE - 2000:
        n += 1
        request = f"{n // 100:016x}"
        lines.append(line(service, "service", n, "dispatched", request_id=request) if n % 100 == 1 else line(service, "service", n, "sample", details={"poses": 30, "motions": 30, "late_ms": 1.5}))
        size += len(lines[-1]) + 1
    beats = [line(headset, "headset", i, "clock", details={"low_ms": 0, "high_ms": 2, "to": service}) for i in range(1, 9000)]
    acts = [line(headset, "headset", 9000 + i, "input", action=i, details={"do": "grab"}) for i in range(1, 3000)]
    (tmp_path / "trace").mkdir()
    (tmp_path / "trace" / f"trace-{trace}-service-{service}.ndjson").write_text("\n".join(lines) + "\n")
    (tmp_path / "trace" / f"trace-{trace}-headset-{headset}.ndjson").write_text("\n".join(beats + acts) + "\n")
    del lines

    async def test(it):
        async def nothing():
            return None

        # a Mac that is busy with something else is late now and then; a review that holds up the others is late each time
        for _ in range(3):
            reading = asyncio.create_task(it.host.ask(it.host.review(trace)))
            longest, began = 0.0, time.monotonic()
            while not reading.done():
                asked = time.monotonic()
                await it.host.ask(nothing())
                longest = max(longest, time.monotonic() - asked)
                await asyncio.sleep(0.02)
            assert (await reading)["events"] == n + len(beats) + len(acts)
            if longest < 1.0:
                return
        raise AssertionError(f"nobody was answered for {longest:.1f} s of the {time.monotonic() - began:.1f} s that it was read")

    async def run():
        mac = await Apart(tmp_path).open()
        try:
            await asyncio.wait_for(test(mac), 120)
        finally:
            await mac.close()
    asyncio.run(run())
