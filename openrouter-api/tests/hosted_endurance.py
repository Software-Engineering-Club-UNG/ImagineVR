"""Repeatable hosted endurance test harness (#317).

Exercises a real loopback Hosting service + simulated Quest wearer + simulated Mac world across:
- >= 3 world generations
- >= 2 reconnects (suspended -> recovering -> active)
- late save acknowledgment from an older generation (#300)
- Watch grant, independent revoke, and stale grant rejection (#286)
- idempotent feedback marker submission (#308)
- redacted diagnostic ZIP export + manifest verification + cleanup (#309)
- full Hosting restart over the same data directory
- while it waits, four times a second: a commit and a motion from the world, which the headset takes; once a round a grab and a let-go
- memory: what Python holds (tracemalloc, garbage collected first) is read after every round, and the run fails if in its second half
  it grew by more than MOST_GROWTH a round (not judged in under JUDGED rounds)

What it does not exercise: no wish and no build (no builder, no model, no speech), so nothing of a turn, its costs or research; no
world is fetched or brought back by the headset; nothing goes by the spare carrier unless IMAGINE_TEST_SPARE is set; no real app,
no Unity, no Wi-Fi. The memory is that of this one process, both made-up peers included, not what the system says the service takes.

Run a full 30-minute endurance pass with:
    PYTHONPATH=openrouter-api:openrouter-api/tests python3 openrouter-api/tests/hosted_endurance.py --duration-seconds 1800
"""

from __future__ import annotations

import argparse
import asyncio
import gc
import hashlib
import json
import sys
import tempfile
import tracemalloc
import zipfile
from pathlib import Path
from time import monotonic

HERE = Path(__file__).resolve().parent
SERVER = HERE.parent
if str(SERVER) not in sys.path:
    sys.path.insert(0, str(SERVER))
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))

from headset import Wearer  # noqa: E402
from hosting import Mac  # noqa: E402
from imagine import exporter, hosted  # noqa: E402
from imagine.room import Clock  # noqa: E402
from macworld import World, motion  # noqa: E402

MOST_GROWTH = 50_000        # bytes a round: 1.5 MB in half an hour of rounds a minute long
JUDGED = 8                  # so many rounds, before anything is said of growth
HAND = {"hand": "r", "at": [0, 1, 0, 0, 0, 0, 1]}
_leaked: list[bytes] = []   # `inject="leak"`


def _memory() -> int:
    gc.collect()
    return tracemalloc.get_traced_memory()[0]



async def _drain(peer) -> list[dict]:
    """Read any queued control messages without blocking so long soak loops mirror real peers."""
    seen: list[dict] = []
    while True:
        try:
            raw = await asyncio.wait_for(peer.line.recv(), 0.005)
        except TimeoutError:
            return seen
        if isinstance(raw, bytes):
            continue
        said = json.loads(raw)
        if said.get("k") == "bye":
            seen.append(said)
            raise RuntimeError(f"peer received bye: {said}")
        if said.get("k") == "room" and hasattr(peer, "state"):
            peer.state = said["state"]
            if hasattr(peer, "e") and said.get("e") != peer.e:
                peer.e = said["e"]
                if "pass" in said and hasattr(peer, "passes"):
                    peer.passes = said["pass"]
                if hasattr(peer, "_n"):
                    peer._n = 0
        if said.get("k") == "commit" and hasattr(peer, "replica"):
            peer.replica.comes(said)
        if said.get("k") in ("room", "lease") and hasattr(peer, "has"):      # as `App.hears` does: what S has is not kept
            peer.has = said["rev"]
            peer.world.commits = [one for one in peer.world.commits if one["rev"] > peer.has]
        seen.append(said)


async def _plays(app, wearer: Wearer) -> None:
    """What goes on all the time: something counts in the world, and something moves."""
    app.world.goal()
    await app.say(app.world.commits[-1])
    await app.move((1007, [0, 1, 0], [0, 0, 0, 1], [0, 0, 0], 0))
    await wearer.beat()
    await wearer.pose()


async def _takes(app, wearer: Wearer) -> str:
    """A grab and a let-go, by way of the world."""
    codes = []
    for do, more in (("grab", {}), ("release", {"v": [0, 0, 0]})):
        await wearer.act(do, i=1007, **HAND, **more)
        outcome = app.world.act(await app.hears("act"))
        codes.append(outcome["code"])
        await app.send_commits()
        await app.say(outcome)
        await wearer.hears("outcome")
    return " ".join(codes)


async def _wait_room(peer, state: str) -> dict:
    while (msg := await peer.hears("room"))["state"] != state:
        pass
    return msg


async def _reset_and_enter(mac: Mac, app, wearer: Wearer, g: int) -> None:
    app.world.g, app.world.rev, app.has = g, 0, 0
    app.world.commits.clear()           # of the world that was
    await app.say({"k": "world", "g": g, "why": "reset"})
    mac.hosting.flush()
    await _wait_room(wearer, "recovering")
    await asyncio.gather(app.stands(), wearer.enters())
    assert mac.hosting.room.state == "active", f"expected active after reset to g={g}, got {mac.hosting.room.state}"


async def _reconnect(mac: Mac, app, wearer: Wearer, creds: dict[str, str]) -> Wearer:
    wearer.line.transport.abort()
    mac.ends.remove(wearer.line)        # `Mac` keeps every line to shut it at the end, and each keeps its TLS buffer alive
    await _wait_room(app, "suspended")
    await asyncio.sleep(0.1)
    knocks = await mac.knocks()
    admitted = await knocks.asks("device", **creds)
    back = Wearer(knocks.line, admitted, before=wearer)
    await asyncio.gather(app.stands(), back.enters())
    return back


async def _run_cycle(data_dir: Path, *, duration_seconds: float, cycle_every: float, inject: str | None) -> dict:
    tracemalloc.start()
    start = monotonic()
    summary: dict = {
        "duration_seconds": duration_seconds,
        "cycle_every": cycle_every,
        "generations": 0,
        "reconnects": 0,
        "late_save_rejected": False,
        "watch_revoked_and_stale_rejected": False,
        "feedback_markers": 0,
        "export_verified": False,
        "restarted": False,
        "divergences": [],
        "cycles": 0,
        "soak_rounds": 0,
        "cycle_samples": [],
        "memory_after_warmup_bytes": 0,
        "memory_end_bytes": 0,
        "memory_growth_per_round_bytes": None,
        "commits": 0,
        "actions": 0,
    }

    mac = await Mac(data_dir, pairs=True, clock=Clock()).open()
    trace_id = None
    try:
        app = await mac.app(World(1, 0, {1007: {"at": [0, 1, 0], "held": None}}))
        wearer = await mac.paired()
        creds = {k: wearer.admitted[k] for k in ("device", "secret")}
        trace_id = mac.hosting.room.trace
        assert trace_id is not None

        # Warmup: enter gen 1, score once.
        await asyncio.gather(app.stands(), wearer.enters())
        summary["generations"] = 1
        app.world.goal()
        await app.say(app.world.commits[-1])
        if inject == "duplicate_reward":
            app.world.goal()
            await app.say(app.world.commits[-1])
        if app.world.score != 1:
            summary["divergences"].append({"step": "warmup_score", "expected": 1, "got": app.world.score})

        # Watch starts Host-only, grants v1, revokes, and rejects stale v1 packet.
        assert mac.hosting.watch.state["watch"] is False
        await wearer.say("watch", watch=True, help=True, mischief=False)
        ws = await wearer.hears("watch_state")
        assert ws["watch"] is True and ws["help"] is True
        v1 = ws["version"]
        await wearer.say("watch", watch=False, help=True, mischief=True)
        ws_off = await wearer.hears("watch_state")
        assert ws_off["watch"] is False and ws_off["help"] is False and ws_off["mischief"] is False
        ok, code = mac.hosting.watch.allows_action(
            category="help", trace=trace_id, epoch=mac.hosting.room.e, g=app.world.g,
            version=v1, event_id="stale-1", expires_ms=10_000, now_ms=1_000,
        )
        summary["watch_revoked_and_stale_rejected"] = (not ok and code in ("watch_off", "stale_grant"))

        # Reconnect #1 (drop headset line, rejoin same seat).
        wearer = await _reconnect(mac, app, wearer, creds)
        summary["reconnects"] += 1

        # Request save A on gen 1, delay ack until gen 2 has saved (#300).
        save_a = "111111111111111a"
        sha_a = hashlib.sha256(b"gen1-snapshot").hexdigest()
        mac.hosting.keeping.save(save_a, app.world.g)
        mac.hosting.keeping.put_down(save_a, mac.hosting.room.e, 1, 1, 1, False, hosted.Snapshot(save_a, b"gen1-snapshot", sha_a, 1, 1, 1))
        mac.hosting.flush()

        # Generation 2 (world replacement).
        await _reset_and_enter(mac, app, wearer, 2)
        summary["generations"] += 1

        save_b = "222222222222222b"
        sha_b = hashlib.sha256(b"gen2-snapshot").hexdigest()
        mac.hosting.keeping.save(save_b, 2)
        mac.hosting.keeping.put_down(save_b, mac.hosting.room.e, 2, 0, 0, False, hosted.Snapshot(save_b, b"gen2-snapshot", sha_b, 2, 0, 0))
        if inject != "missing_checkpoint":
            mac.hosting.keeping.saved(save_b, 2, 0, sha_b, None)
        mac.hosting.flush()
        safe_before = mac.hosting.keeping.status()
        if inject == "missing_checkpoint" and safe_before.get("state") != "saved":
            summary["divergences"].append({"step": "checkpoint_b", "expected": "saved", "got": safe_before.get("state")})

        # Late ack for save A (gen 1) must NOT overwrite gen 2 safe pointer.
        mac.hosting.keeping.saved(save_a, 1, 1, sha_a, None)
        mac.hosting.flush()
        safe_after = mac.hosting.keeping.status()
        summary["late_save_rejected"] = (safe_after.get("g") == safe_before.get("g") and safe_after.get("rev") == safe_before.get("rev"))

        # Reconnect #2 and generation 3.
        wearer = await _reconnect(mac, app, wearer, creds)
        summary["reconnects"] += 1

        await _reset_and_enter(mac, app, wearer, 3)
        summary["generations"] += 1

        # Feedback marker (idempotent retry -> exactly 1 stored marker, zero world change).
        rev_before_fb = app.world.rev
        mac.hosting.record_feedback({"event_id": "endure-fb-1", "category": "performance", "note": "steady"}, source="headset", trace=trace_id, default_rev=rev_before_fb)
        mac.hosting.record_feedback({"event_id": "endure-fb-1", "category": "performance", "note": "steady"}, source="headset", trace=trace_id, default_rev=rev_before_fb)
        summary["feedback_markers"] = len(mac.hosting.markers.list(trace_id))
        assert app.world.rev == rev_before_fb

        summary["memory_after_warmup_bytes"] = _memory()
        last_soak = monotonic()
        next_gen = 4
        while True:
            summary["cycles"] += 1
            await _plays(app, wearer)
            summary["commits"] += 1
            await app.renew()
            mac.hosting.look()
            await _drain(wearer)
            await _drain(app)
            now = monotonic()
            if cycle_every > 0 and duration_seconds > 0 and now - last_soak >= cycle_every:
                last_soak = now
                summary["soak_rounds"] += 1
                # The headset has all that the world has said, and can take something and let it go.
                for _ in range(500):
                    if wearer.replica.rev == app.world.rev:
                        break
                    await _drain(wearer)
                if wearer.replica.rev != app.world.rev or wearer.replica.game.get("vars", {}).get("score") != app.world.score:
                    summary["divergences"].append({"step": f"soak_replica_{summary['soak_rounds']}", "headset": wearer.replica.rev, "world": app.world.rev})
                if (took := await _takes(app, wearer)) != "done done":
                    summary["divergences"].append({"step": f"soak_take_{summary['soak_rounds']}", "got": took})
                summary["actions"] += 2
                wearer.acts.clear()
                await wearer.say("watch", watch=True, help=True, mischief=False)
                ws = await wearer.hears("watch_state")
                v_cur = ws["version"]
                await wearer.say("watch", watch=False, help=True, mischief=True)
                await wearer.hears("watch_state")
                ok, code = mac.hosting.watch.allows_action(
                    category="help", trace=trace_id, epoch=mac.hosting.room.e, g=app.world.g,
                    version=v_cur, event_id=f"soak-stale-{summary['soak_rounds']}", expires_ms=10_000, now_ms=1_000,
                )
                if ok or code not in ("watch_off", "stale_grant"):
                    summary["divergences"].append({"step": f"soak_watch_{summary['soak_rounds']}", "got": (ok, code)})

                save_old = f"{summary['soak_rounds']:015x}a"
                old_g = app.world.g
                sha_old = hashlib.sha256(f"old-{next_gen}".encode()).hexdigest()
                mac.hosting.keeping.save(save_old, old_g)
                mac.hosting.keeping.put_down(save_old, mac.hosting.room.e, old_g, 0, 0, False, hosted.Snapshot(save_old, f"old-{next_gen}".encode(), sha_old, old_g, 0, 0))
                mac.hosting.flush()

                wearer = await _reconnect(mac, app, wearer, creds)
                summary["reconnects"] += 1

                await _reset_and_enter(mac, app, wearer, next_gen)
                next_gen += 1
                summary["generations"] += 1

                save_new = f"{summary['soak_rounds']:015x}b"
                sha_new = hashlib.sha256(f"new-{app.world.g}".encode()).hexdigest()
                mac.hosting.keeping.save(save_new, app.world.g)
                mac.hosting.keeping.put_down(save_new, mac.hosting.room.e, app.world.g, 0, 0, False, hosted.Snapshot(save_new, f"new-{app.world.g}".encode(), sha_new, app.world.g, 0, 0))
                mac.hosting.keeping.saved(save_new, app.world.g, 0, sha_new, None)
                mac.hosting.flush()
                before = mac.hosting.keeping.status()
                mac.hosting.keeping.saved(save_old, old_g, 0, sha_old, None)
                mac.hosting.flush()
                after = mac.hosting.keeping.status()
                if after.get("g") != before.get("g") or after.get("rev") != before.get("rev"):
                    summary["divergences"].append({"step": f"soak_late_ack_{summary['soak_rounds']}", "before": before, "after": after})

                mac.hosting.record_feedback({"event_id": "endure-fb-1", "category": "performance", "note": "steady"}, source="headset", trace=trace_id, default_rev=app.world.rev)
                if len(mac.hosting.markers.list(trace_id)) != 1:
                    summary["divergences"].append({"step": f"soak_feedback_{summary['soak_rounds']}", "got": len(mac.hosting.markers.list(trace_id))})

                # What the peers only keep to be looked at would grow for as long as the run goes.
                app.told.clear()
                wearer.replica.applied.clear()
                if inject == "leak":
                    _leaked.append(bytes(4 * MOST_GROWTH))
                summary["cycle_samples"].append({
                    "elapsed_s": round(monotonic() - start, 1),
                    "memory_bytes": _memory(),
                    "generations": summary["generations"],
                    "reconnects": summary["reconnects"],
                })
                print(f"[soak] round={summary['soak_rounds']} elapsed={summary['cycle_samples'][-1]['elapsed_s']}s mem={summary['cycle_samples'][-1]['memory_bytes']}B gen={summary['generations']} reconn={summary['reconnects']}", file=sys.stderr, flush=True)
            if monotonic() - start >= duration_seconds:
                break
            await asyncio.sleep(min(0.25, max(0.05, duration_seconds - (monotonic() - start))))

        summary["memory_end_bytes"] = _memory()
        if len(samples := summary["cycle_samples"]) >= JUDGED:
            half = samples[len(samples) // 2:]
            grew = (half[-1]["memory_bytes"] - half[0]["memory_bytes"]) // (len(half) - 1)
            summary["memory_growth_per_round_bytes"] = grew
            if grew > MOST_GROWTH:
                summary["divergences"].append({"step": "memory_growth", "bytes_a_round": grew, "most": MOST_GROWTH})
        made = exporter.export(data_dir, trace_id, include_research=False, include_notes=False)
        zip_path = Path(made["path"])
        with zipfile.ZipFile(zip_path, "r") as zf:
            assert zf.testzip() is None
            names = set(zf.namelist())
            assert "manifest.json" in names and "summary.txt" in names
            assert not any(n.startswith("research/") for n in names)
        assert exporter.delete_export(data_dir, made["filename"]) is True
        summary["export_verified"] = True
    finally:
        await mac.close()
        mac.hosting.traces.close()

    # Full Hosting restart over the same data dir must preserve feedback markers.
    mac2 = await Mac(data_dir, pairs=True, clock=Clock()).open()
    try:
        summary["restarted"] = len(mac2.hosting.markers.list(trace_id)) == 1
        if not summary["restarted"]:
            summary["divergences"].append({"step": "restart_feedback", "expected": 1, "got": len(mac2.hosting.markers.list(trace_id))})
    finally:
        await mac2.close()
        mac2.hosting.traces.close()

    tracemalloc.stop()
    _leaked.clear()
    summary["elapsed_seconds"] = round(monotonic() - start, 3)
    summary["qualified_30min"] = duration_seconds >= 1800 and not summary["divergences"]
    return summary


def run(duration_seconds: float = 0.0, cycle_every: float = 60.0, inject: str | None = None) -> dict:
    with tempfile.TemporaryDirectory(prefix="imagine-endurance-") as tmp:
        return asyncio.run(_run_cycle(Path(tmp), duration_seconds=duration_seconds, cycle_every=cycle_every, inject=inject))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--duration-seconds", type=float, default=1800.0)
    parser.add_argument("--cycle-every", type=float, default=60.0)
    parser.add_argument("--inject", choices=("duplicate_reward", "missing_checkpoint", "leak"), default=None)
    args = parser.parse_args()
    result = run(duration_seconds=args.duration_seconds, cycle_every=args.cycle_every, inject=args.inject)
    print(json.dumps(result, indent=2))
    return 0 if not result["divergences"] and result["late_save_rejected"] and result["watch_revoked_and_stale_rejected"] and result["export_verified"] and result["restarted"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
