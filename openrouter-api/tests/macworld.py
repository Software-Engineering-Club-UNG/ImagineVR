"""The Mac's Unity app, as far as docs/hosted-play.md goes: whether it may step its world, what it does when a wearer does something, and what it says of that. It knows nothing else of the service."""

from __future__ import annotations

import asyncio
import hashlib
import json
import math
import struct
import urllib.error
import urllib.request

from websockets.asyncio.client import connect


class Lease:
    """Leave to step the world, on the world's own clock in ms."""

    def __init__(self):
        self.until = 0
        self._sent: dict[int, int] = {}
        self._last = 0          # the last renewal that was answered, or that no answer to counts for any more

    def renew(self, n: int, now: int) -> dict:
        self._sent[n] = now
        return {"k": "renew", "n": n, "t": now}

    def came(self, said: dict) -> None:
        n = said["n"]
        if n > self._last and n in self._sent:
            self.until, self._last = self._sent[n] + said["for_ms"], n
        self._sent = {each: at for each, at in self._sent.items() if each > self._last}

    def over(self) -> None:
        """The room is not active, or the Mac slept. What was asked before counts for nothing."""
        self.until = 0
        self._last = max([self._last, *self._sent])
        self._sent.clear()

    def holds(self, now: int) -> bool:
        return now < self.until


class World:
    """Loose things, whose hand they are in, and a goal that counts. Every action is done once, and its outcome kept."""

    KEPT = 256

    def __init__(self, g: int = 1, rev: int = 0, things: dict | None = None):
        self.g, self.rev, self.tick = g, rev, 0
        self.things = {int(i): {"at": [0, 0, 0], "held": None, **thing} for i, thing in (things or {}).items()}
        self.score = 0
        self.commits: list[dict] = []           # what S may not have yet
        self._last, self._kept = 0, {}

    def commit(self, changes: list, acts: list | None = None, events: list | None = None) -> int:
        self.commits.append({"k": "commit", "g": self.g, "prev": self.rev, "rev": self.rev + 1, "tick": self.tick, "acts": acts or [], "changes": changes, "events": events or []})
        self.rev += 1
        return self.rev

    def act(self, said: dict) -> dict:
        """The outcome."""
        a, same = said["a"], {key: value for key, value in said.items() if key not in ("e", "n", "again")}
        out = {"k": "outcome", "g": self.g, "a": a}
        if a <= self._last:
            if a not in self._kept:
                return {**out, "code": "too_old", "rev": None}
            content, outcome = self._kept[a]
            return {**outcome, "again": True} if content == same else {**out, "code": "reused", "rev": None}
        if a != self._last + 1:
            return {**out, "code": "missing", "from": self._last + 1, "rev": None}
        code = "given_up" if said.get("again") else "old_world" if said["g"] != self.g else self._does(said)
        outcome = {**out, "code": code, "rev": self.rev if code == "done" else None}
        self._last, self._kept[a] = a, (same, outcome)
        self._kept.pop(a - self.KEPT, None)
        return outcome

    def _does(self, said: dict) -> str:
        do, hand, thing = said["do"], said.get("hand"), self.things.get(said.get("i"))
        if thing is None:
            return "no_such"
        if do == "grab":
            if thing["held"]:
                return "held"
            if math.dist(said["at"][:3], thing["at"]) > 0.16 + 0.25:
                return "too_far"
            thing["held"] = hand
            self.commit([{"c": "set", "i": said["i"], "held": hand}], [said["a"]])
            return "done"
        if do == "release":
            if thing["held"] != hand:
                return "not_yours"
            thing["held"], thing["at"] = None, said["at"][:3]
            self.commit([{"c": "set", "i": said["i"], "held": None, "v": said["v"]}], [said["a"]])
            return "done"
        return "no_such"

    def goal(self) -> None:
        """What a rule does, a tick later."""
        self.tick += 1
        self.score += 1
        self.commit([{"c": "game", "vars": {"score": self.score}}], events=[{"act": "banner", "text": "Goal!"}])

    def holding(self, said: dict) -> None:
        """What the wearer does not hold any more is put down, and never thrown."""
        for i, thing in self.things.items():
            if thing["held"] and said.get(thing["held"]) != i:
                thing["held"] = None
                self.commit([{"c": "set", "i": i, "held": None}])

    def snapshot(self) -> bytes:
        lines = [{"op": "snapshot", "v": 1, "g": self.g, "rev": self.rev, "tick": self.tick, "catalog": "", "language": 3, "lines": 1},
                 {"op": "state", "k": "now", "list": [{"i": i, "as": "prop", **thing} for i, thing in self.things.items()]}]
        return "".join(json.dumps(line) + "\n" for line in lines).encode()


class Keeps:
    """When the world is put down to be saved, and what is done with one that is brought: docs/hosted-play.md, "Saves". `does` is what it would do now, for whoever has its connections."""

    EVERY, FAILED, PATIENCE = 30.0, 60.0, 5.0

    def __init__(self):
        self.goes, self.half, self.wish, self.participant = True, False, False, "p"
        self.stands: str | None = "its own"
        self.does: list[dict] = []
        self.g, self._rev, self._made = 1, 0, 0
        self._begins()

    def _begins(self) -> None:
        self._safe = self._rev                          # up to there nothing would be lost
        self._asked: dict[str, float] = {}              # and since when
        self._waits: dict[str, int] = {}                # put down, and nobody has said yet what became of it
        self._known: set[str] = set()                   # what was asked for already, or brought
        self._own: str | None = None
        self._next, self._lacks = 0.0, False

    def changes(self) -> None:
        self._rev += 1

    def _puts(self, id: str, now: float) -> None:
        self._waits[id] = self._rev
        self._next = max(self._next, now + self.EVERY)
        self.does.append({"saving": id, "begun": self.wish})

    def look(self, now: float) -> None:
        if self.half:
            return
        for id, since in list(self._asked.items()):
            if not self.wish or not self.goes or now - since >= self.PATIENCE:
                del self._asked[id]
                self._puts(id, now)
        if now >= self._next and not self.wish:
            self._saves(now)

    def _saves(self, now: float) -> None:
        """By itself."""
        if self.participant is not None and not self._lacks and self._rev > self._safe and not self._waits and not self._asked:
            self._made += 1
            self._own = f"own{self._made}"
            self._puts(self._own, now)

    def lands(self, now: float) -> None:
        """The first line of a wish is about to change something. As it is now nothing of that wish is in it."""
        wish, self.wish = self.wish, False
        self._saves(now)
        self.wish = wish

    def save(self, id: str, now: float) -> None:
        if id not in self._known:
            self._known.add(id)
            self._asked[id] = now
            wanted, self._next = self._next, now + 1        # what is asked for, and nothing else
            self.look(now)
            self._next = max(wanted, now + self.EVERY) if id in self._waits else wanted

    def safe(self, id: str, code: str | None, now: float) -> None:
        self._asked.pop(id, None)
        rev = self._waits.pop(id, None)
        if code is None and rev is not None:
            self._safe = max(self._safe, rev)
        elif code == "lacks":
            self._lacks = True
        elif id == self._own:
            self._next = now + self.FAILED

    def load(self, id: str, good: bool) -> None:
        if id in self._known:
            return
        self._known.add(id)
        if not good:
            self.does.append({"cannot": id, "code": "cannot_load"})
            return
        self._another("load", id)
        self.stands = id

    def _another(self, why: str, id: str | None) -> None:
        self.g += 1
        self._safe = self._rev
        self._asked.clear()
        self.does.append({"world": self.g, "why": why, "id": id})

    def seat(self, participant: str | None) -> None:
        """Who is here now. Whoever was here before leaves nothing."""
        if participant == self.participant:
            return
        left, self.participant = self.participant, participant
        if left is not None:
            self._another("reset", None)
            self.stands = None
        self._begins()


class Turn:
    """A wish that the world has in hand, or that waits. `event`: a story asks, and not the wearer."""

    def __init__(self, request: str, event: str | None = None):
        self.request, self.event = request, event
        self.attempt, self.state = 1, "waits"           # asked, restoring, begun
        self.lines: list[dict] = []
        self.line = self.landed = 0
        self.closed, self.usable, self.needs, self.stands = False, False, None, set()


class Builds:
    """What the world does about wishes: docs/hosted-play.md, "The turn". `does` is what it would do now, for whoever has its connections."""

    BARE = ("transcript", "think", "note", "say", "error", "prefs", "saves")

    def __init__(self, commit=lambda changes, request, line: (1, 0)):
        """`commit` says of which world, and what its revision is then."""
        self.commit, self.lease = commit, False
        self.turns: list[Turn] = []             # the first is the one whose turn it is
        self.does: list[dict] = []
        self._at = (1, 0)
        self._quiet = 0.0

    def _of(self, request: str) -> Turn | None:
        return next((turn for turn in self.turns if turn.request == request), None)

    def _next(self) -> None:
        if self.turns and self.lease and self.turns[0].state == "waits":
            turn = self.turns[0]
            turn.state = "asked"
            self.does.append({"ask": turn.request, "attempt": turn.attempt})

    def _says(self, turn: Turn, over: str | None = None, code: str | None = None) -> None:
        self._quiet = 0.0
        self.does.append({"played": turn.request, "line": turn.line, "landed": turn.landed, "usable": turn.usable, "over": over, "code": code, "g": self._at[0], "rev": self._at[1]})
        if over is not None:
            self.turns.remove(turn)

    def wish(self, request: str) -> None:
        if self._of(request) is None:
            self.turns.insert(next((i for i, turn in enumerate(self.turns) if self._waits(turn)), len(self.turns)), Turn(request))
            self._next()

    @staticmethod
    def _waits(turn: Turn) -> bool:
        """A story of which nobody has been told yet: whatever the wearer asks for goes first."""
        return turn.event is not None and turn.state == "waits"

    def story(self, request: str, event: str) -> None:
        if len(self.turns) < 8 and all(turn.event is None for turn in self.turns):
            self.turns.append(Turn(request, event))
            self._next()

    def stop(self, request: str) -> None:
        self.turns = [turn for turn in self.turns if not self._waits(turn)]
        turn = self._of(request)
        if turn is None:
            return
        if turn.state == "waits":
            self.turns.remove(turn)
        else:
            self._says(turn, "stopped")
            if turn.state == "begun":
                self.does.append({"restore": request})
        self._told_first = turn.state == "begun"
        if not self._told_first:
            self._next()

    _told_first = False         # the builder is told what stands before anything else is asked of it

    def gone(self) -> None:
        """Whom they were for is not here any more. The builder has forgotten the place as well, and says so to whoever asks it next."""
        self.turns, self.does, self._told_first = [], [], False

    def leased(self, on: bool) -> None:
        self.lease = on
        if on and not self._told_first:
            self._next()

    def answered(self, status: int, code: str | None = None) -> None:
        turn = next(turn for turn in self.turns if turn.state == "asked")
        if status == 200:
            turn.state = "begun"
        elif turn.event is not None:
            self.lease = self.lease and code != "not_now"
            self.turns.remove(turn)
            self._next()
        elif status == 409 and turn.attempt == 1:
            turn.state, turn.attempt = "restoring", 2
            self.does.append({"restore": turn.request})
        elif code == "not_now":
            turn.state, self.lease = "waits", False     # until a lease comes that is newer than this answer
        else:
            self.turns.remove(turn)
            self._next()

    def told(self) -> None:
        """The builder has the place again."""
        self._told_first = False
        for turn in self.turns:
            if turn.state == "restoring":
                turn.state = "waits"
        self._next()

    def comes(self, request: str, stmt: dict) -> None:
        if turn := self._of(request):
            turn.lines.append(stmt)

    def closed(self, request: str) -> None:
        if turn := self._of(request):
            turn.closed = True

    def play(self) -> bool:
        """The next line, if there is one and the world goes."""
        turn = self.turns[0] if self.turns else None
        if turn is None or not self.lease or turn.state != "begun":
            return False
        if turn.line == len(turn.lines):
            if turn.closed:
                self._says(turn, "failed", "broke")
                self._next()
            return turn.closed
        stmt = turn.lines[turn.line]
        turn.line += 1
        op = stmt["op"]
        if op == "done":
            self._says(turn, "done")
            self._next()
        elif op in self.BARE:
            self._says(turn)
        elif op == "ready":
            turn.needs = set(stmt["needs"])
        elif op != "status":
            turn.landed += 1
            turn.stands.add(stmt.get("id"))
            self._at = self.commit([{"c": "put", "statement": stmt}], turn.request, turn.line)
            usable = turn.needs is not None and turn.needs <= turn.stands
            if turn.landed == 1 or usable and not turn.usable:
                turn.usable = usable
                self._says(turn)
        return True

    def passes(self, seconds: float) -> None:
        self._quiet += seconds
        if self.turns and not self._waits(self.turns[0]) and self._quiet >= 10:
            self._says(self.turns[0])

    def again(self) -> None:
        for turn in self.turns:
            if turn.state != "waits":
                self._says(turn)


class App:
    """The connection of the app that has that world."""

    def __init__(self, world: World, port: int, secret: str, authority: str = "a" * 16):
        self.world, self.port, self.secret, self.authority = world, port, secret, authority
        self.e = self.has = 0
        self.state = None
        self.told: list[dict] = []
        self._n = self._renewals = self._moves = self._snapshots = 0
        self.saves = True
        self.participant: str | None = None

    async def open(self) -> App:
        self.line = await connect(f"ws://127.0.0.1:{self.port}/control/world", additional_headers={"X-App-Token": self.secret}, compression=None, ping_interval=None, proxy=None, max_size=None, close_timeout=2)
        self._n = self._renewals = self._moves = 0
        await self.line.send(json.dumps({"k": "hello", "authority": self.authority, "g": self.world.g, "rev": self.world.rev, **({"saves": True} if self.saves else {})}))
        self.hello = json.loads(await asyncio.wait_for(self.line.recv(), 5))
        return self

    async def say(self, said: dict) -> int:
        self._n += 1
        await self.line.send(json.dumps({**said, "e": self.e, "n": self._n}))
        return self._n

    async def renew(self) -> int:
        self._renewals += 1
        await self.line.send(json.dumps({"k": "renew", "e": self.e, "n": self._renewals, "t": self._renewals}))
        return self._renewals

    async def move(self, *things: tuple) -> None:
        self._moves += 1
        await self.line.send(motion(self.e, self.world.g, self._moves, self.world.tick, self.world.rev, *things))

    async def send_commits(self, since: int | None = None) -> None:
        """All that the service may lack."""
        for one in self.world.commits:
            if one["rev"] > (self.has if since is None else since):
                await self.say(one)

    async def hears(self, *kinds: str, seconds: float = 5.0) -> dict | bytes:
        while True:
            said = await asyncio.wait_for(self.line.recv(), seconds)
            if isinstance(said, bytes):
                if "pose" in kinds:
                    return said
                continue
            said = json.loads(said)
            if said["k"] not in ("room", "bye") and said.get("e", self.e) != self.e:
                continue                        # said in another epoch: dropped unread
            self.told.append(said)
            if said["k"] == "room":
                self.e, self.state = said["e"], said["state"]
                left, self.participant = self.participant, said["participant"]
                if left is not None and self.participant != left:
                    self.world, self.has = World(self.world.g + 1), 0           # nothing is left of it for whoever comes next
                    await self.say({"k": "world", "g": self.world.g, "why": "reset"})
            if said["k"] in ("room", "lease"):
                self.has = said["rev"]
                self.world.commits = [one for one in self.world.commits if one["rev"] > self.has]
            if said["k"] in kinds:
                return said

    def put(self, name: str, data: bytes, secret: str | None = None) -> int:
        asked = urllib.request.Request(f"http://127.0.0.1:{self.port}/control/world/snapshot/{name}", data, {"X-App-Token": secret or self.secret}, method="PUT")
        try:
            with urllib.request.build_opener(urllib.request.ProxyHandler({})).open(asked, timeout=5) as answer:
                return answer.status
        except urllib.error.HTTPError as exc:
            return exc.code

    async def puts_down(self, id: str, begun: bool = False) -> bytes:
        """The world as it is now, to be saved."""
        await self.send_commits()
        self.has, data = self.world.rev, self.world.snapshot()
        self._snapshots += 1
        name = f"{self._snapshots:016x}"
        assert await asyncio.to_thread(self.put, name, data) == 204
        await self.say({"k": "saving", "id": id, "g": self.world.g, "rev": self.world.rev, "tick": self.world.tick, "snapshot": name, "begun": begun})
        return data

    def fetch(self, id: str) -> tuple[int, bytes]:
        asked = urllib.request.Request(f"http://127.0.0.1:{self.port}/control/world/snapshot/{id}", headers={"X-App-Token": self.secret})
        try:
            with urllib.request.build_opener(urllib.request.ProxyHandler({})).open(asked, timeout=5) as answer:
                return answer.status, answer.read()
        except urllib.error.HTTPError as exc:
            return exc.code, b""

    async def loads(self, said: dict) -> None:
        """What was brought takes the place of what there is."""
        status, data = await asyncio.to_thread(self.fetch, said["id"])
        assert status == 200 and len(data) == said["bytes"] and hashlib.sha256(data).hexdigest() == said["sha256"]
        now = [thing for line in data.splitlines()[1:] if (stmt := json.loads(line)).get("k") == "now" for thing in stmt["list"]]
        self.world = World(self.world.g + 1, 0, {thing["i"]: {key: value for key, value in thing.items() if key not in ("i", "as")} | {"held": None} for thing in now})
        self.has = 0
        await self.say({"k": "world", "g": self.world.g, "why": "load", "id": said["id"], "request": said["request"]})

    async def stands(self) -> None:
        """Does what `prepare` asks for."""
        await self.prepares(await self.hears("prepare"))

    async def prepares(self, said: dict) -> None:
        self.world.holding(said["holding"])
        sent = self.has
        await self.send_commits()
        self.has = max(sent, self.world.rev)
        name = None
        if said["snapshot"]:
            self._snapshots += 1
            name = f"{self._snapshots:016x}"
            assert await asyncio.to_thread(self.put, name, self.world.snapshot()) == 204
        await self.say({"k": "ready", "g": self.world.g, "rev": self.world.rev, "tick": self.world.tick, "snapshot": name})


def motion(e: int, g: int, n: int, tick: int, rev: int, *things: tuple, speed: int = 1000) -> bytes:
    """docs/hosted-play.md, `motion`. A thing is (i, place, rotation, speed in m/s, what it does)."""
    out = struct.pack("<BBH5IHH", 2, 1, len(things), e, g, n, tick, rev, speed, 0)
    for i, at, turn, v, does in things:
        out += struct.pack("<I3f4h3hH", i, *at, *(round(each * 32767) for each in turn), *(round(each * 100) for each in v), does)
    return out
