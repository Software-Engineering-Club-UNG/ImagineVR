"""A character's line said again and again is made, and paid for, once."""

import asyncio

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
