"""Research consent follows the wearer, with no effect on play or routine diagnostics (#306)."""

import asyncio
import json
import threading

from headset import Wearer
from hosting import in_the_world, plays, settles
from imagine.research import Research


async def consent(wearer, enabled):
    await wearer.say("research", enabled=enabled)
    return await wearer.hears("research_state", seconds=0.5)


def test_only_the_current_wearers_grant_can_record_a_turn(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac, wearer=await mac.paired())
        port, host = mac.hosting.headset_door.port, mac.hosting
        off, on, after, preference = "1" * 16, "2" * 16, "3" * 16, "4" * 16

        async def typed(request, text):
            assert (await wearer.wishes(port, request, text))[0] == 200
            assert (await app.hears("wish"))["request"] == request
            await host.begins(request, False, lambda: None, lambda _goes: None)
            await host.goes(request)

        await typed(off, "before enrollment")
        assert not (tmp_path / "research").exists()
        assert (await consent(wearer, True))["version"] == 1
        assert (await app.hears("research_state"))["enabled"] is True
        await host.wrote(off, {"op": "say", "text": "old answer arrived later"})
        cookie = wearer.admitted["secret"]
        private_path = "/" + "Users" + "/synthetic/private.txt"
        await typed(on, f"build a dock, using {cookie} and sk-or-test in {private_path}")
        await host.wrote(on, {"op": "transcript", "text": "heard words", "headers": {"Authorization": cookie}})
        await host.wrote(on, {"op": "say", "text": "a private answer"})
        await typed(preference, "I prefer private preference marker")
        await host.wrote(preference, {"op": "say", "text": "the assistant repeated private preference marker"})

        path = tmp_path / "research" / ("research-" + wearer.admitted["trace"] + ".ndjson")
        await settles(lambda: path.exists() and len(path.read_text().splitlines()) >= 3)
        assert (await consent(wearer, False))["version"] == 2
        assert (await consent(wearer, True))["version"] == 3
        await host.wrote(on, {"op": "say", "text": "revoked turn arrived later"})
        await typed(after, "after fresh enrollment")
        await settles(lambda: "after fresh enrollment" in path.read_text())
        written = path.read_text()
        assert not any(marker in written for marker in ("before enrollment", "old answer", "revoked turn", "private preference marker", cookie, "sk-or-test", "/Users/", "Authorization"))
        records = [json.loads(line) for line in written.splitlines()]
        assert [(line["event"], line["grant_version"]) for line in records] == [("typed", 1), ("transcript", 1), ("say", 1), ("typed", 3)]
        assert all(line["session_id"] == wearer.admitted["trace"] for line in records)
        host.traces.close()
        routine = "".join(each.read_text() for each in (tmp_path / "trace").glob("*.ndjson"))
        assert not any(marker in routine for marker in ("build a dock", "heard words", "private answer", "fresh enrollment"))
    plays(tmp_path, test, pairs=True)


def test_suspension_revokes_research_and_deletion_stays_with_the_current_seat(tmp_path):
    async def test(mac):
        wearer = await mac.paired()
        app, wearer = await in_the_world(mac, wearer=wearer)
        trace = wearer.admitted["trace"]
        assert (await consent(wearer, True))["version"] == 1
        old_epoch = wearer.e
        app.world.g, app.world.rev = 2, 0
        await app.say({"k": "world", "g": 2, "why": "load"})
        await wearer.hears("world")
        assert (await wearer.hears("room"))["state"] == "recovering"
        await asyncio.gather(app.stands(), wearer.enters())
        assert wearer.e == old_epoch and mac.hosting.research.state == {"enabled": True, "version": 1}
        await wearer.beat(ready=False)
        assert (await wearer.hears("room"))["state"] == "suspended"
        state = await wearer.hears("research_state")
        assert (state["enabled"], state["version"]) == (False, 2)
        await asyncio.gather(app.stands(), wearer.enters())
        assert (await consent(wearer, True))["version"] == 3

        folder = tmp_path / "research"
        folder.mkdir(exist_ok=True)
        current = folder / f"research-{trace}.ndjson"
        current.write_text("synthetic current record\n")
        previous = folder / "research-9876543210987654.ndjson"
        previous.write_text("synthetic previous record\n")
        await wearer.say("research_delete", trace="9876543210987654")
        assert (await wearer.hears("research_deleted"))["ok"] is True
        assert previous.exists() and not current.exists()

        await wearer.say("leave")
        await wearer.hears("bye")
        following = await mac.paired()
        assert isinstance(following, Wearer) and following.admitted["trace"] != trace
        assert (await consent(following, False))["version"] == 0
    plays(tmp_path, test, pairs=True)


def test_revocation_discards_writes_behind_a_slow_sink(tmp_path, monkeypatch):
    store = Research(tmp_path, lambda: 1.0)
    trace, request = "1" * 16, "2" * 16
    store.follow(trace, 1, True)
    store.set(trace, 1, True)
    slow, resume = threading.Event(), threading.Event()
    original = store._append

    def paused(job):
        slow.set()
        assert resume.wait(2)
        original(job)

    monkeypatch.setattr(store, "_append", paused)
    try:
        previous = store.grant(trace, 1)
        store.write(previous, request, "typed", "old write at the disk")
        assert slow.wait(2)
        store.write(previous, request, "say", "old write in the queue")
        store.set(trace, 1, False)
        store.set(trace, 1, True)
        store.write(previous, request, "say", "old grant resubmitted")
        store.write(store.grant(trace, 1), request, "typed", "fresh grant")
        resume.set()
        path = store.folder / f"research-{trace}.ndjson"
        asyncio.run(settles(lambda: path.exists() and path.stat().st_size > 0))
        assert [json.loads(line)["text"] for line in path.read_text().splitlines()] == ["fresh grant"]
    finally:
        resume.set()
        store.close()
