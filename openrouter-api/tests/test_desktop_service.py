"""The service as a desktop app starts it: the real process, spoken to only as docs/desktop-service.md says (#275)."""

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

from desktop import FILES, LAUNCHER, SECRET, SERVER, App, Outside, alive, answers, cached, until, writes
from imagine import LANGUAGE_VERSION, offered, provider, service, stt, weights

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
    assert {path.relative_to(data).as_posix() for path in data.rglob("*") if path.is_file()} == {"service.lock", "settings.json", "logs/service.log", "logs/crash.log"}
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
    ({"contract": 2}, "wrong_contract", False), ({"catalog": "0.0.0"}, "wrong_catalog", False), ({"language": LANGUAGE_VERSION + 1}, "wrong_language", False), ({"data": "/dev/null/x"}, "data_folder", True),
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
    assert app.line["contract"] == 1 and app.line["pid"] == app.process.pid
    now = app.get("status")
    assert (now["state"], now["speech"]["state"], now["instance"]) == ("loading_speech", "loading", app.line["instance"])
    assert app.client.post("/v1/turn", headers={"X-Session-Id": "s"}, json={"text": "a ball"}).status_code == 200
    now = app.reaches("ready")
    assert now["speech"]["code"] is None and now["generation"]["state"] == "not_ready", "it runs, and nothing can be built: those are two things"


@pytest.mark.parametrize("speech,weights,state,code", [("ready", False, "missing", "no_weights"), ("broken", True, "failed", "load_failed")])
def test_without_speech_it_works_and_says_what_is_wrong(start, speech, weights, state, code):
    app = start(speech=speech, weights=weights)
    now = app.reaches("degraded")
    assert (now["speech"]["state"], now["speech"]["code"]) == (state, code)
    sound = b"RIFF" + (36 + 32000).to_bytes(4, "little") + b"WAVEfmt " + (16).to_bytes(4, "little") + b"\1\0\1\0" + (16000).to_bytes(4, "little") + (32000).to_bytes(4, "little") + b"\2\0\x10\0data" + (32000).to_bytes(4, "little") + bytes(32000)
    said = [json.loads(line) for line in app.client.post("/v1/turn", headers={"X-Session-Id": "s", "Content-Type": "audio/wav"}, content=sound).text.splitlines() if line]
    assert next(line for line in said if line["op"] == "error")["kind"] == "speech_not_ready" and "marker-of-what-was-said" not in app.log()


def test_only_the_app_is_answered(start):
    app = start()
    for headers in ({}, {"X-App-Token": ""}, {"X-App-Token": "dev-token"}, {"X-App-Token": SECRET + "x"}, {"Authorization": f"Bearer {SECRET}"}):
        for method, path in (("GET", "/control/status"), ("POST", "/control/stop"), ("POST", "/control/hosting/open"), ("GET", "/v1/health"), ("POST", "/v1/turn"), ("GET", "/control/nothing"), ("GET", "/")):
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


def _turn(app, door=None, who="s"):
    """A turn that goes on until the service lets go of it."""
    said = []

    def ask():
        try:
            with (app.headset(door) if door else app.client).stream("POST", "/v1/turn", headers={"X-Session-Id": who}, json={"text": "a red ball"}) as response:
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
    assert not answers(app.line["port"]) and not (app.data / "service.json").exists()


@pytest.mark.parametrize("speech", ["ready", "slow"])
@pytest.mark.parametrize("how", ["input", "asked", pytest.param("signal", marks=unix)])
def test_it_goes_when_it_is_told_to_also_while_speech_loads(start, speech, how):
    app = start(speech=speech)
    opened = app.post("hosting/open")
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
        from desktop import catalog
        app.stdin.write(json.dumps({"contract": 1, "secret": SECRET, "data": str(tmp_path / "data"), "catalog": catalog(), "language": LANGUAGE_VERSION}).encode() + b"\n")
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
    door = app.post("hosting/open")
    turns = [_turn(app), _turn(app, door, "another")]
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


def test_a_turn_is_built_through_the_headsets_door(start, outside):
    outside.routes["/chat/completions"] = writes({"op": "spawn", "id": "ball", "asset": "beach_ball", "at": [0, 1, 2]}, SAY, cost=0.0025)
    app = start(stand_in={"provider": outside.url, "key": "sk-or-v1-scripted"})
    door = app.post("hosting/open")
    assert app.get("status")["generation"]["state"] == "unknown", "there is a key, and that shows nothing"
    thread, said = _turn(app, door)
    thread.join(20)
    assert [json.loads(line)["op"] for line in said if line][-1] == "done" and "beach_ball" in "".join(said)
    assert app.get("status")["generation"]["state"] == "ready" and app.get("spending")["session"]["confirmed"] >= 0.0025
    assert outside.asks("/chat/completions")[0][2]["Authorization"] == "Bearer sk-or-v1-scripted" and "a red ball" not in app.log() and "scripted" not in app.log()


# ---------------------------------------------------------------------------- the headset's door

def test_the_headsets_door_is_shut_until_it_is_opened_and_has_only_what_a_headset_needs(start):
    app = start()
    assert app.get("status")["hosting"] == {"state": "closed", "port": None, "headset_seen": None}
    opened = app.post("hosting/open")
    assert set(opened) == {"state", "port", "token"} and opened["token"] not in json.dumps(app.get("status"))
    with app.headset(opened) as headset:
        assert app.get("status")["hosting"] == {"state": "open", "port": opened["port"], "headset_seen": None}
        assert headset.get("/v1/health").json()["ok"] and headset.post("/v1/session/reset").status_code == 204
        assert '"op":"done"' in headset.post("/v1/turn", json={"text": "a ball"}).text
        assert app.get("status")["hosting"]["headset_seen"] < 5
        for method, path in (("GET", "/control/status"), ("POST", "/control/stop"), ("GET", "/v1/agent/guide"), ("POST", "/v1/agent/check"), ("GET", "/docs"), ("GET", "/"), ("GET", "/v1/turn"), ("GET", "/v1/../control/status")):
            assert headset.request(method, path).status_code == 404, path
        for wrong in ({}, {"X-App-Token": SECRET}, {"X-App-Token": "dev-token"}):
            assert httpx.get(f"http://127.0.0.1:{opened['port']}/v1/health", headers=wrong, trust_env=False).status_code == 401
        assert httpx.get(f"http://127.0.0.1:{opened['port']}/v1/audio/none.mp3", trust_env=False).status_code == 404, "Unity asks for a sound with no header"
        assert app.client.get("/v1/health", headers={"X-App-Token": opened["token"]}).status_code == 401, "and the headset's is not the app's"
        assert app.post("hosting/open", status=409)["code"] == "already_open"
    assert app.post("hosting/close") == {"state": "closed"} == app.post("hosting/close")
    assert not answers(opened["port"])
    again = app.post("hosting/open", {"port": opened["port"]})
    assert again["port"] == opened["port"] and again["token"] != opened["token"]
    with app.headset({**again, "token": opened["token"]}) as before:
        assert before.get("/v1/health").status_code == 401, "who was let in before is not let in now"
    assert opened["token"] not in app.log() and SECRET not in app.log()


def test_a_port_that_somebody_has_is_left_to_them(start):
    app = start()
    with socket.socket() as other:
        other.bind(("127.0.0.1", 0))
        other.listen()
        port = other.getsockname()[1]
        assert app.post("hosting/open", {"port": port}, 409)["code"] == "port_in_use"
        assert answers(port) and app.get("status")["hosting"]["state"] == "closed"
    assert app.post("hosting/open", {"address": "192.0.2.7"}, 409)["code"] == "cannot_listen"
    for wrong in ({"port": 80}, {"port": "8080"}, {"port": True}, {"port": 70000}, {"address": "localhost"}, {"address": 5}, {"address": "::"}):
        assert app.post("hosting/open", wrong, 422)["code"] == "bad_address"
    assert app.post("hosting/open")["state"] == "open"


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
                                                  "under_way": {"requests": 0, "at_most": 0, "unpriced": 0}, "unresolved_at_most": 0, "ceiling": 1.5, "left": 1.5}
    app.close()
    outside.routes.clear()
    again = start(stand_in={"provider": outside.url})
    assert again.get("settings") | {"catalogue": 0} == said | {"catalogue": 0} and again.get("models")["catalogue"]["count"] == 14
    assert again.post("models/refresh")["catalogue"]["state"] == "stale"


# ---------------------------------------------------------------------------- what is written down

def test_an_error_in_the_log_says_where_and_not_what_was_being_said():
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
        app.reaches("ready", 60)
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
    kinds = {kind.name for kind in provider.KINDS} | set(offered.WHY) | {"speech_not_ready"}
    assert not [name for name in kinds if f"`{name}`" not in page]
