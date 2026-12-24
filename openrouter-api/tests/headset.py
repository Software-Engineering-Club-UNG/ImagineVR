"""A headset, as far as docs/hosted-play.md goes: it opens the carrier, looks at the certificate before it says anything, and talks. It knows nothing else of the service."""

from __future__ import annotations

import asyncio
import hashlib
import json
import ssl
import struct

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


class Replica:
    """What a headset has of the world, and what it does about a commit that is missing. `says` is what it wants to be sent."""

    def __init__(self, g: int = 0, rev: int = 0, things: dict | None = None, game: dict | None = None):
        self.g, self.rev = g, rev
        self.things, self.game = things or {}, game or {}
        self.applied: list[int] = []
        self.says: list[dict] = []
        self._ahead: dict[int, dict] = {}
        self._wanted: float | None = None

    @property
    def whole(self) -> bool:
        """Else no action is sent but `release`."""
        return self._wanted is None

    def comes(self, said: dict, now: float = 0.0) -> None:
        if said["g"] != self.g or said["rev"] <= self.rev:
            return
        if len(self._ahead) < 64 or said["rev"] == self.rev + 1:
            self._ahead[said["rev"]] = said
        while (one := self._ahead.pop(self.rev + 1, None)) is not None:
            self._apply(one)
        if not self._ahead:
            self._wanted = None
        elif self._wanted is None:
            self._wanted = now
            self.says.append({"k": "want", "g": self.g, "from": self.rev + 1})

    def look(self, now: float) -> None:
        if self._wanted is not None and now - self._wanted >= 2:
            self._wanted = now
            self.says.append({"k": "want", "g": self.g, "from": 0})

    def _apply(self, said: dict) -> None:
        for change in said.get("changes", []):
            if change["c"] == "set":
                self.things.setdefault(str(change["i"]), {}).update({key: value for key, value in change.items() if key not in ("c", "i")})
            elif change["c"] == "game":
                self.game.update(change)
        self.rev = said["rev"]
        self.applied.append(self.rev)


class Wearer:
    """A headset that is let in: it counts what it says, and takes what it is told. `held`: what each hand squeezes."""

    def __init__(self, line: ClientConnection, admitted: dict, before: Wearer | None = None):
        self.line, self.admitted = line, admitted
        self.e, self.passes, self.state = admitted["e"], admitted["pass"], admitted["state"]
        self.replica = before.replica if before else Replica()
        self.held = before.held if before else {"l": None, "r": None}
        self.a, self.acts = (before.a, before.acts) if before else (0, {})
        self._n, self._beats, self._poses = 0, 0, 0
        self.told: list[dict] = []

    async def say(self, kind: str, **said) -> int:
        self._n += 1
        await self.line.send(json.dumps({"k": kind, "e": self.e, "n": self._n, **said}))
        return self._n

    async def beat(self, ready: bool = True) -> None:
        self._beats += 1
        await self.line.send(json.dumps({"k": "beat", "e": self.e, "n": self._beats, "ready": ready, "focus": True, "t": self._beats, "rev": self.replica.rev}))

    async def pose(self, tracked: bool = True, **said) -> None:
        self._poses += 1
        await self.line.send(pose(e=self.e, g=self.replica.g, n=self._poses, bits=1 if tracked else 0, **said))

    async def act(self, do: str, **said) -> int:
        self.a += 1
        self.acts[self.a] = {"g": self.replica.g, "a": self.a, "do": do, "rev": self.replica.rev, "t": 0, **said}
        await self.say("act", **self.acts[self.a])
        return self.a

    async def asks_after(self, a: int) -> None:
        """An action that no outcome came to, as it was."""
        await self.say("act", **self.acts[a], again=True)

    async def hears(self, *kinds: str, seconds: float = 5.0) -> dict | bytes:
        """The next message of one of those kinds, having taken note of all on the way. "motion" is a binary one."""
        while True:
            said = await says(self.line, seconds)
            if isinstance(said, bytes):
                if "motion" in kinds:
                    return said
                continue
            if said["k"] != "beat":
                self.told.append(said)
            if said["k"] == "room":
                self.state = said["state"]
                if said["e"] != self.e:
                    self.e, self.passes, self._n, self._beats, self._poses = said["e"], said["pass"], 0, 0, 0
            elif said["k"] == "commit":
                self.replica.comes(said)
            if said["k"] in kinds:
                return said

    async def enters(self) -> None:
        """All the way into the world, or back into it."""
        await self.beat()
        await self.pose()
        await self.say("enter", g=self.replica.g, rev=self.replica.rev, holding=self.held)
        while self.state != "active":
            said = await self.hears("room", "snapshot", "ready")
            if said["k"] == "snapshot":
                self.replica = Replica(said["g"], said["rev"])
            if said["k"] != "room":
                assert (said["g"], said["rev"]) == (self.replica.g, self.replica.rev)
                await self.say("applied", g=said["g"], rev=said["rev"])


def pose(**said) -> bytes:
    """docs/hosted-play.md, `pose`."""
    said = {"kind": 1, "version": 1, "bits": 0, "e": 0, "g": 0, "n": 0, "t": 0, "in": 0, "jump": 0, "rig": [0, 0, 0, 0], "head": [0, 1.6, 0, 0, 0, 0, 1], "left": [0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1],
            "right": [0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1], "squeezed": [0, 0, 0, 0], "sticks": [0, 0, 0, 0], **said}

    def turned(q):
        return [round(each * 32767) for each in q]

    return struct.pack("<BBH5IHH4f3f4h3f8h3f8h4B4b", said["kind"], said["version"], said["bits"], *(said[each] for each in ("e", "g", "n", "t", "in")), said["jump"], 0, *said["rig"],
                       *said["head"][:3], *turned(said["head"][3:]), *said["left"][:3], *turned(said["left"][3:]), *said["right"][:3], *turned(said["right"][3:]), *said["squeezed"], *said["sticks"])
