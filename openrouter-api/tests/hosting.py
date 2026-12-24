"""What the tests of hosted play share: a Mac that hosts, in this process, on the loopback address, with a clock that the test moves."""

from __future__ import annotations

import asyncio
import contextlib
import os

import macworld
from headset import Knocks, SpareLine, Wearer, carrier, says
from imagine import doors, hosted, identity, wire
from imagine.devices import Devices
from imagine.pairing import About, Shown


class Moved:
    """A clock that goes when it is told to. In sleep only the one goes on."""

    def __init__(self):
        self.at, self.up = 1000.0, 50.0

    def now(self):
        return self.at

    def awake(self):
        return self.up

    def by(self, seconds, asleep=False):
        self.at += seconds
        self.up += 0 if asleep else seconds


CATALOG, LANGUAGE = "1.2.0badcafe", 3
SPARE = bool(os.environ.get("IMAGINE_TEST_SPARE"))       # all that is tested by a WebSocket can be by the spare too
SECRET = "the-secret-of-the-app-0123456789-marker"


class Mac:
    """Both doors, and nobody behind them but what the test puts there."""

    @property
    def spare(self) -> bool:
        """Whether a headset comes by that."""
        return SPARE

    def __init__(self, tmp_path, pairs=False, clock=None):
        """`pairs`: a headset has to show who it is. Else its word is taken for it."""
        self.clock, self.who = clock or Moved(), identity.own(tmp_path)
        self.hosting = hosted.Hosting(SECRET, "1" * 16, self.who, Devices(tmp_path, self.who.new), About("1.0.0-test", CATALOG, LANGUAGE, "ImagineVR K7Q2"), tmp_path, self.clock)
        self.room, self.pairing = self.hosting.room, self.hosting.pairing
        if not pairs:
            self.pairing.meet = self._takes_their_word
        self.ends: list = []
        self.caps = ("play-v1", "edits-v1", "structures-v2")

    async def _takes_their_word(self, end, receive):
        return Shown(wire.read(await receive())["device"], "TEST", "device", {}, self.caps)

    async def open(self) -> Mac:
        h = self.hosting
        h.headset_door = hosted.HeadsetDoor(doors.listen("127.0.0.1", 0), self.who, h.headset, h.strangers)
        h.world_door = hosted.WorldDoor(doors.listen("127.0.0.1", 0), h.world_app)
        await h.headset_door.open()
        await h.world_door.open()
        self.room.open()
        h.flush()
        return self

    def passes(self, seconds: float, asleep: bool = False) -> None:
        """Time, a tenth of a second after the other, as the service looks at it. Asleep it is all at once."""
        if asleep:
            self.clock.by(seconds, asleep=True)
            self.hosting.look()
            return
        for _ in range(round(seconds * 10)):
            self.clock.by(0.1)
            self.hosting.look()

    async def app(self, world=None, **more) -> macworld.App:
        app = await macworld.App(world or macworld.World(), self.hosting.world_door.port, SECRET, **more).open()
        self.ends.append(app.line)
        return app

    async def line(self):
        port = self.hosting.headset_door.port
        line = SpareLine(port, self.who.pin) if self.spare else await carrier(port, self.who.pin)
        self.ends.append(line)
        return line

    async def wearer(self, device: str = "A", before: Wearer | None = None) -> Wearer:
        line = await self.line()
        await line.send('{"k":"hello","device":"%s"}' % device)
        return Wearer(line, await says(line), before)

    async def knocks(self, **hello) -> Knocks:
        """Somebody at the door who has said hello, and heard it."""
        at_the_door = Knocks(await self.line())
        await at_the_door.hello(**hello)
        return at_the_door

    async def paired(self, before: Wearer | None = None) -> Wearer:
        """A headset that has scanned the code on the screen."""
        self.pairing.open()
        at_the_door = await self.knocks()
        return Wearer(at_the_door.line, await at_the_door.asks("qr", proof=self.pairing.invitation.proof), before)

    async def close(self) -> None:
        for line in self.ends:
            with contextlib.suppress(Exception):
                line.transport.abort()
        for door in (self.hosting.headset_door, self.hosting.world_door):       # how one is shut in peace is tested once, and takes a third of a second
            door._task.cancel()
            door._listener.close()
        await asyncio.to_thread(self.hosting.research.close)


def plays(tmp_path, test, **how) -> None:
    """Runs `test(mac)` in a loop of its own, and shuts everything whatever comes of it."""
    async def run():
        mac = await Mac(tmp_path, **how).open()
        try:
            await asyncio.wait_for(test(mac), 20)
        finally:
            await mac.close()
    asyncio.run(run())


async def settles(true, what: str = "", seconds: float = 5.0):
    """Waits for what the other end does with what was sent to it."""
    end = asyncio.get_running_loop().time() + seconds
    while not (found := true()):
        assert asyncio.get_running_loop().time() < end, what or "it did not come to that"
        await asyncio.sleep(0.002)
    return found


async def in_the_world(mac: Mac, world=None, wearer: Wearer | None = None):
    """A wearer who has come in, and the app whose world that is."""
    app = await mac.app(world)
    wearer = wearer or await mac.wearer()
    await asyncio.gather(app.stands(), wearer.enters())
    await app.hears("room") if app.state != "active" else None
    return app, wearer
