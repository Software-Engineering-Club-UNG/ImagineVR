"""The smoke suite itself, against a stub provider: a script for the model, or for the whole server."""

import importlib.util
import json
from pathlib import Path

import httpx
import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import config, gen, llm, main, tts

from test_fanout import who_is_asked

PATH = Path(__file__).resolve().parents[1] / "scripts" / "smoke.py"
spec = importlib.util.spec_from_file_location("smoke", PATH)
smoke = importlib.util.module_from_spec(spec)
spec.loader.exec_module(smoke)

TOKEN = "s3cret-app-token"
HEALTH = {"model": "stub", "catalog_version": "c1", "capabilities": ["play-v1", "gen-v1"]}
DONE = {"op": "done", "outcome": "world_changed"}
SWORD = {"op": "give", "asset": "sword", "id": "sword"}
TWO = ("modern", [("two turns", [("build it", smoke.built), ("give me a sword", smoke.has("give"))])])


def stubbed(*answers):
    """A server that answers each turn with the next of these streams, and remembers what it was sent."""
    sent = []

    def answer(request):
        if request.url.path == "/v1/health":
            return httpx.Response(200, json=HEALTH)
        sent.append((request.headers, json.loads(request.content)))
        stream = answers[len(sent) - 1]
        return httpx.Response(200, text="".join("\n" + json.dumps(s) + "\n" for s in stream))

    return httpx.Client(transport=httpx.MockTransport(answer)), sent


def report(client, *suites):
    lines = []
    return smoke.run(client, "http://stub", TOKEN, suites, lines.append), "\n".join(lines)


@pytest.mark.parametrize("first, why", [
    ([{"op": "error", "message": "boom " + TOKEN}, {"op": "done", "outcome": "failed"}], "error: boom ***"),
    ([SWORD, DONE, DONE], "2 `done` statements"),
    ([SWORD], "0 `done` statements"),
    ([DONE, SWORD], "after `done`"),
    ([SWORD, {"op": "done", "outcome": "failed"}], "ended failed"),
], ids=["an error", "done twice", "never done", "done too soon", "failed"])
def test_a_bad_first_turn_fails_the_scenario_whatever_the_second_would_say(first, why):
    client, sent = stubbed(first, [SWORD, DONE])
    code, text = report(client, TWO)
    assert code == 1 and len(sent) == 1, "it stops at the step that failed"
    assert "[modern] two turns" in text and 'turn 1 of 2 "build it"' in text and why in text
    assert "first " in text and "total " in text
    assert TOKEN not in text


def test_each_profile_sends_what_its_app_sends():
    client, sent = stubbed([SWORD, DONE], [SWORD, DONE], [SWORD, DONE])
    code, text = report(client, TWO, ("legacy", [("old", [("give me a sword", smoke.has("give"))])]))
    assert code == 0, text
    assert [h["x-client-capabilities"] for h, _ in sent] == [smoke.PROFILES["modern"]] * 2 + [smoke.PROFILES["legacy"]]
    assert all(h["x-app-token"] == TOKEN and h["x-catalog-version"] == "c1" for h, _ in sent)
    assert sent[0][0]["x-session-id"] == sent[1][0]["x-session-id"] != sent[2][0]["x-session-id"]
    assert TOKEN not in text


def test_the_profiles_are_the_headsets_own():
    client = (PATH.parents[2] / "client/Assets/ImagineVR/Scripts/Net/TurnClient.cs").read_text(encoding="utf-8")
    # goal-v1 is last until the headset shows the mark (#262): the app that does says it, and this line then asks for all of them again
    assert any(f'"{said}"' in client for said in (smoke.PROFILES["modern"], smoke.PROFILES["modern"].removesuffix(",goal-v1")))


def test_an_older_app_must_not_be_sent_what_it_cannot_play():
    client, _ = stubbed([{"op": "var", "name": "score"}, SWORD, DONE])
    code, text = report(client, ("legacy", [("old", [("give me a sword", smoke.has("give"))])]))
    assert code == 1 and "an older app was sent var" in text


# ---- the whole server, with only the model replaced

FOREST = [{"op": "sky", "preset": "dawn"}, {"op": "terrain", "type": "hills"},
          *({"op": "scatter", "id": f"s{i}", "asset": "pine_tree", "count": 5} for i in range(3)),
          {"op": "spawn", "id": "bob", "asset": "person", "name": "Bob", "persona": "A baker.", "behavior": "wander"},
          {"op": "say", "text": "A forest."}]
DETAIL = [{"op": "scatter", "id": "rocks", "asset": "rock", "count": 8}]
PLAY = [{"op": "var", "name": "score"}, {"op": "when", "id": "w", "event": "hit", "target": "rock", "do": [{"act": "add", "var": "score"}]},
        {"op": "say", "text": "Hit the rocks."}]


@pytest.fixture
def server(monkeypatch):
    replies = {"director": FOREST, "detail": DETAIL, "play": PLAY, "npc": [{"op": "speak", "text": "Bread."}],
               "event": [{"op": "narrate", "text": "She is free."}]}
    calls = []

    async def fake(system_prompt, content, model=None):
        who = who_is_asked(content)
        calls.append(who)
        if isinstance(replies[who], Exception):
            raise replies[who]
        for line in replies[who]:
            yield json.dumps(line)

    monkeypatch.setattr(llm, "stream_lines", fake)
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "APP_TOKEN", TOKEN)
    monkeypatch.setattr(config, "DEPTH", 2)
    monkeypatch.setattr(tts, "enabled", lambda: False)
    monkeypatch.setattr(gen, "enabled", lambda: False)
    main.load_files(force=True)
    return TestClient(app), replies, calls


def cases(*titles):
    return [case for case in smoke.CASES if case[0] in titles]


DEPTH = "a place has depth and something to do"


def test_the_modern_profile_reaches_the_third_version(server):
    client, _, calls = server
    code, text = report(client, ("modern", cases(DEPTH, "a character answers for themselves",
                                                 "the story goes on when something happens in it")))
    assert code == 0, text
    assert {"director", "detail", "play", "npc", "event"} <= set(calls)


def test_the_legacy_profile_gets_one_call_and_no_new_words(server):
    client, replies, calls = server
    replies["director"] = [{"op": "give", "asset": "sword"}, {"op": "var", "name": "score"}]
    code, text = report(client, ("legacy", smoke.COMPATIBILITY[:1]))
    assert code == 0, text
    assert calls == ["director"]


def test_a_worker_that_never_answers_is_noticed(server):
    client, replies, _ = server
    replies["play"] = llm.LLMError("down")
    code, text = report(client, ("modern", cases(DEPTH)))
    assert code == 1 and "turn 1 of 1" in text and "not what was asked for" in text, text
