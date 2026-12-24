#!/usr/bin/env python3
"""Joins the traces that the headset, the Mac's world and its service wrote of a hosted game.

    python3 scripts/hosted_trace.py FILE_OR_FOLDER...          # each game as one timeline
    python3 scripts/hosted_trace.py --json FILE_OR_FOLDER...   # the same for a program

The headset's come with `scripts/headset_log.py pull`, the Mac's are in `trace/` in the service's folder. docs/hosted-play.md, "Traces",
says what is in them. Nobody's time of day is believed: a duration is from one process alone, and what is said about two is a range.
What nobody wrote down is unknown, and never 0.
"""

from __future__ import annotations

import datetime
import heapq
import json
import math
import re
import sys
from collections import Counter
from pathlib import Path

ROLES = ("headset", "host", "service")
DRIFT = 0.0001              # so much may two clocks move apart: 0.1 ms in a second
JUMP = 1000.0               # ms by which the time of day has moved against the clock that only goes on
_ID, _WORD = re.compile(r"[0-9a-f]{16}"), re.compile(r"[a-z0-9_]{1,24}")
# in one request each of these comes after those before it
STAGES = ("asked", "transcribed", "dispatched", "first_token", "first_placed", "first_shown", "usable")


# ---------------------------------------------------------------------------- reading

def _number(value) -> bool:
    return type(value) in (int, float) and math.isfinite(value)


def _event(raw: str) -> dict | None:
    """One that can be placed, or None. Anybody may have written the file."""
    try:
        e = json.loads(raw)
        good = (e["schema_version"] == 1 and all(_ID.fullmatch(e[name]) for name in ("session_id", "process_id")) and e["device_role"] in ROLES and type(e["sequence"]) is int and e["sequence"] > 0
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


# ---------------------------------------------------------------------------- one game

class Game:
    def __init__(self, events: list[dict]):
        self.processes: dict[str, list[dict]] = {}
        for e in sorted(events, key=lambda e: e["sequence"]):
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

    # ---- time

    def when(self, e: dict) -> tuple[float, float] | None:
        """Between which two moments of the service's clock it was, or None."""
        at, process = e["monotonic_ms"], e["process_id"]
        if process == self.reference:
            return at, at
        known = [(low - abs(at - then) * DRIFT, high + abs(at - then) * DRIFT) for then, low, high in self._clocks.get(process, ())]
        if not known:
            return None
        low, high = max(each[0] for each in known), min(each[1] for each in known)
        return (at + low, at + high) if low <= high else None       # they contradict each other, so none is believed

    def here(self, a: dict | None, b: dict | None) -> float | None:
        """How long from the one to the other, if one process saw both."""
        if a is None or b is None or a["process_id"] != b["process_id"] or b["sequence"] < a["sequence"] or b["monotonic_ms"] < a["monotonic_ms"]:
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
        return {"process": its[0]["process_id"], "role": its[0]["device_role"], "build": str(its[0].get("build_id"))[:64], "events": len(its), "missing": its[-1]["sequence"] - len(its),
                "dropped": dict(dropped), "clock_moved": jumps, "clock_known": its[0]["process_id"] == self.reference or its[0]["process_id"] in self._clocks}

    def report(self) -> dict:
        order = self.ordered()
        whens = [self.when(e) for e in order]
        begun = min((when[0] for when in whens if when), default=None)
        timeline = [{"id": e["event_id"], "ms": [round(when[0] - begun, 1), round(when[1] - begun, 1)] if when else None} for e, when in zip(order, whens)]

        def first(event: str, last: bool = False, **more) -> dict | None:
            return next((e for e in (reversed(order) if last else order) if e["event"] == event and all(e.get(name) == value for name, value in more.items())), None)

        actions = []
        for a in dict.fromkeys(e["action"] for e in order if type(e.get("action")) is int):
            sent, did, seen = first("input", action=a), first("acted", action=a), first("confirmed", action=a)
            commit = first("committed", action=a)
            applied = first("applied", world_generation=commit.get("world_generation"), revision=commit.get("revision")) if commit else None
            said = next((e["details"] for e in (seen, did, sent) if e), {})
            actions.append({"action": a, "do": _word(said.get("do")), "code": _word((seen or did or {"details": {}})["details"].get("code")), "input_to_confirmed_ms": self.here(sent, seen),
                            "input_to_acted_ms": self.across(sent, did), "committed_to_applied_ms": self.across(commit, applied)})
        requests = []
        for request in dict.fromkeys(e["request_id"] for e in order if isinstance(e.get("request_id"), str)):
            at = {stage: first(stage, request_id=request) for stage in (*STAGES, "turn_over")}
            said = {stage: e["details"] if e else {} for stage, e in at.items()}
            if (call := said["first_token"].get("call")) is not None:       # one before it may have been turned away
                at["dispatched"] = next((e for e in order if e["event"] == "dispatched" and e.get("request_id") == request and e["details"].get("call") == call), at["dispatched"])
            attempt = next((e["attempt"] for e in reversed(order) if e.get("request_id") == request and e["device_role"] == "service" and type(e.get("attempt")) is int), None)
            seconds, calls = said["transcribed"].get("seconds"), said["turn_over"].get("calls")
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
                saves.append({"outcome": _word(e["details"].get("what")), "ms": self.here(begun_, e)})
                begun_ = None
        if begun_ is not None:
            saves.append({"outcome": None, "ms": None})
        return {"game": order[0]["session_id"], "processes": sorted((self._process(its) for its in self.processes.values()), key=lambda one: (ROLES.index(one["role"]), one["process"])),
                "timeline": timeline, "actions": actions, "requests": requests, "away": away, "saves": saves}


def _word(value) -> str | None:
    """A code, and nothing else that somebody may have put there."""
    return value if isinstance(value, str) and _WORD.fullmatch(value) else None


def join(texts) -> dict:
    games, repeated, unreadable = read(texts)
    return {"repeated": repeated, "unreadable": unreadable, "games": [Game(events).report() for events in games.values()]}


# ---------------------------------------------------------------------------- for people

def _ms(value) -> str:
    if value is None:
        return "unknown"
    if isinstance(value, list):
        low, high = value
        return f"{(low + high) / 2:.0f} ms ± {(high - low) / 2:.0f}" if high - low >= 1 else f"{low:.0f} ms"
    return f"{value:.0f} ms"


def _about(e: dict) -> str:
    said = [f"{name} {_word(value) or (value if _number(value) else '?')}" for name, value in e["details"].items() if _WORD.fullmatch(name) and value is not None]
    named = [f"{short} {e[name]}" for name, short in (("epoch", "epoch"), ("world_generation", "world"), ("revision", "rev"), ("action", "action"), ("attempt", "attempt")) if type(e.get(name)) is int]
    if isinstance(e.get("request_id"), str) and _ID.fullmatch(e["request_id"]):
        named.append(f"request {e['request_id'][:6]}")
    return ", ".join(said) + (f"  ({', '.join(named)})" if named else "")


def tell(joined: dict, texts, everything: bool = False) -> list[str]:
    events = {e["event_id"]: e for its in read(texts)[0].values() for e in its}
    out = [f"{joined['repeated']} events were there more than once, and count once. {joined['unreadable']} lines could not be read."]
    for game in joined["games"]:
        out += ["", f"game {game['game']}"]
        for one in game["processes"]:
            more = [f"{one['missing']} missing"] + [f"{count} left out: {why or '?'}" for why, count in one["dropped"].items()] + [f"its time of day moved by {jump['ms'] / 1000:+.1f} s" for jump in one["clock_moved"]]
            build = one["build"] if re.fullmatch(r"[0-9A-Za-z.+_-]{1,64}", one["build"]) else "?"
            out.append(f"  {one['role']:8} {one['process'][:6]}  build {build}, {one['events']} events, " + ", ".join(more) + ("" if one["clock_known"] else ", its clock is unknown: only the order holds"))
        out.append("  what happened, in seconds on the service's clock")
        for each in game["timeline"]:
            e = events[each["id"]]
            if e["event"] in ("sample", "clock") and not everything:
                continue
            when = "        ?       " if each["ms"] is None else f"{sum(each['ms']) / 2000:9.3f}" + (f" ±{(each['ms'][1] - each['ms'][0]) / 2000:.3f}" if each["ms"][1] - each["ms"][0] >= 1 else "       ")
            out.append(f"    {when:16} {e['device_role']:8} {e['event']}  {_about(e)}")
        for a in game["actions"]:
            out.append(f"  action {a['action']} ({a['do'] or '?'}, {a['code'] or 'outcome unknown'}): from the hand to its answer {_ms(a['input_to_confirmed_ms'])}, to the world {_ms(a['input_to_acted_ms'])}, "
                       f"from the world to the picture {_ms(a['committed_to_applied_ms'])}")
        for r in game["requests"]:
            out.append(f"  request {r['request'][:6]} attempt {r['attempt'] or '?'} ({r['outcome'] or 'outcome unknown'}{', ' + r['code'] if r['code'] else ''}), {'?' if r['calls'] is None else r['calls']} asked of a provider: transcription {_ms(r['transcription_ms'])}, first token {_ms(r['dispatched_to_first_token_ms'])}, "
                       f"then placed {_ms(r['first_token_to_placed_ms'])}, then shown {_ms(r['placed_to_shown_ms'])}; from the asking to the first thing shown {_ms(r['asked_to_shown_ms'])}, to when it could be used {_ms(r['asked_to_usable_ms'])}")
        for each in game["away"]:
            out.append(f"  away ({each['why'] or '?'}) for {_ms(each['ms'])}, then {each['until'] or 'unknown'}")
        for each in game["saves"]:
            out.append(f"  save: {each['outcome'] or 'outcome unknown'} after {_ms(each['ms'])}")
    return out


def main() -> None:
    args = sys.argv[1:]
    wants = [a for a in args if not a.startswith("--")]
    if not wants or set(args) - set(wants) - {"--json", "--all"}:
        sys.exit(__doc__)
    files = [file for each in map(Path, wants) for file in (sorted(each.glob("trace-*.ndjson")) if each.is_dir() else [each])]
    if not files:
        sys.exit("there is no trace in it")
    texts = [file.read_text(encoding="utf-8", errors="replace") for file in files]
    joined = join(texts)
    print(json.dumps(joined, indent=1) if "--json" in args else "\n".join(tell(joined, texts, "--all" in args)))


if __name__ == "__main__":
    main()
