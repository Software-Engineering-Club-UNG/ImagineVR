"""What the tests of hosted play share: a Mac that hosts, in this process, on the loopback address, with a clock that the test moves."""

from __future__ import annotations

import asyncio
import contextlib

import macworld
from headset import Wearer, carrier, says
from imagine import doors, hosted, identity, wire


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


SECRET = "the-secret-of-the-app-0123456789-marker"


class Mac:
    """Both doors, and nobody behind them but what the test puts there."""

    def __init__(self, tmp_path, meet=None):
        self.clock, self.who = Moved(), identity.own(tmp_path)
        self.hosting = hosted.Hosting(SECRET, "1" * 16, self.clock, meet or self._takes_their_word)
        self.room = self.hosting.room
        self.ends: list = []

    async def _takes_their_word(self, end, receive):
        return wire.read(await self.hosting.first(receive))["device"]

    async def open(self) -> Mac:
        h = self.hosting
        h.headset_door = hosted.HeadsetDoor(doors.listen("127.0.0.1", 0), self.who, h.headset)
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
        line = await carrier(self.hosting.headset_door.port, self.who.pin)
        self.ends.append(line)
        return line

    async def wearer(self, device: str = "A", before: Wearer | None = None) -> Wearer:
        line = await self.line()
        await line.send('{"k":"hello","device":"%s"}' % device)
        return Wearer(line, await says(line), before)

    async def close(self) -> None:
        for line in self.ends:
            with contextlib.suppress(Exception):
                line.transport.abort()
        await asyncio.gather(self.hosting.headset_door.shut(), self.hosting.world_door.shut())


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
