"""How long the logs of a hosted game are, and whether Review counts the same from them as from all that was told (#323).

The traffic is that of the endurance harness (hosted_endurance.py), against a real loopback Hosting with a made-up headset and Mac world,
on a clock that is moved on a quarter of a second at a time, so half an hour takes a minute or so. The service's trace is the one that it
writes. The made-up peers write none, so their lines are made here from what they send and hear, as docs/hosted-play.md says they do, and
kept by the same Keeper. All that each of the three was told is also written out in the old way, every line, and Review is asked about both.

    PYTHONPATH=openrouter-api:openrouter-api/tests python3 openrouter-api/tests/hosted_log_size.py [--seconds 1800]

Calm: a commit and a motion four times a second, a grab and a let-go every 5 s, nothing goes wrong. Bad: besides, every minute the headset
loses its line, every 20 s a grab is refused four times over, every 30 s a second is slow, and at each third minute the world is begun again.
"""

from __future__ import annotations

import argparse
import asyncio
import datetime
import json
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
for each in (HERE, HERE.parent):
    if str(each) not in sys.path:
        sys.path.insert(0, str(each))

from hosted_endurance import HAND, _drain, _plays, _reconnect, _reset_and_enter  # noqa: E402
from hosting import Mac, Moved  # noqa: E402
from imagine import keep, review  # noqa: E402
from macworld import World  # noqa: E402

STEP = 0.25
EPOCH_MS = 1_797_760_800_000


def line(game: str, role: str, process: str, at: float, event: str, details: dict, category: str, **about) -> dict:
    return {"schema_version": 2, "build_id": "size-test", "session_id": game, "device_role": role, "process_id": process, "sequence": 0, "event_id": "",
            "timestamp_utc": datetime.datetime.fromtimestamp((EPOCH_MS + at) / 1000, datetime.UTC).isoformat(timespec="milliseconds").replace("+00:00", "Z"),
            "monotonic_ms": at, "epoch": 1, **about, "category": category, "event": event, "severity": "warning" if details.get("code") not in (None, "done") else "info", "details": details}


def numbered(lines: list[dict], version: int) -> str:
    return "".join(json.dumps({**each, "schema_version": version, "sequence": n, "event_id": f"{each['session_id']}-{each['process_id']}-{n}"}, separators=(",", ":")) + "\n"
                   for n, each in enumerate(lines, 1))


class Peer:
    """A headset or a world: what it is told to its writer, and what that writes."""

    def __init__(self, role: str, process: str, clock, service: str):
        self.role, self.process, self.clock, self.service = role, process, clock, service
        self.keeper, self.told, self.written = keep.Keeper(), [], []
        self.game = None

    def at(self) -> float:
        return round(self.clock.now() * 1000, 1)

    def tells(self, event: str, details: dict, category: str, **about) -> None:
        each = line(self.game, self.role, self.process, self.at(), event, details, category, **about)
        self.told.append(each)
        self.written += self.keeper.takes(each)

    def second(self, **more) -> None:
        self.tells("clock", {"low_ms": 0.0, "high_ms": 4.0, "to": self.service}, "clock")
        told = {"frames": 72, "slow_frames": 0, "waited_ms": 2.0, "late_ms": 1.0, **more} if self.role == "headset" else {"commits": 4, "acts": 0, "late_ms": 1.0, **more}
        self.tells("sample", told, "health")
        self.written += self.keeper.tick(self.at())


async def played(data: Path, seconds: float, bad: bool) -> tuple[str, list[Peer], list[dict]]:
    """The game, played. The peers, and all that the service's writer was told."""
    clock = Moved()
    served: list[dict] = []
    takes = keep.Keeper.takes
    theirs: set[int] = set()

    def heard(keeper, each):
        if id(keeper) not in theirs:
            served.append(each)
        return takes(keeper, each)
    keep.Keeper.takes = heard
    mac = await Mac(data, pairs=True, clock=clock).open()
    try:
        app = await mac.app(World(1, 0, {1007: {"at": [0, 1, 0], "held": None}}))
        wearer = await mac.paired()
        creds = {name: wearer.admitted[name] for name in ("device", "secret")}
        game, service = mac.hosting.room.trace, mac.hosting.traces._process
        headset, host = Peer("headset", "a" * 16, clock, service), Peer("host", "b" * 16, clock, service)
        peers = [headset, host]
        for peer in peers:
            theirs.add(id(peer.keeper))
            peer.game = game
        await asyncio.gather(app.stands(), wearer.enters())
        headset.tells("link", {"what": "open"}, "session")
        action, generation = 0, 1

        def told_to_keep(seen: list[dict], peer: Peer) -> None:
            if any(said.get("k") == "keep" for said in seen):
                peer.written += peer.keeper.keep(peer.at())

        async def takes_and_lets_go(refused: bool = False) -> None:
            nonlocal action
            for do, more in (("grab", {}), ("release", {"v": [0, 0, 0]})):
                for _ in range(4 if refused else 1):
                    action += 1
                    await wearer.act(do, i=1007, **HAND, **more)
                    headset.tells("input", {"do": do}, "action", action=action)
                    outcome = app.world.act(await app.hears("act"))
                    if refused:
                        outcome = {**outcome, "code": "too_far", "rev": None}
                    host.tells("acted", {"do": do, "code": outcome["code"]}, "action", action=action)
                    await app.send_commits()
                    await app.say(outcome)
                    await wearer.hears("outcome")
                    headset.tells("confirmed", {"do": do, "code": outcome["code"]}, "action", action=action)
                if refused:
                    return

        for step in range(1, int(seconds / STEP) + 1):
            for part in (0.1, 0.1):         # the Mac's service looks at its clock ten times a second, and takes a longer pause for lateness
                clock.by(part)
                mac.hosting.look()
            clock.by(STEP - 0.2)
            if bad and step * STEP % 30 == 0:
                clock.by(0.3)
            await _plays(app, wearer)
            host.tells("committed", {"changes": 2, "bytes": 90}, "world", world_generation=generation, revision=app.world.rev)
            await app.renew()
            mac.hosting.look()
            told_to_keep(await _drain(wearer), headset)
            told_to_keep(await _drain(app), host)
            headset.tells("applied", {"changes": 2, "bytes": 90}, "world", world_generation=generation, revision=wearer.replica.rev)
            wearer.replica.applied.clear()
            app.told.clear()
            at = step * STEP
            if at % 5 == 0:
                await takes_and_lets_go()
                wearer.acts.clear()
            if at % 1 == 0:
                slow = bad and at % 30 == 0
                headset.second(**({"slow_frames": 20} if slow else {}))
                host.second(**({"late_ms": 180.0} if slow else {}))
            if bad and at % 20 == 0:
                await takes_and_lets_go(refused=True)
                wearer.acts.clear()
            if bad and at % 60 == 0:
                headset.tells("link", {"what": "closed"}, "session")
                wearer = await _reconnect(mac, app, wearer, creds)
                headset.tells("link", {"what": "open"}, "session")
                if at % 180 == 0:
                    generation += 1
                    await _reset_and_enter(mac, app, wearer, generation)
        for peer in peers:
            peer.written += peer.keeper.close(peer.at())
    finally:
        await mac.close()
        mac.hosting.traces.close()
        keep.Keeper.takes = takes
    return game, peers, served


def measured(seconds: float, bad: bool) -> dict:
    """Lines and bytes, the new way and the old, and Review's figures of both."""
    with tempfile.TemporaryDirectory(prefix="imagine-logsize-") as tmp:
        new, old = Path(tmp) / "new", Path(tmp) / "old"
        game, peers, served = asyncio.run(played(new, seconds, bad))
        (old / "trace").mkdir(parents=True)
        sizes: dict = {"new": {}, "old": {}}
        [service] = (new / "trace").glob("trace-*-service-*.ndjson")
        written = service.read_text()
        files = {"service": (written, numbered(served, 1), service.name)}
        for peer in peers:
            name = f"trace-{game}-{peer.role}-{peer.process}.ndjson"
            files[peer.role] = (numbered(peer.written, 2), numbered(peer.told, 1), name)
            (new / "trace" / name).write_text(files[peer.role][0])
        for role, (now, before, name) in files.items():
            (old / "trace" / name).write_text(before)
            for way, text in (("new", now), ("old", before)):
                sizes[way][role] = {"lines": text.count("\n"), "bytes": len(text)}
        figures = {"new": review.overview(new, game), "old": review.overview(old, game)}
        return {"seconds": seconds, "bad": bad, "sizes": sizes, "figures": figures}


def different(figures: dict) -> list[str]:
    return sorted(name for name in figures["new"] if figures["new"][name] != figures["old"][name])


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--seconds", type=float, default=1800.0)
    args = parser.parse_args()
    for bad in (False, True):
        found = measured(args.seconds, bad)
        print(f"{'bad' if bad else 'calm'}, {args.seconds:.0f} s")
        for way, roles in found["sizes"].items():
            print(f"  {way}: " + ", ".join(f"{role} {one['lines']} lines {one['bytes'] / 1000:.0f} KB" for role, one in roles.items())
                  + f"; all {sum(one['lines'] for one in roles.values())} lines {sum(one['bytes'] for one in roles.values()) / 1000:.0f} KB")
        for name in different(found["figures"]):
            print(f"  differs: {name}\n    old {json.dumps(found['figures']['old'][name])}\n    new {json.dumps(found['figures']['new'][name])}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
