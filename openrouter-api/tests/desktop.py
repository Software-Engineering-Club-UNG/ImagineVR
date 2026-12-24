"""What the tests of the desktop service share: the app that starts it, and the provider and the shop for weights that it talks to. All of it is on this machine."""

from __future__ import annotations

import contextlib
import hashlib
import json
import os
import socket
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import httpx

from imagine import LANGUAGE_VERSION, main

SERVER = Path(__file__).resolve().parent.parent
LAUNCHER = SERVER / "desktop_service.py"
STAND_IN = SERVER / "tests" / "desktop_stand_in.py"
SECRET = "the-secret-of-the-app-0123456789-marker"
WEIGHTS = {"config.json": b"{}", "tokenizer.json": b"[1]", "model.bin": bytes(range(256)) * 1600}       # small enough to make up
FILES = {name: [len(data), hashlib.sha256(data).hexdigest()] for name, data in WEIGHTS.items()}
SIZE = sum(map(len, WEIGHTS.values()))


def catalog() -> str:
    return main.load_files().catalog.version


def cached(home: Path, files=WEIGHTS) -> Path:
    """Weights as another program has left them on this machine."""
    from imagine import weights
    folder = home / "hub" / ("models--" + weights.REPOSITORY.replace("/", "--")) / "snapshots" / weights.REVISION
    folder.mkdir(parents=True)
    for name, data in files.items():
        (folder / name).write_bytes(data)
    return folder


def alive(pid: int) -> bool:
    try:
        os.kill(pid, 0)
        return True
    except ProcessLookupError:
        return False


def until(true, seconds: float = 10.0, what: str = ""):
    """What `true` says when it is something, or a failure after so long."""
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        if found := true():
            return found
        time.sleep(0.03)
    raise AssertionError(what or "it did not come to that in time")


def answers(port: int, host: str = "127.0.0.1") -> bool:
    with contextlib.suppress(OSError), socket.create_connection((host, port), timeout=1):
        return True
    return False


class App:
    """The desktop app, as far as the contract goes: it starts the service, says hello, and asks. It knows nothing else of it."""

    def __init__(self, data: Path, home: Path, stand_in: dict | None = None, launcher: Path = LAUNCHER, hello: bytes | dict | None = None, env: dict | None = None, wait: bool = True):
        self.data = data
        command = [sys.executable, str(launcher)] if stand_in is None else [sys.executable, str(STAND_IN), json.dumps(stand_in), str(launcher)]
        about = {"PATH": os.environ.get("PATH", ""), "HOME": str(home), "HF_HOME": str(home), **({"SYSTEMROOT": os.environ["SYSTEMROOT"]} if "SYSTEMROOT" in os.environ else {}), **(env or {})}
        self.process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd=home, env=about)
        self.said = {"contract": 1, "secret": SECRET, "data": str(data), "catalog": catalog(), "language": LANGUAGE_VERSION}
        if hello is None or isinstance(hello, dict):
            hello = json.dumps({**self.said, **(hello or {})}).encode() + b"\n"
        with contextlib.suppress(BrokenPipeError):
            self.process.stdin.write(hello)
            self.process.stdin.flush()
        self.line: dict = {}
        self.client: httpx.Client | None = None
        if wait:
            self.first()

    def first(self, seconds: float = 30.0) -> dict:
        """The one line that it answers with."""
        read: list[bytes] = []
        reader = threading.Thread(target=lambda: read.append(self.process.stdout.readline()), daemon=True)
        reader.start()
        reader.join(seconds)
        assert read and read[0], f"it said nothing: {self.process.poll()} {self.process.stderr.read(4000) if self.process.poll() is not None else ''}"
        self.line = json.loads(read[0])
        if self.line["event"] == "listening":
            self.client = httpx.Client(base_url=f"http://127.0.0.1:{self.line['port']}", headers={"X-App-Token": SECRET}, timeout=20, trust_env=False)
        return self.line

    def get(self, path: str) -> dict:
        response = self.client.get("/control/" + path)
        assert response.status_code == 200, (path, response.status_code, response.text)
        return response.json()

    def post(self, path: str, said=None, status: int = 200) -> dict:
        response = self.client.post("/control/" + path, json=said) if said is not None else self.client.post("/control/" + path)
        assert response.status_code == status, (path, response.status_code, response.text)
        return response.json()

    def reaches(self, state: str, seconds: float = 10.0) -> dict:
        return until(lambda: (now := self.get("status"))["state"] == state and now, seconds, f"it never was {state}")

    def headset(self, opened: dict) -> httpx.Client:
        return httpx.Client(base_url=f"http://127.0.0.1:{opened['port']}", headers={"X-App-Token": opened["token"], "X-Session-Id": "s"}, timeout=20, trust_env=False)

    def left(self, seconds: float = 10.0) -> int:
        return self.process.wait(seconds)

    def log(self) -> str:
        return "\n".join(path.read_text(encoding="utf-8", errors="replace") for path in sorted((self.data / "logs").glob("*")))

    def close(self) -> None:
        """Whatever has become of the test, nothing it started goes on."""
        if self.client is not None:
            self.client.close()
        with contextlib.suppress(OSError):
            self.process.stdin.close()
        try:
            self.process.wait(10)
        except subprocess.TimeoutExpired:
            self.process.kill()
            self.process.wait(5)
        self.process.stdout.close()
        self.process.stderr.close()


def weighs(first: int | None = None, files=WEIGHTS, ranges: bool = True, then: str = "cut", go: threading.Event | None = None):
    """
    A publisher of weights, for `Outside.routes` under each file. `first`: of the first answer about the model only so many bytes come, and `then`
    the line is `cut`, or nothing more comes until `go` is set (`wait`). `ranges`: whether it goes on from where it is asked to.
    """
    answered = []

    def answer(handler):
        name = handler.path.split("?")[0].rsplit("/", 1)[-1]
        data = files[name]
        begin = int(handler.headers["Range"].removeprefix("bytes=").removesuffix("-")) if ranges and handler.headers.get("Range") else 0
        handler.send_response(206 if begin else 200)
        handler.send_header("Content-Length", str(len(data) - begin))
        if begin:
            handler.send_header("Content-Range", f"bytes {begin}-{len(data) - 1}/{len(data)}")
        handler.end_headers()
        some = first is not None and name == "model.bin" and not answered
        with contextlib.suppress(OSError):
            handler.wfile.write(data[begin:begin + first] if some else data[begin:])
            handler.wfile.flush()
            if some:
                answered.append(name)
                if then == "wait":
                    go.wait(20)
                    handler.wfile.write(data[begin + first:])
                else:
                    handler.close_connection = True

    return {"/weights/" + name: answer for name in files}


class Outside:
    """Everything that the service may ask for by the network. `routes`: path -> what is answered, as a function of the handler or (status, headers, body)."""

    def __init__(self):
        self.asked: list[tuple[str, str, dict, bytes]] = []
        self.routes: dict = {}
        outside = self

        class Handler(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def answer(self):
                body = self.rfile.read(int(self.headers.get("content-length") or 0))
                outside.asked.append((self.command, self.path, dict(self.headers), body))
                how = outside.routes.get(self.path.split("?")[0], (404, {}, b"{}"))
                if callable(how):
                    how = how(self)
                    if how is None:
                        return
                status, headers, said = how
                said = said if isinstance(said, bytes) else json.dumps(said).encode()
                self.send_response(status)
                for name, value in {"Content-Length": str(len(said)), **headers}.items():
                    self.send_header(name, value)
                self.end_headers()
                with contextlib.suppress(OSError):
                    self.wfile.write(said)

            do_GET = do_POST = answer

            def log_message(self, *_):
                pass

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.server.daemon_threads = True
        self.url = f"http://127.0.0.1:{self.server.server_address[1]}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def asks(self, path: str) -> list:
        return [one for one in list(self.asked) if one[1].split("?")[0] == path]

    def close(self) -> None:
        """It may be called twice."""
        self.server.shutdown()
        self.server.server_close()


def writes(*lines: dict, cost: float = 0.001) -> tuple:
    """An answer of the model, as OpenRouter streams it."""
    frames = [{"choices": [{"delta": {"content": json.dumps(line) + "\n"}}]} for line in lines]
    frames += [{"choices": [{"delta": {}, "finish_reason": "stop"}]}, {"choices": [], "usage": {"prompt_tokens": 100, "completion_tokens": 20, "cost": cost}}]
    body = "".join(f"data: {json.dumps(frame)}\n\n" for frame in frames) + "data: [DONE]\n\n"
    return 200, {"Content-Type": "text/event-stream"}, body.encode()
