"""A character is told a short answer that the builder takes for noise."""

import asyncio
from types import SimpleNamespace

import numpy as np
import pytest

from imagine import config, llm, stt, turn
from imagine.session import Session

from test_fanout import CATALOG, NEW, PLAYBOOK, PROMPTS, who_is_asked

SMITH = {"op": "spawn", "id": "smith", "asset": "villager", "at": [0, 0, 3], "name": "Bram"}


def said_aloud(monkeypatch, text, no_speech, talk_to="smith", here=True, capabilities=NEW):
    """What the headset is sent, who was asked, and the session, when Whisper reads `text` out of a recording."""
    asked = []

    async def model(system, content, *_):
        asked.append((who_is_asked(content), content))
        yield '{"op": "speak", "text": "Good."}'

    heard = SimpleNamespace(transcribe=lambda samples, **_: ([SimpleNamespace(text=text, no_speech_prob=no_speech)], None))
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "STT", "local")
    monkeypatch.setattr(stt, "_load_model", lambda: heard)
    monkeypatch.setattr(stt, "wav_to_samples", lambda _: np.zeros(16000, dtype=np.float32))
    monkeypatch.setattr(llm, "stream_lines", model)
    session = Session("s")
    if here:
        session.world.apply(SMITH)

    async def go():
        turn.reset_stt_slots()
        return [s async for s in turn.run_turn(session, CATALOG, PROMPTS, audio=b"", talk_to=talk_to, capabilities=capabilities, playbook=PLAYBOOK)]

    return asyncio.run(go()), asked, session


@pytest.mark.parametrize("text", ["Okay.", "OK", "Thanks!", "Thank you.", "Bye."])
def test_a_character_is_told_a_short_answer_once(monkeypatch, text):
    out, asked, session = said_aloud(monkeypatch, text, 0.1)
    assert [who for who, _ in asked] == ["npc"] and f'THEY SAY TO YOU: "{text}"' in asked[0][1]
    assert {"op": "transcript", "text": text} in out and out[-1]["outcome"] == "answered"
    assert [heard for heard, _ in session.spoken_with("smith")] == [text]


@pytest.mark.parametrize("text,no_speech,how", [
    ("Okay.", 0.5, {}),                             # hardly speech at all
    ("Okay.", 0.9, {}),
    ("you", 0.1, {}),                               # what noise is taken for, and nobody's answer
    ("Thanks for watching!", 0.1, {}),
    ("Okay.", 0.1, {"talk_to": ""}),                # said to the builder
    ("Okay.", 0.1, {"here": False}),                # they have gone: it is no order to build something
    ("Okay.", 0.1, {"capabilities": ""}),           # a headset whose characters do not answer
])
def test_nothing_comes_of_what_is_no_answer(monkeypatch, text, no_speech, how):
    out, asked, session = said_aloud(monkeypatch, text, no_speech, **how)
    assert not asked and out[-1] == {"op": "done", "outcome": "not_understood"}
    assert list(session.world.things) == (["smith"] if how.get("here", True) else []) and not session.history


def test_the_builder_hears_the_rest_as_before(monkeypatch):
    _, asked, _ = said_aloud(monkeypatch, "Okay, build a barn", 0.6, talk_to="")
    assert asked and asked[0][0] == "director"
