"""Keeping a world: the statement, the prompt that goes with it, and the server's memory after a load."""

import asyncio
import json

from fastapi.testclient import TestClient

from imagine import config, llm, saves
from imagine.language import Checker, WorldState
from imagine.main import app, load_files, state
from imagine.router import modules_for
from imagine.session import Session
from imagine.turn import run_turn

from test_prompts import CATALOG, PROMPTS


def check(raw, play=True):
    return Checker(CATALOG, WorldState(), play=play).check(raw)


def test_the_statement_is_repaired_not_refused():
    assert check({"op": "saves", "act": "save", "name": "my castle"}) == {"op": "saves", "act": "save", "name": "my castle"}
    assert check({"op": "load", "name": "castle"}) == {"op": "saves", "act": "load", "name": "castle"}
    assert check({"op": "save"}) == {"op": "saves", "act": "save"}
    assert check({"op": "saves", "do": "forget", "name": "x" * 90}) == {"op": "saves", "act": "delete", "name": "x" * 40}
    assert check({"op": "saves", "act": "dance"}) == {"op": "saves", "act": "list"}
    assert check({"op": "saves", "act": "save"}, play=False) is None, "an older headset is sent nothing new"


def test_the_section_is_sent_only_when_asked_about():
    assert modules_for("save this as my castle")[-1] == "saves"
    assert modules_for("load my castle") == ["saves"]
    assert modules_for("bring back my last world") == ["saves"]
    assert "saves" not in modules_for("make it night")
    assert len(PROMPTS.sections["saves"]) < 1500
    assert '"op":"saves"' in PROMPTS.director(["saves"])


def built():
    world = WorldState()
    checker = Checker(CATALOG, world, frame=[3.0, 4.0, 90.0], play=True)
    lines = [checker.check(raw, strict=False) for raw in (
        {"op": "sky", "preset": "clear_noon"}, {"op": "terrain", "type": "hills"},
        {"op": "spawn", "id": "keep", "asset": "person", "at": [0, 0, 6]}, {"op": "var", "name": "score"})]
    return world, "\n".join(json.dumps(line) for line in lines)


def test_a_restored_session_remembers_what_the_first_one_did():
    world, body = built()
    session = Session("s")
    session.spoken_with("bob").append(("hi", "hello"))
    assert saves.restore(session, body.encode()) == 4
    assert session.world.render() == world.render()
    assert not session.talk


def test_damaged_and_foreign_lines_are_left_out():
    session = Session("s")
    body = '\n'.join(['{"op":"sky","preset":"clear_noon"}', '{"op":"spawn","id":"a","asset":"rock","at":["x",0,1],"frame":[1,1,1]}',
                      '{"op":"make"}', '{"op":"say","text":"hi"}', '{"op":"terr', '[1]', '{"op":"spawn","id":"b","asset":"rock"}'])
    assert saves.restore(session, body.encode() + b"\n\xff\xfe") == 2
    assert list(session.world.things) == ["b"]
    session.world.render([1.0, 2.0, 30.0])


def test_the_restore_route(monkeypatch):
    monkeypatch.setattr(config, "APP_TOKEN", "t")
    load_files()        # as the server does when it starts, which this client does not wait for
    client = TestClient(app)
    headers = {"X-App-Token": "t", "X-Session-Id": "restore-test"}
    _, body = built()
    assert client.post("/v1/session/restore", headers=headers, content=body).status_code == 204
    assert "keep" in state.sessions.get("restore-test").world.things
    assert client.post("/v1/session/restore", headers={"X-App-Token": "no"}, content=body).status_code == 401
    assert client.post("/v1/session/restore", headers=headers, content=b"x" * (saves.MAX_BYTES + 1)).status_code == 413


def turn(monkeypatch, lines):
    async def stream(system, content, model=None):
        for line in lines:
            yield json.dumps(line)

    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(llm, "stream_lines", stream)

    async def run():
        return [s async for s in run_turn(Session("s"), CATALOG, PROMPTS, text="load my castle", capabilities="play-v1")]

    return asyncio.run(run())


def test_nothing_else_is_built_after_a_load(monkeypatch):
    out = turn(monkeypatch, [{"op": "saves", "act": "load", "name": "castle"}, {"op": "sky", "preset": "night"},
                             {"op": "say", "text": "Here it comes."}])
    assert [s["op"] for s in out if s["op"] not in ("status", "done")] == ["saves", "say"]
