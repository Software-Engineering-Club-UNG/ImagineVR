"""
What stands between the Mac's world and the server's own /v1/turn while the Mac hosts: docs/hosted-play.md, "The turn". The world asks for a
turn by the name of a wish. Whether it begins, whether a provider may be asked and what the world hears of the answer is said by hosted.py, in
its own loop; this is in the loop that builds, and changes nothing about how that is done.
"""

from __future__ import annotations

import asyncio
import contextlib
import json
import logging
import re

from . import leave, private
from .turn import Caps
from .wishes import WORDS

log = logging.getLogger("imagine.hosted")

TURN, SPEAK, RESTORE = "/v1/turn", "/v1/speak", "/v1/session/restore"
MOST = 4096                 # there are no words in it
_ID = re.compile(r"[0-9a-f]{16}")


def _head(scope, name: bytes) -> str:
    return next((value for each, value in scope["headers"] if each == name), b"").decode("latin-1")


async def _say(send, status: int, code: str) -> None:
    data = json.dumps({"code": code, "message": WORDS[code]}).encode()
    await send({"type": "http.response.start", "status": status, "headers": [(b"content-type", b"application/json"), (b"content-length", str(len(data)).encode()), (b"cache-control", b"no-store")]})
    await send({"type": "http.response.body", "body": data})


class _Going(leave.Leave):
    """One turn, for whoever asks a provider in it. `request` None: a line of a rule, which belongs to none."""

    def __init__(self, host, request: str | None, participant: str = ""):
        self._host, self._request, self.participant = host, request, participant
        self._loop = asyncio.get_running_loop()
        self._since: float | None = None        # it stands since then
        self._stood = 0.0
        self.cut = asyncio.Event()

    async def asks(self, who: str) -> int:
        if (call := await self._host.ask(self._host.hosting.may_ask(self._request, self.participant, who))) is None:
            raise leave.NotWanted
        return call

    def answers(self, call: int, who: str) -> None:
        self._host.tell(self._host.hosting.wishes.answers, self._request, call, who)

    def turned_away(self) -> None:
        self._host.tell(self._host.hosting.wishes.turned_away, self._request)

    def stood(self) -> float:
        return self._stood + (self._loop.time() - self._since if self._since is not None else 0.0)

    def _is(self, goes: bool) -> None:
        now = self._loop.time()
        if goes and self._since is not None:
            self._stood, self._since = self._stood + now - self._since, None
        elif not goes and self._since is None:
            self._since = now

    async def unwanted(self) -> None:
        """No line of it is wanted any more. Whoever has begun this calls it off, and it does not come back."""
        self.cut.set()
        await asyncio.Event().wait()

    # told from the other loop

    def goes(self, on: bool) -> None:
        self._tell(self._is, on)

    def over(self) -> None:
        self._tell(self.cut.set)

    def _tell(self, what, *about) -> None:
        with contextlib.suppress(RuntimeError):         # the service is leaving
            self._loop.call_soon_threadsafe(what, *about)


class HostedTurns:
    """The world's door to `app`, the server. Until a world has said hello all goes through as it is."""

    def __init__(self, app, host):
        self._app, self._host = app, host

    async def __call__(self, scope, receive, send) -> None:
        hosting, path = self._host.hosting, scope["path"]
        if not hosting.hosts or scope["method"] != "POST" or path not in (TURN, SPEAK, RESTORE):
            await self._app(scope, receive, send)
        elif path == RESTORE:
            self._host.tell(hosting.wishes.word, _head(scope, b"x-request-id"))
            await self._app(scope, receive, send)
        elif path == SPEAK:
            await _say(send, 403, "unknown")            # who hears a line asks for its voice, and the world hears nothing
        else:
            await self._turn(scope, receive, send)

    async def _turn(self, scope, receive, send) -> None:
        hosting, request = self._host.hosting, _head(scope, b"x-request-id")
        said = await self._said(receive)
        event = said.get("event")
        if not _ID.fullmatch(request) or not (isinstance(event, str) or said.get("wish") is True):
            await _say(send, 403, "unknown")
            return
        going = _Going(self._host, request)
        begun = await self._host.ask(hosting.begins(request, isinstance(event, str), going.over, going.goes))
        if isinstance(begun, str):
            await _say(send, 429 if begun == "too_often" else 403, begun)
            return
        words, going.participant, caps = begun
        kind, data = (words.kind, words.data) if words else ("application/json", json.dumps({"event": event}).encode())
        both = sorted(set(caps).intersection(Caps(_head(scope, b"x-client-capabilities")).names))
        theirs = {b"content-type": kind, b"content-length": str(len(data)), b"x-client-capabilities": ",".join(both), b"x-talk-to": words.to if words else "", b"x-preferences": words.preferences if words else ""}
        inner = {**scope, "headers": [(name, value) for name, value in scope["headers"] if name not in theirs] + [(name, value.encode("latin-1")) for name, value in theirs.items() if value]}
        await self._answered(request, going, inner, data, receive, send)

    @staticmethod
    async def _said(receive) -> dict:
        """What the world says it asks for. Anything else is nothing."""
        data = b""
        while (got := await receive())["type"] == "http.request":
            data = (data + got.get("body", b""))[:MOST + 1]
            if not got.get("more_body"):
                break
        try:
            said = json.loads(data) if len(data) <= MOST else None
        except (ValueError, RecursionError):
            said = None
        return said if isinstance(said, dict) else {}

    async def _answered(self, request: str, going: _Going, scope, data: bytes, receive, send) -> None:
        """The server's answer to it, line by line past whoever has a say in it, until it is over or nobody wants it any more."""
        host, hosting = self._host, self._host.hosting
        status, given = 0, False

        async def takes():
            nonlocal given
            if given:
                return await receive()
            given = True
            return {"type": "http.request", "body": data, "more_body": False}

        async def gives(message) -> None:
            nonlocal status
            if message["type"] == "http.response.start":
                if message["status"] != 200:
                    await host.ask(hosting.turned_down(request, message["status"]))
                elif not await host.ask(hosting.goes(request)):
                    await going.unwanted()
                status = message["status"]
            elif status == 200 and (line := message.get("body", b"").strip()):          # each is one, and an empty one only says that it goes on
                if (stmt := await host.ask(hosting.wrote(request, json.loads(line)))) is None:
                    await going.unwanted()
                message = {**message, "body": json.dumps(stmt, separators=(",", ":"), ensure_ascii=False).encode() + b"\n"}
            await send(message)

        async def works() -> None:
            leave.of.set(going)             # and whatever it begins has it from here
            await self._app(scope, takes, gives)

        work, cut = asyncio.create_task(works()), asyncio.create_task(going.cut.wait())
        try:
            await asyncio.wait({work, cut}, return_when=asyncio.FIRST_COMPLETED)
        finally:
            over = work.done()
            work.cancel()
            cut.cancel()
            [failed, _] = await asyncio.gather(work, cut, return_exceptions=True)
            if over and failed is not None:
                log.error("a turn broke: %s", private.failure(failed))
            if status == 200:
                await host.ask(hosting.written(request))
            elif not status:
                await host.ask(hosting.turned_down(request, 500))
        if not status:
            await _say(send, 403, "unknown")
        elif status == 200 and (not over or failed is not None):
            await send({"type": "http.response.body", "body": b""})
