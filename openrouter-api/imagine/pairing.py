"""
Who may have the seat: by six digits that are typed, by a QR code, or because this Mac knows the headset. docs/hosted-play.md, "Pairing".

The digits go by Bluetooth's Passkey Entry (Core Specification 6.0, Vol 2, Part H, 7.2.3 and 7.7.1), round by round as the page has it.
Whoever has not been let in reaches nothing but what is here.
"""

from __future__ import annotations

import base64
import hashlib
import hmac
import json
import re
import secrets
from collections import deque
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from typing import NamedTuple

import segno

from . import wire
from .devices import LABEL, Devices, digest
from .identity import text as base32
from .room import SEATED, Clock, Refused, Room
from .wire import Fault

SPEAKS = (1, 1)                     # the versions, the first and the last
NEEDS = ("play-v1", "edits-v1", "structures-v2")
HOLDS = 300.0                       # a code and a proof
WAITS = 180.0                       # for the wearer
ROUNDS, ONE_ROUND = 30.0, 5.0
MOST_MESSAGES = 64
FREE, FIRST_WAIT, LONGEST_WAIT = 3, 10.0, 300.0         # attempts that failed, and what comes after
_HEX = re.compile(r"[0-9a-f]{32}")


# ---------------------------------------------------------------------------- the rounds

def f1(u: bytes, v: bytes, x: bytes, z: int) -> bytes:
    """7.7.1. U and V are the two ends of this connection, X a nonce and Z a bit of the code."""
    return hmac.digest(x, u + v + bytes((z,)), "sha256")[:16]


def binding(theirs: str, ours: str) -> bytes:
    """U: that it is this connection, and that nobody has changed what either has offered."""
    return hashlib.sha256(hashlib.sha256(theirs.encode()).digest() + hashlib.sha256(ours.encode()).digest()).digest()


class Rounds:
    """The side that shows the code. It gives away one bit in each round, and only to whoever knew all those before."""

    MANY = 20

    def __init__(self, u: bytes, v: bytes, code: str, nonce: Callable[[], bytes] = lambda: secrets.token_bytes(16)):
        if u == v:
            raise Refused("wrong_code")
        self._u, self._v, self._code, self._nonce = u, v, int(code), nonce
        self._sent: set[bytes] = set()
        self.i = 1

    @property
    def over(self) -> bool:
        return self.i > self.MANY

    @property
    def _z(self) -> int:
        return 0x80 | self._code >> self.i - 1 & 1

    def _says(self, what: bytes) -> bytes:
        self._sent.add(what)
        return what

    def _theirs(self, what: bytes) -> bytes:
        if what in self._sent:
            raise Refused("wrong_code")
        return what

    def commits(self, ca: bytes) -> bytes:
        self._ca, self._nb = self._theirs(ca), self._nonce()
        return self._says(f1(self._v, self._u, self._nb, self._z))

    def reveals(self, na: bytes) -> bytes:
        if not hmac.compare_digest(f1(self._u, self._v, self._theirs(na), self._z), self._ca):
            raise Refused("wrong_code")
        self.i += 1
        return self._says(self._nb)


# ---------------------------------------------------------------------------- the panel

@dataclass
class About:
    """What this Mac says of itself to whoever asks."""
    build: str
    catalog: str
    language: int
    alias: str


class Invitation(NamedTuple):
    code: str
    proof: str
    until: float


class Guest(NamedTuple):
    """Who has come by a code. It is known until the room ends, and longer only if the wearer says so."""
    device: str
    label: str
    secret: str             # its digest


class Shown(NamedTuple):
    """Who a connection is, and what it is told of that."""
    device: str
    label: str
    way: str                # "qr", "code" or "device"
    more: dict
    caps: tuple[str, ...] = ()          # what it can play


class Pairing:
    def __init__(self, room: Room, clock: Clock, devices: Devices, pin: bytes, about: About):
        self._room, self._clock, self._pin = room, clock, pin
        self.devices, self.about = devices, about
        self.invitation: Invitation | None = None
        self.asking: dict[object, str] = {}             # who waits for the wearer, by connection: the labels
        self.guest: Guest | None = None
        self._late: str | None = None                   # the guest whose minute was over before it was back
        self._used: deque[str] = deque(maxlen=64)       # digests of proofs that held once
        self._failures, self._wait_until = 0, 0.0
        self._in_rounds: object | None = None

    # ---- what the app does

    def open(self) -> None:
        """The panel. If it is open, a new code and a new proof."""
        if self._room.state != "pairing":
            self._room.show()
            self._failures, self._wait_until = 0, 0.0
        if self._room.state == "pairing":
            self._invite()

    def close(self) -> None:
        self._room.hide()
        self.look()

    def _invite(self, proof: bool = True) -> None:
        """Another code, and mostly another proof with it."""
        was = self.invitation
        if was is not None and proof:
            self._used.append(digest(was.proof))
        code = f"{secrets.randbelow(1_000_000):06}"
        if was is not None and not proof:
            self.invitation = was._replace(code=code)
        else:
            self.invitation = Invitation(code, base32(secrets.token_bytes(16)), self._clock.now() + HOLDS)

    def look(self) -> None:
        if self._room.state != "pairing":
            if self.invitation is not None:
                self._used.append(digest(self.invitation.proof))
                self.invitation = None
        elif self.invitation is None or self._clock.now() >= self.invitation.until:
            self._invite()
        if self.guest is not None and self._room.device != self.guest.device:
            self._late = self.guest.device if self._room.why == "too_late" else None
            self.guest = None

    def text(self, address: str, port: int) -> str:
        """What the QR code says."""
        return f"IVR1:{address}:{port}:{base32(self._pin)}:{self.invitation.proof}"

    def left_ms(self) -> int:
        return max(0, round((self.invitation.until - self._clock.now()) * 1000))

    # ---- who is it

    async def meet(self, end, receive: Callable[[], Awaitable[str]]) -> Shown:
        """
        Everything between a connection and the seat, and what it can play. `receive` gives the next message, and `end.by` is until when. When this comes back
        the seat is still to be taken, in the same step, so that of two that are ready at the same time one has it.
        """
        many = 1

        async def hears(seconds: float) -> str:
            nonlocal many
            end.by = self._clock.now() + seconds
            said = await receive()
            many += 1
            if many > MOST_MESSAGES:
                raise Fault("too_many")
            return said

        theirs = await receive()
        hello = wire.read(theirs, wire.LONGEST_BEFORE)
        label, caps = self._fits(hello), tuple(each for each in hello["caps"] if isinstance(each, str))
        ours = json.dumps({"k": "hello", "v": SPEAKS[1], "build": self.about.build, "alias": self.about.alias, "random": secrets.token_urlsafe(32)}, separators=(",", ":"))
        end.line.pass_on("hello", ours, None)
        self.asking[end] = label
        try:
            said = wire.read(await hears(WAITS), wire.LONGEST_BEFORE)
            if said["k"] != "pair":
                raise Fault("not_understood")
            self._room.look()
            self.look()
            if said.get("way") == "device":
                return self._again(said)._replace(caps=caps)
            if said.get("way") == "qr":
                return self._by_proof(said, label)._replace(caps=caps)
            if said.get("way") == "code":
                await self._by_code(end, said.get("spent") is True, binding(theirs, ours), hears)
                return self._let_in(label, "code")._replace(caps=caps)
            raise Fault("not_understood")
        finally:
            del self.asking[end]

    def _fits(self, said: dict) -> str:
        """Its label, if both can play together."""
        about, speaks, catalog, language, caps = self.about, said.get("v"), said.get("catalog"), said.get("language"), said.get("caps")
        if said["k"] != "hello" or not isinstance(speaks, list) or len(speaks) != 2 or any(type(each) is not int for each in speaks):
            raise Fault("not_understood")

        def refused(code: str, update: str | None):
            return Refused(code, build=about.build, update=update)
        if min(speaks[1], SPEAKS[1]) < max(speaks[0], SPEAKS[0]):       # before anything else: what else it says may have another form by then
            raise refused("wrong_version", "headset" if speaks[1] < SPEAKS[0] else "mac")
        if not isinstance(catalog, str) or type(language) is not int or not isinstance(caps, list) or not isinstance(said.get("label"), str) or not LABEL.fullmatch(said["label"]) or not _random(said.get("random")):
            raise Fault("not_understood")
        if (catalog, language) != (about.catalog, about.language):
            raise refused("wrong_catalog", "headset" if language < about.language else "mac" if language > about.language else None)
        if not all(each in caps for each in NEEDS):
            raise refused("lacks", "headset")
        return said["label"]

    def _asked(self) -> None:
        if self._room.state in SEATED:
            raise Refused("occupied")
        if self.invitation is None:
            raise Refused("not_pairing")

    def _again(self, said: dict) -> Shown:
        device, secret = said.get("device"), said.get("secret")
        if not isinstance(device, str) or not isinstance(secret, str):
            raise Fault("not_understood")
        guest = self.guest
        if guest is not None and device == guest.device and hmac.compare_digest(guest.secret, digest(secret)):
            return Shown(device, guest.label, "device", {})
        label = self.devices.label(device, secret)
        if label is None:
            raise Refused("too_late" if device == self._late else "unknown_device")
        return Shown(device, label, "device", {})

    def _by_proof(self, said: dict, label: str) -> Shown:
        proof = said.get("proof")
        if not isinstance(proof, str):
            raise Fault("not_understood")
        self._asked()
        if not hmac.compare_digest(digest(proof), digest(self.invitation.proof)):
            raise Refused("expired" if digest(proof) in self._used else "wrong_proof")
        return self._let_in(label, "qr")

    def _let_in(self, label: str, way: str) -> Shown:
        """By a code or a proof, of which this was the only use. Until the room ends it is known by what it is given now."""
        self._room.look()
        self.look()
        self._asked()
        secret = secrets.token_urlsafe(32)
        self.guest = Guest(secrets.token_hex(8), label, digest(secret))
        self._late = None
        return Shown(self.guest.device, label, way, {"device": self.guest.device, "secret": secret})

    async def _by_code(self, end, spent: bool, u: bytes, hears) -> None:
        self._asked()
        if (left := self._wait_until - self._clock.now()) > 0:
            raise Refused("wait", wait_ms=round(left * 1000))
        if spent:                       # the headset knows that somebody may know the code by now
            self._invite(proof=False)
            self._failed()
            raise Refused("wrong_code")
        if self._in_rounds is not None:
            raise Refused("busy")
        code, begun, known = self.invitation.code, self._clock.now(), False
        rounds = Rounds(u, self._pin, code)
        self._in_rounds, end.proves = end, True

        async def hears_of(name: str) -> bytes:
            said = wire.read(await hears(min(ONE_ROUND, begun + ROUNDS - self._clock.now())), wire.LONGEST_BEFORE)
            if said["k"] != "pass" or said.get("i") != rounds.i or not isinstance(said.get(name), str) or not _HEX.fullmatch(said[name]):
                raise Fault("not_understood")
            return bytes.fromhex(said[name])

        def says(i: int, name: str, what: bytes) -> None:
            end.line.plain({"k": "pass", "i": i, name: what.hex()})

        try:
            ca = await hears_of("c")
            known = None                # from here on it is an attempt, and the code has had its use whatever comes of it
            if self.invitation is not None and self.invitation.code == code:
                self._invite(proof=False)
            while True:
                i = rounds.i
                says(i, "c", rounds.commits(ca))
                says(i, "x", rounds.reveals(await hears_of("x")))
                if rounds.over:
                    known = True
                    return
                ca = await hears_of("c")
        finally:
            self._in_rounds, end.proves = None, False
            if known is None:
                self._failed()

    def _failed(self) -> None:
        self._failures += 1
        if self._failures >= FREE:
            self._wait_until = self._clock.now() + min(LONGEST_WAIT, FIRST_WAIT * 2 ** (self._failures - FREE))

    # ---- being known again

    def remember(self, device: str) -> None:
        """The wearer says so. Not a word of it before it is written down."""
        if self.guest is not None and self.guest.device == device:
            self.devices.remember(*self.guest)

    def forget(self, device: str) -> bool:
        """Whether there was any such."""
        return self.devices.forget(device) or self.guest is not None and self.guest.device == device


def _random(said) -> bool:
    try:
        return isinstance(said, str) and re.fullmatch(r"[A-Za-z0-9_-]{43}", said) is not None and len(base64.urlsafe_b64decode(said + "=")) == 32
    except ValueError:
        return False


def pattern(text: str) -> list[str]:
    """The QR code as rows of 1 and 0: version 5 at level M, whatever the address."""
    return ["".join("1" if each else "0" for each in row) for row in segno.make(text, version=5, error="m", mode="alphanumeric", micro=False, boost_error=False).matrix]
