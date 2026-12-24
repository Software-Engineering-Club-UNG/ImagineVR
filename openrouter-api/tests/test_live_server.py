"""live_server.py, which the Unity test of a live turn starts (#268): it serves the real app with scripted stand-ins,
and it never outlives whoever started it."""

import json
import os
import subprocess
import sys
import threading
from pathlib import Path

import httpx
import pytest

SERVER = Path(__file__).resolve().parent / "live_server.py"
HEADERS = {"X-App-Token": "live-test", "X-Session-Id": "s"}


@pytest.fixture
def start(tmp_path):
    started = []

    def begin(*args, script=None, env=None):
        (tmp_path / "script.json").write_text(json.dumps(script or {}), encoding="utf-8")
        process = subprocess.Popen(
            [sys.executable, str(SERVER), "--script", str(tmp_path / "script.json"), "--heard", str(tmp_path / "heard.ndjson"), *args],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, env={**os.environ, **(env or {})})
        started.append(process)
        watchdog = threading.Timer(60, process.kill)
        watchdog.start()
        line = process.stdout.readline()
        watchdog.cancel()
        return process, json.loads(line) if line else None

    yield begin
    for process in started:
        process.kill()
        process.wait()


def test_it_serves_a_turn_from_the_script_and_goes_when_its_input_closes(start, tmp_path):
    lamp = {"when": "a lamp", "lines": ['{"op":"spawn","id":"lamp","asset":"lantern","at":[0,0,3]}']}
    process, up = start(script={"director": [lamp]}, env={"IMAGINE_APP_TOKEN": "somebody-elses", "IMAGINE_TTS": "on"})
    assert up["pid"] == process.pid
    url = f"http://127.0.0.1:{up['port']}"
    assert httpx.get(url + "/v1/health", trust_env=False).json()["model"] == "scripted/model"
    answer = httpx.post(url + "/v1/turn", headers=HEADERS, json={"text": "put down a lamp"}, timeout=30, trust_env=False)
    assert any(s.get("op") == "spawn" and s.get("id") == "lamp" for s in map(json.loads, filter(None, answer.text.splitlines()))), answer.text
    asked = [json.loads(line) for line in (tmp_path / "heard.ndjson").read_text(encoding="utf-8").splitlines()]
    assert any(a["who"] == "director" and 'USER SAYS: "put down a lamp"' in a["content"] for a in asked)
    process.stdin.close()
    assert process.wait(10) == 0


def test_it_goes_after_its_time_even_if_nobody_closes_anything(start):
    process, up = start("--max-seconds", "8")
    assert up
    assert process.wait(30) == 3


def test_it_does_not_start_in_production(start):
    process, up = start(env={"IMAGINE_ENV": "production"})
    assert up is None
    assert process.wait(10) != 0


def test_nothing_the_server_runs_knows_of_the_stand_ins():
    served = [p for folder in ("imagine", "app") for p in (SERVER.parent.parent / folder).rglob("*.py")]
    assert served and not [p.name for p in served if "live_server" in p.read_text(encoding="utf-8")]
