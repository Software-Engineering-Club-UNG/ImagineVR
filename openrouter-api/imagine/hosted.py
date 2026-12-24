"""The headset's door when this Mac hosts: a WebSocket over TLS and nothing without it. docs/hosted-play.md is the contract."""

from __future__ import annotations

import socket

from uvicorn.protocols.websockets.websockets_sansio_impl import WebSocketsSansIOProtocol

from .doors import Listener
from .identity import Identity

PATH = "/v1/hosted"
MOST_MESSAGE = 65_536
WAITING_BYTES = 32_768      # what may lie between us and the system before a sender has to wait
SYSTEM_BYTES = 131_072      # and what the system may hold: enough for 850 KB a second at 150 ms there and back


class _Prompt(WebSocketsSansIOProtocol):
    """
    What is newest can only take the place of what has not been sent yet, so little may be on its way. asyncio by itself takes half a
    megabyte for TLS before it says stop, and the system as much again.
    """

    def connection_made(self, transport) -> None:
        super().connection_made(transport)
        transport.set_write_buffer_limits(high=WAITING_BYTES)


class HeadsetDoor(Listener):
    """`app` gets what comes by it. A message far over the limit ends the connection before it has been read."""

    def __init__(self, listener: socket.socket, identity: Identity, app):
        listener.setsockopt(socket.SOL_SOCKET, socket.SO_SNDBUF, SYSTEM_BYTES)      # whoever is let in has it from here
        super().__init__(listener, app, ssl_context_factory=lambda _config, _default: identity.context, ws=_Prompt, ws_max_size=2 * MOST_MESSAGE,
                         ws_ping_interval=None, ws_per_message_deflate=False, proxy_headers=False)
