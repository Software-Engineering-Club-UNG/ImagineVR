"""
One request is one paid turn, whatever the network does (#302), and the words are the builder's and the wearer's, and never the world's (#282).
The server's own turn is behind the doors here, and what a provider is asked is counted.
"""

import ast
import asyncio
import json
from pathlib import Path

import pytest

from building import BALL, CAPS, SAID, Apart, built
from headset import asks
from hosting import settles
from imagine import config, main, provider, tts
from imagine.hosted_turn import HostedTurns
from test_hosted_wishes import recording

A, B, C = "a" * 16, "b" * 16, "c" * 16
DONE = {"op": "done"}


@pytest.fixture
def at_once(monkeypatch):
    """What is asked again is asked again without a pause."""
    monkeypatch.setattr(provider, "JITTER", 0.0)


@pytest.fixture
def handed(monkeypatch) -> list[dict]:
    """What each turn was begun with."""
    began, really = [], main.run_turn

    def run(session, *about, **how):
        began.append({"session": session.id, **how})
        return really(session, *about, **how)

    monkeypatch.setattr(main, "run_turn", run)
    return began


async def over(it, request: str) -> list:
    """What was shown of it, when it is."""
    await settles(lambda: request not in it.player.asked.told and it.player.asked._to_send[:1] != [request], "it did not end")
    return it.shown(request)


def test_what_is_typed_is_one_request_and_the_world_hears_none_of_it(tmp_path, monkeypatch, handed):
    async def test(it):
        it.mac.caps = ("play-v1", "structures-v2", "something-new")
        await it.lost()
        await it.player.back()
        status, _turn = await it.player.wearer.wishes(it.mac.hosting.headset_door.port, A, "put a marmalade ball there", X_Talk_To="rosa", X_Preferences="soft=stone")
        assert status == 200
        call = await it.provider.call(1)
        assert "marmalade" in call.content
        await call.ends({"op": "think", "text": "a ball"}, BALL, SAID, DONE)
        await settles(lambda: it.wishes._all[A].over)
        assert it.paid == 1 and it.wishes._all[A].asked == 1
        [began] = handed
        assert (began["talk_to"], began["preferences"], began["capabilities"], began["request"]) == ("rosa", "soft=stone", "play-v1,structures-v2", (A, 1))
        assert [stmt["op"] for _, stmt in it.site.lines if stmt["op"] in ("think", "say", "spawn", "done")] == ["think", "spawn", "say", "done"] and it.site.lines[-1][1]["op"] == "done"
        assert all(stmt == {"op": stmt["op"]} for _, stmt in it.site.lines if stmt["op"] in ("think", "say"))
        assert "marmalade" not in json.dumps(it.site.app.told) + json.dumps(it.site.lines) and "There's" not in json.dumps(it.site.lines)
    built(tmp_path, monkeypatch, test)


def test_what_is_said_is_made_out_once_and_told_at_once(tmp_path, monkeypatch, handed):
    async def test(it):
        it.site.plays = False
        await it.player.says(A, recording(2))
        call = await it.provider.call(1)
        await settles(lambda: it.recogniser.text in it.shown(A))
        assert it.shown(A) == ["heard", "transcribing", it.recogniser.text, "asking"]
        assert handed[0]["audio"] == recording(2) and "red ball" in call.content
        await call.ends(BALL, SAID, DONE)
        await it.site.goes_on()
        assert (await over(it, A))[-3:] == ["building", SAID["text"], "done"]
        assert (it.recogniser.asked, it.paid) == (1, 1) and it.site.lines[0] == (A, {"op": "transcript"})
    built(tmp_path, monkeypatch, test)


def test_what_does_not_begin(tmp_path, monkeypatch):
    async def test(it):
        async def asks(request, said, path="/v1/turn"):
            answer = await it.site.http.post(path, content=json.dumps(said), headers={"Content-Type": "application/json", "X-App-Token": config.APP_TOKEN, "X-Session-Id": it.site.session, "X-Request-Id": request, "X-Client-Capabilities": CAPS})
            return answer.status_code, answer.json()["code"]

        assert await asks(A, {"wish": True}) == (403, "unknown")
        for said in ({"text": "a ball"}, {"wish": 1}, [], {"wish": True, "x": "y" * 5000}):
            assert await asks(A, said) == (403, "unknown"), "and nobody builds but by a wish"
        assert await asks("x", {"event": "the bridge fell"}) == (403, "unknown")
        assert await asks(A, {"text": "Hello."}, "/v1/speak") == (403, "unknown")
        await it.player.says(A, "a ball")
        call = await it.provider.call(1)
        assert await asks(A, {"wish": True}) == (403, "begun") and await asks(A, {"event": "x"}) == (403, "unknown")
        await it.player.says(B, "a boat")
        assert await asks(B, {"text": "a boat"}) == (403, "unknown"), "not even of one that waits"
        await it.player.wearer.say("stop", request=B)
        await call.ends(BALL, DONE)
        await over(it, A)
        await over(it, B)
        assert await asks(A, {"wish": True}) == (403, "unknown")
        await it.lost()
        assert await asks(A, {"wish": True}) == (403, "not_now") and await asks(C, {"event": "x"}) == (403, "not_now")
        assert it.paid == 1
    built(tmp_path, monkeypatch, test)


def test_more_than_a_minute_may_have(tmp_path, monkeypatch):
    monkeypatch.setattr(config, "TURNS_PER_MINUTE", 1)

    async def test(it):
        await it.player.says(A, "a ball")
        await (await it.provider.call(1)).ends(BALL, DONE)
        await over(it, A)
        await it.player.says(B, "a ball")
        assert (await over(it, B))[-2:] == ["failed", "cost nothing"] and it.wishes._all[B].code == "too_often"
        await settles(lambda: it.site.answers[-1] == (B, 429, "too_often"))
        assert it.paid == 1
    built(tmp_path, monkeypatch, test)


def test_nothing_is_asked_while_the_world_stands(tmp_path, monkeypatch, at_once):
    """Not for the first time, nor again: what provider.py asks once more is another request, and is counted as one."""
    async def test(it):
        it.recogniser.go.clear()
        await it.player.says(A, recording())
        await settles(lambda: it.recogniser.asked)
        await it.lost()
        it.recogniser.go.set()
        await asyncio.sleep(0.1)
        assert it.paid == 0 and it.wishes._all[A].asked == 0
        await it.player.back()
        first = await it.provider.call(1)
        await it.lost()
        await first.says(503, Retry_After="0")
        await settles(lambda: it.wishes._all[A].asked == 0, "it was certainly turned away, and has cost nothing")
        await asyncio.sleep(0.1)
        assert it.paid == 1
        await it.player.back()
        await (await it.provider.call(2)).ends(BALL, SAID, DONE)
        assert (await over(it, A))[-2:] == [SAID["text"], "done"]
        assert it.paid == 2 and (it.wishes._all[A].asked, it.wishes._all[A].calls) == (1, 2) and it.recogniser.asked == 1
        it.mac.hosting.traces.close()
        traced = [json.loads(line) for path in (tmp_path / "trace").iterdir() for line in path.read_text().splitlines()]
        assert [(each["event"], each["details"].get("call"), each["epoch"]) for each in traced if each["event"] in ("dispatched", "first_token")] == [("dispatched", 1, 2), ("dispatched", 2, 3), ("first_token", 2, 3)]
        assert next(each["details"]["calls"] for each in traced if each["event"] == "turn_over") == 2
    built(tmp_path, monkeypatch, test)


def test_a_voice_waits_like_any_other_request(tmp_path, monkeypatch, at_once):
    monkeypatch.setattr(config, "TTS_MODE", "openrouter")
    monkeypatch.setattr(tts, "_clips", {})
    monkeypatch.setattr(tts, "_said", {})

    async def test(it):
        await it.player.says(A, "how do I sail?")
        call = await it.provider.call(1)
        await it.lost()
        await call.ends({"op": "say", "text": "Pull the rope."}, {"op": "say", "text": "Then let go."}, DONE)
        await asyncio.sleep(0.1)
        assert it.paid == 1
        await it.player.back()
        voices = [await it.provider.call(2), await it.provider.call(3)]
        assert {voice.said["input"] for voice in voices} == {"Pull the rope.", "Then let go."} and {voice.path for voice in voices} == {"/audio/speech"}
        await voices[0].says(400)               # it takes no direction, and is asked again without: another request
        again = await it.provider.call(4)
        assert "instructions" in voices[0].said and "instructions" not in again.said and again.said["input"] == voices[0].said["input"]
        for voice in (voices[1], again):
            await voice.says(200, b"ID3")
        assert (await over(it, A))[-1] == "done"
        assert (it.wishes._all[A].asked, it.wishes._all[A].calls) == (3, 4)
    built(tmp_path, monkeypatch, test)


def test_the_time_of_a_turn_stands_still_with_the_world(tmp_path, monkeypatch):
    monkeypatch.setattr(config, "TURN_SECONDS", 0.8)

    async def test(it):
        it.recogniser.go.clear()
        await it.player.says(A, recording())
        await settles(lambda: it.recogniser.asked)
        await it.lost()
        await asyncio.sleep(1.0)
        await it.player.back()
        it.recogniser.go.set()
        call = await it.provider.call(1)
        await it.lost()
        await asyncio.sleep(0.5)
        await it.player.back()
        await call.ends(BALL, SAID, DONE)
        assert (await over(it, A))[-2:] == [SAID["text"], "done"]
        await it.player.says(B, "another")
        late = await it.provider.call(2)
        await it.lost()
        await it.player.back()
        await settles(lambda: late.gone, "and it goes on when the world does")
        assert (await over(it, B))[-2:] == ["failed", "may have cost something"] and it.wishes._all[B].code == "too_slow"
    built(tmp_path, monkeypatch, test)


def test_a_turn_that_breaks_is_an_end_too(tmp_path, monkeypatch):
    """Whatever is behind it: an answer that is none, one that breaks off, and an empty line, which only says that it goes on."""
    async def test(it):
        async def nothing(_scope, _receive, _send):
            raise RuntimeError("it broke")

        async def refuses(_scope, _receive, send):
            await send({"type": "http.response.start", "status": 400, "headers": []})
            await send({"type": "http.response.body", "body": b'{"message":"unreadable audio"}'})

        async def partway(_scope, _receive, send):
            await send({"type": "http.response.start", "status": 200, "headers": []})
            await send({"type": "http.response.body", "body": b"\n", "more_body": True})
            await send({"type": "http.response.body", "body": json.dumps(BALL).encode() + b"\n", "more_body": True})
            raise RuntimeError("it broke")

        said = []

        async def asks(request, app):
            await it.player.wearer.wishes(it.mac.hosting.headset_door.port, request, "a ball")
            said.clear()

            async def receive():
                return {"type": "http.request", "body": b'{"wish":true}'}

            async def send(message):
                said.append(message)

            await HostedTurns(app, it.host)({"type": "http", "method": "POST", "path": "/v1/turn", "headers": [(b"x-request-id", request.encode())]}, receive, send)
            return it.wishes._all[request]

        it.site._reading.cancel()           # it would ask by itself
        wish = await asks(A, nothing)
        assert (wish.state, wish.code, said[0]["status"]) == ("failed", "broke", 403)
        wish = await asks(B, refuses)
        assert (wish.state, wish.code, said[0]["status"]) == ("failed", "broke", 400)
        wish = await asks(C, partway)
        assert wish.written and wish.lines == 1 and [each.get("body") for each in said[1:]] == [b"\n", json.dumps(BALL, separators=(",", ":")).encode() + b"\n", b""]
    built(tmp_path, monkeypatch, test)


def test_all_of_it_with_what_hosts_in_its_own_thread(tmp_path, monkeypatch, at_once):
    """The other tests have both in one, so that they can move the clock."""
    monkeypatch.setattr(config, "TTS_MODE", "openrouter")
    monkeypatch.setattr(tts, "_clips", {})
    monkeypatch.setattr(tts, "_said", {})

    async def test(it):
        port = it.mac.hosting.headset_door.port
        await it.player.says(A, recording())
        call = await it.provider.call(1)
        await it.player.says(B, "a box")
        await it.lost()
        await call.says(503, Retry_After="0")
        await asyncio.sleep(0.2)
        assert it.paid == 1
        await it.player.back()
        call = await it.provider.call(2)
        await call.writes(BALL, SAID)
        voice = await it.provider.call(3)
        await voice.says(200, b"ID3")
        await call.ends(DONE)
        assert (await over(it, A))[-2:] == [SAID["text"], "done"]
        there = next(each["s"]["audio"] for each in it.player.wearer.told if each["k"] == "told" and each["s"]["op"] == "say")
        assert await asks(port, "GET", there[there.index("/v1/"):], it.player.wearer.passes) == (200, b"ID3")
        call = await it.provider.call(4)
        await call.writes(BALL)
        await it.player.wearer.say("stop", request=B)
        assert (await over(it, B))[-2:] == ["stopped", "may have cost something"]
        await settles(lambda: call.gone)
        assert it.paid == 4 and it.recogniser.asked == 1
        await it.player.wearer.say("leave")
        await settles(lambda: not tts._clips and main.state.sessions.find(it.site.session) is None)
    built(tmp_path, monkeypatch, test, kind=Apart)


def test_there_is_no_request_that_costs_anything_but_by_leave():
    """Whoever adds one has to send it within `leave.to_ask`: else it is paid for while the world stands, and in nobody's count."""
    free = {"account.py": "/key", "offered.py": "/models", "weights.py": "speech files"}         # questions, and no work of a model
    seen = []
    for path in sorted((Path(__file__).resolve().parents[1] / "imagine").glob("*.py")):
        tree = ast.parse(path.read_text(encoding="utf-8"))
        gated = {id(inside) for block in ast.walk(tree) if isinstance(block, ast.AsyncWith) and any("leave.to_ask" in ast.unparse(each.context_expr) for each in block.items) for inside in ast.walk(block)}
        for call in (each for each in ast.walk(tree) if isinstance(each, ast.Call) and isinstance(each.func, ast.Attribute)):
            who = ast.unparse(call.func)
            if who in ("client.post", "client.get", "client.stream", "client.request", "client.send", "client().stream", "client().post", "llm.stream_lines", "httpx.post", "httpx.get", "httpx.stream") and path.name not in free:
                seen.append((path.name, who, id(call) in gated))
    assert ("llm.py", "client().stream", False) in seen         # which only turn.py asks for, and by leave
    assert [each for each in seen if not each[2]] == [("llm.py", "client().stream", False)] and {each[0] for each in seen} == {"gen.py", "llm.py", "notes.py", "tts.py", "turn.py"}
