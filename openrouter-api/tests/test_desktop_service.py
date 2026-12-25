"""The service as a desktop app starts it: the real process, spoken to only as docs/desktop-service.md says (#275)."""

import asyncio
import errno
import io
import json
import logging
import os
import re
import shutil
import signal
import socket
import subprocess
import sys
import threading
import time
import wave

import httpx
import pytest

import macworld
from desktop import FILES, LAUNCHER, SECRET, SERVER, SIZE, WEIGHTS, App, Outside, alive, answers, cached, catalog, until, weighs, writes
from headset import Knocks, Wearer, asks, carrier, says, trusting
from imagine import LANGUAGE_VERSION, config, keeping, offered, provider, room, service, stt, weights

SAY = {"op": "say", "text": "Here you are."}
unix = pytest.mark.skipif(sys.platform == "win32", reason="signals and process groups of Unix")


@pytest.fixture
def home(tmp_path):
    folder = tmp_path / "home"
    folder.mkdir()
    return folder


@pytest.fixture
def start(tmp_path, home):
    """Starts one, and sees to it that none is left whatever becomes of the test."""
    begun = []

    def begin(data="Ünser Ordner", speech="ready", weights=True, **how) -> App:
        if weights and not (home / "hub").exists():
            cached(home)
        stand_in = {"speech": speech, "files": FILES, **how.pop("stand_in", {})}
        begun.append(App(tmp_path / data, home, stand_in, **how))
        return begun[-1]

    yield begin
    for app in begun:
        app.close()
    assert not [app.process.pid for app in begun if alive(app.process.pid)]


@pytest.fixture
def outside():
    one = Outside()
    yield one
    one.close()


# ---------------------------------------------------------------------------- installed

@pytest.mark.skipif(sys.platform != "win32" and os.geteuid() == 0, reason="root may write to anything")
def test_it_runs_from_a_folder_it_may_not_write_to_and_takes_nothing_from_the_environment(tmp_path, home):
    """As an app has it: the launcher itself and no stand-in, in a folder with spaces and accents, started from another."""
    installed = tmp_path / "Programme für VR" / "ImagineVR (1).app"
    shutil.copytree(SERVER, installed / "service", ignore=shutil.ignore_patterns("tests", "evals", "__pycache__", ".env", ".venv"))
    shutil.copytree(SERVER.parent / "shared", installed / "service" / "shared")
    (installed / "service" / ".env").write_text("OPENROUTER_API_KEY=sk-or-v1-marker-of-a-file\nIMAGINE_MODEL=marker/file\n")
    files = sorted(installed.rglob("*"))
    for path in [*files, installed]:
        path.chmod(0o555 if path.is_dir() else 0o444)
    data = tmp_path / "Datos de José"
    app = App(data, home, launcher=installed / "service" / LAUNCHER.name, env={"OPENROUTER_API_KEY": "sk-or-v1-marker-of-the-shell", "IMAGINE_MODEL": "marker/shell", "IMAGINE_APP_TOKEN": "marker-token"})
    try:
        now = app.reaches("degraded")
        assert (now["speech"]["state"], now["speech"]["code"]) == ("missing", "no_weights")
        assert (now["generation"]["key"], now["generation"]["model"], now["generation"]["why"]) == ("none", "anthropic/claude-haiku-5.5", "no_key")
        health = app.client.get("/v1/health").json()
        assert (health["catalog_version"], health["language_version"], health["model"]) == (now["catalog"], now["language"], "offline")
        shown = subprocess.run(["ps", "-ww", "-o", "command=", "-p", str(app.process.pid)], capture_output=True, text=True).stdout
        assert LAUNCHER.name in shown and SECRET not in shown
        app.post("settings", {"preset": "fast"})
    finally:
        app.close()
        for path in [installed, *files]:
            path.chmod(0o755 if path.is_dir() else 0o644)
    assert sorted(installed.rglob("*")) == files, "nothing was written there"
    assert {path.relative_to(data).as_posix() for path in data.rglob("*") if path.is_file()} == {"service.lock", "settings.json", "logs/service.log", "hosted/host.pem", "hosted/name.json", "logs/crash.log"}
    assert list(home.iterdir()) == [], "nor anywhere else"
    assert "marker" not in "".join(path.read_text() for path in data.rglob("*") if path.is_file())


@pytest.mark.parametrize("gone,detail", [("imagine/budget.py", "ImportError|ModuleNotFoundError"), ("shared/catalog.json", ""), ("imagine/prompts/core.md", "")])
def test_an_installation_with_something_missing_says_so(tmp_path, home, gone, detail):
    shutil.copytree(SERVER, tmp_path / "service", ignore=shutil.ignore_patterns("tests", "evals", "__pycache__", ".env", ".venv"))
    shutil.copytree(SERVER.parent / "shared", tmp_path / "service" / "shared")
    (tmp_path / "service" / gone).unlink()
    app = App(tmp_path / "data", home, launcher=tmp_path / "service" / LAUNCHER.name)
    try:
        assert (app.line["event"], app.line["code"], app.line["retry"]) == ("failed", "damaged_installation", False) and re.search(detail, app.line["detail"])
        assert app.left() == 1
        assert not list((tmp_path / "service").rglob("__pycache__")), "it may write here, and leaves the installation as it is"
    finally:
        app.close()


# ---------------------------------------------------------------------------- the first line

@pytest.mark.parametrize("hello,code,retry", [
    (b"\n", "bad_hello", False), (b"hello\n", "bad_hello", False), (b"[1]\n", "bad_hello", False), ({"secret": "short"}, "bad_hello", False), ({"secret": "x" * 40 + "\n"}, "bad_hello", False),
    ({"data": "a/folder"}, "bad_hello", False), ({"data": 5}, "bad_hello", False), ({"language": "3"}, "bad_hello", False), ({"catalog": None}, "bad_hello", False),
    ({"contract": 1}, "wrong_contract", False), ({"build": "a build of <mine>"}, "bad_hello", False), ({"build": None}, "bad_hello", False), ({"catalog": "0.0.0"}, "wrong_catalog", False), ({"language": LANGUAGE_VERSION + 1}, "wrong_language", False), ({"data": "/dev/null/x"}, "data_folder", True),
])
def test_what_it_cannot_start_with(start, hello, code, retry):
    app = start(hello=hello)
    assert (app.line["event"], app.line["code"], app.line["retry"]) == ("failed", code, retry) and app.line["message"].endswith(".") and "short" not in json.dumps(app.line)
    assert app.left() == 1


def test_an_app_that_goes_before_it_has_said_anything_leaves_nothing(start):
    app = start(hello=b"", wait=False)
    app.process.stdin.close()
    assert app.left() in (0, 1)


# ---------------------------------------------------------------------------- how it is

def test_it_can_be_typed_to_while_speech_loads_and_says_which_is_which(start):
    app = start(speech="1.5")
    assert app.line["contract"] == 2 and app.line["pid"] == app.process.pid
    now = app.get("status")
    assert (now["state"], now["speech"]["state"], now["instance"]) == ("loading_speech", "loading", app.line["instance"])
    assert app.client.post("/v1/turn", headers={"X-Session-Id": "s"}, json={"text": "a ball"}).status_code == 200
    now = app.reaches("ready")
    assert now["speech"]["code"] is None and now["generation"]["state"] == "not_ready", "it runs, and nothing can be built: those are two things"


@pytest.mark.parametrize("speech,weights,state,code", [
    ("ready", False, "missing", "no_weights"), ("broken", True, "failed", "load_failed"), ("deaf", True, "failed", "not_heard"), ("gone", True, "failed", "library")])
def test_without_speech_it_works_and_says_what_is_wrong(start, speech, weights, state, code):
    app = start(speech=speech, weights=weights)
    now = app.reaches("degraded")
    assert (now["speech"]["state"], now["speech"]["code"]) == (state, code)
    assert now["speech"]["message"].endswith(".") and _says(app)[-2]["kind"] == "speech_not_ready" and "marker-of-what-was-said" not in app.log()


def _says(app) -> list[dict]:
    """What comes back when somebody speaks."""
    with io.BytesIO() as file:
        with wave.open(file, "wb") as sound:
            sound.setparams((1, 2, 16000, 0, "NONE", ""))
            sound.writeframes(bytes(32000))
        answer = app.client.post("/v1/turn", headers={"X-Session-Id": "s", "Content-Type": "audio/wav"}, content=file.getvalue())
    return [json.loads(line) for line in answer.text.splitlines() if line]


def _heard(app) -> str:
    return next(line for line in _says(app) if line["op"] == "transcript")["text"]


def test_only_the_app_is_answered(start):
    app = start()
    for headers in ({}, {"X-App-Token": ""}, {"X-App-Token": "dev-token"}, {"X-App-Token": SECRET + "x"}, {"Authorization": f"Bearer {SECRET}"}):
        for method, path in (("GET", "/control/status"), ("POST", "/control/stop"), ("POST", "/control/room/open"), ("GET", "/control/pairing"), ("GET", "/control/devices"), ("GET", "/v1/health"), ("POST", "/v1/turn"), ("GET", "/control/nothing"), ("GET", "/")):
            response = httpx.request(method, f"http://127.0.0.1:{app.line['port']}{path}", headers=headers, trust_env=False)
            assert response.status_code == 401 and SECRET not in response.text, (headers, path)
    for path in ("/", "/docs", "/openapi.json", "/control/docs", "/control/openapi.json", "/health"):
        assert app.client.get(path).status_code == 404
    assert app.get("status")["state"] in ("ready", "loading_speech")
    elsewhere = _address()
    assert elsewhere is None or not answers(app.line["port"], elsewhere), "and by the loopback address alone"


def _address() -> str | None:
    """An address of this machine that others can reach, if it has one. Nothing is sent."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
        try:
            probe.connect(("192.0.2.1", 9))
            return probe.getsockname()[0] if not probe.getsockname()[0].startswith("127.") else None
        except OSError:
            return None


# ---------------------------------------------------------------------------- one at a time

def test_a_second_one_says_that_there_is_one_and_leaves_it_alone(start):
    first = start()
    second = start()
    assert (second.line["event"], second.line["code"], second.line["pid"]) == ("failed", "already_running", first.process.pid) and second.left() == 1
    assert first.get("status")["instance"] == first.line["instance"]
    other = start(data="somebody else's")
    assert other.line["event"] == "listening" and other.line["port"] != first.line["port"]


def test_of_two_at_once_one_runs(start):
    both = [start(wait=False) for _ in range(3)]
    lines = [app.first() for app in both]
    assert sorted(line["event"] for line in lines) == ["failed", "failed", "listening"]


@unix
def test_one_that_crashed_is_in_nobodys_way(start):
    first = start()
    first.process.kill()
    first.left()
    again = start()
    assert again.line["event"] == "listening" and again.line["instance"] != first.line["instance"]


def _turn(app, who="s"):
    """A turn that goes on until the service lets go of it."""
    said = []

    def ask():
        try:
            with app.client.stream("POST", "/v1/turn", headers={"X-Session-Id": who}, json={"text": "a red ball"}) as response:
                for line in response.iter_lines():
                    said.append(line)
        except httpx.HTTPError:
            pass

    thread = threading.Thread(target=ask, daemon=True)
    thread.start()
    return thread, said


def test_one_that_is_on_its_way_out_is_waited_for(start, outside):
    """A turn is under way, so that takes a moment."""
    outside.routes["/chat/completions"] = lambda _handler: time.sleep(6)
    first = start(stand_in={"provider": outside.url, "key": "sk-or-v1-scripted"})
    _turn(first)
    until(lambda: outside.asks("/chat/completions"))
    first.post("stop")
    began = time.monotonic()
    assert start().line["event"] == "listening" and first.left() == 0 and time.monotonic() - began > 1.5


# ---------------------------------------------------------------------------- how it ends

def _nothing_left(app):
    assert app.left() == 0
    assert not answers(app.line["port"]) and not answers(app.line["world"]) and not (app.data / "service.json").exists()


@pytest.mark.parametrize("speech", ["ready", "slow"])
@pytest.mark.parametrize("how", ["input", "asked", pytest.param("signal", marks=unix)])
def test_it_goes_when_it_is_told_to_also_while_speech_loads(start, speech, how):
    app = start(speech=speech)
    opened = app.post("room/open", {"address": "127.0.0.1"})
    app.reaches("ready" if speech == "ready" else "loading_speech")
    began = time.monotonic()
    if how == "input":
        app.process.stdin.close()
    elif how == "asked":
        assert app.post("stop") == {"state": "stopping"}
    else:
        app.process.send_signal(signal.SIGTERM)
    _nothing_left(app)
    assert time.monotonic() - began < 5 and not answers(opened["port"])


@unix
def test_it_goes_when_the_app_is_killed_though_somebody_else_holds_its_input(tmp_path, home):
    """An app gives what it has open to every other program it starts: the input is not closed then."""
    cached(home)
    pids = tmp_path / "pids"
    parent = (
        "import json, os, subprocess, sys\n"
        f"service = subprocess.Popen([sys.executable, {str(SERVER / 'tests' / 'desktop_stand_in.py')!r}, {json.dumps({'files': FILES})!r}], stdin=subprocess.PIPE, stdout=subprocess.PIPE)\n"
        "os.set_inheritable(service.stdin.fileno(), True)\n"
        "other = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)'], close_fds=False)\n"
        "service.stdin.write(sys.stdin.buffer.readline()); service.stdin.flush()\n"
        "line = json.loads(service.stdout.readline())\n"
        f"open({str(pids)!r}, 'w').write(json.dumps([service.pid, other.pid, line['port']]))\n"
        "import time; time.sleep(60)\n")
    app = subprocess.Popen([sys.executable, "-c", parent], stdin=subprocess.PIPE, env={"PATH": os.environ["PATH"], "HOME": str(home), "HF_HOME": str(home)})
    found = []
    try:
        app.stdin.write(json.dumps({"contract": 2, "secret": SECRET, "data": str(tmp_path / "data"), "catalog": catalog(), "language": LANGUAGE_VERSION, "build": "1.0.0"}).encode() + b"\n")
        app.stdin.flush()
        found = until(lambda: pids.exists() and pids.read_text() and json.loads(pids.read_text()), 30)
        assert answers(found[2])
        app.kill()
        app.wait()
        until(lambda: not alive(found[0]), 10, "it went on without its app")
        assert alive(found[1]) and not answers(found[2])
    finally:
        app.kill()
        app.wait()
        app.stdin.close()
        for pid in found[:2]:
            if alive(pid):
                os.kill(pid, signal.SIGKILL)


def test_a_turn_under_way_is_let_go_of_and_not_taken_up_again(start, outside):
    outside.routes["/chat/completions"] = lambda _handler: time.sleep(6)
    how = {"provider": outside.url, "key": "sk-or-v1-scripted"}
    app = start(stand_in=how)
    turns = [_turn(app), _turn(app, "another")]
    until(lambda: len(outside.asked) == 2)
    began = time.monotonic()
    app.post("stop")
    _nothing_left(app)
    assert time.monotonic() - began < service.LEAVING_SECONDS
    for thread, _ in turns:
        thread.join(5)
        assert not thread.is_alive()
    again = start(stand_in=how)
    assert again.reaches("ready")["generation"]["state"] == "unknown"
    assert len(outside.asked) == 2, "and nobody is asked for anything by itself"


def test_a_turn_is_built(start, outside):
    outside.routes["/chat/completions"] = writes({"op": "spawn", "id": "ball", "asset": "beach_ball", "at": [0, 1, 2]}, SAY, cost=0.0025)
    app = start(stand_in={"provider": outside.url, "key": "sk-or-v1-scripted"})
    assert app.get("status")["generation"]["state"] == "unknown", "there is a key, and that shows nothing"
    thread, said = _turn(app)
    thread.join(20)
    assert [json.loads(line)["op"] for line in said if line][-1] == "done" and "beach_ball" in "".join(said)
    assert app.get("status")["generation"]["state"] == "ready" and app.get("spending")["session"]["confirmed"] >= 0.0025
    assert outside.asks("/chat/completions")[0][2]["Authorization"] == "Bearer sk-or-v1-scripted" and "a red ball" not in app.log() and "scripted" not in app.log()


# ---------------------------------------------------------------------------- the headset's door

def test_the_search_for_garbage_leaves_out_what_was_there_at_the_start(start):
    """It stops every thread, and a lease waits meanwhile."""
    app = start()
    app.reaches("ready")
    first, then = until(lambda: len(found := re.findall(r"(\d+) objects are here to stay", app.log())) == 2 and found)
    assert 50_000 < int(first) < int(then)


def test_when_hosting_ends_by_a_fault_the_service_does_too(start):
    """Half a service would look like a whole one. The app starts it again."""
    app = start(stand_in={"hosting": 1.0})
    assert app.left() == 2 and not answers(app.line["port"])
    assert "hosting broke" in app.log() and "marker" not in app.log()


CLOSED = {"state": "closed", "why": None, "left_ms": None, "address": None, "port": None, "label": None, "advertised": "off", "world": False, "trace": None}


def _headset(port):
    """httpx, by TLS that takes any certificate."""
    return httpx.Client(base_url=f"https://127.0.0.1:{port}", verify=trusting(), timeout=20, trust_env=False)


def test_the_headsets_door_is_shut_until_it_is_opened_and_nothing_of_the_app_is_behind_it(start):
    app = start()
    before = app.get("status")["room"]
    assert before.items() >= CLOSED.items() and re.fullmatch(r"ImagineVR [2-9A-Z]{4}", before["alias"]) and app.get("room") == before
    assert {"127.0.0.1"}.isdisjoint(each["address"] for each in before["addresses"])
    opened = app.post("room/open", {"address": "127.0.0.1"})
    assert opened == {**before, "state": "waiting", "address": "127.0.0.1", "port": opened["port"]} and app.get("status")["room"] == opened, "and nobody is told of the loopback address"
    with _headset(opened["port"]) as headset:
        for token in ({}, {"X-App-Token": SECRET}, {"X-Imagine-Pass": SECRET}, {"X-Imagine-Pass": ""}):
            for method, path in (("GET", "/control/status"), ("POST", "/control/stop"), ("GET", "/v1/health"), ("POST", "/v1/turn"), ("GET", "/v1/audio/x.mp3"), ("GET", "/v1/agent/guide"), ("GET", "/"), ("GET", "/v1/hosted"), ("GET", "/control/world")):
                answer = headset.request(method, path, headers=token)
                assert (answer.status_code, answer.content) == (401, b""), path
    with pytest.raises(httpx.HTTPError):
        httpx.get(f"http://127.0.0.1:{opened['port']}/v1/health", trust_env=False)
    for path in ("/control/status", "/v1/health", "/control/room"):
        assert httpx.get(f"http://127.0.0.1:{app.line['world']}{path}", headers={"X-App-Token": SECRET}, trust_env=False).status_code == 404, "the world's door has nothing else either"
    assert app.post("room/open", {"address": "127.0.0.1"}, 409) == {"code": "already_open", "message": "It is open already. Close it first.", "port": opened["port"]}
    assert app.post("room/close") == before == app.post("room/close")
    assert not answers(opened["port"])
    assert app.post("room/open", {"address": "127.0.0.1", "port": opened["port"]})["port"] == opened["port"]


def test_a_port_that_somebody_has_is_left_to_them(start):
    app = start()
    with socket.socket() as other:
        other.bind(("127.0.0.1", 0))
        other.listen()
        port = other.getsockname()[1]
        assert app.post("room/open", {"address": "127.0.0.1", "port": port}, 409)["code"] == "port_in_use"
        assert answers(port) and app.get("status")["room"]["state"] == "closed"
    assert app.post("room/open", {"address": "10.255.255.254"}, 409)["code"] == "cannot_listen", "one of another computer"
    for wrong in ({"port": 80}, {"port": "8080"}, {"port": True}, {"port": 70000}, {"address": "localhost"}, {"address": 5}, {"address": "::"}, {"address": "0.0.0.0"}, {"address": "192.0.2.7"}, {"address": "8.8.8.8"}):
        assert app.post("room/open", wrong, 422)["code"] == "bad_address"
    assert app.post("room/open", {"address": "127.0.0.1"})["state"] == "waiting"


def test_a_session_that_is_over_is_reviewed_by_a_service_that_was_started_since(start):
    """The made-up session of shared/hosted-review.json, on the disk of the real process."""
    said = json.loads((SERVER.parent / "shared" / "hosted-review.json").read_text(encoding="utf-8"))
    app = start()

    def refused(path: str) -> tuple[int, str]:
        answer = app.client.get("/control/" + path)
        return answer.status_code, answer.json()["code"]

    assert app.get("reviews") == {"sessions": [], "more": 0} and refused("review") == (409, "not_now")
    for folder, files in (("trace", said["logs"]), ("feedback", said["feedback"]), ("research", said["research"])):
        (app.data / folder).mkdir(exist_ok=True)
        for name, lines in files.items():
            (app.data / folder / name).write_text("\n".join(lines) + "\n", encoding="utf-8")
    session, wish = said["session"], said["requests"][2]
    assert [(one["session_id"], one["now"]) for one in app.get("reviews")["sessions"]] == [(said["other"], False), (session, False)]
    assert app.get(f"review?session={session}") == said["overview"]
    assert app.get(f"review/events?session={session}&show=errors")["total"] == len(said["show"]["errors"]["ids"])
    assert app.get(f"review/events?session={session}&marker=mark-bug")["window"]["why"] == ["cut_short"]
    plain = app.get(f"review/events?session={session}&request={wish}")
    asked = app.get(f"review/events?session={session}&request={wish}&include_research=1&include_notes=1")
    assert "words" not in plain and [each["text"] for each in asked["words"][wish]] == ["make it blue instead", "Now it is blue."]
    after = plain["items"][2]["id"]
    assert app.get(f"review/events?session={session}&request={wish}&after={after}")["items"] == plain["items"][3:]
    for case in said["at"]:
        page = app.get(f"review/events?session={session}&show={case['show']}&at={case['at']}")
        assert (page["items"][0]["id"], page["found"]) == (case["begins"], case["found"]), case["why"]
    for asks, status, code in (("review?session=..%2Fhosted", 422, "bad_session"), (f"review?session={'0' * 16}", 404, "no_such"), (f"review/events?session={session}&show=all", 422, "bad_show"),
                               (f"review/events?session={session}&after=nothing", 422, "bad_after"), (f"review/events?session={session}&marker=mark-other", 404, "no_such"),
                               (f"review/events?session={session}&request=blue", 422, "bad_request")):
        assert refused(asks) == (status, code), asks


def test_a_headset_is_paired_and_plays_in_the_world_of_the_app(start):
    """The real process, with the app, its world and the headset on the outside of it."""
    app = start()
    assert app.post("pairing/open", status=409)["code"] == "closed" and app.get("devices") == []
    port = app.post("room/open", {"address": "127.0.0.1"})["port"]
    assert app.client.get("/control/pairing").status_code == 409
    shown = app.post("pairing/open")
    assert re.fullmatch(r"\d{6}", shown["code"]) and len(shown["qr"]) == 37 and 299_000 < shown["left_ms"] <= 300_000 and shown["asking"] == []

    async def plays():
        world = await macworld.App(macworld.World(1, 0, {7: {"at": [1.5, 1, -3]}}), app.line["world"], SECRET).open()
        about = {"catalog": catalog(), "language": LANGUAGE_VERSION}
        at_the_door = Knocks(await carrier(port))
        hello = await at_the_door.hello(**about)
        assert hello["build"] == "1.0.0-test" and hello["alias"] == app.get("room")["alias"] and app.get("pairing")["asking"] == ["M4T9"]
        wearer = Wearer(at_the_door.line, await at_the_door.by_code(shown["code"]))
        assert app.client.get("/control/pairing").status_code == 409 and app.post("pairing/open", status=409)["code"] == "occupied"
        await asyncio.gather(world.stands(), wearer.enters())
        now = app.get("room")
        assert (now["state"], now["label"], now["world"], now["trace"]) == ("active", "M4T9", True, wearer.admitted["trace"])
        assert now["research"] == {"enabled": False, "version": 0}
        while world.state != "active":
            await world.hears("room")
        await wearer.act("grab", i=7, hand="r", at=[1.5, 1.1, -3, 0, 0, 0, 1])
        outcome = world.world.act(await world.hears("act"))
        await world.send_commits()
        await world.say(outcome)
        assert (await wearer.hears("outcome"))["code"] == "done" and wearer.replica.things["7"]["held"] == "r"
        turn = {"X-Session-Id": "s", "X-Request-Id": "a" * 16}
        refused = await asyncio.to_thread(app.client.post, "/v1/turn", headers=turn, json={"text": "a ball"})
        assert (refused.status_code, refused.json()["code"]) == (403, "unknown"), "nobody builds but by a wish now"
        assert (await wearer.wishes(port, "a" * 16, "a marmalade ball"))[1]["state"] == "heard" and (await world.hears("wish"))["request"] == "a" * 16
        reply = await asyncio.to_thread(app.client.post, "/v1/turn", headers=turn, json={"wish": True})
        lines = [json.loads(line) for line in reply.text.splitlines() if line]
        assert [line["op"] for line in lines] == ["status", "say", "done"] and "text" not in lines[1]
        await world.say({"k": "played", "request": "a" * 16, "line": 3, "landed": 0, "usable": False, "over": "done", "g": 1, "rev": world.world.rev})
        while (said := await wearer.hears("turn"))["state"] != "failed":
            pass
        assert (said["code"], said["asked"]) == ("no_key", 0) and said["message"]
        assert app.get("settings")["voices"] is True and app.post("settings", {"voices": False})["voices"] is False
        assert await asks(port, "POST", "/v1/speak", wearer.passes, b'{"text":"Who goes there?"}') == (200, {"audio": None})
        await wearer.say("remember")
        await wearer.hears("remembered")
        (one,) = app.get("devices")
        assert one["here"] and one["label"] == "M4T9" and one["device"] == wearer.admitted["device"] and set(one) == {"device", "label", "paired", "seen", "here"}

        await wearer.say("research", enabled=True)
        assert (await wearer.hears("research_state"))["enabled"] and app.get("room")["research"] == {"enabled": True, "version": 1}
        assert app.post("research/delete") == {"ok": True}
        assert (await wearer.hears("research_deleted"))["ok"] and app.get("room")["research"] == {"enabled": False, "version": 2}

        assert app.post("room/end")["state"] == "waiting" and (await wearer.hears("bye"))["code"] == "ended"
        back = Knocks(await carrier(port))
        await back.hello(**about)
        known = {each: wearer.admitted[each] for each in ("device", "secret")}
        back = Wearer(back.line, await back.asks("device", **known))
        assert app.post("devices/forget", {"device": known["device"]}) == [] and (await back.hears("bye"))["code"] == "forgotten"
        assert app.post("devices/forget", {"device": known["device"]}) == app.post("devices/forget", {"device": 5}) == []
        again = Knocks(await carrier(port))
        await again.hello(**about)
        assert (await again.asks("device", **known))["code"] == "unknown_device"

        waits = Knocks(await carrier(port))
        await waits.hello(**about)
        app.post("stop")
        assert (await says(waits.line))["code"] == "stopping"
        return [shown["code"], wearer.admitted["secret"], wearer.admitted["pass"]]
    secrets_ = asyncio.run(plays())
    _nothing_left(app)
    kept = app.log() + "".join(path.read_text(errors="replace") for path in (app.data / "hosted").glob("*.json"))
    assert not [each for each in (*secrets_, "marmalade") if each in kept]


# ---------------------------------------------------------------------------- what can be chosen

def test_what_is_chosen_is_kept_and_what_is_wrong_is_told_field_by_field(start, outside):
    from test_settings import ROWS
    outside.routes["/models"] = (200, {}, {"data": ROWS})
    app = start(stand_in={"provider": outside.url})
    assert app.get("models") == {"catalogue": {"state": "none", "fetched": None, "why": None, "count": 0}, "models": []} and not outside.asked
    assert app.post("models/refresh")["catalogue"]["state"] == "fresh" and len(app.get("models")["models"]) == 14
    said = app.post("settings", {"preset": "quality", "models": {"builder": "other/new"}, "ceiling": 1.5, "revision": 0})
    assert (said["revision"], said["models"]["detail"]["id"], said["ceiling"]) == (1, "other/new", 1.5) and said == app.get("settings")
    refused = app.post("settings", {"preset": "best", "marker": 1}, 422)
    assert refused["code"] == "refused" and [problem["field"] for problem in refused["problems"]] == ["marker", "preset"]
    assert app.post("settings", {"preset": "fast", "revision": 0}, 409)["problems"][0]["code"] == "changed_since"
    assert app.client.post("/control/settings", content=b"{no").json()["code"] == "not_json" and app.client.post("/control/settings", content=b" " * 70_000).status_code == 413
    assert app.get("spending") | {"since": 0} == {"since": 0, "session": {"requests": 0, "in": 0, "out": 0, "confirmed": 0, "calculated": 0, "estimated": 0, "unpriced": 0}, "last_turn": None,
                                                  "notes": {"requests": 0, "in": 0, "out": 0, "confirmed": 0, "calculated": 0, "estimated": 0, "unpriced": 0},
                                                  "under_way": {"requests": 0, "at_most": 0, "unpriced": 0}, "unresolved_at_most": 0, "ceiling": 1.5, "left": 1.5}
    app.close()
    outside.routes.clear()
    again = start(stand_in={"provider": outside.url})
    assert again.get("settings") | {"catalogue": 0} == said | {"catalogue": 0} and again.get("models")["catalogue"]["count"] == 14
    assert again.post("models/refresh")["catalogue"]["state"] == "stale"


# ---------------------------------------------------------------------------- the key (#276)

KEY, OTHER = "sk-or-v1-0123456789abcdef", "sk-or-v1-marker-of-a-file"        # neither is one


def _asks(app, text="a red ball", who="s") -> list[dict]:
    answer = app.client.post("/v1/turn", headers={"X-Session-Id": who}, json={"text": text})
    return [json.loads(line) for line in answer.text.splitlines() if line]


def _keys(outside, path="/chat/completions") -> list[str]:
    return [headers["Authorization"].removeprefix("Bearer ") for _, _, headers, _ in outside.asks(path)]


def test_a_key_is_put_in_replaced_and_forgotten(start, outside):
    outside.routes["/chat/completions"] = writes(SAY)
    app = start(stand_in={"provider": outside.url})
    assert app.get("status")["generation"]["key"] == "none" and _asks(app)[-1]["outcome"] == "failed"
    now = app.post("key", {"key": f"  {KEY}\n"})
    assert (now["key"], now["state"], now["why"]) == ("set", "unknown", "not_asked") and not outside.asked, "putting it in asks nobody"
    _asks(app)
    assert set(_keys(outside)) == {KEY} and app.get("status")["generation"]["state"] == "ready"
    assert app.post("key", {"key": OTHER})["state"] == "unknown", "what the last one could do says nothing of this one"
    outside.asked.clear()
    _asks(app)
    assert set(_keys(outside)) == {OTHER}
    now = app.post("key/forget")
    assert (now["key"], now["why"]) == ("none", "no_key") and now == app.get("status")["generation"]
    outside.asked.clear()
    assert _asks(app)[-1]["outcome"] == "failed" and not outside.asked
    app.close()
    assert start(stand_in={"provider": outside.url}).get("status")["generation"]["key"] == "none", "and it was never kept"


def test_what_is_no_key_is_not_taken_and_not_repeated(start):
    app = start(stand_in={"key": "sk-or-test"})
    for said in ({}, {"key": ""}, {"key": 5}, {"key": None}, {"key": "marker"}, {"key": "marker with a space"}, {"key": "marker\nX-Evil: 1"}, {"key": "m\u00e4rker-m\u00e4rker"}, {"key": "marker" * 60}):
        refused = app.post("key", said, 422)
        assert refused["code"] == "not_a_key" and "arker" not in json.dumps(refused) and app.get("status")["generation"]["key"] == "set", "and the one there was stays"


def test_a_key_that_is_forgotten_stops_what_was_still_to_be_sent(start, outside):
    outside.routes["/chat/completions"] = (503, {}, {"error": {"message": "busy"}})
    app = start(stand_in={"provider": outside.url, "key": KEY})
    thread, said = _turn(app)
    until(lambda: outside.asked)
    app.post("key/forget")
    thread.join(20)
    assert len(outside.asked) == 1 and any('"kind":"no_key"' in line for line in said), "it would have been asked again a second later"


def test_what_the_last_key_was_still_told_is_not_held_against_the_new_one(start, outside):
    go = threading.Event()
    outside.routes["/chat/completions"] = lambda _handler: go.wait(20) and (401, {}, {"error": {"message": "no"}})
    app = start(stand_in={"provider": outside.url, "key": KEY})
    thread, _ = _turn(app)
    until(lambda: outside.asked)
    app.post("key", {"key": OTHER})
    go.set()
    thread.join(20)
    assert _keys(outside) == [KEY] and app.get("status")["generation"]["why"] == "not_asked"
    _asks(app, who="another")
    assert app.get("status")["generation"]["why"] == "key_rejected", "until it is told so itself"


LOOKED = [
    ((200, {}, {"data": {"label": "sk-or-v1-012...def", "limit": 20, "limit_remaining": 12.5, "limit_reset": "monthly", "usage": 7.5}}), "accepted", ("unknown", "key_accepted"), {"limit": 20, "left": 12.5, "resets": "monthly"}),
    ((200, {}, {"data": {"label": "marker", "limit": None, "limit_remaining": None, "limit_reset": "marker"}}), "accepted", ("unknown", "key_accepted"), {"limit": None, "left": None, "resets": None}),
    ((200, {}, {"data": {"limit": 5, "limit_remaining": -0.01}}), "out_of_credit", ("not_ready", "out_of_credit"), {"limit": 5, "left": 0, "resets": None}),
    ((401, {}, {"error": {"message": "marker"}}), "key_rejected", ("not_ready", "key_rejected"), None), ((402, {}, {}), "out_of_credit", ("not_ready", "out_of_credit"), None),
    ((429, {"Retry-After": "5"}, {}), "busy", ("unknown", "not_asked"), None), ((500, {}, {}), "provider_down", ("unknown", "not_asked"), None), ((404, {}, {}), "provider_down", ("unknown", "not_asked"), None),
    ((200, {}, b"<html>marker"), "provider_down", ("unknown", "not_asked"), None), ((200, {}, {"data": ["marker"]}), "provider_down", ("unknown", "not_asked"), None),
    (None, "no_network", ("not_ready", "no_network"), None),
]


def test_a_key_is_looked_at_when_the_app_says_so_and_only_its_kind_is_told(start, outside):
    app = start(stand_in={"provider": outside.url})
    for answer, result, state, budget in LOOKED:
        if answer is None:
            outside.close()         # nobody is there any more
        outside.routes["/key"] = answer
        outside.asked.clear()
        app.post("key", {"key": KEY})
        assert not outside.asked
        found = app.post("key/check")
        assert (found["result"], found["budget"], (found["generation"]["state"], found["generation"]["why"])) == (result, budget, state) and found["message"].endswith("."), answer
        assert [(method, path) for method, path, _, _ in outside.asked] == ([("GET", "/key")] if answer else []), "one question, and free"
        assert not re.search(r"marker|sk-or|012\.\.\.def", json.dumps(found) + app.log())


def test_looking_at_no_key_asks_nobody_and_one_that_was_replaced_meanwhile_tells_nothing(start, outside):
    app = start(stand_in={"provider": outside.url})
    assert app.post("key/check")["result"] == "no_key" and not outside.asked
    go, found = threading.Event(), []
    outside.routes["/key"] = lambda _handler: go.wait(20) and (401, {}, {})
    app.post("key", {"key": KEY})
    thread = threading.Thread(target=lambda: found.append(httpx.post(f"{app.client.base_url}/control/key/check", headers={"X-App-Token": SECRET}, timeout=30, trust_env=False)))
    thread.start()
    until(lambda: outside.asked)
    app.post("key", {"key": OTHER})
    go.set()
    thread.join(20)
    assert found[0].status_code == 409 and found[0].json()["code"] == "changed_since" and app.get("status")["generation"]["why"] == "not_asked"


# ---------------------------------------------------------------------------- the weights (#276)

def _over(app, seconds=15) -> dict:
    """How speech is once the download is over."""
    return until(lambda: (now := app.get("status")["speech"])["download"]["state"] not in ("running", "checking") and now, seconds)


def _coming(app) -> int:
    return app.get("status")["speech"]["download"]["done"]


def test_weights_are_fetched_when_the_app_says_so_and_then_used_without_a_network(start, outside):
    """As the publisher does it: each file is sent on to an address that is signed, and good for whoever has it."""
    outside.routes.update({path.replace("/weights/", "/signed/"): answer for path, answer in weighs().items()})
    outside.routes.update({"/weights/" + name: (302, {"Location": f"/signed/{name}?Signature=marker"}, b"") for name in WEIGHTS})
    app = start(weights=False, stand_in={"provider": outside.url})
    now = app.reaches("degraded")["speech"]
    assert (now["state"], now["code"], now["copy"]) == ("missing", "no_weights", None) and now["download"] | {"lacking": 0} == {
        "state": "none", "code": None, "message": None, "from": "huggingface.co", "licence": "MIT", "size": SIZE, "done": 0, "lacking": 0}, "all this is known beforehand"
    assert not outside.asked and _says(app)[-2]["kind"] == "speech_not_ready"
    assert app.post("speech/download")["download"]["state"] in ("running", "checking", "none")
    now = _over(app)
    assert (now["state"], now["copy"], now["download"]["state"], now["download"]["code"]) == ("ready", "app", "none", None) and app.get("status")["state"] == "ready"
    assert _heard(app) == "put a red ball in front of me"
    assert sorted(path for _, path, _, _ in outside.asked if path.startswith("/weights/")) == sorted("/weights/" + name for name in WEIGHTS) and "marker" not in app.log() and not [1 for _, _, headers, _ in outside.asked if "Authorization" in headers]
    assert app.post("speech/download", status=409)["code"] == "already_there"
    app.close()
    outside.asked.clear()
    assert start(weights=False).reaches("ready")["speech"]["copy"] == "app" and not outside.asked


@pytest.mark.parametrize("ranges", [True, False])
def test_a_line_that_breaks_is_gone_on_with(start, outside, ranges):
    outside.routes.update(weighs(100_000, ranges=ranges))
    app = start(weights=False, stand_in={"provider": outside.url})
    app.post("speech/download")
    assert _over(app)["copy"] == "app"
    first, second = [headers.get("Range") for _, path, headers, _ in outside.asked if path.endswith("model.bin")]
    assert first is None and second == "bytes=100000-"


def test_a_download_that_the_app_was_closed_on_is_gone_on_with(start, outside):
    go = threading.Event()
    outside.routes.update(weighs(100_000, then="wait", go=go))
    app = start(weights=False, stand_in={"provider": outside.url})
    app.post("speech/download")
    until(lambda: _coming(app) == 100_005)
    app.close()
    go.set()
    outside.asked.clear()
    again = start(weights=False, stand_in={"provider": outside.url})
    now = again.reaches("degraded")["speech"]
    assert (now["code"], now["download"]["state"], now["download"]["done"]) == ("no_weights", "none", 100_005) and not outside.asked, "and not by itself"
    again.post("speech/download")
    assert _over(again)["copy"] == "app" and [(path, headers.get("Range")) for _, path, headers, _ in outside.asked] == [("/weights/model.bin", "bytes=100000-")]


def test_a_download_that_is_called_off_leaves_nothing_and_can_be_begun_again(start, outside):
    go = threading.Event()
    outside.routes.update(weighs(100_000, then="wait", go=go))
    app = start(weights=False, stand_in={"provider": outside.url})
    app.post("speech/download")
    until(lambda: _coming(app) == 100_005)
    asked = len(outside.asked)
    assert app.post("speech/download")["download"]["state"] == "running"
    time.sleep(0.5)         # in which another would have asked for the rest
    assert len(outside.asked) == asked and _coming(app) == 100_005, "it is on its way already"
    now = app.post("speech/cancel")
    assert (now["state"], now["download"]["state"], now["download"]["done"]) == ("missing", "none", 0) and not list((app.data / "speech").rglob("*"))
    go.set()
    assert app.post("speech/cancel")["download"]["state"] == "none"
    app.post("speech/download")
    assert _over(app)["copy"] == "app"


@pytest.mark.parametrize("wrong,code", [("bytes", "damaged_download"), ("long", "source_down"), ("404", "source_down"), ("503", "source_down"), ("nobody", "no_network")])
def test_what_cannot_be_fetched_is_said_and_can_be_tried_again(start, outside, wrong, code):
    other = {**WEIGHTS, "model.bin": WEIGHTS["model.bin"][:-1] + b"!" if wrong == "bytes" else WEIGHTS["model.bin"] + b"!"}
    if wrong in ("bytes", "long"):
        outside.routes.update(weighs(files=other))
    elif wrong != "nobody":
        outside.routes.update({"/weights/" + name: (int(wrong), {}, b"marker") for name in WEIGHTS})
    app = start(weights=False, stand_in={"provider": outside.url if wrong != "nobody" else "http://127.0.0.1:9"})
    app.post("speech/download")
    now = _over(app)
    assert (now["state"], now["download"]["state"], now["download"]["code"]) == ("missing", "failed", code) and now["download"]["message"].endswith(".")
    assert not weights.own(app.data).exists() and "marker" not in app.log()
    if wrong != "nobody":
        outside.routes.update(weighs())
        app.post("speech/download")
        assert _over(app)["copy"] == "app"


def test_what_will_not_fit_is_not_begun_and_how_much_is_missing_is_said(start, outside):
    outside.routes.update(weighs())
    app = start(weights=False, stand_in={"provider": outside.url, "free": weights.SPARE + SIZE - 1000})
    assert app.reaches("degraded")["speech"]["download"]["lacking"] == 1000
    refused = app.post("speech/download", status=409)
    assert (refused["code"], refused["lacking"]) == ("no_space", 1000) and not outside.asked and not (app.data / "speech").exists()
    app.close()
    assert start(weights=False, stand_in={"provider": outside.url, "free": weights.SPARE + SIZE}).post("speech/download")["download"]["code"] is None


def test_a_disk_that_fills_up_meanwhile_has_its_room_back(tmp_path, monkeypatch):
    async def full(_client, path, _size):
        path.write_bytes(b"some")
        raise OSError(errno.ENOSPC, "marker")
    monkeypatch.setattr(weights, "_rest", full)
    with pytest.raises(weights.NotFetched) as failed:
        asyncio.run(weights.fetch(tmp_path))
    assert failed.value.code == "no_space" and weights.kept(tmp_path) == 0 and not list((tmp_path / "speech").rglob("*"))


def _as_it_is(folder) -> dict:
    return {path.name: (path.stat().st_mtime_ns, path.read_bytes()) for path in folder.iterdir()}


@pytest.mark.parametrize("ends", ["called off", "damaged", "whole"])
def test_the_copy_in_use_stays_in_use_until_another_has_passed(start, home, outside, ends):
    """One that another program has fetched is used where it is, and only read."""
    theirs = cached(home)
    was, go = _as_it_is(theirs), threading.Event()
    wrong = {**WEIGHTS, "model.bin": b"!" + WEIGHTS["model.bin"][1:]}
    outside.routes.update(weighs(100_000, then="wait", go=go, files=wrong if ends == "damaged" else WEIGHTS))
    app = start(stand_in={"provider": outside.url})
    assert app.reaches("ready")["speech"]["copy"] == "shared" and not outside.asked
    app.post("speech/download")
    until(lambda: _coming(app) == 100_005)
    assert app.get("status")["state"] == "ready" and _heard(app).startswith("put a red ball"), "it works meanwhile"
    if ends == "called off":
        app.post("speech/cancel")
    go.set()
    now = _over(app)
    assert (now["state"], now["copy"], now["download"]["code"]) == ("ready", "app" if ends == "whole" else "shared", "damaged_download" if ends == "damaged" else None)
    assert _heard(app).startswith("put a red ball") and _as_it_is(theirs) == was
    app.close()
    assert start(stand_in={"provider": outside.url}).reaches("ready")["speech"]["copy"] == now["copy"]


def test_a_copy_that_does_not_pass_does_not_take_the_place_of_one_that_does(tmp_path, monkeypatch):
    """The library opens the new one and hears nothing in it. What was in use stays, and so does the new one, beside it."""
    async def fetched(_folder):
        made = tmp_path / "speech" / "coming"
        made.mkdir(parents=True)
        return made
    monkeypatch.setattr(weights, "fetch", fetched)
    monkeypatch.setattr(stt, "_open", lambda folder: folder)
    monkeypatch.setattr(stt, "_hear", lambda model, *_: "Your country can do for you!" if "coming" not in model else "you")
    monkeypatch.setattr(stt, "_model", "the last one")
    monkeypatch.setattr(config, "STT_MODEL_PATH", "/the/last/one")
    monkeypatch.setattr(stt, "unready", "")

    async def go():
        speech = service.Speech(tmp_path)
        speech._is("ready", copy="shared")
        await speech.fetch()
        await speech._fetching
        return speech.told()
    now = asyncio.run(go())
    assert (now["state"], now["copy"], now["download"]["state"], now["download"]["code"]) == ("ready", "shared", "failed", "not_heard")
    assert (stt._model, config.STT_MODEL_PATH, stt.unready) == ("the last one", "/the/last/one", "") and not weights.own(tmp_path).exists()


@pytest.mark.parametrize("theirs,ours,code,copy", [
    ({"model.bin": WEIGHTS["model.bin"][:-1] + b"!"}, None, "damaged", None), ({"model.bin": b""}, None, "damaged", None), ({"model.bin": None}, None, "damaged", None),
    ({}, {"model.bin": b"half"}, None, "shared"), (None, {"tokenizer.json": b"[2]"}, "damaged", None),
])
def test_a_copy_that_is_broken_or_half_there_is_never_opened(start, tmp_path, home, outside, theirs, ours, code, copy):
    outside.routes.update(weighs())
    whole = lambda changed: {name: data for name, data in {**WEIGHTS, **changed}.items() if data is not None}  # noqa: E731
    before = _as_it_is(cached(home, whole(theirs))) if theirs is not None else None
    if ours is not None:
        folder = weights.own(tmp_path / "Ünser Ordner")
        folder.mkdir(parents=True)
        for name, data in whole(ours).items():
            (folder / name).write_bytes(data)
    app = start(weights=False, stand_in={"provider": outside.url})
    now = app.reaches("ready" if copy else "degraded")["speech"]
    assert (now["state"], now["code"], now["copy"]) == ("ready" if copy else "missing", code, copy) and not outside.asked
    app.post("speech/download")
    assert _over(app)["copy"] == "app" and weights.kept(app.data) == 0
    assert sorted(path.name for path in (app.data / "speech").iterdir()) == [weights.own(app.data).name], "and the broken one is gone"
    if before:
        assert _as_it_is(home / "hub" / "models--Systran--faster-whisper-base.en" / "snapshots" / weights.REVISION) == before, "but not theirs"


def test_speech_can_be_looked_at_again(start, home):
    app = start(weights=False)
    app.reaches("degraded")
    folder = cached(home)
    assert (app.post("speech/check")["state"], app.get("status")["state"]) == ("ready", "ready")
    (folder / "model.bin").write_bytes(b"spoiled")
    now = app.post("speech/check")
    assert (now["state"], now["code"]) == ("missing", "damaged") and _says(app)[-2]["kind"] == "speech_not_ready"


# ---------------------------------------------------------------------------- where the key is not (#276)

@unix
def test_no_key_and_no_secret_is_anywhere_but_on_its_way_to_the_provider(start, home, outside):
    """The provider says the key back in everything it answers. It is looked for in all that the service writes, says and is started with."""
    echo = {"error": {"message": f"the key {KEY} of Bearer {KEY} is no good", "metadata": {"raw": KEY}}, "data": {"label": KEY, "limit": 1, "limit_remaining": 1, "limit_reset": KEY}}
    outside.routes.update({"/key": (200, {}, echo), "/models": (500, {"X-Key": KEY}, echo), "/chat/completions": (401, {}, echo)} | {"/weights/" + name: (403, {"X-Key": KEY}, echo) for name in WEIGHTS})
    app = start(weights=False, stand_in={"provider": outside.url})
    app.reaches("degraded")
    answers_, port = [], app.post("room/open", {"address": "127.0.0.1"})["port"]
    app.post("pairing/open")

    def ask(method, path, client=app.client, **how):
        answer = client.request(method, path, **how)
        answers_.append(f"{len(answers_)} {answer.status_code} {dict(answer.headers)} {answer.text}")

    for key in (KEY, OTHER, KEY):
        ask("POST", "/control/key", json={"key": key})
    ask("POST", "/control/key", json={"key": f"{KEY} {KEY}"})
    ask("POST", "/control/key", content=f'{{"key": "{KEY}'.encode())
    ask("POST", "/control/settings", json={"preset": KEY, KEY: 1, "models": {KEY: KEY, "builder": KEY}})
    ask("POST", f"/control/{KEY}")
    routes = sorted((method, route.path) for route in service.control.routes for method in route.methods - {"HEAD"} if route.path not in ("/control/stop", "/control/key", "/control/key/forget", "/control/room/open", "/control/room/close", "/control/pairing", "/control/pairing/open"))
    assert len(routes) >= 10
    with _headset(port) as headset:
        for text in ("a red ball", f"write {KEY} on the wall"):
            ask("POST", "/v1/turn", json={"text": text}, headers={"X-Session-Id": "s"})
            ask("POST", "/v1/turn", headset, json={"text": text}, headers={"X-Session-Id": "s", "X-Request-Id": "abc123"})
        outside.routes["/chat/completions"] = 200, {"Content-Type": "text/event-stream"}, f'data: {json.dumps({"choices": [], **echo})}\n\n'.encode()
        ask("POST", "/v1/turn", json={"text": "a boat"}, headers={"X-Session-Id": "t"})
        for method, path in [*routes, ("GET", "/v1/health"), ("GET", "/v1/agent/guide")]:
            ask(method, path)
        ask("GET", "/v1/health", headset)
    assert KEY in _keys(outside) and _keys(outside, "/key") == [KEY], "it did go where it belongs"
    _over(app)
    shown = subprocess.run(["ps", "-ww", "-E", "-o", "command=", "-p", str(app.process.pid)], capture_output=True, text=True).stdout if sys.platform == "darwin" \
        else "".join(open(f"/proc/{app.process.pid}/{name}", errors="replace").read() for name in ("cmdline", "environ"))
    assert "desktop_service.py" in shown and str(home) in shown, "the arguments and the environment"
    ask("POST", "/control/key/forget")
    ask("GET", "/control/status")
    app.process.send_signal(signal.SIGABRT)         # and what is written when it falls over
    app.left()
    crash = (app.data / "logs" / "crash.log").read_text()
    assert "Fatal Python error" in crash
    kept = {str(path): path.read_bytes().decode("utf-8", "replace") for folder in (app.data, home) for path in folder.rglob("*") if path.is_file()}
    assert any(name.endswith("service.log") and "the key was looked at: accepted" in text for name, text in kept.items())
    kept |= {"answers": "\n".join(answers_), "output": app.process.stdout.read().decode() + app.process.stderr.read().decode(), "arguments and environment": shown}
    for secret in (KEY, KEY[9:], OTHER, SECRET):
        assert not [f"{name}: {text[max(text.find(secret) - 150, 0):][:200]}" for name, text in kept.items() if secret in text], secret


# ---------------------------------------------------------------------------- what is written down

def test_an_error_in_the_log_says_where_and_not_what_was_being_said(monkeypatch):
    monkeypatch.setattr(config, "LOG_CONTENT", True)     # a developer's setting must not change the managed log
    try:
        raise RuntimeError("the marker they said, with sk-or-v1-0123456789abcdef")
    except RuntimeError:
        record = logging.LogRecord("uvicorn.error", logging.ERROR, __file__, 1, "Exception with %s", ("sk-or-v1-0123456789abcdef",), sys.exc_info())
    written = service._Plain("%(message)s").format(record)
    assert "RuntimeError at test_desktop_service.py" in written and "marker" not in written and "0123456789" not in written


@pytest.mark.parametrize("said,kept", [(None, "1"), ("0", "0")])
def test_the_speech_library_counts_nothing_for_its_maker_unless_somebody_wants_that(said, kept):
    env = {name: value for name, value in os.environ.items() if name != "ORT_DISABLE_TELEMETRY"} | ({"ORT_DISABLE_TELEMETRY": said} if said else {})
    found = subprocess.run([sys.executable, "-c", "import imagine.config, os, sys; assert 'onnxruntime' not in sys.modules; print(os.environ['ORT_DISABLE_TELEMETRY'])"],
                           cwd=SERVER, env=env, capture_output=True, text=True)
    assert found.stdout.strip() == kept, found.stderr


REAL = weights.shared()


@pytest.mark.skipif(weights.find(SERVER / "none") is None, reason="the real weights are not on this machine")
def test_with_the_real_library_and_weights_it_hears_and_writes_nothing_of_its_own(tmp_path, home):
    """The weights in this user's cache are read where they are. HOME is another, so whatever a library writes for itself shows."""
    before = {path: path.stat().st_mtime_ns for path in REAL.iterdir()}
    app = App(tmp_path / "data", home, launcher=LAUNCHER, env={"HF_HUB_CACHE": str(REAL.parents[2]), "ORT_DISABLE_TELEMETRY": "0"})
    try:
        assert app.reaches("ready", 60)["speech"]["copy"] == "shared", "and it has made out the recording that comes with it"
        again = app.post("speech/check")
        assert (again["state"], again["copy"], again["download"]["size"], again["download"]["done"]) == ("ready", "shared", 147_769_510, 0)
        sound = _speech(tmp_path)
        said = [json.loads(line) for line in app.client.post("/v1/turn", headers={"X-Session-Id": "s", "Content-Type": "audio/wav"}, content=sound, timeout=60).text.splitlines() if line]
        heard = next(line for line in said if line["op"] == "transcript")["text"].lower()
        assert ("red ball" in heard) if shutil.which("say") else True, heard
    finally:
        app.close()
    assert list(home.iterdir()) == [] and {path: path.stat().st_mtime_ns for path in REAL.iterdir()} == before


def _speech(folder) -> bytes:
    """Somebody who asks for something, where the system can speak; or else nothing but quiet."""
    if shutil.which("say"):
        subprocess.run(["say", "-o", str(folder / "said.wav"), "--data-format=LEI16@16000", "Put a red ball in front of me."], check=True, timeout=60)
        samples = stt.wav_to_samples((folder / "said.wav").read_bytes())
        frames = (samples * 32767).astype("<i2").tobytes()
    else:
        frames = bytes(32000)
    with wave.open(str(folder / "sound.wav"), "wb") as sound:
        sound.setparams((1, 2, 16000, 0, "NONE", ""))
        sound.writeframes(frames)
    return (folder / "sound.wav").read_bytes()


def test_the_contract_says_all_that_there_is():
    """Every route, every reason for not starting, and everything that can be the matter is on the page that the app is written by."""
    page = (SERVER.parent / "docs" / "desktop-service.md").read_text(encoding="utf-8")
    source = (SERVER / "imagine" / "service.py").read_text(encoding="utf-8")
    assert f"version **{service.CONTRACT}**" in page
    for route in service.control.routes:
        for method in route.methods - {"HEAD"}:
            assert f"`{method} {route.path}`" in page, route.path
    codes = set(re.findall(r'(?:Failed\(|Problem\(\d+, |"code": )"(\w+)"', source)) | {"wrong_catalog", "wrong_language"}
    assert len(codes) > 15 and not [code for code in codes if f"`{code}`" not in page]
    hosting = (SERVER.parent / "docs" / "hosted-play.md").read_text(encoding="utf-8")
    codes = set(re.findall(r'(?:_problem|Problem)\(\d+, "(\w+)"', "".join((SERVER / "imagine" / name).read_text(encoding="utf-8") for name in ("host.py", "doors.py")))) | set(room.WORDS) | set(keeping.WORDS)
    assert len(codes) > 30 and not [code for code in codes if f"`{code}`" not in hosting]
    kinds = {kind.name for kind in provider.KINDS} | set(offered.WHY) | set(service.Speech.WORDS) | {"speech_not_ready"}
    assert not [name for name in kinds if f"`{name}`" not in page]
