"""
The way in for a headset that cannot have a WebSocket: docs/hosted-play.md, "The spare".

What is said to it are the lines of one answer that goes on, and what it says comes by one request after the other. `Spare` makes of the two
what a WebSocket is to the rest of the service, so that nothing else knows which of them it is.
"""

from __future__ import annotations

import asyncio
import base64
import binascii
import json
import re
import secrets

from . import wire

LINE, UP = "/v1/hosted/line", "/v1/hosted/line/up"
MOST_BEFORE, MOST = 4 * wire.LONGEST_BEFORE, 8 * wire.LONGEST       # bytes in one request, before it is known who speaks and after
MOST_UNREAD = 256           # messages that nobody has listened to yet
_PART = re.compile(rb"[1-9][0-9]{0,8}")


def number(said: bytes) -> int | None:
    """Which part it is."""
    return int(said) if _PART.fullmatch(said) else None


def _message(line: bytes) -> dict:
    try:
        if line.startswith(b'{"b":'):
            return {"type": "websocket.receive", "bytes": base64.b64decode(json.loads(line)["b"], validate=True)}
        return {"type": "websocket.receive", "text": line.decode()}
    except (ValueError, TypeError, KeyError, binascii.Error, RecursionError):
        raise wire.Fault("not_understood") from None


class Spare:
    """`receive` and `send` are of the request that opened it, whose body was `hello`."""

    def __init__(self, receive, send, hello: bytes):
        self.name = secrets.token_hex(32)       # whoever has it speaks for this connection
        self.end = None                         # the same in hosted.py
        self._gone, self._down = receive, send
        self._part = 0                          # the last that was taken
        self._came: asyncio.Queue[dict] = asyncio.Queue()
        self._came.put_nowait(_message(hello.strip()))

    async def opens(self) -> None:
        await self._down({"type": "http.response.start", "status": 200, "headers": [(b"content-type", b"application/x-ndjson"), (b"cache-control", b"no-store"), (b"connection", b"close")]})
        await self._says(json.dumps({"line": self.name}, separators=(",", ":")))

    async def _says(self, line: str) -> None:
        await self._down({"type": "http.response.body", "body": line.encode() + b"\n", "more_body": True})

    async def watches(self) -> None:
        """Until the headset is gone."""
        while (await self._gone())["type"] != "http.disconnect":
            pass
        self._came.put_nowait({"type": "websocket.disconnect"})

    async def receive(self) -> dict:
        return await self._came.get()

    async def send(self, said: dict) -> None:
        if said["type"] == "websocket.close":
            await self._down({"type": "http.response.body", "body": b""})
        elif said.get("text") is not None:
            await self._says(said["text"])      # what the world said was written anew (wire.body), so there is no end of a line in it
        else:
            await self._says('{"b":"' + base64.b64encode(said["bytes"]).decode() + '"}')

    def takes(self, part: int, data: bytes) -> bool:
        """What came as that part, once however often it is sent. False: one before it is missing. A Fault: it says nothing."""
        if part <= self._part:
            return True
        if part != self._part + 1:
            return False
        self._part = part
        for line in data.split(b"\n"):
            if line.strip():
                self._came.put_nowait(_message(line))
        if self._came.qsize() > MOST_UNREAD:
            raise wire.Fault("too_fast")
        return True
