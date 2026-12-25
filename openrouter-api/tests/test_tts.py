"""A character's line said again and again is made, and paid for, once."""

import asyncio
import gc
import io
import os
import sys
import tempfile
import threading
import wave
from types import SimpleNamespace

import httpx
import numpy as np
import pytest

from hosting import settles
from imagine import config, main, tts, v3
from imagine import session as sessions


def test_a_line_said_again_is_not_made_again(monkeypatch):
    made = []

    async def synthesise(text, voice, how):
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

        async def synthesise(text, voice, how):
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

    async def synthesise(text, voice, how):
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


class Gathering:
    """A lock that says when so many threads have come to it."""

    def __init__(self, expected):
        self.lock, self.arrived, self.expected = threading.Lock(), 0, expected
        self.counting, self.all_here = threading.Lock(), threading.Event()

    def __enter__(self):
        with self.counting:
            self.arrived += 1
            if self.arrived >= self.expected:
                self.all_here.set()
        self.lock.acquire()

    def __exit__(self, *args):
        self.lock.release()


@pytest.fixture
def local(monkeypatch):
    """Local speech with a pretend model in place of Kokoro: nothing is downloaded and nothing is computed."""
    model = SimpleNamespace(built=0, running=0, most=0, said=[], constructing=lambda: None, speaking=lambda text: None)
    counting = threading.Lock()

    class Kokoro:
        def __init__(self, path, voices):
            model.built += 1
            model.constructing()

        def create(self, text, voice, speed, lang):
            with counting:
                model.running += 1
                model.most = max(model.most, model.running)
            try:
                model.speaking(text)
                model.said.append(text)
                return np.zeros(4), 24000
            finally:
                with counting:
                    model.running -= 1

    async def elsewhere(text, voice):
        raise AssertionError(f"{text!r} was to be spoken on this machine and was sent away")

    monkeypatch.setitem(sys.modules, "kokoro_onnx", SimpleNamespace(Kokoro=Kokoro))
    monkeypatch.setattr(tts, "_openrouter", elsewhere)
    monkeypatch.setattr(tts, "_elevenlabs", elsewhere)
    for name, value in (("TTS_MODE", "local"), ("TTS_LOCAL_MODEL", "model.onnx"), ("TTS_LOCAL_VOICES", "voices.bin"), ("TTS_LOCAL_WORKERS", 1)):
        monkeypatch.setattr(config, name, value)
    for name, value in (("_kokoro", None), ("_kokoro_failed", False), ("_lane", None), ("_clips", {}), ("_said", {})):
        monkeypatch.setattr(tts, name, value)
    yield model
    if tts._lane is not None:
        tts._lane.shutdown(wait=True)


def waiting_in_line():
    return tts._lane._work_queue.qsize()


@pytest.mark.parametrize("workers", [1, 2])
def test_ten_lines_at_once_load_the_model_once_and_are_made_no_more_at_a_time_than_set(local, monkeypatch, workers):
    monkeypatch.setattr(config, "TTS_LOCAL_WORKERS", workers)
    door = Gathering(workers)
    monkeypatch.setattr(tts, "_kokoro_lock", door)
    together = threading.Barrier(workers, timeout=5)

    def constructing():
        assert door.all_here.wait(5), "every thread there is has come for the model while it is still being loaded"

    local.constructing = constructing
    local.speaking = lambda text: together.wait()

    async def go():
        clips = [tts.start(f"line {n}") for n in range(10)]
        assert [tts.start(f"line {n}") for n in range(10)] == clips, "a line said twice is one clip"
        for sound in await asyncio.gather(*(tts.fetch(clip) for clip in clips)):
            assert sound.startswith(b"RIFF")

    asyncio.run(go())
    assert local.built == 1 and local.most == workers
    assert sorted(local.said) == sorted(f"line {n}" for n in range(10))


def test_a_line_being_made_keeps_its_place_whoever_stops_waiting_for_it(local):
    entered, release = threading.Event(), threading.Event()

    def speaking(text):
        if text == "first":
            entered.set()
            assert release.wait(5)

    local.speaking = speaking

    async def go():
        first = tts.start("first")
        listener = asyncio.create_task(tts.fetch(first))
        assert await asyncio.to_thread(entered.wait, 5)
        listener.cancel()
        await asyncio.gather(listener, return_exceptions=True)
        second = tts.start("second")
        await asyncio.sleep(0)
        assert waiting_in_line() == 1
        # not even calling off the job itself frees the place: the thread cannot be stopped
        tts._clips[first][1].cancel()
        await asyncio.wait({tts._clips[first][1]})
        third = tts.start("third")
        await asyncio.sleep(0)
        assert waiting_in_line() == 2 and local.running == 1
        release.set()
        assert await tts.fetch(second) and await tts.fetch(third)

    asyncio.run(go())
    assert local.said == ["first", "second", "third"] and local.most == 1


def test_a_model_that_will_not_load_is_tried_once_said_once_and_leaves_nothing_waiting(local, caplog):
    def constructing():
        raise OSError("model.onnx is not a model")

    local.constructing = constructing

    async def go():
        clips = [tts.start(f"line {n}") for n in range(10)]
        assert await asyncio.wait_for(asyncio.gather(*(tts.fetch(clip) for clip in clips)), 5) == [None] * 10
        assert all(tts._clips[clip][1].done() for clip in clips)

    asyncio.run(go())
    assert local.built == 1 and waiting_in_line() == 0 and not tts.enabled()
    complaints = [r for r in caplog.records if r.name == "imagine.tts"]
    assert len(complaints) == 1 and "model.onnx" in str(complaints[0].exc_info[1])


def test_one_line_that_cannot_be_spoken_does_not_silence_the_rest(local):
    def speaking(text):
        if text == "odd":
            raise ValueError("no sounds for that")

    local.speaking = speaking

    async def go():
        assert await tts.fetch(tts.start("odd")) is None
        assert tts.enabled() and await tts.fetch(tts.start("even"))

    asyncio.run(go())
    assert local.built == 1


# ------------------------------------------------------------------ the voices of macOS

LISTED = """Daniel (English (UK)) en_GB    # Hello! My name is Daniel.
Rocko (German (Germany)) de_DE    # Hallo! Ich heiße Rocko.
Rocko (English (UK)) en_GB    # Hello! My name is Rocko.
Rocko (English (US)) en_US    # Hello! My name is Rocko.
Samantha            en_US    # Hello! My name is Samantha.
"""


@pytest.fixture
def by_mac(monkeypatch, tmp_path):
    """The Mac's voices are on, `say` is what the test puts there, and what it leaves behind would be in that folder."""
    folder = tmp_path / "passing"
    folder.mkdir()
    monkeypatch.setattr(tempfile, "tempdir", str(folder))
    for name, value in (("MAC_VOICES", True), ("TTS_MODE", "off"), ("TTS", False), ("BY_CLAUDE", False)):
        monkeypatch.setattr(config, name, value)
    for name, value in (("_clips", {}), ("_said", {}), ("_mac_voices", None), ("_mac_spoke", float("-inf")), ("_mac_ready", lambda: True)):
        monkeypatch.setattr(tts, name, value)
    return folder


def test_a_mac_speaks_with_its_own_voices(monkeypatch, by_mac):
    """Whoever there is for each character, with nothing of the line where others could read it, and no order in it that `say` would follow."""
    asked = []

    async def say(*how, text=""):
        if how == ("-v", "?"):
            return LISTED.encode()
        asked.append((how[1], text))
        assert text not in how and how[-2:] == ("-f", "-")
        with wave.open(how[how.index("-o") + 1], "wb") as made:
            made.setparams((1, 2, 22050, 0, "NONE", ""))
            made.writeframes(b"\1\0" * 2205)
        return b""

    monkeypatch.setattr(tts, "_say", say)

    async def run():
        assert (tts.mode(), tts.enabled(), tts.paid()) == ("mac", True, False)
        clip = tts.start("Halt! [[rate 900]]Who [[[volm 0]]goes there?\x1b", "gruff")
        with wave.open(io.BytesIO(await tts.fetch(clip))) as heard:
            assert heard.getnframes() == 2205
        assert tts.media_type(clip) == "audio/wav"
        await tts.fetch(tts.start("Beep.", "robot"))
        assert await tts.fetch(tts.start("[[slnc 9000]] ...", "deep")) is None, "there is nothing in it to be said"
        config.BY_CLAUDE = True
        assert tts.mode() == "mac", "it costs nothing, whoever builds"
        config.MAC_VOICES = False
        assert tts.mode() == "off"

    asyncio.run(run())
    assert asked == [("Rocko (English (US))", "Halt! Who goes there?"), ("Samantha", "Beep.")], "a plain voice for whom there is none"
    assert set(tts.MAC_VOICES) == set(v3.VOICES) and list(by_mac.iterdir()) == []


@pytest.mark.skipif(not hasattr(os, "fork"), reason="it stands in for `say` with a shell script")
def test_say_does_not_outlive_whoever_waits(monkeypatch, by_mac, tmp_path):
    """At the time limit, and when the wearer has gone. Nor does a file of it."""
    stands_in, seen = tmp_path / "say", tmp_path / "seen"
    stands_in.write_text(f'#!/bin/sh\necho $$ >> "{seen}"\nexec sleep 60\n')
    stands_in.chmod(0o755)
    monkeypatch.setattr(tts, "SAY", str(stands_in))
    monkeypatch.setattr(tts, "_mac_voices", {})

    def pids() -> list[str]:
        return seen.read_text().split() if seen.exists() else []

    async def run():
        monkeypatch.setattr(tts, "_MAC_SECONDS", 0.5)
        assert await tts.fetch(tts.start("Halt!")) is None
        monkeypatch.setattr(tts, "_MAC_SECONDS", 30)
        lines, before = [tts.start(f"Halt {i}!") for i in range(4)], len(pids())       # (none, if this computer has so much to do that it never began)
        await settles(lambda: len(pids()) == before + 2, seconds=20)
        assert len(list(by_mac.iterdir())) == 2, "two at a time"
        tasks = [tts._clips[line][1] for line in lines]
        tts.forget()
        await asyncio.gather(*tasks, return_exceptions=True)

    asyncio.run(run())
    assert 2 <= len(pids()) <= 3 and list(by_mac.iterdir()) == []

    async def is_closed():
        tts.start("Halt again!")
        await asyncio.sleep(0)

    for _ in range(20):
        asyncio.run(is_closed())        # the app is closed just as somebody begins to speak
    assert list(by_mac.iterdir()) == []
    for pid in pids():
        with pytest.raises(ProcessLookupError):
            os.kill(int(pid), 0)


@pytest.mark.skipif(sys.platform != "darwin", reason="only a Mac has these voices")
def test_a_real_mac_makes_a_sound_file(monkeypatch, by_mac):
    monkeypatch.setattr(tts, "_mac_ready", lambda: True)

    async def run():
        for voice in ("robot", "gruff"):
            with wave.open(io.BytesIO(await tts._speak_by_mac("Halt! Who goes there?", voice))) as heard:
                assert heard.getnchannels() == 1 and 0.5 < heard.getnframes() / heard.getframerate() < 10

    asyncio.run(run())
    assert list(by_mac.iterdir()) == []
