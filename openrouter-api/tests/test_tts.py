"""A character's line said again and again is made, and paid for, once."""

import asyncio

import pytest

from imagine import tts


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
