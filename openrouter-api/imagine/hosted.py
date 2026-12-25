"""
When this Mac hosts: the headset's door, the world's door, and what goes from the one to the other. docs/hosted-play.md is the contract.

Who has the seat and whether the world may go on is `room.py`, what a message is and which goes first `wire.py`. Here are the
connections. All of it runs in one loop, and nothing in it waits for anything but the network.
"""

from __future__ import annotations

import asyncio
import contextlib
import hashlib
import hmac
import json
import logging
import re
import secrets
import socket
from collections import Counter
from collections.abc import Callable, Coroutine
from pathlib import Path
from typing import NamedTuple

from uvicorn.protocols.websockets.websockets_sansio_impl import WebSocketsSansIOProtocol

from . import keeping, prefs, spare, stt, wire
from .devices import Devices
from .doors import Listener
from .effects import KINDS, Effects
from .fix import name_of
from .gate import Gate, Strangers, before
from .identity import Identity
from .keeping import Keeping, Snapshot
from .markers import MarkerStore
from .pairing import About, Pairing, Shown
from .research import Grant, Research
from .room import WORLD, Clock, Refused, Room, bye
from .rover import Rover
from .spare import Spare
from .traces import Traces
from .watch import Watch
from .wire import Fault, Heard, Line
from .wishes import ENDS, WORDS, WORKSHOP, Wishes, Words

log = logging.getLogger("imagine.hosted")

PATH, SNAPSHOTS = "/v1/hosted", "/v1/hosted/snapshot/"
CAN = ("check-v1",)          # what a headset may ask of this Mac that an older one has not: it shows a switch only then
WISH, SAVE = (re.compile(rf"/v1/hosted/{each}/([0-9a-f]{{16}})/([0-9a-f]{{16}})") for each in ("wish", "save"))
FEEDBACK, FEEDBACK_TRANSCRIBE = "/v1/hosted/feedback", "/v1/hosted/feedback/transcribe"
SPEAK, MADE = "/v1/speak", re.compile(r"/v1/audio/[0-9a-f]{32}\.(?:mp3|wav)|/v1/gen/[0-9a-f]{24}")
WORLD_PATH, WORLD_SNAPSHOTS = "/control/world", "/control/world/snapshot/"
WAITING_BYTES = 32_768      # what may lie between us and the system before a sender has to wait
SYSTEM_BYTES = 131_072      # and what the system may hold: enough for 850 KB a second at 150 ms there and back
LOOKS = 0.1                 # so often the clock is looked at
HELLO = 5.0                 # so long the first message may take
MOST_WAITING, MOST_WAITING_BYTES = 256, 1_048_576       # of what is ordered, for a headset
KEEP_EVERY = 5          # seconds between two that tell the others to write what they hold (#323)
FAULTS = ("wrong_scope", "stale_grant", "replayed", "bad_effect", "bad_rover")       # refusals of an effect or the rover that point to a fault
MOST_UNANSWERED = 32
MOST_SNAPSHOT, MOST_LINES = 4_194_304, 20_000
MOST_SOUND, MOST_TYPED, MOST_FEEDBACK = 1_100_000, 4096, 8192
LETTERS = 600               # of what was typed
ARRIVES = 30.0              # so long what a headset sends up may take
PUT_DOWN = 3                # snapshots that were put down and not spoken of yet
_ID, _SHA256 = re.compile(r"[0-9a-f]{16}"), re.compile(r"[0-9a-f]{64}")


# ---------------------------------------------------------------------------- the doors

class _Prompt:
    """
    What is newest can only take the place of what has not been sent yet, so little may be on its way. asyncio by itself takes half a
    megabyte for TLS before it says stop, and the system as much again.
    """

    lines: dict

    def connection_made(self, transport) -> None:
        super().connection_made(transport)
        transport.set_write_buffer_limits(high=WAITING_BYTES)
        self.lines[self.client] = transport

    def connection_lost(self, exc) -> None:
        self.lines.pop(self.client, None)
        super().connection_lost(exc)


class _Door(Listener):
    def __init__(self, listener: socket.socket, app, http: type | None = None, **how):
        self.lines: dict[tuple, asyncio.Transport] = {}         # of the WebSockets, and with `http` of what speaks that
        if http is not None:
            how["http"] = type("_Request", (_Prompt, http), {"lines": self.lines})
        super().__init__(listener, app, ws=type("_WebSocket", (_Prompt, WebSocketsSansIOProtocol), {"lines": self.lines}), ws_max_size=2 * wire.LONGEST, ws_ping_interval=None, ws_per_message_deflate=False,
                         proxy_headers=False, **how)

    def cut(self, client: tuple) -> None:
        """Ends a connection that takes nothing any more, whatever still waits in it."""
        if client in self.lines:
            self.lines[client].abort()


class HeadsetDoor(_Door):
    """`app` gets what comes by it. A message far over the limit ends the connection before it has been read."""

    def __init__(self, listener: socket.socket, identity: Identity, app, strangers: Strangers):
        listener.setsockopt(socket.SOL_SOCKET, socket.SO_SNDBUF, SYSTEM_BYTES)      # whoever is let in has it from here
        super().__init__(listener, app, server=lambda config: Gate(config, strangers), http=before(strangers), h11_max_incomplete_event_size=16_384,
                         ssl_context_factory=lambda _config, _default: identity.context)


class WorldDoor(_Door):
    """On the loopback address, for the Mac's own app and its world."""


# ---------------------------------------------------------------------------- who is connected

class End:
    """One connection, of a headset or of the world. The room knows it by its being the same object."""

    def __init__(self, door: _Door, client: tuple, headset: bool):
        self.door, self.client = door, tuple(client)
        self.line, self.heard = Line(by_epoch=headset), Heard(by_epoch=headset)
        self.unanswered: set[int] = set()       # actions that no outcome has come to yet
        self.by: float | None = None            # until then it has to have said something
        self.proves = False                     # it is in the middle of showing who it is
        self.over = asyncio.Event()             # and nothing more is said to it
        self.trace: str | None = None           # the game that it was let into, and as which epoch
        self.epoch = 0
        self._cut_at: float | None = None

    def look(self, now: float) -> None:
        if self.by is not None and now >= self.by:
            self.by = None
            self.line.last(bye("silent"))
        if self.line.ending and self._cut_at is None:
            self._cut_at = now + 1
        elif self._cut_at is not None and now >= self._cut_at:
            self.door.cut(self.client)


def _head(headers, name: bytes) -> bytes:
    return next((value for each, value in headers if each == name), b"")


async def _answer(send, status: int, data: bytes = b"", kind: bytes = b"application/x-ndjson", close: bool = False) -> None:
    headers = [(b"content-length", str(len(data)).encode()), (b"cache-control", b"no-store")] + ([(b"content-type", kind)] if data else [])
    if status == 401 or close:
        headers.append((b"connection", b"close"))
    await send({"type": "http.response.start", "status": status, "headers": headers})
    await send({"type": "http.response.body", "body": data})


async def _body(receive, most: int) -> bytes | None:
    """What was sent up, or None: it did not come whole, or not in time."""
    data = bytearray()
    try:
        async with asyncio.timeout(ARRIVES):
            while (got := await receive())["type"] == "http.request":
                data += got.get("body", b"")
                if len(data) > most:
                    raise _NotTaken(413, "wish_too_long")
                if not got.get("more_body"):
                    return bytes(data)
    except TimeoutError:
        pass
    return None


async def _say(send, status: int, said: dict, close: bool = False) -> None:
    await _answer(send, status, json.dumps(said, separators=(",", ":"), ensure_ascii=False).encode(), b"application/json", close)


async def _refuse(send, status: int, code: str, words: dict = WORDS) -> None:
    await _say(send, status, {"code": code, "message": words[code]}, close=status == 413)


def _id(said: dict, name: str = "request", form: re.Pattern = _ID) -> str:
    """Of which wish it speaks; or of which save."""
    if not isinstance(request := said.get(name), str) or not form.fullmatch(request):
        raise Fault("not_understood")
    return request


class _NotTaken(Exception):
    """What was sent up is no wish."""

    def __init__(self, status: int, code: str):
        super().__init__(code)
        self.status, self.code = status, code


def _words(headers, data: bytes) -> Words:
    kind = _head(headers, b"content-type").split(b";")[0].strip().lower()
    if kind == b"audio/wav":
        seconds = stt.wav_seconds(data)
        if seconds <= 0:
            raise _NotTaken(400, "bad_sound")
        if seconds > 30:
            raise _NotTaken(413, "wish_too_long")
    elif len(data) > MOST_TYPED:
        raise _NotTaken(413, "wish_too_long")
    else:
        kind = b"application/json"
        try:
            said = json.loads(data)
        except (ValueError, RecursionError):
            said = None
        if said == {"workshop": True} and said["workshop"] is True:
            return Words(kind.decode(), WORKSHOP)
        text = said.get("text") if isinstance(said, dict) else None
        if not isinstance(text, str) or not (text := text.strip()[:LETTERS]):
            raise _NotTaken(400, "nothing_said")
        data = json.dumps({"text": text}).encode()
    check, checked = (_head(headers, name).decode("latin-1") for name in (b"x-check", b"x-checked"))
    check = check if kind == b"audio/wav" and check in ("always", "unsure") else ""
    checked = checked if kind == b"application/json" and _ID.fullmatch(checked) else ""
    return Words(kind.decode(), data, name_of(_head(headers, b"x-talk-to").decode("latin-1")), _head(headers, b"x-preferences").decode("latin-1"), check, checked)


class Hosting:
    def __init__(self, secret: str, instance: str, identity: Identity, devices: Devices, about: About, data: Path, clock: Clock | None = None):
        self.clock = clock or Clock()
        self.room = Room(self.clock)
        self.identity, self.strangers = identity, Strangers(self.clock)
        self.pairing = Pairing(self.room, self.clock, devices, identity.pin, about)
        self.wishes = Wishes(self.room, self.clock, self._left)
        self.keeping = Keeping(self.room, self.clock)
        self._about = about
        self.builder = None                     # in the loop that builds, once there is one: hosted_turn.py
        self.label: str | None = None           # of the headset that has the seat
        self.caps: tuple[str, ...] = ()         # and what it can play
        self.world: End | None = None
        self.snapshot: Snapshot | None = None   # by which the headset comes into step
        self._put_down: dict[str, Snapshot] = {}
        self.instance = instance
        self.traces = Traces(data, instance, about.build, self.clock.now)
        self.research = Research(data, self.clock.now)
        self.watch = Watch()
        self.effects = Effects(self.watch)
        self.rover = Rover(self.watch)
        self.markers = MarkerStore(data, self.clock.now)
        self._counts: Counter = Counter()       # since the last sample
        self._late, self._looked, self._sampled = 0.0, self.clock.awake(), self.clock.now()
        self._kept = -KEEP_EVERY
        self._secret = secret.encode()
        self._ends: set[End] = set()
        self._spares: dict[str, Spare] = {}
        self.hosts = False                      # a world has been here, and from then on nobody builds but by a wish
        self._going: dict[str, Callable[[bool], None]] = {}         # who is told of a turn in hand whether the world goes
        self._goes, self._changed = False, asyncio.Event()

    # ---- time

    def look(self) -> None:
        """Ten times a second."""
        self.room.look()
        self.flush()
        self.strangers.look()
        for end in list(self._ends):
            end.look(self.clock.now())
        self._sample()

    def _sample(self) -> None:
        """Once a second what cannot be told one by one."""
        now, awake = self.clock.now(), self.clock.awake()
        self._late, self._looked = max(self._late, awake - self._looked - LOOKS), awake
        if now - self._sampled < 1:
            return
        room, counts = self.room, self._counts
        self._sampled, self._counts, late, self._late = now, Counter(), self._late, 0.0
        line = room.conn.line if room.conn is not None else None
        self.traces.write(room.trace, "sample", epoch=room.epoch, g=room.g, rev=room.rev, **{name: counts[name] for name in ("poses", "motions", "commits", "acts")},
                          waiting=len(line.waiting) if line else None, waited_ms=round(line.waited() * 1000, 1) if line else None, late_ms=round(max(0.0, late) * 1000, 1),
                          headset_queue=line.pressure() if line else None, world_queue=self.world.line.pressure() if self.world else None)
        self.traces.tell_lost(room.trace)
        self.traces.tick()
        if now - self._kept >= KEEP_EVERY and self.traces.troubled(room.trace):
            self._kept = now        # the other two write what they hold of the moment before
            for end in (room.conn, self.world):
                if end is not None:
                    end.line.say({"k": "keep"}, room.epoch)

    # ---- what the room has to say

    def flush(self) -> None:
        self.wishes.look()
        self.keeping.look()
        if self._goes != (self.room.state == "active"):
            self._goes = not self._goes
            for tell in self._going.values():
                tell(self._goes)
        self._changed.set()             # whoever waits looks again
        self._changed = asyncio.Event()
        past, self.room.past = self.room.past, []
        for each in past:
            self.traces.write(each.pop("trace"), "room", **each)
        past, self.wishes.past, self.keeping.past = self.wishes.past + self.keeping.past, [], []
        for each in past:
            self.traces.write(each.pop("trace"), each.pop("event"), **each)
        said, self.room.out = self.room.out, []
        for to, what in said:
            end = self.world if to is WORLD else to
            if end is None:
                continue
            if what["k"] == "room" and what["state"] != "active":
                end.line.drop("lease", "pose", "motion")
            end.line.say(what, self.room.e)
        self.pairing.look()
        if self.room.device is None:
            self.snapshot, self.label, self.caps = None, None, ()
            self._put_down.clear()
        if self.research.follow(self.room.trace, self.room.e, self.room.state in ("connected", "recovering", "active")):
            self._tell_research()
        if self.watch.follow(self.room.trace, self.room.e, self.room.g, self.room.state in ("connected", "recovering", "active")):
            self._tell_watch()
        self._tell_effects(self.effects.look(g=self.room.g, playing=self.room.state == "active", now=self.clock.now()))
        self._tell_effects(self.rover.look(g=self.room.g, playing=self.room.state == "active"))
        conn = self.room.conn
        if conn is None:
            return
        if conn.heard.e != self.room.epoch:
            conn.heard.anew(self.room.epoch)
            conn.unanswered.clear()
        if self._behind(conn.line):
            conn.line.drop_ordered("commit", "outcome", "snapshot", "turn", "told")
            if self._behind(conn.line):
                conn.line.last(bye("too_fast"))         # it asks and asks, and does not read what it is told
            else:
                self.room.resync("behind")
                self.flush()

    @staticmethod
    def _behind(line: Line) -> bool:
        return len(line.waiting) > MOST_WAITING or line.bytes > MOST_WAITING_BYTES

    # ---- a connection, whosever it is

    async def _talk(self, end: End, receive, send, hear) -> None:
        line = end.line

        async def reads() -> None:
            try:
                await hear(end, receive)
            except Fault as exc:
                line.last(bye(exc.code))
            except Refused as exc:
                line.last(bye(exc.code, **exc.more))

        async def writes() -> None:
            while not line.over:
                said = line.next()
                if said is None:
                    await line.wake.wait()
                    continue
                await send({"type": "websocket.send", "text" if isinstance(said, str) else "bytes": said})
            await send({"type": "websocket.close"})

        self._ends.add(end)
        reading, writing = asyncio.create_task(reads()), asyncio.create_task(writes())
        try:
            await asyncio.wait({reading, writing}, return_when=asyncio.FIRST_COMPLETED)
            if line.ending and not writing.done():
                await asyncio.wait({writing}, timeout=1)
        finally:
            self._ends.discard(end)
            end.over.set()
            reading.cancel()
            writing.cancel()
            await asyncio.gather(reading, writing, return_exceptions=True)

    @staticmethod
    async def _text(receive) -> str:
        """The next message of somebody who has not shown yet who they are."""
        if (got := await receive())["type"] != "websocket.receive":
            raise Refused("silent")
        if got.get("text") is None:
            raise Fault("not_understood")
        return got["text"]

    # ---- the headset

    async def headset(self, scope, receive, send) -> None:
        if scope["type"] == "http":
            await {("POST", spare.LINE): self._by_spare, ("POST", spare.UP): self._came_up}.get((scope["method"], scope["path"]), self._fetched)(scope, receive, send)
        elif scope["type"] == "websocket":
            if scope["path"] != PATH:
                await send({"type": "websocket.close"})
                return
            await receive()
            await send({"type": "websocket.accept"})
            await self._talks(End(self.headset_door, scope["client"], headset=True), receive, send)

    async def _talks(self, end: End, receive, send) -> None:
        """From its hello until it is gone, whatever carries it."""
        self.strangers.opened(end.client, end)
        try:
            await self._talk(end, receive, send, self._hear_headset)
        finally:
            self.strangers.known(end.client)        # and gone
            self.traces.write(end.trace, "link", epoch=end.epoch, what="closed", code=end.line.code)
            self.room.lost(end)
            self.flush()

    async def _by_spare(self, scope, receive, send) -> None:
        """A headset that cannot have a WebSocket, with its hello."""
        try:
            hello = await _body(receive, wire.LONGEST_BEFORE)
            line = Spare(receive, send, hello) if hello is not None else None
        except (_NotTaken, Fault) as exc:
            await _answer(send, exc.status if isinstance(exc, _NotTaken) else 400, close=True)
            return
        if line is None:
            await _answer(send, 408, close=True)
            return
        line.end = End(self.headset_door, scope["client"], headset=True)
        self._spares[line.name] = line
        await line.opens()
        watching = asyncio.create_task(line.watches())
        try:
            await self._talks(line.end, line.receive, line.send)
        finally:
            del self._spares[line.name]
            watching.cancel()
            await asyncio.gather(watching, return_exceptions=True)

    async def _came_up(self, scope, receive, send) -> None:
        """What a headset says by the spare. Its line's name is what lets it in, and no body is read of whoever has none."""
        given, part = _head(scope["headers"], b"x-imagine-line"), spare.number(_head(scope["headers"], b"x-imagine-part"))
        line = next((each for each in self._spares.values() if hmac.compare_digest(given, each.name.encode())), None)
        if line is None or part is None:
            await _answer(send, 401 if line is None else 400, close=True)
            return
        known = line.end is self.room.conn
        if known:
            self.strangers.known(scope["client"])       # until then it is one more of the few at the door, with as little time as they have
        try:
            data = await _body(receive, spare.MOST if known else spare.MOST_BEFORE)
            if data is None:
                await _answer(send, 408, close=True)
                return
            taken = line.takes(part, data)
        except _NotTaken:
            line.end.line.last(bye("too_long"))
            await _answer(send, 413, close=True)
            return
        except Fault as exc:
            line.end.line.last(bye(exc.code))
            taken = True
        await _answer(send, 401 if line.name not in self._spares else 204 if taken else 409)

    def _passes(self, scope) -> bool:
        given, passes = _head(scope["headers"], b"x-imagine-pass"), self.room.passes.encode()
        return bool(passes) and hmac.compare_digest(given, passes)

    async def _fetched(self, scope, receive, send) -> None:
        """The long things. Nothing is looked up, and no body read, for whoever has not the pass of this epoch."""
        if not self._passes(scope):
            await _answer(send, 401)
            return
        self.strangers.known(scope["client"])
        if scope["method"] == "POST" and (wish := WISH.fullmatch(scope["path"])):
            await self._wished(*wish.groups(), scope, receive, send)
        elif scope["method"] == "POST" and (save := SAVE.fullmatch(scope["path"])):
            await self._brought(*save.groups(), scope, receive, send)
        elif scope["method"] == "POST" and scope["path"] == FEEDBACK:
            await self._feedback(scope, receive, send)
        elif scope["method"] == "POST" and scope["path"] == FEEDBACK_TRANSCRIBE:
            await self._feedback_transcribe(scope, receive, send)
        elif scope["method"] == "POST" and scope["path"] == SPEAK:
            await self._speaks(scope, receive, send)
        elif scope["method"] == "GET" and self.builder is not None and MADE.fullmatch(scope["path"]):
            if there := await self._built(receive, self.builder.fetch(scope["path"])):
                status, kind, data = there
                await _answer(send, status, data if status == 200 else b"", kind)
        elif scope["method"] == "GET" and self.snapshot is not None and scope["path"] == SNAPSHOTS + self.snapshot.id:
            await _answer(send, 200, self.snapshot.data)
        elif scope["method"] == "GET" and scope["path"].startswith(SNAPSHOTS) and (data := self.keeping.fetch(scope["path"].removeprefix(SNAPSHOTS))):
            await _answer(send, 200, data)
        else:
            await _answer(send, 404)

    async def _brought(self, participant: str, id: str, scope, receive, send) -> None:
        """A world that the wearer brings. It is looked at beside the loop: four megabytes take longer than a lease may wait."""
        try:
            data = await _body(receive, MOST_SNAPSHOT)
        except _NotTaken:
            await _refuse(send, 413, "too_big", keeping.WORDS)
            return
        if data is None:
            await _answer(send, 408, close=True)
            return
        given, request = (_head(scope["headers"], name).decode("latin-1") for name in (b"x-imagine-sha256", b"x-imagine-request"))

        def looks() -> str | None:
            if hashlib.sha256(data).hexdigest() != given:
                return "not_whole"
            return "too_big" if data.count(b"\n") > MOST_LINES else keeping.whole(data, self._about.catalog, self._about.language)

        wrong = await asyncio.to_thread(looks)
        if not self._passes(scope):
            await _answer(send, 401)
        elif participant != self.room.participant:
            await _refuse(send, 409, "unknown", keeping.WORDS)
        elif wrong:
            await _refuse(send, {"not_whole": 400, "too_big": 413}.get(wrong, 409), wrong, keeping.WORDS)
        else:
            try:
                said = self.keeping.bring(id, data, given, request if _ID.fullmatch(request) else None)
            except Refused as exc:
                await _refuse(send, 409, exc.code, keeping.WORDS)
            else:
                self.flush()
                await _say(send, 200, said)

    async def _wished(self, participant: str, request: str, scope, receive, send) -> None:
        """What was said. All of it is read before anything is said of it, or whoever is still sending would not hear that."""
        refused, grant = None, self._research_grant()
        if participant != self.room.participant:
            refused = "unknown"
        else:
            try:
                self.wishes.comes(request)
            except Refused as exc:
                refused = exc.code
        try:
            data = await _body(receive, MOST_SOUND)
            if data is None:
                await _answer(send, 408, close=True)            # nobody reads that, or it was not to be waited for any longer
                return
            if not self._passes(scope):
                await _answer(send, 401)
                return
            if refused:
                await _refuse(send, 409, refused if refused == "unknown" or self.room.state == "active" else "not_now")
                return
            words = _words(scope["headers"], data)
            if words.workshop and "play-v1" not in self.caps:
                raise _NotTaken(409, "lacks")
            recorded = not words.workshop and words.check != "always"       # (what is always shown first is only kept once it is built: somebody may be trying their microphone)
            turn = self.wishes.claim(request, words, grant if recorded and grant == self._research_grant() else None)
        except _NotTaken as exc:
            await _refuse(send, exc.status, exc.code)
        except Refused as exc:
            await _refuse(send, 409, exc.code)
        else:
            self.flush()
            await _say(send, 200, turn)
        finally:
            if refused is None:
                self.wishes.went(request)

    async def _feedback(self, scope, receive, send) -> None:
        """Record a marker or note with zero turn, provider or world side effects (#308)."""
        try:
            data = await _body(receive, MOST_FEEDBACK)
        except _NotTaken as exc:
            await _refuse(send, exc.status, exc.code)
            return
        if data is None:
            await _answer(send, 408, close=True)
            return
        if not self._passes(scope):
            await _answer(send, 401)
            return
        self.room.look()
        trace = self.room.trace
        default_rev = self.room.rev if self.room.g else None
        if trace is None:
            await _refuse(send, 409, "not_now")
            return
        try:
            said = json.loads(data or b"{}")
            if not isinstance(said, dict):
                raise ValueError("not_json")
            receipt = await asyncio.to_thread(self.record_feedback, said, source="headset", trace=trace, default_rev=default_rev)
        except ValueError as exc:
            await _say(send, 400, {"code": str(exc), "message": "That feedback could not be recorded."})
        except Refused as exc:
            await _refuse(send, 409, exc.code)
        except OSError:
            await _say(send, 500, {"code": "not_saved", "message": "That feedback could not be saved."})
        else:
            await _say(send, 200, receipt)

    async def _feedback_transcribe(self, scope, receive, send) -> None:
        """Local-only Whisper transcription for feedback dictation. Never stored, never sent to a provider (#308)."""
        try:
            data = await _body(receive, MOST_SOUND)
        except _NotTaken as exc:
            await _refuse(send, exc.status, exc.code)
            return
        if data is None:
            await _answer(send, 408, close=True)
            return
        if not self._passes(scope):
            await _answer(send, 401)
            return
        seconds = stt.wav_seconds(data)
        if seconds <= 0:
            await _refuse(send, 400, "bad_sound")
            return
        if seconds > 30:
            await _refuse(send, 413, "wish_too_long")
            return
        if stt.unready:
            await _say(send, 503, {"code": "speech_not_ready", "message": stt.unready})
            return
        try:
            text = await stt.transcribe(data)
        except Exception:  # noqa: BLE001 - local STT failure must never fall back to a cloud provider
            await _say(send, 503, {"code": "speech_not_ready", "message": "Local speech recognition is unavailable. Type your note instead."})
            return
        await _say(send, 200, {"text": text})

    def record_feedback(self, said: dict, *, source: str, trace: str | None = None, default_rev: int | None = None) -> dict:
        if trace is None:
            self.room.look()
            trace = self.room.trace
            default_rev = self.room.rev if self.room.g else None
        if trace is None:
            raise Refused("not_now")
        event_id = said.get("event_id") or secrets.token_hex(8)
        revision = said["revision"] if "revision" in said else default_rev
        return self.markers.record(
            trace,
            event_id,
            marker_id=said.get("marker_id"),
            category=str(said.get("category") or "other"),
            rating=said.get("rating"),
            note=said.get("note"),
            request_id=said.get("request_id"),
            revision=revision,
            source=source,
            traces=self.traces,
        )

    async def _speaks(self, scope, receive, send) -> None:
        """A line that a rule speaks, which only who hears it asks for."""
        participant = self.room.participant
        try:
            data = await _body(receive, MOST_TYPED)
        except _NotTaken as exc:
            await _refuse(send, exc.status, exc.code)
            return
        if data is None:
            await _answer(send, 408, close=True)
        elif not self._passes(scope):
            await _answer(send, 401)
        elif self.room.state != "active":
            await _refuse(send, 409, "not_now")
        elif self.builder is None:
            await _answer(send, 404)
        elif there := await self._built(receive, self.builder.speak(participant, data)):
            status, kind, said = there
            if status == 200:
                await _answer(send, 200, said, kind)
            else:
                await _refuse(send, *{400: (400, "nothing_said"), 429: (429, "too_often")}.get(status, (500, "broke")))

    async def _built(self, receive, wanted: Coroutine) -> tuple[int, bytes, bytes] | None:
        """It comes to that in the loop that builds, or to nothing: whoever asked has hung up."""
        async def hangs_up() -> None:
            while (await receive())["type"] != "http.disconnect":
                pass

        job, gone = asyncio.wrap_future(asyncio.run_coroutine_threadsafe(wanted, self.builder.loop)), asyncio.create_task(hangs_up())
        try:
            await asyncio.wait({job, gone}, return_when=asyncio.FIRST_COMPLETED)
            return job.result() if job.done() else None
        finally:
            job.cancel()
            gone.cancel()

    def _left(self, participant: str) -> None:
        if self.builder is not None:
            with contextlib.suppress(RuntimeError):         # it is over
                self.builder.loop.call_soon_threadsafe(self.builder.forget, participant)

    async def _hear_headset(self, end: End, receive) -> None:
        self.admit(end, await self.pairing.meet(end, lambda: self._text(receive)))
        while (got := await receive())["type"] == "websocket.receive":
            if end is not self.room.conn:       # somebody else has the seat, or nobody, and it has been told so
                continue
            if got.get("text") is None:
                self._posed(end, got["bytes"])
            else:
                self._said_headset(end, wire.read(got["text"]))
            self.flush()

    def admit(self, end: End, shown: Shown) -> None:
        room = self.room
        room.admit(end, shown.device)
        self.label, self.caps, end.by = shown.label, shown.caps, None
        self.keeping.can = keeping.CAPABILITY in shown.caps
        self.strangers.known(end.client)
        with self._written():
            self.pairing.devices.seen(shown.device)
        end.heard.anew(room.epoch)
        end.trace, end.epoch = room.trace, room.epoch
        self.traces.write(room.trace, "paired", epoch=room.epoch, way=shown.way)
        self.traces.write(room.trace, "link", epoch=room.epoch, what="open")
        end.line.plain({"k": "admitted", "e": room.epoch, "instance": self.instance, "room": room.room, "participant": room.participant, "trace": room.trace, "pass": room.passes, "state": room.state, "can": list(CAN), **shown.more})
        self.flush()

    @contextlib.contextmanager
    def _written(self):
        """What is about the list of headsets, if nobody waits for it to have been done."""
        try:
            yield
        except OSError as exc:
            log.warning("the list of remembered headsets cannot be written: %s", type(exc).__name__)

    def forget(self, device: str) -> bool:
        """It is not known any more, and if it plays it is over. An OSError if it could not be written down; it holds until the service ends."""
        try:
            return self.pairing.forget(device)
        finally:
            if self.room.device == device:
                self.room.end("forgotten")
                self.flush()

    def _posed(self, end: End, data: bytes) -> None:
        said = wire.pose(data)
        if said.e != end.heard.e or not end.heard.newer("pose", said.n):
            return
        self._counts["poses"] += 1
        self.room.pose(end, said.tracked)
        if self.room.state == "active" and said.g == self.room.g and self.world is not None:
            self.world.line.newest("pose", data)

    def _said_headset(self, end: End, said: dict) -> None:
        now, room = self.clock.now(), self.room
        if not end.heard.reads(said, now):
            return
        kind, n = said["k"], said["n"]
        if kind == "beat":
            if room.beat(end, n, said.get("ready") is True):
                end.line.newest("beat", json.dumps({"k": "beat", "e": room.epoch, "n": n, "t": wire.whole(said, "t"), "at": round(now * 1000), "state": room.state}))
        elif kind == "enter":
            holding = said.get("holding")
            if not isinstance(holding, dict):
                raise Fault("not_understood")
            room.enter(end, wire.whole(said, "g"), wire.whole(said, "rev"), {hand: wire.whole(holding, hand, 1) if holding.get(hand) is not None else None for hand in ("l", "r")}, n)
        elif kind == "applied":
            room.applied(end, wire.whole(said, "g"), wire.whole(said, "rev"))
        elif kind == "leave":
            room.leave(end)
        elif kind == "want":
            self._wanted(end, wire.whole(said, "g"), wire.whole(said, "from"))
        elif kind == "act":
            self._acted(end, said)
        elif kind == "remember":
            try:
                self.pairing.remember(room.device)
                end.line.say({"k": "remembered"}, room.epoch)
            except OSError:
                room.no(end, "not_saved", n)
        elif kind == "forget":
            with self._written():
                self.forget(room.device)
        elif kind == "ask":
            self.wishes.ask(_id(said), wire.whole(said, "had"))
        elif kind == "save":
            self.keeping.save(_id(said, "id"), wire.whole(said, "g"))
        elif kind == "saved":
            if not isinstance(said.get("code"), str | None):
                raise Fault("not_understood")
            self.keeping.saved(_id(said, "id"), wire.whole(said, "g"), wire.whole(said, "rev"), _id(said, "sha256", _SHA256), said.get("code"))
        elif kind == "stop":
            self.wishes.stop(_id(said) if said.get("request") is not None else None)
        elif kind == "dismiss":
            self._tell_effects(self.effects.dismiss())
        elif kind == "research":
            if type(enabled := said.get("enabled")) is not bool:
                raise Fault("not_understood")
            room.look()
            self.flush()
            if end is room.conn:
                if room.state in ("connected", "recovering", "active"):
                    self.research.set(room.trace, room.e, enabled)
                self._tell_research()
        elif kind == "research_delete":
            self.delete_research(end)
        elif kind == "watch":
            if any(type(said.get(flag)) is not bool for flag in ("watch", "help", "mischief")) or type(said.get("rover", False)) is not bool:
                raise Fault("not_understood")
            room.look()
            self.flush()
            if end is room.conn:
                if room.state in ("connected", "recovering", "active"):
                    self.watch.set(room.trace, room.e, room.g, watch=said["watch"], help_=said["help"], mischief=said["mischief"], rover=said.get("rover", False))      # (a headset from before the rover does not name it)
                self._tell_watch()

    def _tell_watch(self) -> None:
        for end in (self.room.conn, self.world):
            if end is not None:
                end.line.say({"k": "watch_state", **self.watch.state}, self.room.e)

    # ---- playing along (#288)

    def _tell_effects(self, said: list[dict]) -> None:
        for each in said:
            for end in (self.room.conn, self.world):
                if end is not None:
                    end.line.say(each, self.room.e)

    def _asked_effect(self, end: End, said: dict) -> None:
        room = self.room
        self.flush()        # what is over is over before it is counted
        found = self.effects.ask(_id(said, "id"), said, trace=room.trace, g=room.g, playing=room.state == "active", now=self.clock.now())
        if found["k"] == "effect_no":
            if found["code"] in FAULTS:     # the Mac's world asked for what it should have known not to; the other refusals are play
                kind = said.get("kind")
                self.traces.write(room.trace, "effect", epoch=room.epoch, what=kind if isinstance(kind, str) and kind in KINDS else None, code=found["code"])
            end.line.say(found, room.e)
            return
        self.traces.write(room.trace, "effect", epoch=room.epoch, what=found["kind"])
        self._tell_effects([found])

    def _asked_rover(self, end: End, said: dict) -> None:
        """A toy car for the friend at the Mac (#289)."""
        room = self.room
        self.flush()
        found = self.rover.ask(_id(said, "id"), said, trace=room.trace, g=room.g, playing=room.state == "active")
        if found["k"] == "rover_no":
            if found["code"] in FAULTS:
                self.traces.write(room.trace, "effect", epoch=room.epoch, what="rover", code=found["code"])
            end.line.say(found, room.e)
            return
        self.traces.write(room.trace, "effect", epoch=room.epoch, what="rover")
        self._tell_effects([found])

    def _research_grant(self) -> Grant | None:
        return self.research.grant(self.room.trace, self.room.e) if self.room.state == "active" else None

    def _tell_research(self) -> None:
        for end in (self.room.conn, self.world):
            if end is not None:
                end.line.say({"k": "research_state", **self.research.state}, self.room.e)

    def delete_research(self, end: End | None = None) -> asyncio.Future | None:
        """Delete only the service's records for the current seat. Only the local Mac may omit `end`."""
        self.room.look()
        if self.room.trace is None or end is not None and end is not self.room.conn:
            return None
        loop, trace = asyncio.get_running_loop(), self.room.trace
        receipt = loop.create_future()
        self.research.set(trace, self.room.e, False)
        self._tell_research()

        def tells(ok: bool):
            if not receipt.done():
                receipt.set_result(ok)
            if self.room.trace == trace and self.room.conn is not None:
                self.room.conn.line.say({"k": "research_deleted", "ok": ok}, self.room.e)

        def done(ok: bool):
            with contextlib.suppress(RuntimeError):
                loop.call_soon_threadsafe(tells, ok)

        self.research.delete(trace, done)
        return receipt

    def _wanted(self, end: End, g: int, since: int) -> None:
        """Something is missing between two commits."""
        if self.room.state != "active" or g != self.room.g:
            return
        lacking = self.room.history.after(since - 1, self.room.rev) if since else None
        if lacking is None:
            self.room.resync("lost")
        else:
            for text in lacking:
                end.line.pass_on("commit", text, self.room.epoch)

    def _acted(self, end: End, said: dict) -> None:
        a = wire.whole(said, "a", 1)
        if not isinstance(said.get("do"), str):
            raise Fault("not_understood")
        if self.room.state != "active" or self.world is None:
            end.line.say({"k": "outcome", "g": self.room.g, "a": a, "code": "not_now", "rev": None}, self.room.epoch)
            return
        self._counts["acts"] += 1
        end.unanswered.add(a)
        if len(end.unanswered) > MOST_UNANSWERED:
            raise Fault("too_fast")
        self.world.line.pass_on("act", wire.body(said), self.room.epoch)

    # ---- the turns, which are done in another loop (hosted_turn.py)

    async def begins(self, request: str, event: bool, cut: Callable[[], None], goes: Callable[[bool], None]) -> tuple[Words | None, str, tuple[str, ...]] | str:
        """What was said, who said it and what they can play; or why it does not begin. `cut` and `goes` are told when it is over and whether the world goes."""
        try:
            words = self.wishes.begins(request, cut, event, self._research_grant())
        except Refused as exc:
            return exc.code
        finally:
            self.flush()
        self._going[request] = goes
        goes(self._goes)
        grant, attempt = self.wishes.research(request)
        if grant is not None and grant == self._research_grant() and attempt == 1 and words is not None and not prefs.asks(words.text):
            self.research.write(grant, request, "typed", words.text)
        return words, self.room.participant, self.caps

    async def goes(self, request: str) -> bool:
        wanted = self.wishes.goes(request)
        self.flush()
        return wanted

    async def turned_down(self, request: str, status: int) -> None:
        self._going.pop(request, None)
        self.wishes.turned_down(request, status)
        self.flush()

    async def wrote(self, request: str, stmt: dict) -> dict | None:
        said = self.wishes.wrote(request, stmt)
        grant, _ = self.wishes.research(request)
        if grant is not None and grant == self._research_grant() and said is not None and not said.get("private") and stmt.get("by") != "claude":
            self.research.write(grant, request, stmt["op"], stmt.get("text"))
        self.flush()
        return said

    async def written(self, request: str) -> None:
        self._going.pop(request, None)
        self.wishes.written(request)

    def spent(self, request: str, cost: dict) -> None:
        self.wishes.spent(request, cost)
        self.flush()

    async def may_ask(self, request: str | None, participant: str, who: str) -> int | None:
        """Comes back when a provider may be asked, or None: never."""
        while not (call := self.wishes.asks(request, participant, who)) and call is not None:
            await self._changed.wait()
        self.flush()
        return call

    # ---- the world

    async def world_app(self, scope, receive, send) -> None:
        if scope["type"] == "lifespan":
            return
        good, path = hmac.compare_digest(_head(scope["headers"], b"x-app-token"), self._secret), scope["path"]
        if scope["type"] == "http":
            if not good:
                await _answer(send, 401)
            elif scope["method"] == "PUT" and path.startswith(WORLD_SNAPSHOTS) and _ID.fullmatch(path.removeprefix(WORLD_SNAPSHOTS)):
                await self._put(path.removeprefix(WORLD_SNAPSHOTS), receive, send)
            elif scope["method"] == "GET" and path.startswith(WORLD_SNAPSHOTS) and (data := self.keeping.fetch_brought(path.removeprefix(WORLD_SNAPSHOTS))):
                await _answer(send, 200, data)
            else:
                await _answer(send, 404)
            return
        if not good or path != WORLD_PATH:
            await send({"type": "websocket.close"})
            return
        await receive()
        await send({"type": "websocket.accept"})
        end = End(self.world_door, scope["client"], headset=False)
        try:
            await self._talk(end, receive, send, self._hear_world)
        finally:
            if self.world is end:
                self.world = None
                self.room.world_lost()
                self.flush()

    async def _hear_world(self, end: End, receive) -> None:
        end.by = self.clock.now() + HELLO
        said = wire.read(await self._text(receive))
        end.by = None
        authority = said.get("authority")
        if said["k"] != "hello" or not isinstance(authority, str) or not _ID.fullmatch(authority):
            raise Fault("not_understood")
        g, rev = self.room.world(authority, wire.whole(said, "g", 1), wire.whole(said, "rev"))
        self.world, self.hosts, self.keeping.world_can = end, True, said.get("saves") is True
        end.line.plain({"k": "hello", "instance": self.instance, "g": g, "rev": rev})
        self.wishes.here()
        self.keeping.here()
        self.flush()
        while (got := await receive())["type"] == "websocket.receive":
            if got.get("text") is None:
                self._moved(end, got["bytes"])
            else:
                self._said_world(end, wire.read(got["text"], deepest=wire.DEEPEST_OF_WORLD))
            self.flush()

    def _moved(self, end: End, data: bytes) -> None:
        said, room = wire.motion(data), self.room
        if room.state == "active" and room.conn is not None and (said.e, said.g) == (room.epoch, room.g) and end.heard.newer("motion", said.n):
            self._counts["motions"] += 1
            room.conn.line.newest("motion", data)

    def _said_world(self, end: End, said: dict) -> None:
        room, kind = self.room, said["k"]
        if not end.heard.reads(said):
            return
        if kind == "renew":
            given = room.lease(said["n"], wire.whole(said, "t")) if len(end.line.waiting) <= MOST_WAITING else None
            if given is not None:
                end.line.newest("lease", json.dumps(given))
        elif kind == "world":           # also with an epoch that is over: whose world it is does not hang on who sees it
            if room.new_world(wire.whole(said, "g", 1), why := str(said.get("why"))[:20], said["n"]):
                self.wishes.new_world(_id(said) if said.get("request") is not None else None)
                self.keeping.new_world(why, _id(said, "id") if said.get("id") is not None else None)
        elif kind == "played":
            if said.get("over") not in (None, *ENDS) or type(said.get("usable")) is not bool:
                raise Fault("not_understood")
            self.wishes.played(_id(said), *(wire.whole(said, each) for each in ("line", "landed")), said["usable"], said.get("over"), said.get("code"), *(wire.whole(said, each) for each in ("g", "rev")))
        elif kind == "saving":          # and a world that was put down is that, whoever sees it
            self.keeping.put_down(_id(said, "id"), said.get("e"), *(wire.whole(said, each) for each in ("g", "rev", "tick")), said.get("begun") is True, self._put_down.pop(_id(said, "snapshot"), None))
        elif kind == "cannot":
            self.keeping.cannot(_id(said, "id"), str(said.get("code")))
        elif kind == "effect":          # one of an epoch that is over is refused by name, not dropped
            self._asked_effect(end, said)
        elif kind == "effect_end":
            self._tell_effects(self.effects.end(_id(said, "id"), str(said.get("why"))))
        elif kind == "rover":
            self._asked_rover(end, said)
        elif kind == "rover_end":
            self._tell_effects(self.rover.end(_id(said, "id"), str(said.get("why"))))
        elif said.get("e") != room.e:
            return
        elif kind == "commit":
            self._committed(said)
        elif kind == "ready":
            self._stands(said)
        elif kind == "outcome" and room.state == "active" and room.conn is not None:
            room.conn.unanswered.discard(wire.whole(said, "a", 1))
            room.conn.line.pass_on("outcome", wire.body(said), room.epoch)
            if said.get("code") != "done":
                self.traces.keep(room.trace)

    def _committed(self, said: dict) -> None:
        room, text = self.room, wire.body(said)
        g, prev, rev, tick = (wire.whole(said, name) for name in ("g", "prev", "rev", "tick"))
        if g == room.g and rev <= room.rev and room.takes_commits:
            return              # it was had already
        if code := room.take(g, prev, rev, tick, text):
            room.no(WORLD, code, said["n"])
            return
        self._counts["commits"] += 1
        self.keeping.commit(said)
        if room.state == "active" and room.conn is not None:
            room.conn.line.pass_on("commit", text, room.epoch)

    def _stands(self, said: dict) -> None:
        room = self.room
        g, rev, tick = (wire.whole(said, name) for name in ("g", "rev", "tick"))
        if room.wants_snapshot:
            snapshot = self._put_down.pop(_id(said, "snapshot"), None)
            if snapshot is None or (g, rev, tick) != (snapshot.g, snapshot.rev, snapshot.tick):
                room.no(WORLD, "not_understood", said["n"])
                return
            self.snapshot = snapshot
        lacking = room.ready(g, rev, tick)
        if lacking is None or room.conn is None:
            return
        if room.wants_snapshot:
            room.conn.line.say({"k": "snapshot", "id": snapshot.id, "g": g, "rev": rev, "tick": tick, "bytes": len(snapshot.data), "sha256": snapshot.sha256}, room.epoch)
            return
        for text in lacking:
            room.conn.line.pass_on("commit", text, room.epoch)
        room.conn.line.say({"k": "ready", "g": g, "rev": rev, "tick": tick}, room.epoch)

    async def _put(self, name: str, receive, send) -> None:
        data = bytearray()
        while True:
            got = await receive()
            if got["type"] != "http.request":
                return
            data += got.get("body", b"")
            if len(data) > MOST_SNAPSHOT:
                break
            if not got.get("more_body"):
                break
        if len(data) > MOST_SNAPSHOT or data.count(b"\n") > MOST_LINES:
            self.room.too_big()
            self.flush()
            await _answer(send, 413)
            return
        try:
            head = json.loads(data[:data.index(b"\n")])
            if head["op"] != "snapshot" or head["v"] != 1:
                raise ValueError
            g, rev, tick = (wire.whole(head, each) for each in ("g", "rev", "tick"))
        except (ValueError, KeyError, TypeError, RecursionError, Fault):
            await _answer(send, 422)
            return
        while len(self._put_down) >= PUT_DOWN:
            del self._put_down[next(iter(self._put_down))]
        self._put_down[name] = Snapshot(name, g, rev, tick, bytes(data), hashlib.sha256(data).hexdigest())
        await _answer(send, 204)

    # ---- the doors

    headset_door: HeadsetDoor | None = None
    world_door: WorldDoor | None = None

    async def farewell(self, door: _Door, last: dict | None) -> None:
        """Whoever is connected by it is told so, and has a second to hear it. None: nobody can hear anything."""
        theirs = [end for end in self._ends if end.door is door]
        for end in theirs:
            if last is None:
                door.cut(end.client)
            else:
                end.line.last(last)
        if theirs:
            await asyncio.wait([asyncio.ensure_future(end.over.wait()) for end in theirs], timeout=1)
