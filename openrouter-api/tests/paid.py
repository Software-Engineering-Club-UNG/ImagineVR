"""
Everything that a turn may cost, counted: a provider that streams for real, as slowly as the test wants, and a recogniser that does nothing by itself.
The provider is on this machine, and speaks as much of OpenRouter's language as the server listens to.
"""

from __future__ import annotations

import asyncio
import json

from imagine import config, llm, stt


class Call:
    """One request that has come. Nothing is answered before the test says so."""

    def __init__(self, path: str, said: dict, writer: asyncio.StreamWriter):
        self.path, self.said, self._writer = path, said, writer
        self.answered = asyncio.Event()
        self.begun = False

    @property
    def gone(self) -> bool:
        """Whoever asked has hung up."""
        return self._writer.is_closing()

    @property
    def content(self) -> str:
        """The last that it was told."""
        said = self.said["messages"][-1]["content"]
        return said if isinstance(said, str) else "".join(each.get("text", "") for each in said)

    def _frame(self, data: str) -> None:
        if not self.begun:
            self.begun = True
            self._writer.write(b"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n")
        said = f"data: {data}\n\n".encode()
        self._writer.write(f"{len(said):x}\r\n".encode() + said + b"\r\n")

    async def writes(self, *lines: dict) -> None:
        for line in lines:
            self._frame(json.dumps({"choices": [{"delta": {"content": json.dumps(line) + "\n"}}]}))
        await self._writer.drain()

    async def ends(self, *lines: dict) -> None:
        await self.writes(*lines)
        self._frame(json.dumps({"choices": [{"delta": {}, "finish_reason": "stop"}]}))
        self._frame(json.dumps({"choices": [], "usage": {"prompt_tokens": 100, "completion_tokens": 20, "cost": 0.001}}))
        self._frame("[DONE]")
        self._writer.write(b"0\r\n\r\n")
        await self._writer.drain()
        self.answered.set()

    async def says(self, status: int, data: bytes = b"{}", **headers) -> None:
        """An answer that is no stream: a refusal, or a sound."""
        said = {"Content-Length": str(len(data)), "Connection": "close", **{name.replace("_", "-"): value for name, value in headers.items()}}
        self._writer.write(f"HTTP/1.1 {status} X\r\n".encode() + "".join(f"{name}: {value}\r\n" for name, value in said.items()).encode() + b"\r\n" + data)
        await self._writer.drain()
        self.answered.set()

    def breaks(self) -> None:
        """The line to the provider is gone, partway."""
        self._writer.transport.abort()
        self.answered.set()


class Provider:
    def __init__(self):
        self.calls: list[Call] = []
        self._new = asyncio.Event()

    async def open(self) -> Provider:
        self._server = await asyncio.start_server(self._serve, "127.0.0.1", 0)
        self.url = f"http://127.0.0.1:{self._server.sockets[0].getsockname()[1]}"
        return self

    async def _serve(self, reader, writer) -> None:
        try:
            head = (await reader.readuntil(b"\r\n\r\n")).decode()
            length = next((int(line.split(":")[1]) for line in head.split("\r\n") if line.lower().startswith("content-length:")), 0)
            call = Call(head.split()[1], json.loads(await reader.readexactly(length) or b"{}"), writer)
            self.calls.append(call)
            self._new.set()
            gone = asyncio.create_task(reader.read())           # which comes back when whoever asked has hung up
            await asyncio.wait({gone, asyncio.create_task(call.answered.wait())}, return_when=asyncio.FIRST_COMPLETED)
        except (asyncio.IncompleteReadError, ConnectionError):
            pass
        finally:
            writer.close()

    async def call(self, n: int, seconds: float = 5.0) -> Call:
        """The n-th that comes, the first being 1."""
        async with asyncio.timeout(seconds):
            while len(self.calls) < n:
                self._new.clear()
                await self._new.wait()
        return self.calls[n - 1]

    def close(self) -> None:
        for call in self.calls:
            call.breaks()
        self._server.close()


class Recogniser:
    """What was said, when the test lets it be known."""

    def __init__(self, text: str = "put a red ball in front of me"):
        self.text, self.asked, self.go = text, 0, asyncio.Event()
        self.sure = -0.1        # how sure it is, for whoever asks that (stt.UNSURE)
        self.go.set()

    async def __call__(self, _audio, _hint, _replying=False, doubt=None) -> str:
        self.asked += 1
        if doubt is not None:
            doubt.append(self.sure)
        await self.go.wait()
        return self.text


async def stands_in(monkeypatch, key: str = "sk-or-test") -> tuple[Provider, Recogniser]:
    """Both in the place of the real ones, until the test is over."""
    provider, recogniser = await Provider().open(), Recogniser()
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", key)
    monkeypatch.setattr(config, "OFFLINE", not key)
    monkeypatch.setattr(config, "OPENROUTER_BASE", provider.url)
    monkeypatch.setattr(llm, "URL", provider.url + "/chat/completions")
    monkeypatch.setattr(llm, "_client", None)
    monkeypatch.setattr(stt, "unready", None)
    monkeypatch.setattr(stt, "transcribe", recogniser)
    return provider, recogniser
