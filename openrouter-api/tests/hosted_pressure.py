"""Repeatable pressure on the hosted protocol (#314). Run with PYTHONPATH=. python tests/hosted_pressure.py.

The peers use real loopback connections. At the service's carrier boundary, each direction delivers
messages in order after a seeded one-way delay. A simulated loss adds a retry round trip. The small
flight window makes backpressure visible without changing system networking or dropping TCP messages.
"""

from __future__ import annotations

import argparse
import asyncio
import hashlib
import json
import math
import random
from itertools import zip_longest
from pathlib import Path
from tempfile import TemporaryDirectory
from time import perf_counter
from typing import NamedTuple

from headset import Replica, Wearer, asks
from hosting import Mac, settles
from imagine.hosted import MOST_WAITING_BYTES, SNAPSHOTS
from imagine.room import Clock
from macworld import World


class Profile(NamedTuple):
    delay_ms: int
    jitter_ms: int
    loss_percent: int
    disconnect: bool = False


PROFILES = {
    "local": Profile(0, 0, 0),
    "typical": Profile(20, 4, 0),
    "degraded": Profile(75, 15, 2),
    "poor": Profile(150, 30, 5),
    "interrupted": Profile(75, 15, 2, True),
}
SEED, FLIGHT = 314, 4
HAND = {"hand": "r", "at": [0, 1, 0, 0, 0, 0, 1], "in": 0, "jump": 0}
BALL = 1007


class Hop:
    """A single direction's bounded, ordered window of messages in flight."""

    def __init__(self, profile: Profile, seed: int):
        self.profile, self.random = profile, random.Random(seed)
        self.pending = asyncio.Queue(FLIGHT)
        self.last_at = 0.0
        self.retries = 0

    async def offer(self, message: dict) -> None:
        delay, jitter, loss, _ = self.profile
        if message["type"] in ("websocket.receive", "websocket.send"):
            delay += self.random.randint(-jitter, jitter)
            if self.random.randrange(100) < loss:
                self.retries += 1
                delay += 2 * self.profile.delay_ms
        self.last_at = max(self.last_at, perf_counter() + delay / 1000)
        await self.pending.put((self.last_at, message))

    async def take(self) -> dict:
        at, message = await self.pending.get()
        wait = at - perf_counter()
        if wait > 0:
            await asyncio.sleep(wait)
        return message


class Pressure:
    def __init__(self, mac: Mac, profile: Profile, seed: int):
        self.hosting = mac.hosting
        self.profile, self.seed = profile, seed
        self.hops: list[tuple[Hop, Hop]] = []
        self.links: set[asyncio.Task] = set()
        self.peaks: dict[str, dict] = {"to_headset": {}, "to_world": {}}
        self.room_states: set[tuple[str, str | None]] = set()
        self.snapshot_waiting, self.send_snapshot = asyncio.Event(), asyncio.Event()
        self.original_talk = self.hosting._talk
        self.original_fetch = self.hosting._fetched
        self.hosting._talk = self.talk
        self.hosting._fetched = self.fetch

    async def talk(self, end, receive, send, hear) -> None:
        task = asyncio.current_task()
        self.links.add(task)
        try:
            await self.delayed_talk(end, receive, send, hear)
        finally:
            self.links.discard(task)

    async def delayed_talk(self, end, receive, send, hear) -> None:
        if end.door is not self.hosting.headset_door or self.profile.delay_ms == 0:
            return await self.original_talk(end, receive, send, hear)
        first_seed = self.seed + 2 * len(self.hops)
        up, down = Hop(self.profile, first_seed), Hop(self.profile, first_seed + 1)
        self.hops.append((up, down))

        async def incoming():
            while True:
                message = await receive()
                await up.offer(message)
                if message["type"] == "websocket.disconnect":
                    return

        async def outgoing():
            while True:
                message = await down.take()
                await send(message)
                if message["type"] == "websocket.close":
                    return

        tasks = [asyncio.create_task(incoming()), asyncio.create_task(outgoing())]
        try:
            await self.original_talk(end, up.take, down.offer, hear)
            if end.line.ending:
                await asyncio.wait(tasks[1:], timeout=1)
        finally:
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)

    async def fetch(self, scope, receive, send) -> None:
        async def held(message):
            if scope["path"].startswith(SNAPSHOTS) and message["type"] == "http.response.body" and message.get("body"):
                self.snapshot_waiting.set()
                await self.send_snapshot.wait()
            await send(message)

        await self.original_fetch(scope, receive, held)

    async def samples(self) -> None:
        next_look = 0.0
        while True:
            if perf_counter() >= next_look:
                self.hosting.look()
                next_look = perf_counter() + 0.1
            self.room_states.add((self.hosting.room.state, self.hosting.room.why))
            for direction, end in (("to_headset", self.hosting.room.conn), ("to_world", self.hosting.world)):
                if end is not None:
                    peak = self.peaks[direction]
                    for name, value in end.line.pressure().items():
                        peak[name] = max(value, peak.get(name, 0))
            await asyncio.sleep(0.005)


async def enter(mac: Mac, app, wearer: Wearer, pressure: Pressure) -> int:
    """Fetch the real snapshot, with its HTTP response held while the lobby still receives beats."""
    await wearer.beat()
    await wearer.pose()
    await wearer.say("enter", g=0, rev=0, holding=wearer.held)
    await app.stands()
    snapshot = await wearer.hears("snapshot")
    pending = asyncio.create_task(asks(mac.hosting.headset_door.port, "GET", SNAPSHOTS + snapshot["id"], wearer.passes))
    try:
        await asyncio.wait_for(pressure.snapshot_waiting.wait(), timeout=3)
        for _ in range(2):
            await wearer.beat()
            reply = await wearer.hears("beat")
            assert reply["state"] == "connected" and not pending.done()
        # A game action has no effect while the snapshot is still in flight.
        await wearer.say("act", g=1, a=1, do="grab", rev=snapshot["rev"], t=0, i=BALL, **HAND)
        assert (await wearer.hears("outcome"))["code"] == "not_now"
        assert app.world.score == 0 and app.world.things[BALL]["held"] is None
        pressure.send_snapshot.set()
        status, data = await pending
    finally:
        if not pending.done():
            pending.cancel()
            await asyncio.gather(pending, return_exceptions=True)
    assert status == 200 and len(data) == snapshot["bytes"] and hashlib.sha256(data).hexdigest() == snapshot["sha256"]
    state = json.loads(data.splitlines()[1])
    things = {str(item["i"]): {name: item[name] for name in ("at", "held")} for item in state["list"]}
    wearer.replica = Replica(snapshot["g"], snapshot["rev"], things)
    await wearer.say("applied", g=snapshot["g"], rev=snapshot["rev"])
    assert (await wearer.hears("room"))["state"] == "active"
    return len(data)


async def scenery(app) -> None:
    """Burst of ordered detail mixed with replaceable motion, while an action waits."""
    world = app.world
    for batch in range(18):
        changes = []
        for index in range(36):
            instance = 10_000 + 36 * batch + index
            position = [batch, 1, index]
            world.things[instance] = {"at": position, "held": None}
            changes.append({"c": "set", "i": instance, "at": position, "held": None, "detail": "雪" * 180})
        world.commit(changes)
        await app.say(world.commits[-1])
        await app.move((BALL, [0, 1, 0], [0, 0, 0, 1], [0, 0, 0], 0))


async def presence(wearer: Wearer) -> None:
    while True:
        await wearer.beat()
        await wearer.pose()
        await asyncio.sleep(1)


async def presses(app, wearer: Wearer, do: str, feedback: list[str], *, dense=False, score=False, interrupt=False):
    started = perf_counter()
    # The local reaction records the input immediately. It never decides ball ownership or score.
    feedback.append(do)
    local_ms = (perf_counter() - started) * 1000
    action = await wearer.act(do, i=BALL, **HAND, v=[0, 0, 0])
    if dense:
        await scenery(app)
    came = await app.hears("act")
    assert came["a"] == action
    result = app.world.act(came)
    assert result["code"] == "done"
    await app.say(app.world.commits[-1])
    if score:
        app.world.goal()
        await app.say(app.world.commits[-1])
    wearer.held["r"] = BALL if do == "grab" else None
    if interrupt:
        return action, local_ms, started
    await app.say(result)
    response = await wearer.hears("outcome", seconds=6)
    assert response["a"] == action and response["code"] == "done" and wearer.replica.rev >= response["rev"]
    assert wearer.replica.things[str(BALL)]["held"] == app.world.things[BALL]["held"]
    return action, local_ms, (perf_counter() - started) * 1000


async def reconnect(mac: Mac, app, wearer: Wearer, action: int) -> Wearer:
    wearer.line.transport.abort()
    assert (await app.hears("room"))["state"] == "suspended"
    await asyncio.sleep(0.25)
    knocks = await mac.knocks()
    admitted = await knocks.asks("device", **{name: wearer.admitted[name] for name in ("device", "secret")})
    assert admitted["participant"] == wearer.admitted["participant"]
    back = Wearer(knocks.line, admitted, before=wearer)
    await asyncio.gather(app.stands(), back.enters())
    await back.asks_after(action)
    cached = app.world.act(await app.hears("act"))
    assert cached["again"] and cached["code"] == "done"
    await app.say(cached)
    assert (await back.hears("outcome"))["rev"] == cached["rev"]
    return back


def percentiles(values: list[float]) -> dict[str, float]:
    ordered = sorted(values)
    return {f"p{percent}": round(ordered[math.ceil(percent / 100 * len(ordered)) - 1], 2) for percent in (50, 95, 99)}


async def exercise(folder: Path, profile: Profile, seed: int) -> dict:
    mac = await Mac(folder, pairs=True, clock=Clock()).open()
    pressure = Pressure(mac, profile, seed)
    watcher = asyncio.create_task(pressure.samples())
    pulse = None
    try:
        props = {each: {"at": [4, 1, each % 40], "asset": "crate"} for each in range(2000, 2640)}
        world = World(1, 1, {BALL: {"at": [0, 1, 0]}, 1006: {"at": [2, 1, 0]}, **props})
        app = await mac.app(world)
        wearer = await mac.paired()
        snapshot_bytes = await enter(mac, app, wearer, pressure)
        pulse = asyncio.create_task(presence(wearer))
        feedback, accepted, local, confirmed = [], [], [], []
        reconnect_ms = None
        for turn in range(6):
            do = "grab" if turn % 2 == 0 else "release"
            cut = profile.disconnect and turn == 1
            action, reaction_ms, confirmation = await presses(app, wearer, do, feedback, dense=turn == 0, score=turn == 1, interrupt=cut)
            if cut:
                pulse.cancel()
                await asyncio.gather(pulse, return_exceptions=True)
                offline = perf_counter()
                wearer = await reconnect(mac, app, wearer, action)
                reconnect_ms = round((perf_counter() - offline) * 1000, 2)
                confirmation = (perf_counter() - confirmation) * 1000
                pulse = asyncio.create_task(presence(wearer))
            accepted.append(action)
            local.append(reaction_ms)
            confirmed.append(confirmation)

        assert feedback == ["grab", "release"] * 3 and accepted == list(range(1, 7)) and world._last == 6
        divergent = next((expected or applied for expected, applied in zip_longest(range(2, world.rev + 1), wearer.replica.applied) if expected != applied), None)
        assert divergent is None, f"First divergent revision: {divergent}"
        await wearer.beat()
        while (beat := await wearer.hears("beat"))["e"] != wearer.e:
            pass
        assert beat["state"] == "active"
        expected = {str(index): (item["at"], item["held"]) for index, item in world.things.items()}
        actual = {index: (item["at"], item["held"]) for index, item in wearer.replica.things.items()}
        assert (world.rev, world.score, expected) == (wearer.replica.rev, wearer.replica.game["vars"]["score"], actual)
        assert world.score == 1 and world.things[BALL]["held"] is None and mac.room.state == "active"
        assert pressure.peaks["to_headset"]["ordered_bytes"] <= MOST_WAITING_BYTES
        assert ("suspended", "silent") not in pressure.room_states
        return {
            "seed": seed, "carrier": "spare" if mac.spare else "websocket", "one_way_ms": profile.delay_ms, "jitter_ms": profile.jitter_ms, "loss_percent": profile.loss_percent,
            "flight_messages": FLIGHT, "simulated_retries": {"up": sum(up.retries for up, _ in pressure.hops), "down": sum(down.retries for _, down in pressure.hops)},
            "snapshot_bytes": snapshot_bytes, "queue_peaks": pressure.peaks, "accepted_actions": accepted, "revision": world.rev, "score": world.score, "ball_owner": None,
            "synthetic_input_callback_ms": percentiles(local), "confirmation_ms": percentiles(confirmed), "reconnect_ms": reconnect_ms, "first_divergent_revision": divergent,
        }
    finally:
        tasks = [task for task in (pulse, watcher) if task is not None]
        for task in tasks:
            task.cancel()
        await asyncio.gather(*tasks, return_exceptions=True)
        await mac.close()
        await settles(lambda: not pressure.links, "simulated peers left a connection open")
        mac.hosting.traces.close()


def run(folder: Path, name: str, seed: int = SEED) -> dict:
    return asyncio.run(asyncio.wait_for(exercise(folder, PROFILES[name], seed), timeout=20))


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--profile", choices=PROFILES, help="Run only this profile. By default run all five.")
    parser.add_argument("--seed", type=int, default=SEED)
    args = parser.parse_args()
    with TemporaryDirectory(prefix="imaginevr-pressure-") as output:
        reports = {name: run(Path(output) / name, name, args.seed) for name in ([args.profile] if args.profile else PROFILES)}
    print(json.dumps(reports, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
