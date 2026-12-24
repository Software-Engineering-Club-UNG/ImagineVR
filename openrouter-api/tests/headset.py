"""A headset, as far as docs/hosted-play.md goes: it opens the carrier, looks at the certificate before it says anything, and talks. It knows nothing else of the service."""

from __future__ import annotations

import asyncio
import base64
import hashlib
import hmac
import ipaddress
import json
import re
import secrets
import ssl
import struct

from websockets.asyncio.client import ClientConnection, connect
from websockets.exceptions import ConnectionClosedOK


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


class SpareLine:
    """The same by requests, as a headset has it that cannot have a WebSocket: docs/hosted-play.md, "The spare". It opens with the first thing that is said."""

    def __init__(self, port: int, pin: bytes | None = None):
        self.port, self.only, self.pin = port, pin, pin
        self.name, self.part, self.close_code, self.asked = None, 0, None, []
        self.up = None                          # the connection that is used for one request after the other
        self._lines: asyncio.Queue[str | bytes | None] = asyncio.Queue()
        self._over = asyncio.Event()
        self._one = asyncio.Lock()

    async def _connects(self):
        reader, writer = await asyncio.open_connection("127.0.0.1", self.port, ssl=trusting())
        shown = hashlib.sha256(writer.get_extra_info("ssl_object").getpeercert(True)).digest()
        if self.only is not None and shown != self.only:
            writer.transport.abort()
            raise AnotherMac
        self.pin = self.only = shown
        return reader, writer

    async def send(self, said: str | bytes) -> None:
        if self.close_code:
            if self._lines.qsize() < 2:
                raise ConnectionClosedOK(None, None)
            return                              # why it is over has not been read yet
        if self.name is None:
            await self.opens(said)
            return
        line = said if isinstance(said, str) else json.dumps({"b": base64.b64encode(said).decode()}, separators=(",", ":"))
        async with self._one:
            self.part += 1
            for _ in range(3):
                if await self.asks(self.part, line.encode() + b"\n") is not None:
                    break                       # whatever it is: that the line is over is heard by the line

    async def opens(self, hello: str) -> None:
        self.reader, self.writer = await self._connects()
        self.transport = self.writer.transport
        self.writer.write(f"POST /v1/hosted/line HTTP/1.1\r\nHost: x\r\nContent-Length: {len(hello.encode())}\r\n\r\n{hello}".encode())
        self.head = await self.reader.readuntil(b"\r\n\r\n")
        self.status = int(self.head.split()[1])
        if self.status != 200:
            self._ends()
            return
        self.name = json.loads(await self._chunk())["line"]
        self._reading = asyncio.create_task(self._reads())

    async def _chunk(self) -> bytes:
        size = int(await self.reader.readuntil(b"\r\n"), 16)
        return (await self.reader.readexactly(size + 2))[:-2]

    async def _reads(self) -> None:
        try:
            while chunk := await self._chunk():
                assert chunk.count(b"\n") == 1 and chunk.endswith(b"\n"), "a message is a line"
                self._lines.put_nowait(base64.b64decode(json.loads(chunk)["b"]) if chunk.startswith(b'{"b":') else chunk[:-1].decode())
        except (asyncio.IncompleteReadError, OSError):
            pass
        self._ends()

    def _ends(self) -> None:
        self.close_code = 1000
        self._lines.put_nowait(None)
        self._over.set()

    async def asks(self, part, body: bytes, name: str | None = None) -> int | None:
        """The status, or None: the connection was gone, and it is to be asked again by another."""
        self.asked.append(part)
        try:
            if self.up is None:
                self.up = await self._connects()
            reader, writer = self.up
            writer.write(f"POST /v1/hosted/line/up HTTP/1.1\r\nHost: x\r\nX-Imagine-Line: {name or self.name}\r\nX-Imagine-Part: {part}\r\nContent-Length: {len(body)}\r\n\r\n".encode() + body)
            head = await reader.readuntil(b"\r\n\r\n")
            await reader.readexactly(int(re.search(rb"(?i)content-length: ([0-9]+)", head)[1]) if b" 204 " not in head else 0)
            if b"connection: close" in head.lower():
                self.hangs_up()
            return int(head.split()[1])
        except (asyncio.IncompleteReadError, OSError):
            self.hangs_up()
            return None

    def hangs_up(self) -> None:
        if self.up is not None:
            self.up[1].transport.abort()
            self.up = None

    async def recv(self) -> str | bytes:
        if (said := await self._lines.get()) is None:
            self._lines.put_nowait(None)
            raise ConnectionClosedOK(None, None)
        return said

    async def wait_closed(self) -> None:
        await self._over.wait()

    async def close(self) -> None:
        self.transport.abort()
        self.hangs_up()


class Upload:
    """A request at the headset's door that sends its body when it is told to."""

    def __init__(self, port: int, method: str, path: str, passes: str | None, length: int = 0, kind: str = "application/json", **headers):
        self.port, self.length = port, length
        said = {"Host": "127.0.0.1", "Content-Length": str(length), "Content-Type": kind, "Connection": "close", **({} if passes is None else {"X-Imagine-Pass": passes}), **{name.replace("_", "-"): value for name, value in headers.items()}}
        self.head = f"{method} {path} HTTP/1.1\r\n".encode() + b"".join(f"{name}: {value}\r\n".encode() for name, value in said.items()) + b"\r\n"

    async def __aenter__(self) -> Upload:
        self.reader, self.writer = await asyncio.open_connection("127.0.0.1", self.port, ssl=trusting())
        self.writer.write(self.head)
        await self.writer.drain()
        return self

    async def __aexit__(self, *_exc) -> None:
        self.writer.transport.abort()

    async def sends(self, data: bytes) -> None:
        self.writer.write(data)
        await self.writer.drain()

    async def answer(self, seconds: float = 5.0) -> tuple[int, dict | bytes]:
        """The status and what came with it, when the other end has closed."""
        said = await asyncio.wait_for(self.reader.read(), seconds)
        head, _, body = said.partition(b"\r\n\r\n")
        kind = re.search(rb"(?i)content-type: ([^\r\n;]+)", head)
        return int(head.split()[1]), json.loads(body) if kind and kind[1] == b"application/json" else body


async def asks(port: int, method: str, path: str, passes: str | None, data: bytes = b"", kind: str = "application/json", **headers) -> tuple[int, dict | bytes]:
    async with Upload(port, method, path, passes, len(data), kind, **headers) as line:
        await line.sends(data)
        return await line.answer()


async def says(line: ClientConnection, seconds: float = 5.0) -> dict | bytes:
    """The next message."""
    said = await asyncio.wait_for(line.recv(), seconds)
    return json.loads(said) if isinstance(said, str) else said


# ---------------------------------------------------------------------------- pairing, the side that enters the code

HELLO = {"k": "hello", "v": [1, 1], "build": "1.0.0-test", "catalog": "1.2.0badcafe", "language": 3, "caps": ["play-v1", "edits-v1", "structures-v2"], "label": "M4T9"}


class NotThisMac(Exception):
    """It has not shown that it knows the code. Nothing more is said to it."""


def f1(u: bytes, v: bytes, x: bytes, z: int) -> bytes:
    return hmac.new(x, u + v + bytes([z]), hashlib.sha256).digest()[:16]


def u_of(ours: str, theirs: str) -> bytes:
    return hashlib.sha256(hashlib.sha256(ours.encode()).digest() + hashlib.sha256(theirs.encode()).digest()).digest()


class Entering:
    """The twenty rounds. `goes_on(None)` is the first message, and then each answer gives the next one, until `done`."""

    def __init__(self, u: bytes, v: bytes, code: str, nonces=None):
        self.u, self.v, self.bits = u, v, [0x80 | (int(code) >> each) % 2 for each in range(20)]
        self.nonces = iter(nonces or (secrets.token_bytes(16) for _ in range(20)))
        self.i, self.cb, self.done, self.mine = 0, None, False, set()

    def _begins(self) -> dict:
        self.i += 1
        self.na, self.cb = next(self.nonces), None
        ca = f1(self.u, self.v, self.na, self.bits[self.i - 1])
        self.mine |= {self.na, ca}
        return {"k": "pass", "i": self.i, "c": ca.hex()}

    def goes_on(self, said: dict | None) -> dict | None:
        if said is None:
            return self._begins()
        if self.done:
            return None
        name = "x" if self.cb else "c"
        if said["k"] != "pass" or said["i"] != self.i or bytes.fromhex(said.get(name, "")) in self.mine | {b""}:
            raise NotThisMac
        if name == "c":
            self.cb = bytes.fromhex(said["c"])
            return {"k": "pass", "i": self.i, "x": self.na.hex()}
        if f1(self.v, self.u, bytes.fromhex(said["x"]), self.bits[self.i - 1]) != self.cb:
            raise NotThisMac
        self.done = self.i == 20
        return None if self.done else self._begins()


class Knocks:
    """A headset at the door that is not let in yet."""

    def __init__(self, line: ClientConnection):
        self.line = line

    async def hello(self, **other) -> dict:
        self.ours = json.dumps({**HELLO, "random": secrets.token_urlsafe(32), **other})
        await self.line.send(self.ours)
        self.theirs = await asyncio.wait_for(self.line.recv(), 5)
        return json.loads(self.theirs)

    async def asks(self, way: str, **said) -> dict:
        """The answer to `pair`, or to anything else that is said now."""
        await self.line.send(json.dumps({"k": "pair", "way": way, **said}))
        return await says(self.line)

    async def by_code(self, code: str, v: bytes | None = None, rounds: int = 20) -> dict:
        """Types it, and goes through so many rounds: what the Mac said last. `v`: which certificate it takes the Mac's to be."""
        await self.line.send(json.dumps({"k": "pair", "way": "code"}))
        self.rounds = Entering(u_of(self.ours, self.theirs), v or self.line.pin, code)
        self.next = self.rounds.goes_on(None)
        return await self.goes_on(rounds)

    async def step(self) -> dict:
        """One message of the rounds, and the answer."""
        await self.line.send(json.dumps(self.next))
        if (said := await says(self.line))["k"] != "bye":
            self.next = self.rounds.goes_on(said)
        return said

    async def goes_on(self, rounds: int = 20) -> dict:
        said = None
        while self.next is not None and (self.next["i"] <= rounds or "x" in self.next):
            if (said := await self.step())["k"] == "bye":
                return said
        return await says(self.line) if self.rounds.done else said


def of_qr(text: str) -> tuple[str, int, bytes, str] | None:
    """Address, port, the certificate's hash and the proof; or None if it is no text of ours."""
    found = re.fullmatch(r"IVR1:([0-9.]{7,15}):([0-9]{4,5}):([A-Z2-7]{52}):([A-Z2-7]{26})", text, re.ASCII)
    if not found or int(found[2]) > 65535:
        return None
    try:
        address = ipaddress.IPv4Address(found[1])
    except ValueError:
        return None
    if not any(address in ipaddress.IPv4Network(each) for each in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16")):
        return None
    return found[1], int(found[2]), base64.b32decode(found[3] + "===="), found[4]


# ---------------------------------------------------------------------------- the world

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


class Asked:
    """What a headset does about its wishes: docs/hosted-play.md, "The words" and "What the wearer hears of it". `does` is what it would do now, `shows` what is new to see."""

    ENDS = ("done", "stopped", "failed")

    def __init__(self):
        self.active, self.does, self.shows = True, [], []
        self._to_send: list[str] = []           # the first is on its way
        self._when = "now"                      # it is sent again: now, in a second, with another pass, when the world goes
        self._sent: set[str] = set()
        self.told: dict[str, int] = {}          # those of which there was no end yet, and how much of them is known
        self._asking: set[str] = set()

    def says(self, request: str) -> None:
        self._to_send.append(request)
        if len(self._to_send) == 1:
            self._post()

    def _post(self) -> None:
        if self._to_send:
            self._when = "sent"
            self._sent.add(self._to_send[0])
            self.does.append({"post": self._to_send[0]})

    def answered(self, turn: dict | None = None, status: int | None = None, code: str | None = None) -> None:
        """Neither: there was no answer."""
        request = self._to_send[0]
        if turn is None and status in (None, 401, 408) or code == "not_now":
            self._when = {None: "second", 408: "second", 401: "pass"}.get(status, "room")
            return
        self._to_send.pop(0)
        if turn is not None:
            self.told[request] = 0
            self.turn({**turn, "request": request})
        else:
            self.shows.append([request, code])
        self._post()

    def second(self) -> None:
        if self._when == "second":
            self._post()

    def passed(self) -> None:
        if self._when in ("pass", "second"):
            self._post()

    def room(self, active: bool) -> None:
        self.active = active
        if active:
            for request in self.told:
                self._ask(request)
            if self._when == "room":
                self._post()

    def _ask(self, request: str) -> None:
        self._asking.add(request)
        self.does.append({"ask": request, "had": self.told[request]})

    def turn(self, said: dict) -> None:
        request, state = said["request"], said["state"]
        if request not in self.told:
            return
        self._asking.discard(request)
        if said.get("told", 0) > self.told[request]:
            self._ask(request)
            if state in self.ENDS:              # when all of it is there
                return
        self.shows.append([request, state])
        if state in self.ENDS or state == "unknown":
            del self.told[request]
            if state in ("stopped", "failed") and "asked" in said:
                self.shows.append([request, "may have cost something" if said["asked"] else "cost nothing"])

    def tells(self, said: dict) -> None:
        request, i = said["request"], said["i"]
        if request not in self.told or i <= self.told[request]:
            return
        if i > self.told[request] + 1 and request not in self._asking:
            self._ask(request)
            return
        self.told[request] = i
        self.shows.append([request, said["s"].get("text")])

    def stranger(self) -> None:
        """Whoever has the seat now has asked for nothing."""
        self.shows += [[request, "unknown"] for request in self.told] + [[request, "unknown" if request in self._sent else "not_sent"] for request in self._to_send]
        self.told, self._to_send, self._when = {}, [], "now"


class Shelf:
    """
    What a headset does about saves: docs/hosted-play.md, "Saves". `does` is what it would do now, `shows` what is new to see. `files` (name -> digest of what is in it) and
    `point` are on its disk and outlive the rest.
    """

    BACK, FETCHES = "back", 3

    def __init__(self, files: dict | None = None, point: dict | None = None, participant: str = "p", g: int = 1):
        self.files, self.point = dict(files or {}), point
        self.participant, self.g = participant, g
        self.does, self.shows = [], []
        self._anew()

    def _anew(self) -> None:
        self._places: dict[str, tuple[str, str | None]] = {}    # id -> the name the wearer gave, and what they agreed to replace there
        self._asked: set[str] = set()                           # nothing has been heard of it
        self._coming: dict[str, tuple[dict, int]] = {}          # what is fetched, and for the how manieth time
        self._written: dict[str, dict] = {}                     # what was said of it. It is never written again
        self._unanswered: set[str] = set()
        self._brings: dict[str, tuple[str, int]] = {}           # id -> which file, and how often that was not whole

    # ---- the wearer

    def saves(self, name: str, id: str, over: bool = False) -> None:
        self._places[id] = name, self.files.get(name) if over else None
        self._asked.add(id)
        self.does.append({"save": id, "g": self.g})

    def brings(self, name: str, id: str) -> None:
        self._brings[id] = name, 0
        if len(self._brings) == 1:
            self.does.append({"post": id})

    def brought(self, id: str) -> str:
        """Which file that is."""
        return self._brings[id][0]

    # ---- the service

    def saving(self, said: dict) -> None:
        id = said["id"]
        self._asked.discard(id)
        if id in self._written:
            self._unanswered.add(id)
            self.does.append(self._written[id])
        else:                                                   # what there is of it already is of no use
            self._coming[id] = said, 1
            self.does.append({"fetch": id})

    def fetched(self, id: str, whole: bool, disk: str | None = None) -> None:
        """What came of fetching it; and `disk`, why it could not be written."""
        if id not in self._coming:
            return
        said, times = self._coming.pop(id)
        if not whole and times < self.FETCHES:
            self._coming[id] = said, times + 1
            self.does.append({"fetch": id})
            return
        name, agreed = self._places.get(id, (self.BACK, None))
        code = "not_whole" if not whole else "old_world" if id not in self._places and said["g"] != self.g else disk
        if code is None:
            if said["begun"]:
                name += " (unfinished)"
            elif id in self._places and self.files.get(name) != agreed:
                name = next(other for many in range(2, 99) if (other := f"{name} {many}") not in self.files)
            self.files[name] = said["sha256"]
            if not said["begun"]:
                self._goes_back_to(name, said["g"], said["rev"])
        if id in self._places:
            self.shows.append([name, code or "saved"])
        self._written[id] = {"saved": id, "g": said["g"], "rev": said["rev"], "sha256": said["sha256"], "code": code}
        self._unanswered.add(id)
        self.does.append(self._written[id])

    def _goes_back_to(self, name: str, g: int, rev: int) -> None:
        """In one step, when the file is in its place; and never to what is older."""
        point = self.point
        if g == self.g and (point is None or point["participant"] != self.participant or (g, rev) > (point["g"], point["rev"])):
            self.point = {"file": name, "participant": self.participant, "g": g, "rev": rev}

    def safe(self, said: dict) -> None:
        id, code = said["id"], said["code"]
        self._unanswered.discard(id)
        if id in self._asked and code != "not_now":
            self._asked.discard(id)
            if code:
                self.shows.append([self._places[id][0], code])
        if id in self._brings:
            self._brought(id, code, said["g"])

    def _brought(self, id: str, code: str | None, g: int | None = None) -> None:
        name, _ = self._brings.pop(id)
        self.shows.append([name, code or "loaded"])
        if code is None:
            self.g = max(self.g, g)
            self._goes_back_to(name, g, 0)
        self.does += [{"post": each} for each in list(self._brings)[:1]]

    def answered(self, id: str, status: int | None = None, over: bool = False, code: str | None = None, g: int | None = None, **_more) -> None:
        """What came to the POST. No status: there was no answer."""
        if id not in self._brings:                              # `safe` was faster
            return
        if status == 200 and over:
            self._brought(id, code, g)
        elif status == 400 and not self._brings[id][1]:         # the file is read again
            self._brings[id] = self._brings[id][0], 1
            self.does.append({"post": id})
        elif status not in (None, 200, 401, 408) and code != "not_now":
            self._brought(id, code)

    def room(self, active: bool) -> None:
        if active:                                              # once each time, whatever had no end
            self.does += [{"save": id, "g": self.g} for id in sorted(self._asked)] + [self._written[id] for id in sorted(self._unanswered)] + [{"post": id} for id in list(self._brings)[:1]]

    def world(self, g: int) -> None:
        self.g = g

    def lost(self) -> None:
        self._coming.clear()

    def stranger(self, participant: str) -> None:
        """The seat is another one, or the Mac was started again: it knows nothing of what was before, and is told nothing."""
        self.shows += [[self._places[id][0], "not_saved"] for id in self._places if id not in self._written]
        self.shows += [[name, "not_loaded"] for name, _ in self._brings.values()]
        self.participant = participant
        self._anew()


class Disk:
    """What `Shelf` would do, done over the line of whoever wears the headset. `data` is what the files hold, by digest, and outlives them all."""

    def __init__(self, files: dict[str, bytes] | None = None):
        self.data = {hashlib.sha256(data).hexdigest(): data for data in (files or {}).values()}
        self.shelf = Shelf({name: hashlib.sha256(data).hexdigest() for name, data in (files or {}).items()}, participant="", g=0)
        self.wearer: Wearer | None = None
        self.told: list[dict] = []                              # each `safe`
        self.written: list[str] = []                            # an id for each time that something was written
        self.space, self.holds, self.held = True, False, []     # `holds`: what it would say of its disk goes no further than `held`
        self._instance, self.said = None, {}

    def read(self, name: str) -> bytes:
        return self.data[self.shelf.files[name]]

    def seated(self, wearer: Wearer, port: int) -> None:
        """Has the seat, or has it again."""
        before = self._instance, self.shelf.participant
        self.wearer, self.port, self._instance = wearer, port, wearer.admitted["instance"]
        if (self._instance, wearer.admitted["participant"]) != before:
            self.shelf.stranger(wearer.admitted["participant"])
        self.shelf.world(wearer.replica.g)

    async def lost(self) -> None:
        await self.wearer.line.close()
        self.shelf.lost()

    async def saves(self, name: str, id: str, over: bool = False) -> None:
        self.shelf.saves(name, id, over)
        await self.does()

    async def brings(self, name: str, id: str) -> None:
        self.shelf.brings(name, id)
        await self.does()

    def packed(self, name: str) -> bytes:
        """A save as it is sent: the first line is this headset's own."""
        head, rest = self.read(name).split(b"\n", 1)
        head = {**json.loads(head), "rev": 0, "catalog": HELLO["catalog"], "language": HELLO["language"], "lines": rest.count(b"\n")}
        return json.dumps(head).encode() + b"\n" + rest

    async def does(self) -> None:
        while self.shelf.does:
            each, wearer = self.shelf.does.pop(0), self.wearer
            if "save" in each:
                await wearer.say("save", id=each["save"], g=each["g"])
            elif "fetch" in each:
                said = self.said[each["fetch"]]
                status, data = await asks(self.port, "GET", f"/v1/hosted/snapshot/{said['snapshot']}", wearer.passes)
                whole = status == 200 and len(data) == said["bytes"] and hashlib.sha256(data).hexdigest() == said["sha256"]
                if whole and self.space:
                    self.data[said["sha256"]] = data
                    self.written.append(said["id"])
                self.shelf.fetched(said["id"], whole, None if self.space else "no_space")
            elif "saved" in each:
                word = {"id": each["saved"], **{name: each[name] for name in ("g", "rev", "sha256", "code")}}
                self.held.append(word)
                if not self.holds:
                    await wearer.say("saved", **word)
            else:
                data = self.packed(self.shelf.brought(each["post"]))
                status, said = await asks(self.port, "POST", f"/v1/hosted/save/{wearer.admitted['participant']}/{each['post']}", wearer.passes, data, "application/x-ndjson", X_Imagine_Sha256=hashlib.sha256(data).hexdigest())
                self.shelf.answered(each["post"], status, **{name: value for name, value in (said or {}).items() if name in ("over", "code", "g")})

    async def hears(self, *kinds: str, seconds: float = 5.0) -> dict:
        """The next of those, having done on the way what is to be done about saves."""
        while True:
            was = self.wearer.state
            said = await self.wearer.hears("saving", "safe", "room", "world", *kinds, seconds=seconds)
            if said["k"] == "saving":
                self.said[said["id"]] = said
                self.shelf.saving(said)
            elif said["k"] == "safe":
                self.told.append(said)
                self.shelf.safe(said)
            elif said["k"] == "world":
                self.shelf.world(said["g"])
            elif said["k"] == "room" and said["state"] == "active" != was:
                self.back()
            await self.does()
            if said["k"] in kinds:
                return said

    def back(self) -> None:
        self.shelf.world(self.wearer.replica.g)
        self.shelf.room(True)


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

    async def wishes(self, port: int, request: str, said: str | bytes, **headers) -> tuple[int, dict]:
        """Types it, or sends a recording."""
        data, kind = (said, "audio/wav") if isinstance(said, bytes) else (json.dumps({"text": said}).encode(), "application/json")
        return await asks(port, "POST", f"/v1/hosted/wish/{self.admitted['participant']}/{request}", self.passes, data, kind, **headers)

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
            if said["k"] not in ("room", "beat", "bye") and said.get("e", self.e) != self.e:
                continue                                                # said in another epoch: dropped unread
            if said["k"] != "beat":
                self.told.append(said)
            if said["k"] == "room":
                self.state = said["state"]
                if said["e"] != self.e:
                    self.e, self.passes, self._n = said["e"], said["pass"], 0       # latest counters run through the carrier
            elif said["k"] == "commit":
                self.replica.comes(said)
            if said["k"] in kinds:
                return said

    async def enters(self) -> None:
        """All the way into the world, or back into it."""
        await self.beat()
        await self.pose()
        await self.say("enter", g=self.replica.g, rev=self.replica.rev, holding=self.held)
        asked = 1
        while self.state != "active":
            said = await self.hears("room", "snapshot", "ready", "no")
            if said["k"] == "no":
                assert said["code"] == "world_not_ready" and asked < 50, said       # the world is still being emptied of who was here before
                asked += 1
                await asyncio.sleep(0.05)
                await self.say("enter", g=self.replica.g, rev=self.replica.rev, holding=self.held)
                continue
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
