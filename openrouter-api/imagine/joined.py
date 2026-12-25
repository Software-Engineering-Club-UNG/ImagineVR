"""
What the three traces of a hosted game say together: docs/hosted-play.md, "Traces". scripts/hosted_trace.py prints it, and review.py makes a
review of it. Nobody's time of day is believed: a duration is from one process alone, and what is said about two is a range. What nobody wrote
down is unknown, and never 0.

The script runs this with whatever Python there is, so it needs no more than that.
"""

from __future__ import annotations

import datetime
import heapq
import json
import math
import re
from bisect import bisect_right
from collections import Counter

ROLES = ("headset", "host", "service")
DRIFT = 0.0001              # so much may two clocks move apart: 0.1 ms in a second
JUMP = 1000.0               # ms by which the time of day has moved against the clock that only goes on
_ID, _WORD = re.compile(r"[0-9a-f]{16}"), re.compile(r"[a-z0-9_]{1,24}")
# in one request each of these comes after those before it
STAGES = ("asked", "transcribed", "dispatched", "first_token", "first_placed", "first_shown", "usable")

from .windows import order


# ---------------------------------------------------------------------------- reading

def _number(value) -> bool:
    return type(value) in (int, float) and math.isfinite(value)


def _event(raw: str) -> dict | None:
    """One that can be placed, or None. Anybody may have written the file."""
    try:
        e = json.loads(raw)
        good = (e["schema_version"] in (1, 2) and all(_ID.fullmatch(e[name]) for name in ("session_id", "process_id")) and e["device_role"] in ROLES and type(e["sequence"]) is int and e["sequence"] > 0
                and isinstance(e["event_id"], str) and _number(e["monotonic_ms"]) and _WORD.fullmatch(e["event"]) and isinstance(e.setdefault("details", {}), dict))
    except (ValueError, KeyError, TypeError, RecursionError):
        return None
    return e if good else None


def read(texts) -> tuple[dict[str, list[dict]], int, int]:
    """By game: its events, each once. And how many were there more than once, and how many lines could not be read."""
    games: dict[str, dict[str, dict]] = {}
    repeated = unreadable = 0
    for text in texts:
        for raw in text.splitlines():
            if not raw.strip():
                continue
            e = _event(raw)
            if e is None:
                unreadable += 1
            elif e["event_id"] in (events := games.setdefault(e["session_id"], {})):
                repeated += 1
            else:
                events[e["event_id"]] = e
    return {game: list(events.values()) for game, events in games.items()}, repeated, unreadable


def _utc(e: dict) -> float | None:
    try:
        return datetime.datetime.fromisoformat(e["timestamp_utc"].replace("Z", "+00:00")).timestamp() * 1000
    except (KeyError, ValueError, AttributeError, OverflowError):
        return None


def _key(e: dict) -> str:
    """Which revision of which world a line speaks of. Anybody may have put anything there."""
    return json.dumps([e.get("world_generation"), e.get("revision")])


# ---------------------------------------------------------------------------- one game

class _Bounds:
    """The narrowest that all beats of one process allow at a moment, without going through them all."""

    def __init__(self, beats: list[tuple[float, float, float]]):
        beats = sorted(beats)
        self._then = [then for then, _, _ in beats]
        # which beat says most, of those up to each one and of those from it on
        self._low = (self._best(beats, lambda b: b[1] + DRIFT * b[0]), self._best(beats[::-1], lambda b: b[1] - DRIFT * b[0])[::-1])
        self._high = (self._best(beats, lambda b: -(b[2] - DRIFT * b[0])), self._best(beats[::-1], lambda b: -(b[2] + DRIFT * b[0]))[::-1])

    @staticmethod
    def _best(beats: list, says) -> list:
        out, best = [], None
        for beat in beats:
            best = beat if best is None or says(beat) > says(best) else best
            out.append(best)
        return out

    def at(self, moment: float) -> tuple[float, float]:
        n = bisect_right(self._then, moment)
        sides = [side for side, there in ((0, n > 0), (1, n < len(self._then))) if there]
        lows = [self._low[side][n - 1 + side] for side in sides]
        highs = [self._high[side][n - 1 + side] for side in sides]
        return max(low - abs(moment - then) * DRIFT for then, low, _ in lows), min(high + abs(moment - then) * DRIFT for then, _, high in highs)


class Game:
    def __init__(self, events: list[dict]):
        self.processes: dict[str, list[dict]] = {}
        for e in sorted(events, key=order):
            self.processes.setdefault(e["process_id"], []).append(e)
        self._role = {process: its[0]["device_role"] for process, its in self.processes.items()}
        self._clocks: dict[str, list[tuple[float, float, float]]] = {}
        told = [e for e in events if e["event"] == "clock" and all(_number(e["details"].get(name)) for name in ("low_ms", "high_ms"))]
        services = [process for process, role in self._role.items() if role == "service"]
        to = Counter(e["details"].get("to") for e in told if isinstance(e["details"].get("to"), str))
        self.reference = services[0] if services else to.most_common(1)[0][0] if to else None
        for e in told:
            if e["details"].get("to") == self.reference:
                self._clocks.setdefault(e["process_id"], []).append((e["monotonic_ms"], e["details"]["low_ms"], e["details"]["high_ms"]))
        self._bounds = {process: _Bounds(beats) for process, beats in self._clocks.items()}
        self._ordered: list[dict] | None = None

    # ---- time

    def when(self, e: dict) -> tuple[float, float] | None:
        """Between which two moments of the service's clock it was, or None."""
        at, process = e["monotonic_ms"], e["process_id"]
        if process == self.reference:
            return at, at
        if process not in self._bounds:
            return None
        low, high = self._bounds[process].at(at)
        return (at + low, at + high) if low <= high else None       # they contradict each other, so none is believed

    def here(self, a: dict | None, b: dict | None) -> float | None:
        """How long from the one to the other, if one process saw both."""
        if a is None or b is None or a["process_id"] != b["process_id"] or order(b) < order(a) or b["monotonic_ms"] < a["monotonic_ms"]:
            return None
        return round(b["monotonic_ms"] - a["monotonic_ms"], 1)

    def across(self, a: dict | None, b: dict | None) -> list[float] | None:
        """The same for any two of which the first caused the second: at least and at most."""
        if a is None or b is None:
            return None
        if a["process_id"] == b["process_id"]:
            local = self.here(a, b)
            return None if local is None else [local, local]
        first, then = self.when(a), self.when(b)
        if first is None or then is None or then[1] < first[0]:
            return None
        return [round(max(0.0, then[0] - first[1]), 1), round(then[1] - first[0], 1)]

    # ---- order

    def _causes(self) -> list[tuple[dict, dict]]:
        """What cannot have been the other way round, whatever the clocks say. One thing can have more than one effect: a revision is seen again by a headset that was started again."""
        same: dict[tuple, dict[str, list[dict]]] = {}           # what is about the same thing, by event
        for e in (e for its in self.processes.values() for e in its):
            kind = e["event"]
            about = [("action", e.get("action"))] if kind in ("input", "acted", "confirmed", "committed") else []
            about += [("request", e.get("request_id"))] if kind in STAGES else []
            about += [("revision", e.get("world_generation"), e.get("revision"))] if kind in ("committed", "applied") else []
            about += [("epoch", e.get("epoch"))] if kind == "paired" or kind == "link" and e["device_role"] == "headset" and e["details"].get("what") == "open" else []
            for what in about:
                if None not in what[:2]:
                    same.setdefault(json.dumps(what), {}).setdefault(kind, []).append(e)
        found = []
        for its in same.values():
            for chain in (("input", "acted", "confirmed"), ("acted", "committed"), ("committed", "applied"), ("paired", "link"), STAGES):
                here = [its[kind] for kind in chain if kind in its]
                found += [(before[0], e) for before, after in zip(here, here[1:]) for e in after]
        return found

    def ordered(self) -> list[dict]:
        """All of it in one order: that of each process, causes before what they caused, and else by the service's clock as well as it is known."""
        if self._ordered is None:
            self._ordered = self._order()
        return self._ordered

    def _order(self) -> list[dict]:
        after: dict[str, list[dict]] = {}
        waits: Counter = Counter()
        for a, b in [pair for its in self.processes.values() for pair in zip(its, its[1:])] + self._causes():
            after.setdefault(a["event_id"], []).append(b)
            waits[b["event_id"]] += 1
        every = {e["event_id"]: e for its in self.processes.values() for e in its}
        least: dict[str, float] = {}
        ready: list[tuple[float, str]] = []

        def comes(name: str) -> None:
            when = self.when(every[name])
            heapq.heappush(ready, (sum(when) / 2 if when else least.get(name, -math.inf), name))

        for name in every:
            if not waits[name]:
                comes(name)
        out: list[dict] = []
        done: set[str] = set()
        while len(out) < len(every):
            if not ready:           # they contradict each other. The earliest of those that are left goes on
                comes(min((name for name in every if name not in done), key=lambda name: (sum(self.when(every[name]) or (math.inf,)), every[name]["sequence"], name)))
            at, name = heapq.heappop(ready)
            if name in done:
                continue
            done.add(name)
            out.append(every[name])
            for b in after.get(name, ()):
                waits[b["event_id"]] -= 1
                least[b["event_id"]] = max(at, least.get(b["event_id"], -math.inf))
                if waits[b["event_id"]] == 0 and b["event_id"] not in done:
                    comes(b["event_id"])
        return out

    # ---- what there is to say

    def wishes(self) -> dict[str, dict[str, dict | None]]:
        """By request, in the order in which they are first heard of: the line that tells of each stage, and of its end."""
        found: dict[str, dict] = {}
        dispatched: dict[tuple, dict] = {}
        for e in self.ordered():
            if isinstance(request := e.get("request_id"), str):
                found.setdefault(request, dict.fromkeys((*STAGES, "turn_over")))
                if e["event"] in found[request] and found[request][e["event"]] is None:
                    found[request][e["event"]] = e
                if e["event"] == "dispatched":
                    dispatched.setdefault((request, json.dumps(e["details"].get("call"))), e)
        for request, at in found.items():
            if at["first_token"] and (call := at["first_token"]["details"].get("call")) is not None:        # one before it may have been turned away
                at["dispatched"] = dispatched.get((request, json.dumps(call)), at["dispatched"])
        return found

    def _process(self, its: list[dict]) -> dict:
        jumps, before = [], None
        for e in its:
            utc = _utc(e)
            if utc is None:
                continue
            if before is not None and abs(moved := utc - e["monotonic_ms"] - before) > JUMP:
                jumps.append({"at": e["event_id"], "ms": round(moved)})
            before = utc - e["monotonic_ms"]
        dropped: Counter = Counter()
        for e in its:
            if e["event"] == "dropped" and type(e["details"].get("count")) is int:
                dropped[_word(e["details"].get("why"))] += e["details"]["count"]
        return {"process": its[0]["process_id"], "role": its[0]["device_role"], "build": str(its[0].get("build_id"))[:64], "events": len(its), "missing": max(e["sequence"] for e in its) - len(its),
                "dropped": dict(dropped), "clock_moved": jumps, "clock_known": its[0]["process_id"] == self.reference or its[0]["process_id"] in self._clocks}

    def report(self) -> dict:
        order = self.ordered()
        whens = [self.when(e) for e in order]
        begun = min((when[0] for when in whens if when), default=None)
        timeline = [{"id": e["event_id"], "ms": [round(when[0] - begun, 1), round(when[1] - begun, 1)] if when else None} for e, when in zip(order, whens)]

        firsts: dict[tuple, dict] = {}
        attempts: dict[str, int] = {}
        for e in order:
            kind = e["event"]
            if type(e.get("action")) is int:
                firsts.setdefault((kind, "action", e["action"]), e)
            if kind == "applied":
                firsts.setdefault((kind, "revision", _key(e)), e)
            if isinstance(e.get("request_id"), str) and e["device_role"] == "service" and type(e.get("attempt")) is int:
                attempts[e["request_id"]] = e["attempt"]

        actions = []
        for a in dict.fromkeys(e["action"] for e in order if type(e.get("action")) is int):
            sent, did, seen, commit = (firsts.get((kind, "action", a)) for kind in ("input", "acted", "confirmed", "committed"))
            applied = firsts.get(("applied", "revision", _key(commit))) if commit else None
            said = next((e["details"] for e in (seen, did, sent) if e), {})
            actions.append({"action": a, "do": _word(said.get("do")), "code": _word((seen or did or {"details": {}})["details"].get("code")), "input_to_confirmed_ms": self.here(sent, seen),
                            "input_to_acted_ms": self.across(sent, did), "committed_to_applied_ms": self.across(commit, applied)})
        requests = []
        for request, at in self.wishes().items():
            said = {stage: e["details"] if e else {} for stage, e in at.items()}
            attempt, seconds, calls = attempts.get(request), said["transcribed"].get("seconds"), said["turn_over"].get("calls")
            requests.append({"request": request if _ID.fullmatch(request) else "?", "attempt": attempt, "outcome": _word(said["turn_over"].get("outcome")), "code": _word(said["turn_over"].get("code")),
                             "calls": calls if type(calls) is int else None,
                             "transcription_ms": round(seconds * 1000, 1) if _number(seconds) else None, "dispatched_to_first_token_ms": self.here(at["dispatched"], at["first_token"]),
                             "first_token_to_placed_ms": self.across(at["first_token"], at["first_placed"]), "placed_to_shown_ms": self.across(at["first_placed"], at["first_shown"]),
                             "asked_to_shown_ms": self.here(at["asked"], at["first_shown"]), "asked_to_usable_ms": self.here(at["asked"], at["usable"])})
        away, lost = [], None
        for e in (e for e in order if e["event"] == "room" and e["device_role"] == "service"):
            state = e["details"].get("state")
            if state == "suspended" and lost is None:
                lost = e
            elif lost is not None and state in ("active", "connected", "ending"):
                away.append({"why": _word(lost["details"].get("why")), "until": state, "ms": self.here(lost, e)})
                lost = None
        if lost is not None:
            away.append({"why": _word(lost["details"].get("why")), "until": None, "ms": None})
        saves, begun_ = [], None
        told = [e for e in order if e["event"] == "saved"]
        for e in [e for e in told if e["device_role"] == "headset"] or told:        # only the headset knows when it was on its disk
            if e["details"].get("what") == "begun":
                if begun_ is not None:
                    saves.append({"outcome": None, "ms": None})
                begun_ = e
            else:
                took = e["details"].get("ms")          # since version 2 it says so itself: its beginning is only written around trouble
                saves.append({"outcome": _word(e["details"].get("what")), "ms": took if _number(took) else self.here(begun_, e)})
                begun_ = None
        if begun_ is not None:
            saves.append({"outcome": None, "ms": None})
        return {"game": order[0]["session_id"], "processes": sorted((self._process(its) for its in self.processes.values()), key=lambda one: (ROLES.index(one["role"]), one["process"])),
                "timeline": timeline, "actions": actions, "requests": requests, "away": away, "saves": saves}


_PRESSURE = {f"{category}_{measure}" for category in ("ordered", "presence", "motion") for measure in ("bytes", "ms")}


def clean_details(details) -> dict:
    """What may leave the Mac of an event's `details`: codes, numbers and the queues."""
    if not isinstance(details, dict):
        return {}
    clean = {}
    for key, value in details.items():
        if not isinstance(key, str) or _WORD.fullmatch(key) is None:
            continue
        if value is None or type(value) is bool or _number(value):
            clean[key] = value
        elif isinstance(value, str) and (_WORD.fullmatch(value) or (key == "to" and _ID.fullmatch(value))):
            clean[key] = value
        elif key == "did" and isinstance(value, dict) and all(isinstance(k, str) and _WORD.fullmatch(k) and type(v) is int and v >= 0 for k, v in value.items()):
            clean[key] = dict(value)
        elif key in ("headset_queue", "world_queue") and isinstance(value, dict) and set(value) == _PRESSURE and all(_number(v) and v >= 0 for v in value.values()):
            clean[key] = dict(value)
    return clean


def _word(value) -> str | None:
    """A code, and nothing else that somebody may have put there."""
    return value if isinstance(value, str) and _WORD.fullmatch(value) else None


def join(texts) -> dict:
    games, repeated, unreadable = read(texts)
    return {"repeated": repeated, "unreadable": unreadable, "games": [Game(events).report() for events in games.values()]}
