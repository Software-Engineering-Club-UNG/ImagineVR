"""
The Mac's world and the headset at work on what is said, at the service's own doors and with the server's own turn behind them: each does by
itself what docs/hosted-play.md, "Saying and building", says of it, and the test takes the line away. What a provider is asked is counted by paid.py.
"""

from __future__ import annotations

import asyncio
import contextlib
import itertools
import json

import httpx

from headset import Asked, Wearer
from hosting import CATALOG, LANGUAGE, SECRET, Mac, settles
from imagine import config, doors, hosted, main, settings, turn
from imagine.host import Host
from imagine.hosted_turn import HostedTurns
from macworld import App, Builds, World
from paid import Provider, Recogniser, stands_in

CAPS = "play-v1,edits-v1,structures-v2"
BALL = {"op": "spawn", "id": "ball", "asset": "beach_ball", "at": [0, 0, 1]}
SAID = {"op": "say", "text": "There's your ball."}
_sessions = itertools.count(1)


class Site:
    """The app with its world: what `Builds` would do, it does."""

    def __init__(self, app: App, port: int):
        self.app, self.builds, self.session = app, Builds(self._commit), f"hosted-{next(_sessions)}"
        self.http = httpx.AsyncClient(base_url=f"http://127.0.0.1:{port}", trust_env=False, timeout=15)
        self.stands_there = False               # there is something in the world that the builder should know of
        self.plays = True                       # else its lines wait, as in a world that is slow
        self.answers: list[tuple[str, int, str | None]] = []            # to what it asked for: whose, the status and the code
        self.lines: list[tuple[str, dict]] = []         # what it got of them
        self.participant = next((said["participant"] for said in reversed(app.told) if said["k"] == "room"), None)
        self.restored = 0
        self._sent = 0
        self._one = asyncio.Lock()
        self._streams: dict[str, asyncio.Task] = {}
        self._reading = asyncio.create_task(self._reads())

    def _commit(self, changes: list, request: str, line: int) -> tuple[int, int]:
        self.app.world.commit([{**change, "by": [request, line]} for change in changes])
        return self.app.world.g, self.app.world.rev

    async def _reads(self) -> None:
        while True:
            said = await self.app.hears("wish", "stop", "room", "lease", "prepare", seconds=60)
            if said["k"] == "wish":
                self.builds.wish(said["request"])
            elif said["k"] == "stop":
                if stream := self._streams.pop(said["request"], None):
                    stream.cancel()             # it closes the answer
                    await asyncio.gather(stream, return_exceptions=True)
                self.builds.stop(said["request"])
            elif said["k"] == "prepare":
                await self.app.prepares(said)
                self._sent = self.app.world.rev
            elif said["k"] == "lease":
                self.builds.leased(self.app.state == "active")
            elif said["participant"] != self.participant:
                self.participant = said["participant"]
                for stream in self._streams.values():
                    stream.cancel()
                self._streams = {}
                self.builds.leased(False)
                self.builds.gone()
            elif said["state"] == "active":
                await self.app.renew()
            else:
                self.builds.leased(False)
            await self.works()

    async def works(self) -> None:
        """Plays what there is, and does what comes of it, one after the other."""
        async with self._one:
            while True:
                while self.plays and self.builds.play():
                    pass
                if not (does := self.builds.does):
                    return
                self.builds.does = []
                for what in does:
                    await self._does(what)

    async def _does(self, what: dict) -> None:
        if request := what.get("ask"):
            self._streams[request] = asyncio.create_task(self._asks(request, what["attempt"]))
        elif request := what.get("restore"):
            await self.http.post("/v1/session/restore", content=json.dumps(BALL), headers={"X-App-Token": config.APP_TOKEN, "X-Session-Id": self.session, "X-Request-Id": request})
            self.restored += 1
            self.builds.told()
        else:
            await self.app.send_commits(self._sent)
            self._sent = max(self._sent, self.app.world.rev)
            await self.app.say({"k": "played", "request": what.pop("played"), **what})

    async def _asks(self, request: str, attempt: int) -> None:
        story = next((each.event for each in self.builds.turns if each.request == request), None)
        headers = {"X-App-Token": config.APP_TOKEN, "X-Session-Id": self.session, "X-Request-Id": request, "X-Request-Attempt": str(attempt), "X-Client-Capabilities": CAPS, **({"X-Session-Expected": "1"} if self.stands_there else {})}
        with contextlib.suppress(httpx.HTTPError):          # it is lost, and that is an end too
            async with self.http.stream("POST", "/v1/turn", json={"event": story} if story else {"wish": True}, headers=headers) as answer:
                code = None if answer.status_code == 200 else json.loads(await answer.aread()).get("code")
                self.answers.append((request, answer.status_code, code))
                self.builds.answered(answer.status_code, code)
                if answer.status_code != 200:
                    await self.works()
                    return
                self.stands_there = True
                async for line in answer.aiter_lines():
                    if line.strip():
                        self.lines.append((request, json.loads(line)))
                        self.builds.comes(request, json.loads(line))
                        await self.works()
        self.builds.closed(request)
        await self.works()

    async def goes_on(self) -> None:
        self.plays = True
        await self.works()

    async def away(self) -> None:
        """Its connection is gone, and what it has in hand is not."""
        self._reading.cancel()
        self.app.line.transport.abort()
        self.builds.leased(False)

    async def back(self) -> None:
        await self.app.open()
        self._sent = self.app.hello["rev"]
        self._reading = asyncio.create_task(self._reads())
        self.builds.again()
        await self.works()

    async def close(self) -> None:
        for job in (self._reading, *self._streams.values()):
            job.cancel()
        await asyncio.gather(self._reading, *self._streams.values(), return_exceptions=True)
        await self.http.aclose()


class Player:
    """The headset: what `Asked` would do, it does. `lost`: the network is gone, and it knows."""

    def __init__(self, mac: Mac, wearer: Wearer):
        self.mac, self.wearer, self.asked = mac, wearer, Asked()
        self.said: dict[str, str | bytes] = {}
        self._reading = asyncio.create_task(self._reads())

    @property
    def shows(self) -> list:
        return self.asked.shows

    async def says(self, request: str, words: str | bytes) -> None:
        self.said[request] = words
        self.asked.says(request)
        await self.does()

    async def does(self) -> None:
        while self.asked.does:
            what = self.asked.does.pop(0)
            if request := what.get("post"):
                try:
                    status, said = await self.wearer.wishes(self.mac.hosting.headset_door.port, request, self.said[request])
                except (OSError, IndexError, asyncio.IncompleteReadError):
                    self.asked.answered()
                else:
                    self.asked.answered(said) if status == 200 else self.asked.answered(status=status, code=said["code"] if said else None)
            else:
                await self.wearer.say("ask", **{"request": what["ask"], "had": what["had"]})

    async def _reads(self) -> None:
        while True:
            said = await self.wearer.hears("turn", "told", "room", seconds=60)
            if said["k"] == "room":
                self.asked.active = said["state"] == "active"
            else:
                (self.asked.turn if said["k"] == "turn" else self.asked.tells)(said)
            await self.does()

    async def lost(self) -> None:
        self._reading.cancel()
        self.wearer.line.transport.abort()
        self.asked.room(False)
        await settles(lambda: self.mac.room.state != "active")

    async def back(self) -> None:
        """The same headset, within the minute or after it."""
        before = self.wearer
        self.wearer = await self.mac.wearer(before=before)
        same = self.wearer.admitted["participant"] == before.admitted["participant"]
        if not same:
            self.asked.stranger()
        self.asked.passed()
        await self.enters()

    async def enters(self) -> None:
        """Into the world again, over the line that there is."""
        self._reading.cancel()
        await asyncio.gather(self._reading, return_exceptions=True)
        await self.wearer.enters()
        self.asked.room(True)
        self._reading = asyncio.create_task(self._reads())
        await self.does()

    async def close(self) -> None:
        self._reading.cancel()
        await asyncio.gather(self._reading, return_exceptions=True)


class Play:
    """All that there is of it, for one test."""
    mac: Mac
    site: Site
    player: Player
    provider: Provider
    recogniser: Recogniser
    host: Host

    @property
    def wishes(self):
        return self.mac.hosting.wishes

    @property
    def paid(self) -> int:
        """What was asked of a provider."""
        return len(self.provider.calls)

    async def lost(self) -> None:
        """The headset's line is gone, and all three know."""
        await self.player.lost()
        await settles(lambda: not self.site.builds.lease)

    def shown(self, request: str) -> list:
        return [each[1] for each in self.player.shows if each[0] == request]


class Apart(Mac):
    """What hosts is in a thread of its own and goes by the real clock, as in the service."""

    def __init__(self, tmp_path):
        self.host = Host(SECRET, "1" * 16, tmp_path, "1.0.0-test", CATALOG, LANGUAGE, addresses=list)
        self.hosting, self.who, self.ends = self.host.hosting, self.host.hosting.identity, []
        self.room, self.pairing, self.caps = self.hosting.room, self.hosting.pairing, tuple(CAPS.split(","))
        self.pairing.meet = self._takes_their_word

    async def open(self) -> Mac:
        await asyncio.to_thread(self.host.start)
        await self.host.ask(self.host.open("127.0.0.1", 0))
        return self

    async def close(self) -> None:
        for line in self.ends:
            with contextlib.suppress(Exception):
                line.transport.abort()
        await self.host.stop()


async def builds(mac: Mac, monkeypatch, world: World | None = None, key: str = "sk-or-test", depth: int = 0) -> Play:
    """`depth` 0: a turn is one request to a provider, unless a voice or a picture is wanted too."""
    it = Play()
    it.mac = mac
    it.provider, it.recogniser = await stands_in(monkeypatch, key)
    monkeypatch.setattr(config, "DEPTH", depth)
    settings.forget()
    main.load_files(force=True)
    turn.reset_stt_slots()
    if isinstance(mac, Apart):
        it.host = mac.host
    else:
        it.host = Host.__new__(Host)            # what asks the loop that hosts, which here is this one
        it.host.hosting, it.host._loop = mac.hosting, asyncio.get_running_loop()
    it.door = hosted.WorldDoor(doors.listen("127.0.0.1", 0), HostedTurns(main.app, it.host))
    await it.door.open()
    app, wearer = await mac.app(world), await mac.wearer()
    await asyncio.gather(app.stands(), wearer.enters())
    it.site, it.player = Site(app, it.door.port), Player(mac, wearer)
    it.site._sent = app.world.rev
    return it


async def ends(it: Play) -> None:
    await it.player.close()
    await it.site.close()
    it.provider.close()
    it.door._task.cancel()
    it.door._listener.close()


def built(tmp_path, monkeypatch, test, kind: type[Mac] = Mac, **how) -> None:
    """Runs `test(it)`, and shuts everything whatever comes of it."""
    async def run():
        mac = await kind(tmp_path).open()
        it = None
        try:
            it = await builds(mac, monkeypatch, **how)
            await asyncio.wait_for(test(it), 20)
        finally:
            if it is not None:
                await ends(it)
            await mac.close()
    asyncio.run(run())
