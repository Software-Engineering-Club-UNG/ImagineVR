"""What people say, and what is written for them, stays out of the log unless whoever runs the server asks for it."""

import json
import logging
import os
import subprocess
import sys

import pytest

from imagine import config, gen, llm, private, saves, stt, tts
from imagine.session import Session

from test_fanout import run

SECRET = "marzipan"        # in everything a person or a model writes here
KEY = "sk-or-the-key"
SMITH = {"op": "spawn", "id": "smith", "asset": "villager", "at": [0, 0, 3], "name": "Marzipan Bram"}


def http_error(*_):
    return llm.LLMError(f"OpenRouter HTTP 429: too much was asked: 'build a {SECRET} castle' with {KEY}")


def typed(monkeypatch):
    run(monkeypatch, {"director": [{"op": "say", "text": f"A {SECRET} castle."}, {"op": "spawn", "id": SECRET, "asset": f"{SECRET}_castle", "at": [0, 0, 9]}]},
        text=f"build a {SECRET} castle")


def spoken(monkeypatch):
    async def heard(*_):
        return f"build a {SECRET} castle"
    monkeypatch.setattr(stt, "transcribe", heard)
    run(monkeypatch, {"director": [{"op": "say", "text": "Done."}]}, text=None, audio=b"RIFF")


def misheard(monkeypatch):
    async def broken(*_):
        raise ValueError(f"could not decode {SECRET}")
    monkeypatch.setattr(stt, "transcribe", broken)
    run(monkeypatch, {"director": []}, text=None, audio=b"RIFF")


def in_conversation(monkeypatch):
    session = Session("s")
    session.world.apply(SMITH)
    run(monkeypatch, {"npc": [{"op": "speak", "text": f"No {SECRET} here."}, {"op": "sky", "preset": SECRET}]}, text=f"any {SECRET}?", session=session, talk_to="smith")


def dropped(monkeypatch):
    run(monkeypatch, {"director": [{"op": "sky", "preset": "dusk"}, {"op": "terrain", "type": "dunes"}, {"op": "modify", "tint": SECRET}, {"op": "when", "event": SECRET, "do": []}, {"op": "spawn", "note": SECRET},
                                   {"op": "when", "id": SECRET, "event": "hit", "target": f"{SECRET}_door", "do": [{"act": "win"}]}],
                      "detail": [{"op": "clear", "why": SECRET}], "play": [{"op": "sky", "preset": SECRET}], "repair": [{"op": "clear", "why": SECRET}]})


def refused(monkeypatch):
    run(monkeypatch, {"director": http_error()}, text=f"build a {SECRET} castle")


def surprised(monkeypatch):
    run(monkeypatch, {"director": KeyError(SECRET)}, text=f"build a {SECRET} castle")


def restored(monkeypatch):
    saves.restore(Session("s"), json.dumps({"op": "spawn", "id": [SECRET], "asset": "barn", "at": [0, 0, 9]}).encode())


def pictures_and_voices(monkeypatch):
    import asyncio

    async def fails(*_):
        raise http_error()

    async def go():
        monkeypatch.setattr(gen, "_make", fails)
        monkeypatch.setattr(tts, "_synthesise", fails)
        gen.start("sky", SECRET)
        tts.start(SECRET)
        for _ in range(4):
            await asyncio.sleep(0)
    asyncio.run(go())


WAYS = [typed, spoken, misheard, in_conversation, dropped, refused, surprised, restored, pictures_and_voices]


def logged(monkeypatch, caplog, way) -> str:
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", KEY)
    caplog.set_level(logging.DEBUG)
    caplog.clear()
    way(monkeypatch)
    return caplog.text      # as it is written, with any traceback


@pytest.mark.parametrize("way", WAYS)
def test_the_log_quotes_nobody(monkeypatch, caplog, way):
    text = logged(monkeypatch, caplog, way)
    assert text and SECRET not in text.lower() and KEY not in text


@pytest.mark.parametrize("way", WAYS)
def test_it_does_when_it_is_asked_to_and_still_gives_no_key_away(monkeypatch, caplog, way):
    monkeypatch.setattr(config, "LOG_CONTENT", True)
    text = logged(monkeypatch, caplog, way)
    assert SECRET in text.lower() and KEY not in text and "RIFF" not in text


@pytest.mark.parametrize("way,said", [(misheard, "transcription failed: ValueError at test_private.py:"), (refused, "LLMError (HTTP 429)"),
                                      (surprised, "KeyError"), (dropped, "when dropped"), (dropped, "sky is not the play call's to write"), (typed, "heard (23 letters)")])
def test_what_went_wrong_can_still_be_told(monkeypatch, caplog, way, said):
    assert said in logged(monkeypatch, caplog, way)


def test_an_error_says_what_it_came_from():
    try:
        try:
            raise TimeoutError(SECRET)
        except TimeoutError as exc:
            raise llm.LLMError("network error") from exc
    except llm.LLMError as exc:
        said = private.failure(exc)
    assert said.startswith("LLMError at test_private.py:") and ", from TimeoutError at test_private.py:" in said and SECRET not in said


@pytest.mark.parametrize("value,quotes", [("", False), ("off", False), ("yes please", False), ("1", False), ("on", True), (" ON ", True)])
def test_only_on_is_yes_after_a_restart(value, quotes):
    done = subprocess.run([sys.executable, "-c", "import json; from imagine import config; print(json.dumps(config.LOG_CONTENT))"],
                          capture_output=True, text=True, env={**os.environ, "IMAGINE_LOG_CONTENT": value})
    assert json.loads(done.stdout) is quotes
