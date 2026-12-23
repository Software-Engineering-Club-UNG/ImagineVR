"""A character's line said again and again is made, and paid for, once."""

import asyncio
import gc
from types import SimpleNamespace

import httpx
import pytest

from imagine import config, main, tts
from imagine import session as sessions


def test_a_line_said_again_is_not_made_again(monkeypatch):
    made = []

    async def synthesise(text, voice):
        made.append((text, voice))
        if text == "broken":
            raise RuntimeError("no")
        return b"sound"

    monkeypatch.setattr(tts, "_synthesise", synthesise)
    monkeypatch.setattr(tts, "_clips", {})
    monkeypatch.setattr(tts, "_said", {})

    async def run():
        first = tts.start("Halt!", "gruff")
        assert tts.start("Halt!", "gruff") == first
        assert await tts.fetch(first) == b"sound"
        assert tts.start("Halt!", "gruff") == first
        assert tts.start("Halt!", "warm") != first
        bad = tts.start("broken", "gruff")
        assert await tts.fetch(bad) is None
        assert tts.start("broken", "gruff") != bad      # a failure is tried again
        await asyncio.sleep(0)

    asyncio.run(run())
    assert made == [("Halt!", "gruff"), ("Halt!", "warm"), ("broken", "gruff"), ("broken", "gruff")]


def test_one_listener_giving_up_does_not_silence_the_others(monkeypatch):
    made = []

    async def run():
        go = asyncio.Event()

        async def synthesise(text, voice):
            made.append(text)
            await go.wait()
            if text == "broken":
                raise RuntimeError("no")
            return b"sound"

        monkeypatch.setattr(tts, "_synthesise", synthesise)
        clip = tts.start("Halt!", "gruff")
        first = asyncio.create_task(tts.fetch(clip))
        second = asyncio.create_task(tts.fetch(clip))
        await asyncio.sleep(0)
        first.cancel()
        with pytest.raises(asyncio.CancelledError):
            await first
        go.set()
        assert await second == b"sound"
        assert tts.start("Halt!", "gruff") == clip      # still the one that was made

        go.clear()
        bad = tts.start("broken", "gruff")
        gone = asyncio.create_task(tts.fetch(bad))
        await asyncio.sleep(0)
        gone.cancel()
        await asyncio.gather(gone, return_exceptions=True)
        go.set()
        assert await tts.fetch(bad) is None             # it failed, rather than being cancelled
        assert tts.start("broken", "gruff") != bad      # and is tried again
        await asyncio.sleep(0)

    monkeypatch.setattr(tts, "_clips", {})
    monkeypatch.setattr(tts, "_said", {})
    asyncio.run(run())
    assert made == ["Halt!", "broken", "broken"]


@pytest.fixture
def speech(monkeypatch):
    """A clock moved by hand, a synthesiser that waits to be let go, and a server that speaks."""
    s = SimpleNamespace(now=1000.0, made=[], gate=None)

    async def synthesise(text, voice):
        s.made.append(text)
        if s.gate is not None:
            await s.gate.wait()
        if text.startswith("broken"):
            raise RuntimeError("no")
        return b"sound"

    clock = SimpleNamespace(monotonic=lambda: s.now)
    monkeypatch.setattr(tts, "time", clock)
    monkeypatch.setattr(sessions, "time", clock)
    monkeypatch.setattr(tts, "_synthesise", synthesise)
    monkeypatch.setattr(tts, "enabled", lambda: True)
    monkeypatch.setattr(tts, "_clips", {})
    monkeypatch.setattr(tts, "_said", {})
    monkeypatch.setattr(config, "APP_TOKEN", "")
    monkeypatch.setattr(main.state, "sessions", sessions.SessionStore())

    def turns():
        asking = main.state.sessions.find("speech town")
        return len(asking._turn_times) if asking else 0

    async def say(client, line):
        reply = await client.post("/v1/speak", headers={"X-Session-Id": "town"}, json={"text": line})
        return reply.status_code, reply.json().get("audio", "").rsplit("/", 1)[-1]

    s.turns, s.say = turns, say
    return s


def speaking(go):
    """In one event loop, so that a clip still being made lives on between requests."""
    async def run():
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=main.app), base_url="http://test") as client:
            await go(client)

    asyncio.run(run())


def test_a_line_kept_too_long_is_one_miss_and_one_new_clip(speech):
    async def go(client):
        _, first = await speech.say(client, "Halt!")
        assert await tts.fetch(first) == b"sound"
        speech.now += tts._KEEP_SECONDS + 1
        code, second = await speech.say(client, "Halt!")
        assert code == 200 and second != first and speech.turns() == 2
        assert await tts.fetch(second) == b"sound"
        assert await speech.say(client, "Halt!") == (200, second)
        assert speech.turns() == 2, "a repeat is free"

    speaking(go)
    assert speech.made == ["Halt!", "Halt!"]


def test_at_the_limit_a_line_kept_too_long_starts_nothing_and_a_fresh_one_is_still_free(speech):
    async def go(client):
        _, old = await speech.say(client, "Halt!")
        speech.now += tts._KEEP_SECONDS - 30
        _, fresh = await speech.say(client, "Who goes there?")
        for n in range(config.TURNS_PER_MINUTE - 1):
            assert (await speech.say(client, f"line {n}"))[0] == 200
        await tts.fetch(old)
        speech.now += 31        # "Halt!" is past keeping, and the window is still full
        assert speech.turns() == config.TURNS_PER_MINUTE
        await asyncio.sleep(0)
        before = len(speech.made)
        assert (await speech.say(client, "Halt!"))[0] == 429
        assert await speech.say(client, "Who goes there?") == (200, fresh)
        await asyncio.sleep(0)
        assert len(speech.made) == before and speech.turns() == config.TURNS_PER_MINUTE
        assert old not in tts._clips and tts._said[(tts.mode(), None, "Who goes there?")] == fresh

    speaking(go)


def test_a_line_still_being_made_is_shared_however_long_it_takes(speech):
    async def go(client):
        speech.gate = asyncio.Event()
        _, clip = await speech.say(client, "Halt!")
        speech.now += tts._KEEP_SECONDS + 1
        assert await speech.say(client, "Halt!") == (200, clip)
        assert speech.turns() == 1, "counted once"
        speech.gate.set()
        assert await tts.fetch(clip) == b"sound"

    speaking(go)
    assert speech.made == ["Halt!"]


def test_a_clip_that_ages_out_between_one_reading_of_the_clock_and_the_next_is_not_free_and_made_again(speech, monkeypatch):
    async def go(client):
        _, first = await speech.say(client, "Halt!")
        await tts.fetch(first)
        speech.now += tts._KEEP_SECONDS - 0.5
        asked = speech.turns()

        def ticking():
            speech.now += 0.4       # fresh at the first reading of a request, past keeping by the second
            return speech.now

        monkeypatch.setattr(tts, "time", SimpleNamespace(monotonic=ticking))
        assert await speech.say(client, "Halt!") == (200, first)
        await asyncio.sleep(0)
        assert speech.turns() == asked

    speaking(go)
    assert speech.made == ["Halt!"]


@pytest.mark.parametrize("ending", ["failed", "cancelled"])
def test_a_line_that_came_to_nothing_is_a_miss_and_is_complained_of_by_nobody(speech, ending):
    complaints = []

    async def go(client):
        asyncio.get_running_loop().set_exception_handler(lambda _loop, context: complaints.append(context["message"]))
        speech.gate = asyncio.Event()
        _, first = await speech.say(client, "broken" if ending == "failed" else "Halt!")
        line = "broken" if ending == "failed" else "Halt!"
        await asyncio.sleep(0)
        if ending == "failed":
            speech.gate.set()
        else:
            tts._clips[first][1].cancel()
        await asyncio.wait({tts._clips[first][1]})
        assert await tts.fetch(first) is None
        _, second = await speech.say(client, line)
        assert second != first and speech.turns() == 2
        speech.gate.set()
        await asyncio.wait({tts._clips[second][1]})
        tts._clips.clear()
        await asyncio.sleep(0)
        gc.collect()

    speaking(go)
    assert complaints == []
