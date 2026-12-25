"""The server as a desktop app starts it and looks after it. docs/desktop-service.md says what the two owe each other.

One process that belongs to the app that started it. Its door is on the loopback address, and everything is behind a secret that only
the app knows, given to it on its input. The door for a headset is another matter altogether: `host.py`. Everything it writes is in the
folder that the app names.

Nothing here talks to a provider by itself, and nothing that was asked for before a restart is asked for again.
"""

from __future__ import annotations

import asyncio
import contextlib
import faulthandler
import gc
import hmac
import json
import logging
import os
import queue
import re
import secrets
import signal
import socket
import sys
import threading
import time
from logging.handlers import RotatingFileHandler
from pathlib import Path
from typing import NamedTuple

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse

from . import LANGUAGE_VERSION, account, claude, config, llm, main as server, notes, offered, private, provider, settings, spending, stt, tts, weights
from .doors import Listener, Problem, listen
from .host import Host
from .hosted_turn import HostedTurns
from .turn import reset_stt_slots

log = logging.getLogger("imagine.service")

CONTRACT = 2
HELLO_SECONDS = 15.0        # how long the first line of the input may take
LEAVING_SECONDS = 8.0       # by then it is gone, whatever still runs
WAIT_SECONDS = 2.0          # how long a start waits for the one before it to let go of the folder; LEAVING_SECONDS when that is on its way out
MOST_BODY = 64_000
_KEY = re.compile(r"[\x21-\x7e]{8,300}")      # whatever they look like next year, it is one word
_SECRET = re.compile(r"[A-Za-z0-9_-]{32,200}")
_BUILD = re.compile(r"[0-9A-Za-z.+_-]{1,64}")
_INSTANCE = re.compile(r"[0-9a-f]{16}")


class Failed(Exception):
    """It cannot start. `retry`: whether it may go better if it is started again and nothing is changed."""

    def __init__(self, code: str, message: str, retry: bool = False, **more):
        super().__init__(code)
        self.told = {"event": "failed", "code": code, "message": message, "retry": retry, **more}


class Hello(NamedTuple):
    secret: str
    data: Path
    catalog: str
    language: int
    build: str


# ---------------------------------------------------------------------------- the app that started it

class Parent:
    """Whoever holds the other end of the input. When that is closed, or the process that started this one is gone, so is this one."""

    def __init__(self):
        self.pid = os.getppid()
        self.lines: queue.Queue[bytes] = queue.Queue()
        self.gone = lambda why: os._exit(0)     # nothing has begun yet

    def watch(self) -> None:
        threading.Thread(target=self._listen, daemon=True).start()
        threading.Thread(target=self._look, daemon=True).start()

    def _listen(self) -> None:
        source = sys.stdin.buffer
        self.lines.put(source.readline(MOST_BODY))
        while source.read(4096):
            pass
        self.gone("its input was closed")

    def _look(self) -> None:
        """Another child of the app may have been given the other end of the input as well, and hold it open after the app."""
        while os.getppid() == self.pid:
            time.sleep(1)
        self.gone("whoever started it is gone")

    def hello(self) -> Hello:
        try:
            line = self.lines.get(timeout=HELLO_SECONDS)
        except queue.Empty:
            raise Failed("no_hello", "The app has not said what it wants.") from None
        try:
            said = json.loads(line)
            contract, folder = said["contract"], Path(said["data"])
            hello = Hello(said["secret"], folder, said["catalog"], said["language"], said.get("build"))
            good = (isinstance(hello.secret, str) and _SECRET.fullmatch(hello.secret) and folder.is_absolute() and isinstance(hello.catalog, str) and type(hello.language) is int
                    and isinstance(hello.build, str) and _BUILD.fullmatch(hello.build))
        except (ValueError, KeyError, TypeError):
            contract, good = CONTRACT, False
        if contract != CONTRACT:
            raise Failed("wrong_contract", "The app and its service are not of the same version. Install ImagineVR again.", contract=CONTRACT)
        if not good:
            raise Failed("bad_hello", "The app has not said what it wants in a way that makes sense.")
        return hello


# ---------------------------------------------------------------------------- the folder

class Folder:
    """Where everything is that this writes. One service has it at a time."""

    def __init__(self, path: Path):
        self.path = path
        self.previous_exit: dict = {"clean": True}
        self._lock = None
        try:
            path.mkdir(parents=True, exist_ok=True, mode=0o700)
            (path / "logs").mkdir(exist_ok=True)
            self._lock = open(path / "service.lock", "a+b")
        except OSError as exc:
            raise Failed("data_folder", "ImagineVR can't write to its folder.", retry=True, detail=type(exc).__name__) from exc

    def take(self, instance: str) -> None:
        """The system gives the lock back when a process ends, however it ends, so one that crashed is in nobody's way."""
        began = time.monotonic()
        while not self._locked():
            other = self.other()
            if time.monotonic() - began > (LEAVING_SECONDS + 1 if other.get("leaving") else WAIT_SECONDS):
                raise Failed("already_running", "ImagineVR is already running for this user.", retry=True, pid=other.get("pid"))
            time.sleep(0.1)
        self._check_previous_exit()
        self.say(instance)

    def _check_previous_exit(self) -> None:
        marker = self.path / "service.json"
        if not marker.exists() and not marker.is_symlink():
            self.previous_exit = {"clean": True}
            return
        previous = self.other()
        raw_instance = previous.get("instance")
        prev_instance = raw_instance if isinstance(raw_instance, str) and _INSTANCE.fullmatch(raw_instance) else None
        reason = "interrupted_exit" if previous.get("leaving") is True else "unfinished"
        self.previous_exit = {"clean": False, "reason": reason, "instance": prev_instance}
        crash = self.path / "logs" / "crash.log"
        if crash.exists() and not crash.is_symlink():
            with contextlib.suppress(OSError):
                if crash.stat().st_size > 0:
                    crash.replace(self.path / "logs" / "crash-previous.log")

    def _locked(self) -> bool:
        try:
            if sys.platform == "win32":
                import msvcrt
                self._lock.seek(0)
                msvcrt.locking(self._lock.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(self._lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return True
        except OSError:
            return False

    def say(self, instance: str, leaving: bool = False) -> None:
        with contextlib.suppress(OSError):
            made = self.path / "service.json.new"
            if made.is_symlink():
                made.unlink()
            fd = os.open(made, os.O_WRONLY | os.O_CREAT | os.O_TRUNC | os.O_NOFOLLOW, 0o600)
            with os.fdopen(fd, "w", encoding="utf-8") as stream:
                stream.write(json.dumps({"pid": os.getpid(), "instance": instance, "leaving": leaving}))
            made.replace(self.path / "service.json")

    def other(self) -> dict:
        try:
            return json.loads((self.path / "service.json").read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return {}

    def leave(self) -> None:
        with contextlib.suppress(OSError):
            (self.path / "service.json").unlink()


class _Plain(logging.Formatter):
    """An error in the log is what went wrong and where. What was being said when it did is not in it, and no key is."""

    def formatException(self, ei) -> str:
        return private.failure(ei[1], include_content=False)

    def format(self, record: logging.LogRecord) -> str:
        record.exc_text = None
        return private.redacted(super().format(record))


def _worth_keeping(record: logging.LogRecord) -> bool:
    """Warnings, errors, and what tells of starting and stopping (#323): no line for what went well."""
    return record.levelno >= logging.WARNING or record.name in ("imagine.service", "imagine.host", "imagine.account")


def _log_to(folder: Path) -> None:
    handler = RotatingFileHandler(folder / "service.log", maxBytes=1_000_000, backupCount=2, encoding="utf-8")
    handler.setFormatter(_Plain("%(asctime)s %(name)s %(levelname)s %(message)s"))
    handler.addFilter(_worth_keeping)
    logging.root.handlers[:] = [handler]
    logging.getLogger("httpx").setLevel(logging.WARNING)        # it writes down every address in full, and those of a download are signed
    sys.excepthook = lambda kind, exc, trace: log.critical("it broke: %s", private.failure(exc))
    threading.excepthook = lambda args: log.critical("a thread broke: %s", private.failure(args.exc_value))


def _let_go_of_output(folder: Path) -> None:
    """After the one line nobody reads what is written there, and a pipe that is full or broken would stop whoever writes to it."""
    crash = open(folder / "crash.log", "w", encoding="utf-8")   # what the system's libraries say, and where it was when one of them fell over
    faulthandler.enable(crash)
    with open(os.devnull, "w") as nowhere:
        os.dup2(nowhere.fileno(), 1)
    os.dup2(crash.fileno(), 2)


# ---------------------------------------------------------------------------- the door

class Door(Listener):
    """The app's own. What is behind it knows one token of its own that nobody is ever told."""

    def __init__(self, listener: socket.socket, secret: str, app):
        super().__init__(listener, self)
        self._secret, self._app = secret.encode(), app

    async def __call__(self, scope, receive, send) -> None:
        if scope["type"] == "websocket":
            await send({"type": "websocket.close"})
            return
        given = next((value for name, value in scope["headers"] if name == b"x-app-token"), b"")
        method, path = scope["method"], scope["path"]
        if path.startswith("/claude/"):        # Claude's, behind a pass of its own (claude.py)
            await claude.desk.door(scope, receive, send)
            return
        # A sound file has a name that cannot be guessed, and Unity asks for it with no header.
        if not hmac.compare_digest(given, self._secret) and (method != "GET" or not path.startswith("/v1/audio/")):
            await JSONResponse({"code": "not_allowed", "message": "bad app token"}, 401)(scope, receive, send)
            return
        if not path.startswith(("/control/", "/v1/")):
            await JSONResponse({"code": "not_here", "message": "There is nothing here."}, 404)(scope, receive, send)
            return
        inner = [(name, value) for name, value in scope["headers"] if name != b"x-app-token"] + [(b"x-app-token", config.APP_TOKEN.encode())]
        await self._app({**scope, "headers": inner}, receive, send)


# ---------------------------------------------------------------------------- speech

class Speech:
    """
    The recogniser: `loading`, `ready`, `missing` (there is no copy of its weights that can be used) or `failed` (there is, and it does not
    work). It is ready when it has made out a recording of which it is known what it says. Without it everything can be typed.

    Beside that a copy of the weights may be on its way, `running` or `checking`, which changes nothing of what is in use until it is
    there and has passed the same test.
    """

    NOT_YET = "Speech recognition isn't set up on the computer yet. Set it up there, or type it, then try again."
    BROKEN = "Speech recognition doesn't work on the computer. Look at it there, or type it, then try again."
    WORDS = {
        "no_weights": "The files for speech recognition are not on this computer yet.",
        "damaged": "The files for speech recognition on this computer are damaged or not all there. Download them again.",
        "library": "A part of ImagineVR that speech recognition needs is missing. Install ImagineVR again.",
        "load_failed": "Speech recognition can't be started on this computer.",
        "not_heard": "Speech recognition starts, but it didn't make out a test recording.",
        "no_space": "There isn't enough room on the disk for the speech recognition files.",
        "cannot_write": "ImagineVR can't write the speech recognition files to its folder.",
        "no_network": "The speech recognition files can't be reached. Check the internet connection, then try again.",
        "source_down": "The download of the speech recognition files broke off. Try again to go on from there.",
        "damaged_download": "The speech recognition files arrived damaged. Try again.",
    }

    def __init__(self, data: Path):
        self.data = data
        self.state, self.code, self.copy = "loading", None, None
        self.download, self.failure = "none", None
        self._fetching: asyncio.Task | None = None
        self._checking: asyncio.Task | None = None
        self._one = asyncio.Lock()      # what opens weights and says how it is: one at a time, or the slower would have the last word

    def _is(self, state: str, code: str | None = None, copy: str | None = None) -> None:
        self.state, self.code, self.copy = state, code, copy
        stt.unready = {"missing": self.NOT_YET, "failed": self.BROKEN}.get(state, "")

    async def _take(self, folder: Path, settle=None) -> str | None:
        """Why the weights in that folder cannot be used, or None: they are."""
        try:
            await asyncio.to_thread(stt.take, folder, settle)
            return None
        except Exception as exc:  # noqa: BLE001 - whatever is wrong with it, they can still type
            log.error("speech does not work: %s", private.failure(exc))
            return exc.code if isinstance(exc, weights.NotFetched) else "library" if isinstance(exc, ImportError) else "not_heard" if isinstance(exc, stt.Deaf) else "load_failed"

    # ---- what there is

    async def check(self) -> None:
        """Looks for a copy, reads all of it, opens it and has it hear the recording. Whoever asks while that goes on waits for the same."""
        if self._checking is None or self._checking.done():
            self._checking = asyncio.create_task(self._check())
        await asyncio.shield(self._checking)

    async def _check(self) -> None:
        async with self._one:
            if self.state != "ready":
                self._is("loading")         # whoever speaks now is heard when it is there
            folder, found = await asyncio.to_thread(weights.find, self.data)
            if folder is None:
                self._is("missing", "damaged" if found == "damaged" else "no_weights")
            elif code := await self._take(folder):
                self._is("failed", code, found)
            else:
                self._is("ready", copy=found)
            log.info("speech: %s %s", self.state, self.code or self.copy)

    # ---- and what is on its way

    async def fetch(self) -> None:
        """Begins to fetch a copy for the app, or goes on with the one that was begun. It takes nobody's word but the app's for it."""
        whole = await asyncio.to_thread(weights.look, weights.own(self.data)) == "whole"
        if self.download in ("running", "checking"):
            return
        if whole:
            raise Problem(409, "already_there", "The files for speech recognition are there and whole.")
        try:
            lacking = weights.lacking(self.data)
        except OSError:
            raise Problem(409, "cannot_write", self.WORDS["cannot_write"]) from None
        if lacking:
            raise Problem(409, "no_space", self.WORDS["no_space"], lacking=lacking)
        self.download, self.failure = "running", None
        self._fetching = asyncio.create_task(self._fetch())

    async def _fetch(self) -> None:
        try:
            folder = await weights.fetch(self.data)
            self.download = "checking"
            async with self._one:
                code = await self._take(folder, lambda: weights.install(self.data))
                if code is None:
                    self._is("ready", copy="app")
        except weights.NotFetched as exc:
            code = exc.code
        except Exception as exc:  # noqa: BLE001 - it is over, and that has to be seen
            log.error("the download broke: %s", private.failure(exc))
            code = "source_down"
        self.download, self.failure = "failed" if code else "none", code
        log.info("speech: the download is over: %s", code or "it is in use")

    async def call_off(self) -> None:
        """Stops the download and removes what came of it. One that is all there and being checked is let finish."""
        if self.download == "running":
            self._fetching.cancel()
            await asyncio.gather(self._fetching, return_exceptions=True)
            self.download = "none"
        if self.download != "checking":
            self.download, self.failure = "none", None
            await asyncio.to_thread(weights.drop, self.data)

    def told(self) -> dict:
        try:
            lacking = weights.lacking(self.data) if self.copy != "app" else 0
        except OSError:
            lacking = 0
        return {"state": self.state, "code": self.code, "message": self.WORDS.get(self.code), "model": config.STT_MODEL, "copy": self.copy,
                "download": {"state": self.download, "code": self.failure, "message": self.WORDS.get(self.failure), "from": "huggingface.co", "licence": "MIT",
                             "size": weights.size(), "done": weights.kept(self.data), "lacking": lacking}}


# ---------------------------------------------------------------------------- the service

def _here_to_stay() -> None:
    """
    What is there now is left out when Python looks for garbage. That stops every thread, also the one that hosts, and for the longer the
    more there is: with this the longest wait for a lease was 83 ms and not 142, with all at once that a service can have to do.
    """
    gc.collect()
    gc.freeze()
    log.info("%d objects are here to stay", gc.get_freeze_count())


class Service:
    def __init__(self, hello: Hello, folder: Folder, instance: str):
        self.hello, self.folder, self.instance = hello, folder, instance
        claude.forget()
        self.speech = Speech(folder.path)
        self.local: Door | None = None
        self.host: Host | None = None
        self.leaving = asyncio.Event()
        self._jobs: set[asyncio.Task] = set()

    def begin(self, job) -> asyncio.Task:
        task = asyncio.create_task(job)
        self._jobs.add(task)
        task.add_done_callback(self._jobs.discard)
        return task

    async def run(self, listener: socket.socket, say) -> None:
        reset_stt_slots()
        try:
            self.host = await asyncio.to_thread(Host, self.hello.secret, self.instance, self.folder.path, self.hello.build, self.hello.catalog, self.hello.language)
        except OSError as exc:
            raise Failed("data_folder", "ImagineVR can't write to its folder.", retry=True, detail=type(exc).__name__) from exc
        try:
            world = await asyncio.to_thread(self.host.start)
        except OSError as exc:
            raise Failed("cannot_listen", "ImagineVR can't open a connection on this computer.", retry=True, detail=type(exc).__name__) from exc
        self._turns = HostedTurns(server.app, self.host)       # before anybody can be told where a door is
        self.local = Door(listener, self.hello.secret, self._route)
        claude.desk.serve(self.folder.path, self.local.port, self.instance)
        self.notes = notes.Maker(self.folder.path, lambda: self.host.hosting.room.trace)
        await self.local.open()
        _here_to_stay()
        say({"event": "listening", "contract": CONTRACT, "port": self.local.port, "world": world, "pid": os.getpid(), "instance": self.instance})
        self.begin(self.speech.check()).add_done_callback(lambda _over: _here_to_stay())        # the libraries for speech are large
        while not self.leaving.is_set():
            with contextlib.suppress(TimeoutError):
                await asyncio.wait_for(self.leaving.wait(), 1)
            if self.local.broken:
                raise RuntimeError("the app's listener ended")
            if self.host.broken:
                raise RuntimeError("hosting ended")
            self.notes.follow(self.host.hosting.room.trace)
            if self.host.hosting.room.state == "active":
                tts.warm()
        await self.notes.close()
        claude.desk.close()
        await asyncio.gather(self.host.stop(), self.local.shut())
        if llm._client is not None:
            await llm._client.aclose()

    async def _route(self, scope, receive, send) -> None:
        await (control if scope["path"].startswith("/control/") else self._turns)({**scope, "service": self}, receive, send)

    def leave(self, why: str) -> None:
        """From the loop. It is over within LEAVING_SECONDS, whatever is still going on."""
        if not self.leaving.is_set():
            log.info("leaving: %s", why)
            self.folder.say(self.instance, leaving=True)
            self.leaving.set()

    # ---- what there is to show

    def state(self) -> str:
        return "stopping" if self.leaving.is_set() else {"ready": "ready", "loading": "loading_speech"}.get(self.speech.state, "degraded")

    def generation(self) -> dict:
        chosen = settings.now()
        return {"by": chosen.by, "key": "set" if config.OPENROUTER_API_KEY else "none", "model": chosen.model, "preset": chosen.preset, "revision": chosen.revision,
                **(claude.desk.generation() if chosen.by == "claude" else provider.known.tell(chosen.model, not config.OFFLINE))}

    async def status(self) -> dict:
        return {
            "contract": CONTRACT, "instance": self.instance, "pid": os.getpid(), "state": self.state(),
            "catalog": server.state.files.catalog.version, "language": LANGUAGE_VERSION,
            "previous_exit": self.folder.previous_exit,
            "speech": self.speech.told(),
            "generation": self.generation(),
            "builder": {"by": settings.now().by, "state": claude.desk.state()},
            "room": await self.host.ask(self.host.told()),
        }


# ---------------------------------------------------------------------------- what the app can ask

control = FastAPI(docs_url=None, redoc_url=None, openapi_url=None)


@control.exception_handler(Problem)
async def _problem(_request: Request, exc: Problem):
    return JSONResponse(exc.told, exc.status)


@control.exception_handler(404)
@control.exception_handler(405)
async def _nothing(_request: Request, _exc):
    return JSONResponse({"code": "not_here", "message": "There is nothing here."}, 404)


@control.exception_handler(Exception)
async def _broke(_request: Request, _exc):
    return JSONResponse({"code": "broke", "message": "Something went wrong inside ImagineVR."}, 500)


def _service(request: Request) -> Service:
    return request.scope["service"]


async def _said(request: Request) -> dict:
    """What came with it, or a Problem that repeats none of it."""
    body = bytearray()
    async for chunk in request.stream():
        body.extend(chunk)
        if len(body) > MOST_BODY:
            raise Problem(413, "too_long", "That is too long.")
    try:
        said = json.loads(body or b"{}")
    except ValueError:
        said = None
    if not isinstance(said, dict):
        raise Problem(400, "not_json", "That is not what was expected.")
    return said


@control.get("/control/status")
async def status(request: Request):
    return await _service(request).status()


@control.post("/control/stop")
async def stop(request: Request):
    _service(request).leave("the app said so")
    return {"state": "stopping"}


@control.post("/control/key")
async def set_key(request: Request):
    """The first or another. It is held in memory, here and nowhere else, and is never told to anybody but the provider."""
    key = (await _said(request)).get("key")
    if not isinstance(key, str) or not _KEY.fullmatch(key.strip()):
        raise Problem(422, "not_a_key", "That doesn't look like a key. Copy it from OpenRouter once more.")
    config.use_key(key.strip())
    provider.anew()
    log.info("there is a key")
    return _service(request).generation()


@control.post("/control/key/forget")
async def forget_key(request: Request):
    config.use_key("")
    provider.anew()
    log.info("the key is forgotten")
    return _service(request).generation()


@control.post("/control/key/check")
async def check_key(request: Request):
    try:
        found = await account.check()
    except account.Changed:
        raise Problem(409, "changed_since", "The key was changed while it was being checked.") from None
    return {**found, "generation": _service(request).generation()}


@control.get("/control/claude")
async def claude_stands():
    return claude.desk.told()


@control.post("/control/claude")
async def claude_switch(request: Request):
    on = (await _said(request)).get("on")
    if not isinstance(on, bool):
        raise Problem(422, "not_understood", "Say whether Claude is to be on.")
    if on and settings.now().by != "claude":
        raise Problem(409, "not_chosen", "Choose Claude as the builder first.")
    if on and claude.desk.told()["move_first"]:
        raise Problem(409, "move_first", "Move ImagineVR to the Applications folder first.")
    try:
        claude.desk.switch(on)
    except OSError:
        raise Problem(500, "cannot_write", "ImagineVR can't write to its folder, so Claude stays switched off.") from None
    log.info("Claude is switched %s", "on" if on else "off")
    return claude.desk.told()


@control.post("/control/speech/check")
async def check_speech(request: Request):
    await _service(request).speech.check()
    return _service(request).speech.told()


@control.post("/control/speech/download")
async def download_speech(request: Request):
    await _service(request).speech.fetch()
    return _service(request).speech.told()


@control.post("/control/speech/cancel")
async def cancel_speech(request: Request):
    await _service(request).speech.call_off()
    return _service(request).speech.told()


@control.get("/control/settings")
async def read_settings():
    return settings.described()


@control.post("/control/settings")
async def write_settings(request: Request):
    said = await _said(request)
    try:
        settings.change(said)
    except settings.Refused as exc:
        raise Problem(409 if exc.problems[0]["code"] == "changed_since" else 422, "refused", "Nothing was changed.", problems=exc.problems) from None
    if settings.now().by != "claude":
        claude.desk.switch(False)
    return settings.described()


@control.get("/control/models")
async def models():
    return {"catalogue": offered.state(), "models": offered.listed()}


@control.post("/control/models/refresh")
async def refresh_models():
    await offered.refresh()
    return {"catalogue": offered.state(), "models": offered.listed()}


@control.get("/control/spending")
async def read_spending():
    return spending.purse.tell(settings.now().ceiling)


def _host(request: Request) -> Host:
    return _service(request).host


@control.get("/control/room")
async def read_room(request: Request):
    host = _host(request)
    return await host.ask(host.told())


@control.post("/control/room/open")
async def open_room(request: Request):
    said, host = await _said(request), _host(request)
    return await host.ask(host.open(said.get("address"), said.get("port", 0)))


@control.post("/control/room/close")
async def close_room(request: Request):
    host = _host(request)
    return await host.ask(host.close())


@control.post("/control/room/end")
async def end_room(request: Request):
    host = _host(request)
    return await host.ask(host.end())


@control.post("/control/room/alias")
async def call_room(request: Request):
    said, host = await _said(request), _host(request)
    return await host.ask(host.call(said.get("alias")))


@control.post("/control/research/delete")
async def delete_research(request: Request):
    host = _host(request)
    return await host.ask(host.delete_research())


@control.get("/control/feedback")
async def read_feedback(request: Request):
    host = _host(request)
    return await host.ask(host.list_feedback(request.query_params.get("session_id")))


@control.post("/control/feedback")
async def write_feedback(request: Request):
    said, host = await _said(request), _host(request)
    return await host.ask(host.record_feedback(said))


@control.get("/control/reviews")
async def read_reviews(request: Request):
    host = _host(request)
    return await host.ask(host.reviews())


@control.get("/control/review")
async def read_review(request: Request):
    host = _host(request)
    return await host.ask(host.review(request.query_params.get("session")))


@control.get("/control/notes")
async def read_notes(request: Request):
    return _notes(lambda: _service(request).notes.told(_session(request.query_params.get("session_id"))))


@control.post("/control/notes")
async def make_notes(request: Request):
    said = await _said(request)
    return _notes(lambda: _service(request).notes.ask(_session(said.get("session_id"))))


def _session(said) -> str:
    if not isinstance(said, str) or not re.fullmatch(r"[0-9a-f]{16}", said):
        raise Problem(422, "not_understood", "Which session is not said.")
    return said


def _notes(ask):
    try:
        return ask()
    except LookupError:
        raise Problem(404, "no_such", "There is nothing of that session.") from None
    except notes.Refused as exc:
        raise Problem(exc.status, exc.code, exc.message) from None


@control.get("/control/review/events")
async def read_review_events(request: Request):
    host = _host(request)
    query = request.query_params
    return await host.ask(host.review_events(query.get("session"), show=query.get("show", ""), marker=query.get("marker"), request=query.get("request"), after=query.get("after"), at=query.get("at"),
                                             include_research=query.get("include_research") == "1", include_notes=query.get("include_notes") == "1"))


@control.get("/control/export/preview")
async def preview_export(request: Request):
    host = _host(request)
    query = request.query_params
    return await host.ask(host.preview_export(query.get("session_id"), include_research=query.get("include_research") == "1", include_notes=query.get("include_notes") == "1"))


@control.post("/control/export")
async def create_export(request: Request):
    said, host = await _said(request), _host(request)
    usage = spending.purse.tell(settings.now().ceiling)
    return await host.ask(host.export_diagnostics(said.get("session_id"), include_research=said.get("include_research") is True, include_notes=said.get("include_notes") is True, usage=usage))


@control.post("/control/export/delete")
async def delete_export(request: Request):
    said, host = await _said(request), _host(request)
    return await host.ask(host.delete_export(said.get("filename")))


@control.get("/control/pairing")
async def read_pairing(request: Request):
    host = _host(request)
    return await host.ask(host.pairing())


@control.post("/control/pairing/open")
async def open_pairing(request: Request):
    host = _host(request)
    return await host.ask(host.pair())


@control.post("/control/pairing/close")
async def close_pairing(request: Request):
    host = _host(request)
    return await host.ask(host.pair_no_more())


@control.get("/control/devices")
async def read_devices(request: Request):
    host = _host(request)
    return await host.ask(host.devices())


@control.post("/control/devices/forget")
async def forget_device(request: Request):
    said, host = await _said(request), _host(request)
    return await host.ask(host.forget(said.get("device")))


# ---------------------------------------------------------------------------- from first to last

def _say(told: dict) -> None:
    print(json.dumps(told), flush=True)


def _prepare(hello: Hello, folder: Folder) -> socket.socket:
    try:
        catalog = server.load_files(force=True).catalog.version
    except Exception as exc:  # noqa: BLE001 - whatever is wrong with them, nothing can be built without
        log.error("the catalog, prompts and examples cannot be read: %s", private.failure(exc))
        raise Failed("damaged_installation", "Files of ImagineVR are missing or damaged. Install it again.", detail=type(exc).__name__) from exc
    if catalog != hello.catalog or LANGUAGE_VERSION != hello.language:
        raise Failed("wrong_catalog" if catalog != hello.catalog else "wrong_language", "The app and its service are not of the same version. Install ImagineVR again.",
                     catalog=catalog, language=LANGUAGE_VERSION)
    config.APP_TOKEN = secrets.token_urlsafe(32)
    settings.keep_in(folder.path)
    offered.keep_in(folder.path)
    try:
        return listen("127.0.0.1", 0)
    except OSError as exc:
        raise Failed("cannot_listen", "ImagineVR can't open a connection on this computer.", retry=True, detail=type(exc).__name__) from exc


async def _serve(parent: Parent, hello: Hello, folder: Folder, instance: str, listener: socket.socket) -> None:
    loop = asyncio.get_running_loop()
    loop.set_exception_handler(lambda _loop, about: log.error("in the loop: %s", private.failure(about.get("exception"))))
    service = Service(hello, folder, instance)

    def leave(why: str) -> None:        # from any thread
        end = threading.Timer(LEAVING_SECONDS, os._exit, (0,))      # also when the loop is stuck
        end.daemon = True
        end.start()
        with contextlib.suppress(RuntimeError):
            loop.call_soon_threadsafe(service.leave, why)

    parent.gone = leave
    for name in ("SIGTERM", "SIGINT", "SIGHUP"):
        if hasattr(signal, name):
            signal.signal(getattr(signal, name), lambda number, _frame: leave(f"signal {number}"))

    def say(told: dict) -> None:
        _say(told)
        _let_go_of_output(folder.path / "logs")
        log.info("listening on port %d as %s", told["port"], instance)

    await service.run(listener, say)
    _end(folder, 0)


def _end(folder: Folder | None, code: int) -> None:
    """Not sys.exit, and not the end of asyncio.run: both wait for the thread that loads the speech model, which cannot be stopped."""
    if folder is not None:
        folder.leave()
        log.info("gone, %d", code)
        logging.shutdown()
    os._exit(code)


def main() -> None:
    config.LOG_CONTENT = False           # detailed research requires the current hosted wearer's grant
    parent, instance = Parent(), secrets.token_hex(8)
    parent.watch()
    code, folder = 0, None
    try:
        hello = parent.hello()
        held = Folder(hello.data)
        held.take(instance)
        folder = held
        _log_to(folder.path / "logs")
        if not held.previous_exit["clean"]:
            log.warning("previous session ended abnormally: %s (%s)", held.previous_exit["reason"], held.previous_exit.get("instance") or "unknown")
        asyncio.run(_serve(parent, hello, folder, instance, _prepare(hello, folder)))
    except Failed as exc:
        _say(exc.told)
        code = 1
    except BaseException as exc:  # noqa: BLE001 - and the app sees that by the code
        log.critical("it broke: %s", private.failure(exc))
        code = 2
    _end(folder, code)
