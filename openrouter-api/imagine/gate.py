"""
Who is at the headset's door and has not shown yet who it is. Anybody on the network can be, so there are few of them, each for a short
time, and they cost little: docs/hosted-play.md, "Attempts".

uvicorn would take everybody, and give a TLS handshake that never ends a minute. So this does the accepting.
"""

from __future__ import annotations

import asyncio
import contextlib
import logging
from collections import Counter
from dataclasses import dataclass

from uvicorn.protocols.http.h11_impl import H11Protocol

from .doors import Server

log = logging.getLogger("imagine.hosted")

MOST = 8                    # of them at a time
SHOWS = 5.0                 # so long one has until it says what it wants, the handshake and all
PACE = 0.02                 # between two that are let in to shake hands: a thousand a second would cost the game its time


@dataclass
class Stranger:
    by: float | None                            # it has until then
    transport: asyncio.Transport | None = None
    shaking: asyncio.Task | None = None         # hands
    end: object | None = None                   # its WebSocket, when it has one

    @property
    def busy(self) -> bool:
        """It proves who it is, and is not sent away for another."""
        return self.end is not None and self.end.proves

    def away(self) -> None:
        """Without a word: what does not read could not be told anything."""
        if self.transport is not None:
            self.transport.abort()
        elif self.shaking is not None:
            self.shaking.cancel()


class Strangers:
    """By address and port, the one that came first first. One stays in it until it is known or its connection is really gone."""

    def __init__(self, clock):
        self._clock = clock
        self.here: dict[tuple, Stranger] = {}

    def comes(self, client: tuple) -> Stranger:
        """There is always room for one more. Whose address has the most of them makes it, so that one busy address keeps out nobody else."""
        while len(self.here) >= MOST:
            many = Counter(each[0] for each, one in self.here.items() if not one.busy)
            first = next(each for each, one in self.here.items() if not one.busy and many[each[0]] == max(many.values()))
            self.here.pop(first).away()
        self.here[client] = Stranger(self._clock.now() + SHOWS)
        return self.here[client]

    def known(self, client: tuple) -> None:
        self.here.pop(tuple(client), None)

    def gone(self, client: tuple, one: Stranger | None) -> None:
        """None: it had been sent away before its connection was made."""
        if one is not None and self.here.get(client) is one:
            del self.here[client]

    def opened(self, client: tuple, end) -> None:
        """It has a WebSocket, and whoever talks with it watches the time from here on."""
        if one := self.here.get(tuple(client)):
            one.end, end.by, one.by = end, one.by, None

    def look(self) -> None:
        now = self._clock.now()
        for client, one in list(self.here.items()):
            if one.by is not None and now >= one.by:
                self.here.pop(client).away()


class Gate(Server):
    """uvicorn, with an accepting of our own in front of it."""

    def __init__(self, config, strangers: Strangers):
        super().__init__(config)
        self._strangers = strangers

    async def startup(self, sockets=None) -> None:
        self.servers = []
        self._accepting = asyncio.create_task(self._accept(sockets[0]))
        self.started = True

    async def shutdown(self, sockets=None) -> None:
        self._accepting.cancel()
        await asyncio.gather(self._accepting, return_exceptions=True)
        for one in list(self._strangers.here.values()):
            one.away()
        await super().shutdown(sockets)

    async def _accept(self, listener) -> None:
        loop = asyncio.get_running_loop()
        while True:
            try:
                sock, client = await loop.sock_accept(listener)
            except OSError as exc:          # no more files, or the network has gone from under it
                log.warning("nobody can be let in: %s", type(exc).__name__)
                await asyncio.sleep(1)
                continue
            one = self._strangers.comes(client[:2])
            one.shaking = asyncio.create_task(self._shake(loop, sock, client[:2], one))
            await asyncio.sleep(PACE)

    async def _shake(self, loop, sock, client: tuple, one: Stranger) -> None:
        try:
            await loop.connect_accepted_socket(lambda: self.config.http_protocol_class(config=self.config, server_state=self.server_state, app_state=self.lifespan.state), sock, ssl=self.config.ssl,
                                               ssl_handshake_timeout=SHOWS, ssl_shutdown_timeout=1)
        except (OSError, asyncio.CancelledError):       # that of ssl is an OSError
            self._strangers.gone(client, one)
            with contextlib.suppress(OSError):
                sock.close()


def before(strangers: Strangers) -> type[H11Protocol]:
    """What a connection speaks until it has a WebSocket: enough for a request with a few headers, and no more."""

    class Before(H11Protocol):
        def connection_made(self, transport) -> None:
            super().connection_made(transport)
            self.one = strangers.here.get(self.client)
            if self.one is not None:
                self.one.transport = transport
            else:                           # sent away while it shook hands
                transport.abort()

        def connection_lost(self, exc) -> None:
            strangers.gone(self.client, self.one)
            super().connection_lost(exc)

    return Before
