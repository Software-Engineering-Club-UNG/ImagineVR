"""A headset, as far as docs/hosted-play.md goes: it opens the carrier, looks at the certificate before it says anything, and talks. It knows nothing else of the service."""

from __future__ import annotations

import asyncio
import hashlib
import json
import ssl

from websockets.asyncio.client import ClientConnection, connect


class AnotherMac(Exception):
    """The certificate is not the one that was expected. Nothing has been sent."""


def trusting() -> ssl.SSLContext:
    """TLS that takes any certificate: whose it is is found out by its hash."""
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname, context.verify_mode = False, ssl.CERT_NONE
    return context


async def carrier(port: int, pin: bytes | None = None, address: str = "127.0.0.1", path: str = "/v1/hosted", compression: str | None = None) -> ClientConnection:
    """An open WebSocket, with the hash of the certificate that was shown as `.pin`. `pin`: the only one that will do."""
    shown = []

    class Looks(ClientConnection):
        def connection_made(self, transport):
            shown.append(hashlib.sha256(transport.get_extra_info("ssl_object").getpeercert(True)).digest())
            super().connection_made(transport)
            if pin is not None and shown[0] != pin:
                transport.abort()

    try:
        line = await connect(f"wss://{address}:{port}{path}", ssl=trusting(), create_connection=Looks, compression=compression, ping_interval=None, proxy=None, max_size=None, close_timeout=2)
    except Exception:
        if pin is not None and shown and shown[0] != pin:
            raise AnotherMac from None
        raise
    line.pin = shown[0]
    return line


async def says(line: ClientConnection, seconds: float = 5.0) -> dict | bytes:
    """The next message."""
    said = await asyncio.wait_for(line.recv(), seconds)
    return json.loads(said) if isinstance(said, str) else said
