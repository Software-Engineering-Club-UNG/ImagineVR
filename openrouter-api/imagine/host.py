"""
The part of the service that hosts, in a thread and a loop of its own: the one that transcribes and builds is late now and then by
more than a lease may wait. docs/hosted-play.md, "What the app asks" and "Being found".

`ask` is the only way into it from outside. What is asked runs in the loop here, and is told as a `Problem` when it is not done.
"""

from __future__ import annotations

import asyncio
import contextlib
import errno
import ipaddress
import logging
import threading
from collections.abc import Callable, Coroutine
from concurrent.futures import Future
from pathlib import Path

from . import doors, exporter, hosted, identity, nearby, pairing, private, review
from .devices import Devices
from .doors import Problem
from .room import WORDS, Clock, Refused, bye

log = logging.getLogger("imagine.hosted")

NETWORK = 2.0               # so often it is looked whether the address is still this computer's
BEGINS = 20.0               # a key is made at the very first start
WORDS_HERE = {
    "stopping": "ImagineVR is closing.", "already_open": "It is open already. Close it first.", "closed": "Open the world to a headset first.",
    "cannot_listen": "ImagineVR can't be reached by that address and port. Choose another port, or 0 for any that is free.",
    "no_network": "This Mac isn't on a network that a headset could be on. Join one, then try again.",
    "bad_address": "The address is one of this computer's, like 192.168.1.20, and the port is from 1024 to 65535, or 0 for any that is free.",
    "bad_alias": "The name may have letters, digits, spaces and hyphens, and 24 of them at most.",
    "not_pairing": "The code isn't shown. Open pairing first.",
}


def _problem(status: int, code: str, **more) -> Problem:
    return Problem(status, code, WORDS_HERE.get(code) or WORDS[code], **more)


def _can_be(address) -> bool:
    """One that a QR code may name, or this computer's own."""
    try:
        return isinstance(address, str) and (nearby.private(address) or ipaddress.IPv4Address(address).is_loopback)
    except ValueError:
        return False


class Host:
    def __init__(self, secret: str, instance: str, data: Path, build: str, catalog: str, language: int, clock: Clock | None = None,
                 addresses: Callable[[], list] = nearby.addresses, library: Callable = nearby.system):
        """An OSError if what it keeps cannot be written."""
        who = identity.own(data)
        self._data = data
        self._name = nearby.Name(data)
        about = pairing.About(build, catalog, language, self._name.alias)
        self.hosting = hosted.Hosting(secret, instance, who, Devices(data, who.new), about, data, clock)
        self._room, self._pairing, self._about = self.hosting.room, self.hosting.pairing, about
        self._addresses = addresses
        self._nearby = nearby.Nearby(library, self._clash)
        self._address: str | None = None
        self._interface: str | None = None
        self._away = False                      # the address is not there just now
        self._clashes = 0
        self._one = asyncio.Lock()              # opens, shuts or moves the door at a time
        self._loop: asyncio.AbstractEventLoop | None = None
        self._leaving: asyncio.Event | None = None
        self._thread: threading.Thread | None = None

    # ---- from outside

    def start(self) -> int:
        """The world's port."""
        begun: Future = Future()
        self._thread = threading.Thread(target=self._run, args=(begun,), name="hosting", daemon=True)
        self._thread.start()
        return begun.result(BEGINS)

    @property
    def broken(self) -> bool:
        return self._thread is not None and not self._thread.is_alive()

    async def ask(self, wanted: Coroutine):
        """From another loop."""
        try:
            return await asyncio.wrap_future(asyncio.run_coroutine_threadsafe(wanted, self._loop))
        except Refused as exc:
            raise _problem(409, exc.code, **exc.more) from None

    def tell(self, what: Callable, *about) -> None:
        """The same for what nobody waits for. All that is asked and told from one loop happens in that order."""
        with contextlib.suppress(RuntimeError):         # it is over
            self._loop.call_soon_threadsafe(what, *about)

    async def stop(self) -> None:
        """Whoever plays is told. It has as long as a door takes to shut."""
        if self._thread is not None and self._thread.is_alive():
            self._loop.call_soon_threadsafe(self._leaving.set)
            await asyncio.to_thread(self._thread.join, 5)

    # ---- the thread

    def _run(self, begun: Future) -> None:
        try:
            asyncio.run(self._live(begun))
        except BaseException as exc:  # noqa: BLE001 - the service sees that it is over, and ends
            if not begun.done():
                begun.set_exception(exc)
            log.critical("hosting broke: %s", private.failure(exc))

    async def _live(self, begun: Future) -> None:
        self._loop, self._leaving = asyncio.get_running_loop(), asyncio.Event()
        self._loop.set_exception_handler(lambda _loop, about: log.error("in the loop that hosts: %s", private.failure(about.get("exception"))))
        door = self.hosting.world_door = hosted.WorldDoor(doors.listen("127.0.0.1", 0), self.hosting.world_app)
        await door.open()
        begun.set_result(door.port)
        async with asyncio.TaskGroup() as tasks:        # when one of them breaks it is all over
            jobs = [tasks.create_task(self._look()), tasks.create_task(self._watch())]
            await self._leaving.wait()
            for job in jobs:
                job.cancel()
        await self._shut("stopping")
        while self._room.state == "ending":
            await asyncio.sleep(hosted.LOOKS)
            self.hosting.look()
        await self._leave_door("stopping")
        await door.shut()
        await asyncio.to_thread(self.hosting.traces.close)
        await asyncio.to_thread(self.hosting.research.close)

    async def _look(self) -> None:
        while True:
            await asyncio.sleep(hosted.LOOKS)
            self.hosting.look()
            if self._room.state == "closed" and self.hosting.headset_door is not None and not self._one.locked():       # the last save has gone over
                async with self._one:
                    await self._leave_door("ended")
            self._alias()
            if self.hosting.world_door.broken:
                raise RuntimeError("the world's listener ended")

    async def _watch(self) -> None:
        while True:
            await asyncio.sleep(NETWORK)
            await self.network()

    # ---- the door

    async def _door(self, address: str, port: int) -> None:
        listener = await asyncio.to_thread(doors.listen, address, port)
        door = hosted.HeadsetDoor(listener, self.hosting.identity, self.hosting.headset, self.hosting.strangers)
        await door.open()
        self.hosting.headset_door, self._address = door, address

    async def open(self, address=None, port=0) -> dict:
        """As the app has said it."""
        if not (address is None or _can_be(address)) or type(port) is not int or not (port == 0 or 1024 <= port <= 65535):
            raise _problem(422, "bad_address")
        async with self._one:
            if self._leaving.is_set():
                raise _problem(409, "stopping")
            if (door := self.hosting.headset_door) is not None:
                raise _problem(409, "already_open", port=door.port)
            there = self._addresses()
            if address is None and not there:
                raise _problem(409, "no_network")
            address = address or there[0][0]
            try:
                await self._door(address, port)
            except OSError as exc:
                log.warning("the headset's listener could not be opened: %s", type(exc).__name__)
                raise _problem(409, "cannot_listen") from exc
            self._interface = next((name for each, name in there if each == address), None)      # none for 127.0.0.1, which is for a cable and is told to nobody
            self._away, self._clashes = False, 0
            self._room.open()
            self.hosting.flush()
            self._advertise()
            log.info("open for a headset on port %d", self.hosting.headset_door.port)
        return self.room()

    async def close(self) -> dict:
        async with self._one:
            await self._shut("ended")
        return self.room()

    async def _shut(self, why: str) -> None:
        """The door too, unless a last save is still to go through it. Then that is seen to by whoever looks."""
        self._nearby.hide()
        self._room.close(why)
        self.hosting.flush()
        if self._room.state == "closed":
            await self._leave_door(why)

    async def _leave_door(self, why: str) -> None:
        door, self.hosting.headset_door = self.hosting.headset_door, None
        self._address = self._interface = None
        if door is not None:
            await self.hosting.farewell(door, bye(why))
            await door.shut()
            log.info("shut for headsets")

    # ---- the network

    def _advertise(self) -> None:
        if self._interface is None or self._away:
            return
        try:
            index = nearby.socket.if_nametoindex(self._interface)
        except OSError:
            index = 0
        self._nearby.show(nearby.Shown(self._name.alias, self._name.host, self._address, index, self.hosting.headset_door.port))

    def _clash(self) -> None:
        """Another Mac has the same four letters by chance, one time in 700 000."""
        self._clashes += 1
        if self._clashes <= 3:
            with contextlib.suppress(OSError):
                self._name.another_host()
            self._advertise()

    async def network(self) -> None:
        """The same interface may have another address by now, and then the door is there."""
        async with self._one:
            if self._interface is None:
                return
            here = [each for each, name in self._addresses() if name == self._interface]
            if self._address in here:
                if self._away:
                    self._away = False
                    self._advertise()
                return
            if not here:
                if not self._away:
                    self._away = True
                    self._nearby.hide()
                return
            old = self.hosting.headset_door
            self._nearby.hide()
            await self.hosting.farewell(old, None)
            await old.shut()
            try:
                try:
                    await self._door(here[0], old.port)
                except (OSError, Problem):
                    await self._door(here[0], 0)
            except OSError as exc:      # it has gone again. The old address is not there, so this is tried again
                log.warning("the headset's listener could not be moved: %s", type(exc).__name__)
                return
            self._away = False
            self._advertise()
            log.info("the address has changed. Open for a headset on port %d", self.hosting.headset_door.port)

    # ---- what the app asks

    def _alias(self) -> str:
        self._about.alias = self._nearby.name or self._name.alias
        return self._about.alias

    async def told(self) -> dict:
        return self.room()

    def room(self) -> dict:
        room, door = self._room, self.hosting.headset_door
        return {"state": room.state, "why": room.why, "left_ms": room.left_ms(), "alias": self._alias(), "address": self._address, "port": door.port if door else None,
                "label": self.hosting.label, "addresses": [{"address": address, "interface": name} for address, name in self._addresses()],
                "advertised": self._nearby.state, "world": room.here, "trace": room.trace if room.device else None, "research": self.hosting.research.state, "watch": self.hosting.watch.state, "save": self.hosting.keeping.status()}

    async def end(self) -> dict:
        self._room.end("ended")
        self.hosting.flush()
        return self.room()

    async def delete_research(self) -> dict:
        pending = self.hosting.delete_research()
        return {"ok": await pending if pending is not None else False}

    async def record_feedback(self, said: dict) -> dict:
        self._room.look()
        trace = self._room.trace
        default_rev = self._room.rev if self._room.g else None
        if trace is None:
            raise _problem(409, "not_now")
        try:
            return await asyncio.to_thread(self.hosting.record_feedback, said, source="host", trace=trace, default_rev=default_rev)
        except ValueError as exc:
            raise Problem(422, str(exc), "That feedback could not be recorded.") from None
        except OSError:
            raise _problem(500, "not_saved") from None

    async def list_feedback(self, session_id: str | None = None) -> dict:
        self._room.look()
        trace = session_id or self._room.trace
        return {"session_id": trace, "markers": await asyncio.to_thread(self.hosting.markers.list, trace)}

    async def preview_export(self, session_id: str | None, *, include_research: bool = False, include_notes: bool = False) -> dict:
        self._room.look()
        target = session_id or self._room.trace
        if not target:
            raise _problem(409, "not_now")
        try:
            return await asyncio.to_thread(exporter.preview, self._data, target, include_research=include_research, include_notes=include_notes)
        except ValueError as exc:
            raise Problem(422, str(exc), "That diagnostic export cannot be prepared.") from None

    async def export_diagnostics(self, session_id: str | None, *, include_research: bool = False, include_notes: bool = False, usage: dict | None = None) -> dict:
        self._room.look()
        target = session_id or self._room.trace
        if not target:
            raise _problem(409, "not_now")
        current_usage = usage if target == self._room.trace else None
        try:
            return await asyncio.to_thread(exporter.export, self._data, target, include_research=include_research, include_notes=include_notes, usage=current_usage)
        except ValueError as exc:
            raise Problem(422, str(exc), "That diagnostic export cannot be created.") from None
        except OSError as exc:
            if exc.errno in (errno.ENOSPC, errno.EDQUOT):
                raise Problem(507, "no_space", "There isn't enough free disk space on this Mac for the diagnostic export.") from None
            raise _problem(500, "not_saved") from None

    async def delete_export(self, filename: str) -> dict:
        return {"ok": await asyncio.to_thread(exporter.delete_export, self._data, filename)}

    async def reviews(self) -> dict:
        self._room.look()
        now = self._room.trace if self._room.device else None
        listed = await asyncio.to_thread(review.sessions, self._data)
        return {**listed, "sessions": [{**one, "now": one["session_id"] == now} for one in listed["sessions"]]}

    async def review(self, session_id: str | None) -> dict:
        return await self._reviewed(review.overview, session_id)

    async def review_events(self, session_id: str | None, **asked) -> dict:
        return await self._reviewed(review.timeline, session_id, **asked)

    async def _reviewed(self, what: Callable, session_id: str | None, **asked) -> dict:
        """Of the session that is named, or of the one that goes on. Read in a thread of its own, as it can take seconds."""
        self._room.look()
        target = session_id or self._room.trace
        if not target:
            raise _problem(409, "not_now")
        try:
            return await asyncio.to_thread(what, self._data, target, **asked)
        except ValueError as exc:
            raise Problem(422, str(exc), "That can't be shown.") from None
        except LookupError:
            raise Problem(404, "no_such", "There is nothing of that any more.") from None

    async def call(self, alias) -> dict:
        if not isinstance(alias, str):
            raise _problem(422, "bad_alias")
        try:
            if not self._name.call(alias):
                raise _problem(422, "bad_alias")
        except OSError:
            raise _problem(500, "not_saved") from None
        finally:
            if self._nearby.state != "off":
                self._advertise()
        return self.room()

    async def pair(self) -> dict:
        if self._room.state == "closed":
            raise _problem(409, "closed")
        self._pairing.open()
        self.hosting.flush()
        if self._nearby.state in ("denied", "failed"):      # it may have been allowed by now
            self._clashes = 0
            self._advertise()
        return self._shown()

    async def pair_no_more(self) -> dict:
        self._pairing.close()
        self.hosting.flush()
        return self.room()

    async def pairing(self) -> dict:
        self._room.look()
        self.hosting.flush()
        return self._shown()

    def _shown(self) -> dict:
        if self._pairing.invitation is None:
            raise _problem(409, "not_pairing")
        text = self._pairing.text(self._address, self.hosting.headset_door.port)
        return {"code": self._pairing.invitation.code, "qr": pairing.pattern(text), "left_ms": self._pairing.left_ms(), "asking": list(self._pairing.asking.values())}

    async def devices(self) -> list[dict]:
        return [{**one, "here": one["device"] == self._room.device} for one in self._pairing.devices.all()]

    async def forget(self, device) -> list[dict]:
        if isinstance(device, str):
            try:
                self.hosting.forget(device)
            except OSError:
                raise _problem(500, "not_saved") from None
        return await self.devices()
