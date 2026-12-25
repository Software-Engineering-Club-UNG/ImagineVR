"""
The other way the packed service is started (#325): `"ImagineVR Service" mcp`, a small MCP server over its input and output that a Claude
starts, and that passes everything on to the service which runs already (claude.py, "Claude's door"). It opens no port, keeps nothing
and loads nothing heavy. docs/desktop-service.md, "Who builds".
"""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import json
import secrets
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Any

import httpx
from mcp.server.mcpserver import MCPServer
from mcp.server.mcpserver.exceptions import ToolError

FILE = "claude.json"
BEAT = 5.0
CLOSED = "ImagineVR is closed, or Claude is not switched on in it. Ask the person to open ImagineVR on this Mac, choose Claude as the builder and switch it on."
WHOLE = {"anthropic/maxResultSizeChars": 200_000}         # or Claude Code puts a long answer into a file (code.claude.com/docs/en/mcp)
PROMPT = ("Build for ImagineVR. Use only ImagineVR's tools. First call how_to_build, every part of it, and follow it. Then call next_job, and when there is a job, build it: a small first "
          "piece at once, then more, `done` on the last. Then call next_job again, also when it came back with nothing, until I say stop.")


class Door:
    """The running service, found by its file anew whenever it does not answer as it did."""

    def __init__(self, data: Path | None):
        self.data = data
        self.who = secrets.token_hex(12)
        self._at: tuple[int, str] | None = None
        self._http = httpx.AsyncClient(trust_env=False)        # nothing of a proxy: this stays on this computer

    def files(self) -> list[Path]:
        if self.data is not None:
            return [self.data / FILE]
        support = Path.home() / "Library" / "Application Support"
        there = [*support.glob(f"ImagineVR*/service/{FILE}"), *support.glob(f"*/ImagineVR*/service/{FILE}")]
        return sorted(there, key=lambda path: path.stat().st_mtime if path.exists() else 0, reverse=True)

    async def _post(self, at: tuple[int, str], what: str, said: dict, seconds: float) -> httpx.Response:
        return await self._http.post(f"http://127.0.0.1:{int(at[0])}/claude/{what}", json={**said, "who": self.who}, headers={"X-Claude-Pass": at[1]}, timeout=seconds)

    async def ask(self, what: str, said: dict | None = None, seconds: float = 20.0) -> dict:
        """What the service answers, or a ToolError whose sentence Claude reads."""
        known = [self._at] if self._at else []
        for path in [None, *self.files()]:
            if path is None:
                at = known[0] if known else None
            else:
                try:
                    file = json.loads(path.read_text(encoding="utf-8"))
                    at = int(file["port"]), str(file["pass"])
                except (OSError, ValueError, KeyError, TypeError):
                    continue
                if at in known:
                    continue
            if at is None:
                continue
            try:
                answer = await self._post(at, what, said or {}, seconds)
                told = answer.json()
            except (httpx.HTTPError, ValueError):
                continue
            if answer.status_code == 401:
                continue
            self._at = at
            if answer.status_code != 200:
                raise ToolError(told.get("message", "ImagineVR would not do that."))
            return told
        self._at = None
        raise ToolError(CLOSED)

    async def beat(self) -> None:
        """While Claude has this program open, the service hears of it."""
        while True:
            with contextlib.suppress(ToolError):
                await self.ask("here", seconds=4.0)
            await asyncio.sleep(BEAT)

    async def leave(self) -> None:
        with contextlib.suppress(Exception):
            if self._at:
                await self._post(self._at, "bye", {}, 2.0)
        await self._http.aclose()


def server(data: Path | None = None) -> MCPServer:
    door = Door(data)

    @asynccontextmanager
    async def while_open(_server):
        beat = asyncio.create_task(door.beat())
        try:
            yield door
        finally:
            beat.cancel()
            await asyncio.gather(beat, return_exceptions=True)
            await door.leave()

    mcp = MCPServer("imaginevr", title="ImagineVR", instructions="Build what somebody in an ImagineVR world wishes for. Call how_to_build first, then next_job.", lifespan=while_open)

    @mcp.tool(meta=WHOLE)
    async def how_to_build(part: int = 1) -> str:
        """How to build for ImagineVR and the language of it, in parts: read them all once, and again when a job names another version."""
        said = await door.ask("how", {"part": part})
        more = f"Now call how_to_build with part {part + 1}." if part < said["parts"] else "That was the last part."
        return f"Part {said['part']} of {said['parts']}, version {said['version']}.\n\n{said['how_to_build']}\n\n{more}"

    @mcp.tool()
    async def next_job(wait_seconds: float = 50) -> dict[str, Any]:
        """Waits for the next thing to do: a wish, words to a character, or something that happened. `job` null means nothing came yet: call again."""
        return await door.ask("next", {"wait_seconds": wait_seconds}, seconds=min(max(wait_seconds, 0), 110) + 15)

    @mcp.tool()
    async def build(job: str, lines: list[str | dict[str, Any]] | str, done: bool = False) -> dict[str, Any]:
        """Lines of ImagineScript for a job, one statement of JSON in each. They appear as they are handed in. `done` on the last piece. Answers what became of each line."""
        return await door.ask("build", {"job": job, "lines": lines, "done": done}, seconds=90)

    @mcp.tool()
    async def look() -> str:
        """What stands in the world now."""
        return (await door.ask("look"))["world"]

    @mcp.tool()
    async def find_assets(q: str = "", category: str = "", limit: int = 0, page: int = 0) -> dict[str, Any]:
        """Searches the library of things that can be placed, by name or category."""
        return await door.ask("find", {"q": q, "category": category, "limit": limit or "", "page": page or ""})

    @mcp.tool()
    async def give_up(job: str, say: str) -> dict[str, Any]:
        """Ends a job that cannot be built, with one sentence that the player reads."""
        return await door.ask("give_up", {"job": job, "say": say})

    @mcp.prompt(name="build_for_imaginevr", title="Build for ImagineVR")
    def build_for_imaginevr() -> str:
        """Starts the round: read how to build, then wait and build, again and again."""
        return PROMPT

    return mcp


def main(arguments: list[str]) -> None:
    asks = argparse.ArgumentParser(prog="ImagineVR Service mcp", description="An MCP server for the ImagineVR that is running on this Mac.")
    asks.add_argument("--data", type=Path, help="the folder of the running service, when it is not found by itself")
    server(asks.parse_args(arguments).data).run("stdio")
