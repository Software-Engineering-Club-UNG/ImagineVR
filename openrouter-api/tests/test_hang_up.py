"""A headset that stops a turn hangs up, and says nothing: the server ends the turn by itself, wherever it was.

A real server on this machine, as the hanging up is between it and the socket. Only the model and the recogniser are pretended.
"""

import asyncio
import json
import threading
import time

import httpx
import pytest
import uvicorn

from imagine import config, llm, main, stt, turn
from test_fanout import NEW
from test_game_check import CROWN

SKY = {"op": "sky", "preset": "dusk"}
STREET = {"op": "spawn", "id": "street", "asset": "crate", "at": [0, 0, 8]}


@pytest.fixture
def server(monkeypatch):
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "APP_TOKEN", "")
    monkeypatch.setattr(stt, "warm_up", lambda: None)
    running = uvicorn.Server(uvicorn.Config(main.app, host="127.0.0.1", port=0, log_level="warning"))
    thread = threading.Thread(target=running.run, daemon=True)
    thread.start()
    until(lambda: running.started)
    yield "http://127.0.0.1:%d" % running.servers[0].sockets[0].getsockname()[1]
    running.should_exit = True
    thread.join(10)
    assert not thread.is_alive()


def until(met, seconds=8):
    end = time.monotonic() + seconds
    while not met():
        assert time.monotonic() < end, "waited too long"
        time.sleep(0.01)


@pytest.mark.parametrize("stage", ["hearing", "planning", "building", "modelling", "repairing"])
def test_a_headset_that_hangs_up_ends_the_turn(monkeypatch, server, stage):
    begun, ended = threading.Event(), threading.Event()

    async def model(system, content, model=None):
        try:
            if stage in ("building", "modelling", "repairing"):
                yield json.dumps(SKY)
                yield json.dumps(STREET)
            if stage == "repairing" and "CANNOT BE PLAYED" not in content:
                yield json.dumps(CROWN)
                return
            if stage == "modelling":
                yield json.dumps({"op": "make", "name": "kiosk", "parts": [{"shape": "cube"}], "refine": "a kiosk"})
                if "MODEL THIS" not in content:
                    return
            begun.set()
            await asyncio.sleep(60)
        finally:
            if begun.is_set():
                ended.set()

    async def hear(audio, hint, replying):
        begun.set()
        await asyncio.sleep(0.5)      # a thread cannot be stopped: what it heard comes to nobody
        return "a town"

    monkeypatch.setattr(llm, "stream_lines", model)
    monkeypatch.setattr(stt, "transcribe", hear)
    who = "hang-up-" + stage
    headers = {"X-Session-Id": who, "X-Client-Capabilities": NEW}
    sent = {"content": stt_wav(), "headers": {**headers, "Content-Type": "audio/wav"}} if stage == "hearing" else {"json": {"text": "a town"}, "headers": headers}
    got = []
    with httpx.Client(base_url=server, timeout=10) as headset:
        with headset.stream("POST", "/v1/turn", **sent) as reply:
            lines = reply.iter_lines()
            if stage in ("building", "modelling", "repairing"):
                while "street" not in got:
                    got += [json.loads(line).get("id") for line in [next(lines)] if line.strip()]
            until(begun.is_set)
        session = main.state.sessions.get(who)
        until(lambda: not session.lock.locked())
        if stage != "hearing":
            until(ended.is_set)

        # it knows of what it sent, whether or not that was played, and of no answer
        assert set(session.world.things) == ({"street"} if stage in ("building", "modelling", "repairing") else set())
        assert not session.history

        # and is there for the next one, which is not mistaken for part of the last
        async def answers(system, content, model=None):
            yield json.dumps({"op": "say", "text": "Here."})

        monkeypatch.setattr(llm, "stream_lines", answers)
        said = headset.post("/v1/turn", json={"text": "hello"}, headers=headers).text
        assert '"Here."' in said and '"outcome":"answered"' in said
        assert [text for text, _ in session.history] == ["hello"]


def test_a_headset_that_hangs_up_on_a_model_that_never_pauses(monkeypatch, server):
    """It has always written more than there is room for, so it is hung up on while it waits to hand a line over."""
    wrote, ended = [], threading.Event()

    async def model(system, content, model=None):
        try:
            for n in range(100_000):
                wrote.append(n)
                yield json.dumps({**STREET, "id": "crate_%d" % n})
        finally:
            ended.set()

    monkeypatch.setattr(llm, "stream_lines", model)
    with httpx.Client(base_url=server, timeout=10) as headset:
        with headset.stream("POST", "/v1/turn", json={"text": "crates"}, headers={"X-Session-Id": "flood", "X-Client-Capabilities": NEW}) as reply:
            lines = reply.iter_lines()
            while '"crate_9"' not in next(lines):
                pass
        until(ended.is_set)
        session = main.state.sessions.get("flood")
        until(lambda: not session.lock.locked())
    assert len(wrote) <= len(session.world.things) + turn.MOST_UNREAD + 1 < 100_000


def test_the_place_told_after_a_stop_is_what_the_next_turn_is_about(monkeypatch, server):
    asked = []

    async def model(system, content, model=None):
        asked.append(content)
        for line in ({"op": "spawn", "id": "house%d" % len(asked), "asset": "house"}, {"op": "say", "text": "Built."}):
            yield json.dumps(line)

    monkeypatch.setattr(llm, "stream_lines", model)
    with httpx.Client(base_url=server, timeout=10) as headset:
        def turn_in(session):
            assert headset.post("/v1/turn", json={"text": "a house"}, headers={"X-Session-Id": session, "X-Client-Capabilities": NEW}).status_code == 200

        turn_in("stopped-a")
        for name, more in (("stopped-b", {"X-Continues-Session": "stopped-a"}), ("stopped-c", {}), ("stopped-d", {"X-Continues-Session": "nobody"})):
            assert headset.post("/v1/session/restore", content=json.dumps(STREET), headers={"X-Session-Id": name, **more}).status_code == 204
            turn_in(name)
            assert '"id":"street"' in asked[-1] and "house1" not in asked[-1]
            assert ("you: Built." in asked[-1]) == (name == "stopped-b")
    assert main.state.sessions.find("nobody") is None


@pytest.mark.parametrize("stopped", [True, False])
def test_what_was_never_played_of_a_stopped_turn_is_gone_and_not_missing(monkeypatch, server, stopped):
    asked = []

    async def model(system, content, model=None):
        asked.append(content)
        for line in ([SKY, STREET, {"op": "spawn", "id": "ghost", "asset": "house"}] if len(asked) == 1 else [{"op": "say", "text": "Here."}]):
            yield json.dumps(line)

    monkeypatch.setattr(llm, "stream_lines", model)
    who, headers = "unplayed-%s" % stopped, {"X-Client-Capabilities": NEW, "X-Outcomes": '{"turn":1,"played":[0,0],"of":[]}'}
    with httpx.Client(base_url=server, timeout=10) as headset:
        said = headset.post("/v1/turn", json={"text": "a town"}, headers={**headers, "X-Session-Id": who}).text
        lines = [line for line in said.splitlines() if line.strip()]
        street = 1 + next(i for i, line in enumerate(lines) if '"street"' in line)
        if stopped:
            told = "\n".join(json.dumps(line) for line in (SKY, STREET))
            assert headset.post("/v1/session/restore", content=told, headers={"X-Session-Id": who + "-on", "X-Continues-Session": who}).status_code == 204
            who += "-on"
        # what the headset says of the reply it stopped at the street, or that was cut off there
        headers["X-Outcomes"] = '{"turn":2,"played":[1,%d],"of":[]}' % street
        assert headset.post("/v1/turn", json={"text": "what is here?"}, headers={**headers, "X-Session-Id": who}).status_code == 200
    assert '"id":"street"' in asked[1]
    assert ("NOT THERE" in asked[1]) == ('"id":"ghost"' in asked[1]) == (not stopped)


def stt_wav() -> bytes:
    import io
    import wave
    out = io.BytesIO()
    with wave.open(out, "wb") as wav:
        wav.setnchannels(1), wav.setsampwidth(2), wav.setframerate(16000)
        wav.writeframes(b"\0\0" * 16000)
    return out.getvalue()
