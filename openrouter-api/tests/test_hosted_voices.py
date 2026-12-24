"""Voices and pictures at the headset's own door (#282 #302): made once, by the count of what a provider was asked, for nobody who may not hear them, and gone with the wearer."""

import asyncio
import json

import pytest

from building import BALL, SAID, built
from headset import Upload, asks
from hosting import settles
from imagine import config, gen, main, provider, tts

A = "a" * 16
HELLO = {"text": "Who goes there?", "voice": "gruff"}


@pytest.fixture(autouse=True)
def speaks(monkeypatch):
    monkeypatch.setattr(config, "TTS_MODE", "openrouter")
    tts.forget()
    gen.forget()
    yield
    tts._clips.clear()
    tts._said.clear()
    gen._jobs.clear()


async def says(it, line: dict | bytes = HELLO, passes: str | None = None) -> tuple[int, dict]:
    return await asks(it.mac.hosting.headset_door.port, "POST", "/v1/speak", passes or it.player.wearer.passes, line if isinstance(line, bytes) else json.dumps(line).encode())


async def gets(it, path: str, passes: str | None = None) -> tuple[int, bytes]:
    return await asks(it.mac.hosting.headset_door.port, "GET", path, passes or it.player.wearer.passes)


def name(said: dict) -> str:
    """The end of the address, which is all that a headset uses of it."""
    return said["audio"][said["audio"].index("/v1/audio/"):]


def test_a_line_is_made_once(tmp_path, monkeypatch):
    """Twice at the same moment, again after that, and again when they are back in the world."""
    async def test(it):
        both = await asyncio.gather(says(it), says(it))
        assert both[0] == both[1] and both[0][0] == 200
        hears = asyncio.create_task(gets(it, name(both[0][1])))
        voice = await it.provider.call(1)
        assert (voice.path, voice.said["input"], voice.said["voice"]) == ("/audio/speech", "Who goes there?", "ash")
        assert await says(it) == both[0]
        await voice.says(200, b"ID3 a voice")
        assert await hears == (200, b"ID3 a voice")
        await it.lost()
        await it.player.back()
        assert await says(it) == both[0] and await gets(it, name(both[0][1])) == (200, b"ID3 a voice")
        assert it.paid == 1
        assert name((await says(it, {**HELLO, "voice": "child"}))[1]) != name(both[0][1])
        await it.provider.call(2)
        assert it.wishes._all == {}, "and it is nobody's wish"
    built(tmp_path, monkeypatch, test)


def test_so_many_new_ones_in_a_minute(tmp_path, monkeypatch):
    monkeypatch.setattr(config, "TURNS_PER_MINUTE", 2)

    async def test(it):
        one = await says(it)
        assert (await says(it, {"text": "Halt!"}))[0] == 200
        status, said = await says(it, {"text": "Or I shoot!"})
        assert (status, said["code"]) == (429, "too_often") and said["message"]
        assert await says(it) == one, "what there is costs nothing, and counts for nothing"
        await it.provider.call(2)
        assert it.paid == 2
        await it.player.says(A, "a ball")
        await (await it.provider.call(3)).ends(BALL, {"op": "done"})        # nor does it use up what they may ask for
        await settles(lambda: it.shown(A)[-1:] == ["done"])
    built(tmp_path, monkeypatch, test)


def test_not_while_the_world_stands_and_not_without_words(tmp_path, monkeypatch):
    async def test(it):
        for said, status, code in ((b"{", 400, "nothing_said"), (b'{"text":" "}', 400, "nothing_said"), (b"[]", 400, "nothing_said"), (json.dumps({"text": "x" * 5000}).encode(), 413, "wish_too_long")):
            answered, told = await says(it, said)
            assert (answered, told["code"]) == (status, code)
        await it.player.wearer.beat(ready=False)
        await settles(lambda: it.mac.room.state == "suspended")
        assert (await says(it))[1]["code"] == "not_now"
        assert it.paid == 0 and not tts._clips
        monkeypatch.setattr(config, "TTS_MODE", "off")
        monkeypatch.setattr(config, "TTS", False)
        await it.player.enters()
        assert await says(it) == (200, {"audio": None})
    built(tmp_path, monkeypatch, test)


def test_a_line_is_not_asked_again_while_the_world_stands(tmp_path, monkeypatch):
    monkeypatch.setattr(provider, "JITTER", 0.0)

    async def test(it):
        there = name((await says(it))[1])
        voice = await it.provider.call(1)
        await it.lost()
        await voice.says(503, Retry_After="0")
        await asyncio.sleep(0.1)
        assert it.paid == 1
        await it.player.back()
        await (await it.provider.call(2)).says(200, b"ID3")
        assert await gets(it, there) == (200, b"ID3") and it.paid == 2
        it.mac.hosting.traces.close()
        traced = [json.loads(line) for path in (tmp_path / "trace").iterdir() for line in path.read_text().splitlines()]
        assert [(each["details"]["who"], each.get("request_id"), each["epoch"]) for each in traced if each["event"] == "dispatched"] == [("voice", None, 1), ("voice", None, 2)]
    built(tmp_path, monkeypatch, test)


def test_nobody_without_the_pass_is_listened_to(tmp_path, monkeypatch):
    async def test(it):
        port = it.mac.hosting.headset_door.port
        for passes in (None, it.player.wearer.passes[:-1]):
            async with Upload(port, "POST", "/v1/speak", passes, 60) as line:       # and not a byte of that comes
                assert await line.answer(1) == (401, b"")
        there = name((await says(it))[1])
        await (await it.provider.call(1)).says(200, b"ID3")
        assert await gets(it, there, "0" * 32) == (401, b"")
        words = json.dumps({"text": "Halt!"}).encode()
        async with Upload(port, "POST", "/v1/speak", it.player.wearer.passes, len(words)) as line:
            await line.sends(words[:-1])
            await it.lost()
            await it.player.back()
            await line.sends(words[-1:])
            assert await line.answer() == (401, b"")
        assert it.paid == 1
        for path in ("/v1/audio/x.mp3", f"/v1/audio/{'0' * 32}.mp3", f"/v1/audio/{'0' * 32}.txt", f"/v1/gen/{'0' * 24}", "/v1/gen/../health", "/v1/health", "/v1/turn"):
            assert (await gets(it, path))[0] == 404, path
    built(tmp_path, monkeypatch, test)


def test_a_picture(tmp_path, monkeypatch):
    monkeypatch.setattr(gen.fetch, "__defaults__", (0.05,))

    async def test(it):
        made = asyncio.get_running_loop().create_future()

        async def makes():
            return await made

        gen._jobs["f" * 24] = (0.0, asyncio.create_task(makes()))
        assert (await gets(it, f"/v1/gen/{'f' * 24}"))[0] == 202
        made.set_result(b"\xff\xd8 a picture")
        await asyncio.sleep(0)
        assert await gets(it, f"/v1/gen/{'f' * 24}") == (200, b"\xff\xd8 a picture")
    built(tmp_path, monkeypatch, test)


def test_one_who_hangs_up_waits_for_nothing_more(tmp_path, monkeypatch):
    async def test(it):
        there = name((await says(it))[1])
        voice = await it.provider.call(1)
        waiting = []
        really = tts.fetch

        async def fetch(clip):
            waiting.append(clip)
            try:
                return await really(clip)
            finally:
                waiting.remove(clip)

        monkeypatch.setattr(tts, "fetch", fetch)
        async with Upload(it.mac.hosting.headset_door.port, "GET", there, it.player.wearer.passes):
            await settles(lambda: waiting)
        await settles(lambda: not waiting)
        await voice.says(200, b"ID3")
        assert await gets(it, there) == (200, b"ID3") and it.paid == 1, "and it is there for the next"
    built(tmp_path, monkeypatch, test)


def test_what_breaks_is_told(tmp_path, monkeypatch):
    async def test(it):
        def start(*_about):
            raise RuntimeError("it broke")

        monkeypatch.setattr(tts, "start", start)
        status, said = await says(it)
        assert (status, said["code"]) == (500, "broke")
    built(tmp_path, monkeypatch, test)


def test_nothing_is_left_when_the_wearer_has_gone(tmp_path, monkeypatch):
    """Not what was said, nor what was answered, nor the voices of it: not in the builder either, which has its own memory."""
    monkeypatch.setattr(config, "TURNS_PER_MINUTE", 1)

    async def test(it):
        await it.player.says(A, "a marmalade ball")
        call = await it.provider.call(1)
        await call.ends(BALL, SAID, {"op": "done"})
        await (await it.provider.call(2)).says(200, b"ID3")                 # the voice of "There's your ball."
        await settles(lambda: it.shown(A)[-1:] == ["done"])
        there = name((await says(it))[1])
        voice = await it.provider.call(3)
        gen._jobs["f" * 24] = (0.0, asyncio.create_task(asyncio.sleep(60)))
        session = main.state.sessions.find(it.site.session)
        assert session.history and len(tts._clips) == 2
        await it.lost()
        it.mac.passes(61)
        await settles(lambda: voice.gone, "a voice is still made for nobody")
        assert not tts._clips and not tts._said and not gen._jobs
        assert main.state.sessions.find(it.site.session) is None and not [each for each in main.state.sessions._sessions if it.player.wearer.admitted["participant"] in each]
        await it.player.back()
        assert (await gets(it, there))[0] == 404
        again = await says(it)
        assert again[0] == 200 and name(again[1]) != there, "and whoever comes next has a minute of their own"
        await it.provider.call(4)
        it.site.stands_there = True
        await it.player.says("b" * 16, "a box")
        assert "marmalade" not in (await it.provider.call(5)).content
        assert [status for _, status, _ in it.site.answers] == [200, 409, 200], "the builder is told what stands, and not what was said"
    built(tmp_path, monkeypatch, test)
