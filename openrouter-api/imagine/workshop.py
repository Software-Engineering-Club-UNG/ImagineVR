"""
The workshop: a small place to practise in before anything is asked of a model. docs/hosted-play.md, "The workshop".

It is a script of ordinary statements (workshop.ndjson) that goes through the same checker as anything a model writes, and comes to the
headset the way the answer to any wish does. Nothing is asked of any provider for it, so it works with no key, no speech, no money left
and no internet. What it teaches is told by two counters: `step`, from 1 to 6, and `goals`.
"""

from __future__ import annotations

import json
from pathlib import Path

from . import leave, main
from .turn import Caps
from .wishes import FREE

SCRIPT = Path(__file__).with_name("workshop.ndjson")


def lines() -> list[dict]:
    return [json.loads(line) for line in SCRIPT.read_text(encoding="utf-8").splitlines() if line.strip()]


def _head(scope, name: bytes) -> str:
    return next((value for each, value in scope["headers"] if each == name), b"").decode("latin-1")


async def answer(scope, receive, send) -> None:
    """In the place of the server's /v1/turn: the script, line by line, as the answer to a turn. The world the server remembers has it too."""
    caps = Caps(_head(scope, b"x-client-capabilities"))
    files = await main.current_files()
    session_id = _head(scope, b"x-session-id")
    session = main.state.sessions.find(session_id) or main.state.sessions.create(session_id)

    async def says(stmt: dict, more: bool = True) -> None:
        await send({"type": "http.response.body", "body": json.dumps(stmt, separators=(",", ":")).encode() + b"\n", "more_body": more})

    try:
        await send({"type": "http.response.start", "status": 200, "headers": [(b"content-type", b"application/x-ndjson")]})
        if not caps.play:
            await says({"op": "error", "message": "Install the matching app and headset build.", "kind": "lacks"})
            await says({"op": "done", "outcome": "failed"}, more=False)
            return
        async with session.lock:
            checker = caps.checker(caps.library(files.catalog), session.world)
            for raw in lines():
                if (stmt := checker.check(raw)) is not None:
                    await says(stmt)
        session.touch()
        await says({"op": "done", "outcome": "world_changed"}, more=False)
    finally:
        if (who := leave.of.get()) is not None:        # whoever hosts waits to hear what a turn cost
            who.spent(dict(FREE))
