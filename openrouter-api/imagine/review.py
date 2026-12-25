"""
A review of one session on the Mac, made of what is on its disk: the traces of the three, the markers and what was said with them (#310).
docs/desktop-service.md, "Reviewing a session".

It reads and nothing else: no file is changed and nobody is asked. It says what was seen and judges none of it: an undo or a stop is counted
under its own name, and only a number that the wearer gave is a rating. What nobody wrote down is unavailable, and never 0. Words are not in
it unless they are asked for.

A session can be long. Whoever calls this does it in a thread of its own.
"""

from __future__ import annotations

import json
import re
import threading
from collections import Counter
from pathlib import Path

from . import held, private, retention
from .joined import JUMP, ROLES, Game, _event, _key, _number, _utc, _word, clean_details, read
from .markers import CATEGORIES, SOURCES
from .traces import SPENT
from .windows import AFTER_MS, BEFORE_MS, recovered
from .wishes import DRAFTS

PAGE = 200
LEAD = 5                # so many items before the one that a page is asked to be `at`
LEAVING = 60_000                # so near the break the headset has said that it was put away, or was taken off
MOST_SESSIONS = 100             # that are listed
MOST_WORDS = 40                 # lines of one wish
SHOW = ("", "errors", "slow", "feedback", "world")
OUTCOMES = ("done", "stopped", "failed", "unknown")
_ID = re.compile(r"[0-9a-f]{16}")
_NAME = re.compile(r"[A-Za-z0-9_-]{1,80}")
_MANY = ("craft", "voice", "picture")       # of which one turn asks for several, each another
_WORLD = ("committed", "applied", "first_placed", "first_shown", "usable")
_reading = threading.Lock()     # one session at a time, as one can be 200 MB

# what took long, in ms: from one line to another of the same process
SLOW_ACTION, SLOW_FIRST_TOKEN, SLOW_SHOWN, SLOW_USABLE, SLOW_SAVE = 250, 5_000, 10_000, 30_000, 2_000
SLOW_TURN_SECONDS = 30
SLOW_LATE_MS, SLOW_WAITED_MS, SLOW_FRAMES = 100, 250, 8          # of the second that a sample tells of


# ---------------------------------------------------------------------------- reading

def _records(data: Path, folder: str, name: str, session_id: str) -> list[dict]:
    """The lines of such a file that are of that session."""
    found = []
    for raw in (retention.read_regular(data / folder, name) or b"").decode("utf-8", errors="replace").splitlines():
        try:
            item = json.loads(raw)
        except (ValueError, RecursionError):
            continue
        if isinstance(item, dict) and item.get("session_id") == session_id:
            found.append(item)
    return found


def _files(data: Path, session_id: str) -> list[tuple[str, str]]:
    if not isinstance(session_id, str) or _ID.fullmatch(session_id) is None:
        raise ValueError("bad_session")
    return sorted((folder, name) for folder, name, sid, _, _ in retention.session_files(data) if sid == session_id)


def _unknown_versions(texts: list[str], session_id: str) -> Counter:
    """Lines of this session that a newer build wrote in a way that this one does not know."""
    found: Counter = Counter()
    for text in texts:
        for raw in text.splitlines():
            if '"schema_version":1,' in raw or '"schema_version":2,' in raw:
                continue
            try:
                e = json.loads(raw)
                if e["session_id"] == session_id and type(version := e["schema_version"]) is int and version not in (1, 2):
                    found[str(version)[:9]] += 1
            except (ValueError, KeyError, TypeError, RecursionError):
                pass
    return found


class _Session:
    """All that there is of one, read once."""

    def __init__(self, data: Path, session_id: str):
        files = _files(data, session_id)
        if not files:
            raise LookupError("no_such")
        self.id = session_id
        texts, self.unread = [], 0
        for name in (name for folder, name in files if folder == "trace" and name.startswith("trace-")):
            raw = retention.read_regular(data / "trace", name)
            if raw is None:
                self.unread += 1
            else:
                texts.append(raw.decode("utf-8", errors="replace"))
        texts += held.of_folder(data / "trace", [name for folder, name in files if folder == "trace"], retention.read_regular, texts).values()
        games, _, unreadable = read(texts)
        events = games.get(session_id, [])
        self.versions = _unknown_versions(texts, session_id) if unreadable else Counter()
        self.unreadable = max(unreadable - self.versions.total(), 0)
        del texts
        self.game = Game(events)
        self.order = self.game.ordered()
        self.report = self.game.report() if events else {"processes": [], "actions": [], "requests": [], "away": [], "saves": []}
        self.wishes = self.game.wishes()
        self.roles = {e["device_role"] for e in self.order}
        self.whens = [self.game.when(e) for e in self.order]
        self.begun = min((when[0] for when in self.whens if when), default=0.0)
        said: dict[str, dict] = {}
        for item in _records(data, "feedback", f"notes-{session_id}.ndjson", session_id):
            if isinstance(item.get("event_id"), str) and _NAME.fullmatch(item["event_id"]):
                said.setdefault(item["event_id"], item)
        self.feedback = list(said.values())
        windows = recovered(_records(data, "feedback", f"markers-{session_id}.ndjson", session_id))["markers"]
        self.windows = {window["marker_id"]: window for window in windows}
        self.data = data

    def its(self, event: str, role: str) -> list[dict]:
        return [e for e in self.order if e["event"] == event and e["device_role"] == role]

    # ---- markers

    def place(self, entry: dict) -> tuple[str, float] | None:
        """Which process of the service took a marker, and when by its clock. Its file does not say, so the time of day has to."""
        at, utc = entry.get("monotonic_ms"), _utc(entry)
        services = {e["process_id"] for e in self.order if e["device_role"] == "service"}
        if not _number(at) or not services:
            return None
        if len(services) > 1:
            if utc is None:
                return None
            services = {e["process_id"] for e in self.order if e["process_id"] in services and (its := _utc(e)) is not None and abs(its - e["monotonic_ms"] - (utc - at)) <= JUMP}
        return (services.pop(), at) if len(services) == 1 else None

    def partial(self, entry: dict) -> list[str]:
        """Why what is around a marker is not all there, if it is not."""
        window, why = self.windows.get(entry.get("marker_id")), []
        if window is None:
            why.append("not_kept")
        else:
            why += ["cut_short"] if window["truncated"] else []
            why += ["dropped"] if window["dropped"] else []
        return why + ([] if self.place(entry) else ["no_clock"])


# ---------------------------------------------------------------------------- what is counted

def _count(n: int | None, of: int, unavailable: int = 0) -> dict:
    return {"n": n, "of": of, "unavailable": of if n is None else unavailable}


def _middle(values: list[float]) -> float:
    values = sorted(values)
    return round((values[(len(values) - 1) // 2] + values[len(values) // 2]) / 2, 1)


def _measure(found: list) -> dict:
    """Of each one there is: at least and at most how long it took, or a code for why that is not known."""
    known = [each for each in found if not isinstance(each, str)]
    lows, highs = [low for low, _ in known], [high for _, high in known]
    return {"n": len(known), "of": len(found), "unavailable": len(found) - len(known), "why": dict(Counter(each for each in found if isinstance(each, str))),
            "median_ms": [_middle(lows), _middle(highs)] if known else None, "worst_ms": [max(lows), max(highs)] if known else None}


def _here(game: Game, a: dict | None, b: dict | None):
    took = game.here(a, b)
    return [took, took] if took is not None else "not_written" if a is None or b is None else "not_comparable"


def _across(game: Game, a: dict | None, b: dict | None):
    return game.across(a, b) or ("not_written" if a is None or b is None else "not_comparable")


def _by(codes) -> dict:
    return dict(Counter(code or "no_code" for code in codes))


def _costs(s: _Session) -> dict:
    said: dict[str, Counter] = {}
    loose = 0               # a voice for a line of a rule, which belongs to no wish
    for e in s.order:
        if e["device_role"] != "service":
            continue
        if e["event"] == "dispatched" and not isinstance(e.get("request_id"), str):
            loose += 1
        elif e["event"] in ("turn_over", "spent") and isinstance(e.get("request_id"), str):
            details = e["details"]
            if all(_number(details.get(name)) and details[name] >= 0 for name in SPENT):
                said.setdefault(e["request_id"], Counter()).update({name: details[name] for name in SPENT})

    def of(requests: list[str], beside: int = 0) -> dict:
        known = [said[request] for request in requests if request in said]
        sums = {name: round(sum(each[name] for each in known), 6) if known else None for name in SPENT}
        return {"wishes": _count(len(known) if "service" in s.roles else None, len(requests), len(requests) - len(known)),
                "requests": sums["requests"], "confirmed": sums["confirmed"], "calculated": sums["calculated"], "estimated": sums["estimated"],
                "unpriced_requests": sums["unpriced"], "beside": (sums["beside"] or 0) + beside if known or beside else None}

    outcomes = {request: _outcome(at) for request, at in s.wishes.items()}
    return {**of(list(s.wishes), loose), "by_outcome": {outcome: of(theirs) for outcome in OUTCOMES if (theirs := [r for r, o in outcomes.items() if o == outcome])}}


def _outcome(at: dict) -> str:
    said = at["turn_over"]["details"].get("outcome") if at["turn_over"] else None
    return said if said in OUTCOMES else "unknown"


def _wishes(s: _Session) -> dict:
    """What was asked for, and how far each got. A wish that was tried again is one."""
    # words that were only shown (#185) are no wish: the one that builds them is
    every = [at for at in s.wishes.values() if not (at["turn_over"] and at["turn_over"]["details"].get("code") in DRAFTS)]
    accepted = [at for at in every if _outcome(at) == "done" or at["first_placed"] or at["first_shown"] or at["usable"]]
    unknown = sum(1 for at in every if at not in accepted and _outcome(at) == "unknown")
    outcomes = Counter(_outcome(at) for at in every)
    return {"attempted": len(every), "accepted": _count(len(accepted), len(every), unknown),
            "usable": _count(sum(1 for at in every if at["usable"]) if "headset" in s.roles else None, len(every)),
            "unverified": _count(sum(1 for at in accepted if not at["usable"]), len(every), unknown),
            "outcomes": {outcome: outcomes[outcome] for outcome in OUTCOMES}}


def _generation(s: _Session) -> dict:
    game, every = s.game, list(s.wishes.values())

    def turn(at: dict):
        seconds = at["turn_over"]["details"].get("seconds") if at["turn_over"] else None
        return [round(seconds * 1000, 1)] * 2 if _number(seconds) else "not_written"

    return {"asked_to_first_token_ms": _measure([_across(game, at["asked"], at["first_token"]) for at in every]),
            "dispatched_to_first_token_ms": _measure([_here(game, at["dispatched"], at["first_token"]) for at in every]),
            "asked_to_placed_ms": _measure([_across(game, at["asked"], at["first_placed"]) for at in every]),
            "asked_to_shown_ms": _measure([_here(game, at["asked"], at["first_shown"]) for at in every]),
            "asked_to_usable_ms": _measure([_here(game, at["asked"], at["usable"]) for at in every]),
            "turn_ms": _measure([turn(at) for at in every])}


def _corrections(s: _Session) -> dict:
    """The wish that was said next after something was taken back. Nothing that is written says more of one wish putting another right."""
    undone, after = False, set()
    for e in s.order:
        if e["device_role"] != "headset":
            continue
        if e["event"] == "input" and e["details"].get("do") == "undo":
            undone = True
        elif e["event"] == "asked" and undone:
            undone = False
            after.add(e.get("request_id") if isinstance(e.get("request_id"), str) else None)
    asked = sum(1 for at in s.wishes.values() if at["asked"])
    return {"after_undo": _count(len(after - {None}) if "headset" in s.roles else None, len(s.wishes), len(s.wishes) - asked)}


def _retries(s: _Session) -> dict:
    """By the world, which asks once more for the same wish, and of a provider, which is asked once more for the same job."""
    tried, jobs = set(), Counter()
    for e in s.order:
        if e["device_role"] == "service" and isinstance(request := e.get("request_id"), str):
            if type(e.get("attempt")) is int and e["attempt"] > 1:
                tried.add(request)
            if e["event"] == "dispatched" and (who := _word(e["details"].get("who"))) not in _MANY:
                jobs[request, str(e.get("attempt")), who] += 1
    known = "service" in s.roles
    return {"asked_again": _count(len(tried) if known else None, len(s.wishes)),
            "provider_again": _count(len({request for (request, _, _), times in jobs.items() if times > 1}) if known else None, len(s.wishes))}


def _setup(s: _Session) -> tuple[dict, dict]:
    """Who was let in at the door, and how long it then took to be in the world."""
    paired, entered, ways = None, [], []
    for e in (e for e in s.order if e["device_role"] == "service" and e["event"] in ("paired", "room")):
        if e["event"] == "paired":
            if paired is not None:
                entered.append("not_written")
            paired = e
            ways.append(_word(e["details"].get("way")))
        elif paired is not None and e["details"].get("state") == "active":
            entered.append(_here(s.game, paired, e))
            paired = None
    entered += ["not_written"] if paired is not None else []
    first = sum(1 for way in ways if way != "device")
    return ({"paired": len(ways) if "service" in s.roles else None, "ways": _by(ways), "entered_ms": _measure(entered)},
            {"ms": _measure(["no_event"] * first)})          # nobody writes when the code was shown


def _first_use(s: _Session) -> dict:
    active = next((e for e in s.its("room", "service") if e["details"].get("state") == "active"), None)

    def first(event: str) -> dict:
        return _measure([_across(s.game, active, next(iter(s.its(event, "headset")), None))])

    return {"first_action_ms": first("input"), "first_usable_ms": first("usable")}


def _actions(s: _Session) -> tuple[dict, dict]:
    """Since version 2 an action is only written around trouble: how many there were is counted in `health`, and a refusal that came again
    and again is one line that says how many times."""
    done = s.report["actions"]
    known = bool(s.roles & {"headset", "host"})
    role, outcome = ("headset", "confirmed") if "headset" in s.roles else ("host", "acted")
    theirs = [e for e in s.order if e["device_role"] == role]
    by_do = Counter(a["do"] or "no_code" for a in done)
    counted: Counter = Counter()
    for e in theirs:
        if e["event"] == "health" and isinstance(did := e["details"].get("did"), dict):
            counted.update({_word(do): n for do, n in did.items() if type(n) is int and n > 0})
    for do, n in counted.items():
        by_do[do] = max(by_do[do], n)
    total = sum(by_do.values())
    refused, folded = [a["code"] for a in done if a["code"] not in (None, "done")], 0
    if any(e["schema_version"] == 2 for e in theirs):
        lines = [(_word(e["details"].get("code")), e["details"].get("times")) for e in theirs if e["event"] == outcome and e["details"].get("code") not in (None, "done")]
        refused = [code for code, times in lines for _ in range(times if type(times) is int and 0 < times <= 100_000 else 1)]
        folded = len(refused) - len(lines)
    unknown = max(0, sum(1 for a in done if a["code"] is None) - folded)
    return ({"total": total if known else None, "by_do": dict(by_do)},
            {**_count(len(refused) if known else None, total, unknown), "by_code": _by(refused)})


def _answered(s: _Session) -> dict:
    """From the wearer's hand to the answer. Since version 2 each minute says its middle and its worst: the middle here is that of the minutes."""
    theirs = [e for e in s.order if e["device_role"] == "headset"]
    minutes = [e["details"] for e in theirs if e["event"] == "health" and _number(e["details"].get("answered_ms")) and _number(e["details"].get("answered_ms_worst"))]
    if minutes:
        return {"median_ms": _middle([each["answered_ms"] for each in minutes]), "worst_ms": max(each["answered_ms_worst"] for each in minutes)}
    found = [] if any(e["schema_version"] == 2 for e in theirs) else [a["input_to_confirmed_ms"] for a in s.report["actions"] if a["input_to_confirmed_ms"] is not None]
    return {"median_ms": _middle(found) if found else None, "worst_ms": max(found) if found else None}


def _saves(s: _Session) -> dict:
    saves = s.report["saves"]
    ended = Counter(save["outcome"] if save["outcome"] in ("durable", "failed") else "unknown" for save in saves)
    return {"n": len(saves) if s.roles & {"headset", "service"} else None, **{name: ended[name] for name in ("durable", "failed", "unknown")},
            "durable_ms": _measure([[save["ms"]] * 2 if save["ms"] is not None else "not_written" for save in saves if save["outcome"] == "durable"])}


def start(s: _Session, n: int) -> float | None:
    """When that line was, in ms since the session began."""
    when = s.whens[n]
    return None if when is None else when[0] - s.begun


def back(s: _Session, at: float) -> float | None:
    """How long after it the headset was there again, if it was."""
    for n, e in enumerate(s.order):
        there = e["event"] == "room" and e["details"].get("state") == "active" or e["event"] == "link" and e["details"].get("what") == "open"
        if there and (then := start(s, n)) is not None and at < then:
            return then - at
    return None


def left(s: _Session, at: float) -> bool:
    """
    Whether a break that was not mended is only how somebody stopped playing: the headset says that its app was put away (`away`,
    held.py), it was taken off about then, or the wearer said goodbye. Read by the review and by the session's notes (notes.py).
    """
    for n, e in enumerate(s.order):
        if (when := start(s, n)) is None or when < at - LEAVING:
            continue
        said = e["details"]
        if e["event"] == "unclosed" and e["device_role"] == "headset" and said.get("code") == "away":
            return True
        if e["event"] == "room" and said.get("why") == "not_ready" and when <= at + LEAVING:
            return True
        if e["event"] == "link" and said.get("code") == "left":
            return True
    return False


def _lost_for_good(s: _Session) -> float | None:
    """When the break began after which the headset was never there again."""
    lost = None
    for n, e in enumerate(s.order):
        if e["event"] != "room" or e["device_role"] != "service":
            continue
        if e["details"].get("state") == "suspended":
            lost = n if lost is None else lost
        elif e["details"].get("state") in ("active", "connected"):
            lost = None
    return None if lost is None else start(s, lost)


def _breaks(s: _Session) -> dict:
    """One that was never mended and is how somebody stopped playing is none: every session would have it."""
    away, gone_at = s.report["away"], _lost_for_good(s)
    never = [each for each in away if each["until"] in ("ending", None)]
    app_left = bool(never) and gone_at is not None and left(s, gone_at)
    if app_left:
        away = [each for each in away if each["until"] not in ("ending", None)]
    mended = [each for each in away if each["until"] in ("active", "connected")]
    return {"n": len(away) if "service" in s.roles else None, "recovered": len(mended), "ended": sum(1 for each in away if each["until"] == "ending"),
            "open": sum(1 for each in away if each["until"] is None), "why": _by(each["why"] for each in away),
            "never_came_back": (0 if app_left else len(never)) if "service" in s.roles else None, "app_left_ms": round(gone_at) if app_left else None,
            "recovery_ms": _measure([[each["ms"]] * 2 if each["ms"] is not None else "not_comparable" for each in mended])}


def _rating(entry: dict) -> int | None:
    rating = entry.get("rating")
    return rating if type(rating) is int and 1 <= rating <= 5 and entry.get("source") == "headset" else None


def _category(entry: dict) -> str:
    return entry.get("category") if entry.get("category") in CATEGORIES else "other"


def _feedback(s: _Session) -> dict:
    """`ratings` are the wearer's own numbers and no others."""
    ratings = [rating for entry in s.feedback if (rating := _rating(entry)) is not None]
    return {"markers": len(s.feedback), "by_category": _by(map(_category, s.feedback)), "by_source": _by(e.get("source") if e.get("source") in SOURCES else None for e in s.feedback),
            "rated": len(ratings), "ratings": {str(rating): ratings.count(rating) for rating in sorted(set(ratings))},
            "notes": sum(1 for entry in s.feedback if isinstance(entry.get("note"), str)), "partial": sum(1 for entry in s.feedback if s.partial(entry))}


def _missing(s: _Session) -> dict:
    lost, dropped = Counter(), Counter()
    for one in s.report["processes"]:
        lost[one["role"]] += one["missing"]
        dropped.update({why or "no_code": count for why, count in one["dropped"].items()})
    return {"sources": [role for role in ROLES if role not in s.roles], "unclosed": dict(Counter(e["device_role"] for e in s.order if e["event"] == "unclosed" and e["details"].get("code") != "away")), "lost": {role: count for role, count in lost.items() if count}, "dropped": dict(dropped),
            "unreadable_lines": s.unreadable, "unknown_versions": dict(s.versions), "unread_files": s.unread,
            "clock_unknown": sorted({one["role"] for one in s.report["processes"] if not one["clock_known"]})}


def _overview(s: _Session) -> dict:
    setup, pairing = _setup(s)
    actions, refused = _actions(s)
    every = list(s.wishes.values())
    known = "service" in s.roles

    def ended(outcome: str) -> dict:
        theirs = [_word(at["turn_over"]["details"].get("code")) for at in every if _outcome(at) == outcome]
        return {**_count(len(theirs) if known else None, len(every), sum(1 for at in every if _outcome(at) == "unknown")), "by_code": _by(theirs)}

    spans = {}
    for its in s.game.processes.values():
        if its[0]["device_role"] == "service":
            spans[its[0]["process_id"]] = max(e["monotonic_ms"] for e in its) - min(e["monotonic_ms"] for e in its)
    utc = min((at for e in s.order if (at := _utc(e)) is not None), default=None)
    return {
        "session_id": s.id, "began_utc_ms": None if utc is None else round(utc), "ms": round(sum(spans.values()), 1) if spans else None,
        "sources": {role: sum(1 for one in s.report["processes"] if one["role"] == role) for role in ROLES}, "events": len(s.order),
        "setup": setup, "pairing": pairing, "wishes": _wishes(s), "generation": _generation(s), "corrections": _corrections(s), "retries": _retries(s),
        "first_use": _first_use(s), "stops": ended("stopped"), "failures": ended("failed"), "actions": actions, "answered": _answered(s), "refused_actions": refused,
        "saves": _saves(s), "breaks": _breaks(s), "feedback": _feedback(s), "costs": _costs(s), "missing": _missing(s),
    }


def overview(data: Path, session_id: str) -> dict:
    """ValueError: that is no name of a session. LookupError: there is nothing of it."""
    with _reading:
        return _overview(_Session(data, session_id))


# ---------------------------------------------------------------------------- the timeline

def _is_error(e: dict) -> bool:
    kind, said = e["event"], e["details"]
    return (kind == "turn_over" and said.get("outcome") == "failed" or kind == "transcribed" and said.get("outcome") == "not_heard"
            or kind in ("acted", "confirmed") and said.get("code") not in (None, "done") or kind == "saved" and said.get("what") == "failed"
            or kind == "link" and said.get("what") == "closed" and said.get("code") is None
            or kind == "room" and said.get("state") == "suspended" and said.get("why") != "not_ready"       # a lifted headset is play
            or kind == "effect" and said.get("code") is not None or kind == "unclosed" and said.get("code") != "away" or kind == "dropped")


def _slow(s: _Session) -> set[str]:
    """The lines with which something that took long came to its end."""
    def over(a, b, most) -> bool:
        took = s.game.here(a, b)
        return took is not None and took > most

    slow, firsts, begun = set(), {}, {}
    for e in s.order:
        kind, said, process = e["event"], e["details"], e["process_id"]

        def above(name: str, most: float) -> bool:
            return _number(said.get(name)) and said[name] >= most

        if kind == "sample" and (above("late_ms", SLOW_LATE_MS) or above("waited_ms", SLOW_WAITED_MS) or above("slow_frames", SLOW_FRAMES)):
            slow.add(e["event_id"])
        elif kind == "turn_over" and _number(said.get("seconds")) and said["seconds"] > SLOW_TURN_SECONDS:
            slow.add(e["event_id"])
        elif kind == "input" and type(e.get("action")) is int:
            firsts.setdefault((process, e["action"]), e)
        elif kind == "confirmed" and type(e.get("action")) is int and over(firsts.get((process, e["action"])), e, SLOW_ACTION):
            slow.add(e["event_id"])
        elif kind == "saved":
            if said.get("what") == "begun":
                begun[process] = e
            elif over(begun.pop(process, None), e, SLOW_SAVE) or _number(said.get("ms")) and said["ms"] > SLOW_SAVE:      # one that says how long it took
                slow.add(e["event_id"])
    for at in s.wishes.values():
        for a, b, most in (("dispatched", "first_token", SLOW_FIRST_TOKEN), ("asked", "first_shown", SLOW_SHOWN), ("asked", "usable", SLOW_USABLE)):
            if over(at[a], at[b], most):
                slow.add(at[b]["event_id"])
    return slow


def _request(value) -> str | None:
    return value if isinstance(value, str) and _ID.fullmatch(value) else None


def _id_of(n: int, e: dict) -> str:
    return e["event_id"] if _NAME.fullmatch(e["event_id"]) else f"line-{n}"


def _event_item(s: _Session, n: int, e: dict, slow: set[str]) -> dict:
    when = s.whens[n]
    return {"id": _id_of(n, e), "kind": "event",
            "ms": [round(when[0] - s.begun, 1), round(when[1] - s.begun, 1)] if when else None, "role": e["device_role"], "process": e["process_id"], "event": e["event"],
            **{name: e[name] if type(e.get(name)) is int else None for name in ("epoch", "world_generation", "revision", "action", "attempt")},
            "request": _request(e.get("request_id")), "details": clean_details(e["details"]), "error": _is_error(e), "slow": e["event_id"] in slow}


def _feedback_item(s: _Session, entry: dict, notes: bool) -> dict:
    place, why = s.place(entry), s.partial(entry)
    ms = None
    if place and place[0] == s.game.reference:
        ms = [round(place[1] - s.begun, 1)] * 2
    item = {"id": f"feedback-{entry['event_id']}", "kind": "feedback", "ms": ms, "marker_id": entry.get("marker_id") if _NAME.fullmatch(str(entry.get("marker_id"))) else None,
            "source": entry.get("source") if entry.get("source") in SOURCES else None, "category": _category(entry), "rating": _rating(entry),
            "request": _request(entry.get("request_id")), "revision": entry.get("revision") if type(entry.get("revision")) is int else None, "partial": bool(why), "why": why}
    if notes and isinstance(entry.get("note"), str):
        item["note"] = private.redacted(entry["note"])[:1200]
    return item


def _in_order(events: list[tuple[int, dict]], marks: list[dict]) -> list:
    """Each marker before the first line that was certainly or probably later. Those that cannot be placed come last."""
    placed = sorted((mark for mark in marks if mark["ms"]), key=lambda mark: mark["ms"][0])
    out, next_ = [], 0
    for n, item in events:
        while next_ < len(placed) and item["ms"] and sum(item["ms"]) / 2 > placed[next_]["ms"][0]:
            out.append(placed[next_])
            next_ += 1
        out.append((n, item))
    return out + placed[next_:] + [mark for mark in marks if not mark["ms"]]


def _around(s: _Session, entry: dict) -> tuple[set[int], int]:
    """The lines from a minute before a marker to a quarter of a minute after it, and how many cannot be said to be in it or not."""
    place, found, unplaced = s.place(entry), set(), 0
    asked = _request(entry.get("request_id"))
    for n, e in enumerate(s.order):
        when = None
        if place and e["process_id"] == place[0]:
            when = (e["monotonic_ms"], e["monotonic_ms"])
        elif place and place[0] == s.game.reference:
            when = s.whens[n]
        if asked and e.get("request_id") == asked:
            found.add(n)
        elif when is None:
            unplaced += 1
        elif when[1] >= place[1] - BEFORE_MS and when[0] <= place[1] + AFTER_MS:
            found.add(n)
    return found, unplaced


def _of_request(s: _Session, request: str) -> set[int]:
    """One wish from end to end: its own lines, and the commits in which it was put down and seen."""
    def revision(e: dict) -> str | None:
        return _key(e) if all(type(e.get(name)) is int for name in ("world_generation", "revision")) else None

    revisions = {revision(e) for e in s.order if e.get("request_id") == request and e["event"] in ("first_placed", "first_shown", "usable", "turn_over")} - {None}
    return {n for n, e in enumerate(s.order)
            if e.get("request_id") == request or e["event"] in ("committed", "applied") and revision(e) in revisions}


def _words(s: _Session, requests: set[str]) -> dict:
    """What was kept of them with consent: there is nothing else to take it from."""
    out: dict[str, list] = {}
    for record in _records(s.data, "research", f"research-{s.id}.ndjson", s.id):
        request, kind, text = record.get("request_id"), _word(record.get("event")), record.get("text")
        if request in requests and kind and isinstance(text, str) and len(lines := out.setdefault(request, [])) < MOST_WORDS:
            lines.append({"event": kind, "text": private.redacted(text)[:1200]})
    return out


def timeline(data: Path, session_id: str, *, show: str = "", marker: str | None = None, request: str | None = None, after: str | None = None, at: str | None = None,
             include_research: bool = False, include_notes: bool = False) -> dict:
    """A page of what happened. `show`: one of SHOW. `after`: the `next` of the page before. `at`: an item whose place is wanted."""
    if show not in SHOW:
        raise ValueError("bad_show")
    if request is not None and _request(request) is None:
        raise ValueError("bad_request")
    with _reading:
        s = _Session(data, session_id)
        slow = _slow(s)
        keep = set(range(len(s.order)))
        marks = s.feedback
        window = None
        if marker is not None:
            entry = next((entry for entry in s.feedback if entry.get("marker_id") == marker), None)
            if entry is None:
                raise LookupError("no_such")
            keep, unplaced = _around(s, entry)
            why = s.partial(entry)
            window = {"marker_id": marker, "before_ms": BEFORE_MS, "after_ms": AFTER_MS, "partial": bool(why), "why": why, "unplaced": unplaced}
            here = s.place(entry)
            marks = [other for other in marks if other is entry or here and (there := s.place(other)) and there[0] == here[0] and here[1] - BEFORE_MS <= there[1] <= here[1] + AFTER_MS]
        if request is not None:
            keep &= _of_request(s, request)
            marks = [entry for entry in marks if entry.get("request_id") == request]
        if show == "feedback":
            keep = set()
        elif show:
            marks = []
            keep = {n for n in keep if (_is_error(s.order[n]) if show == "errors" else s.order[n]["event_id"] in slow if show == "slow" else s.order[n]["event"] in _WORLD)}
        # only the page is written out, the rest is only put in order
        stubs = [(n, {"ms": None if s.whens[n] is None else [s.whens[n][0] - s.begun, s.whens[n][1] - s.begun]}) for n in sorted(keep)]
        items = _in_order(stubs, [_feedback_item(s, entry, include_notes) for entry in marks])
        start, found = 0, None
        if after is not None or at is not None:
            ids = (_id_of(each[0], s.order[each[0]]) if isinstance(each, tuple) else each["id"] for each in items)
            found = next((i for i, each in enumerate(ids) if each == (at if after is None else after)), None)
            if after is None:
                start = max(0, (found or 0) - LEAD)
            elif found is None:
                raise ValueError("bad_after")
            else:
                start = found + 1
        page = [_event_item(s, each[0], s.order[each[0]], slow) if isinstance(each, tuple) else each for each in items[start:start + PAGE]]
        answer = {"session_id": session_id, "show": show, "total": len(items), "items": page, "next": page[-1]["id"] if start + PAGE < len(items) else None}
        if after is None and at is not None:
            answer["found"] = found is not None         # (whoever only pressed a note gets the first page, and no error)
        if window is not None:
            answer["window"] = window
        if include_research:
            answer["words"] = _words(s, {item["request"] for item in page if item["request"]})
        return answer


# ---------------------------------------------------------------------------- which there are

def _ends(data: Path, name: str) -> list[dict]:
    raw = retention.read_regular(data / "trace", name, tail=16_384) or b""
    found = [e for line in raw.decode("utf-8", errors="replace").splitlines() if (e := _event(line))]
    return [found[0], found[-1]] if found else []


def sessions(data: Path) -> dict:
    """Newest first. Of each file only the two ends are read."""
    found: dict[str, list[tuple[str, str]]] = {}
    for folder, name, session_id, _, _ in retention.session_files(data):
        if folder == "trace" or name.startswith("notes-"):
            found.setdefault(session_id, []).append((folder, name))
    out = []
    for session_id, files in found.items():
        roles, spans, began = Counter(), {}, []
        for name in (name for folder, name in files if folder == "trace" and name.startswith("trace-")):
            role = name.split("-")[2]
            roles[role] += 1
            if ends := _ends(data, name):
                spans.setdefault(role, []).append(max(ends[1]["monotonic_ms"] - ends[0]["monotonic_ms"], 0))
                began += [at for at in (_utc(ends[0]),) if at is not None]
        notes = {item.get("event_id") for item in _records(data, "feedback", f"notes-{session_id}.ndjson", session_id) if isinstance(item.get("event_id"), str)}
        times = next((spans[role] for role in ("service", "host", "headset") if role in spans), None)
        out.append({"session_id": session_id, "began_utc_ms": round(min(began)) if began else None, "ms": round(sum(times), 1) if times else None,
                    "sources": {role: roles[role] for role in ROLES}, "markers": len(notes), "notes": ("notes", f"notes-{session_id}.json") in files})
    out.sort(key=lambda one: (one["began_utc_ms"] or 0, one["session_id"]), reverse=True)
    return {"sessions": out[:MOST_SESSIONS], "more": max(len(out) - MOST_SESSIONS, 0)}
