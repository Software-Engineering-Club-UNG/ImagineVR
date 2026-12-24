"""What a script would come to, told to whoever wrote it before anybody is sent it (`POST /v1/agent/check`).

The lines go where a turn's lines go (statements.py) and are held to the same: what they mean, who may write them, how they are
repaired, what is locked, whether the game in them can be played (playable.py). Only the place is another: an empty one, or one made of
the statements that come with the script, which nobody else has and which is gone with the answer. Nothing is said aloud, pictured or
modelled, no model is asked to put a game right, and no session is looked at.

`script` is what the player would be sent, in that order; checked again it comes to itself. `lines` tells of every line that was written,
by its own number, what became of it and which lines of `script` it is now, for a line can become several, or wait for a later one. What
the check had to write itself to make a game work is under `added`.
"""

from __future__ import annotations

import asyncio
import difflib
import json
import logging
import time
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from math import isclose, isfinite
from typing import NamedTuple

from . import expr, joints, policy, private, saves
from .assets import _suggested
from .catalog import Catalog
from .fix import name_of
from .language import canonical, parse_line
from .locks import Locks
from .playable import Game, Playable
from .session import Session
from .statements import Statements, Turn
from .turn import Caps
from .waiting import PLACES, Waiting

log = logging.getLogger("imagine.proposed")

MOST_LINES = 400
MOST_LETTERS = 200_000      # in all of them
LONGEST = 20_000            # in one
MOST_BYTES = 2 * (MOST_LETTERS + saves.MAX_BYTES)       # of the request, where a quote takes two
MOST_SENT = 4000            # statements it may come to: one line can be about all there is
DEEPEST = 12                # one thing within another, in a line
MOST_ASKED = 400            # times the checker is asked again what a field was for
MOST_LIKE = 24              # names that are looked for among those there are
MOST_STRANGE = 100          # assets it may name that nobody has: each is held against the whole library
SECONDS = 20.0              # for all of it
MOST_WAITING = 8            # requests, for there is one looked at at a time
CHECKING = ThreadPoolExecutor(1, thread_name_prefix="check")

WHO = ("agent",)
STATUS = {
    "accepted": "It is played as it was written; what it left open is filled in.",
    "adjusted": "It is played, and something in it is not as it was written: see `changes` and `problems`.",
    "skipped": "It is not played.",
    "unresolved": "It speaks of something that is not there, or waits for what can never happen: it does not do what it says.",
}
CODES = {
    "not_a_statement": "It is not one JSON object with an `op`.",
    "unknown_op": "There is no such operation.",
    "not_for_this_player": "This player has not got what it `needs`.",
    "not_allowed": "That is only the user's to ask for.",
    "nothing_usable": "What it cannot do without is missing or cannot be read.",
    "refused": "It cannot be done here, for the reason given.",
    "noted": "It is played, but not quite as it was asked for.",
    "locked": "The user has locked `target`.",
    "overtaken": "While it waited for an asset, a later line took its place or cleared it away.",
    "nothing_to_tell": "It tells of something that was not done.",
    "waited": "It is played later than it was written, once `asset` had been made.",
    "unknown_asset": "Neither the library nor a `make` has `asset`. The player would see `stands_in`, or a labelled block if that is null.",
    "asset_comes_later": "`asset` is only made further down, and here it has to be made before it is named. Until then it is `stands_in`.",
    "unknown_target": "Nothing here is called `target`.",
    "target_comes_later": "`target` is only put there further down, and this is done at once.",
    "mended": "It could never have happened as it was written, and a line under `added` puts that right.",
    "impossible": "It can never happen. `kind` is what stands in the way and `target` its name.",
}
CHANGES = {
    "from": "What was written there. Without it, `to` was left open and is filled in.",
    "to": "What is there now. Without it, there is no such field in the line as it is played.",
    "as": "The fields it was read as.",
    "ignored": "Leaving it out changes nothing.",
}
_LOST = frozenset(("unknown_asset", "asset_comes_later", "unknown_target", "target_comes_later", "impossible"))
_AT_ONCE = frozenset(("modify", "remove", "speak"))     # done to what is there at that moment, and never again
_USER = frozenset(("player", "ride"))


class Refused(ValueError):
    """It is not looked at. `status` is what that is over HTTP."""

    def __init__(self, status: int, why: str):
        super().__init__(why)
        self.status = status


class Nothing:
    """What a statement sets going beside itself (statements.Effects): here nothing."""

    def voice(self, text, voice):
        return None

    def picture(self, kind, prompt):
        return None

    def model(self, rough, brief, nth):
        return False

    def drop(self, *kind):
        pass


class Sent(NamedTuple):
    """A line of the script as it would be sent."""
    text: str                   # written out at once: a door that is locked later is locked in the very statement that built it
    of: tuple["Line", ...]
    lacks: str = ""             # the asset it is to be, when nobody has it
    why: str = ""               # why it was added, if it was


class Held(Locks):
    """What is locked, and which of it the line that is being looked at is about."""
    about: tuple = ()

    def _judged(self, stmt: dict, held: frozenset) -> tuple[list[dict], list[str]]:
        done, left = super()._judged(stmt, held)
        self.about = (*self.about, *left)
        return done, left


class Line(dict):
    """A statement as it was written, and what has become of it."""

    def __init__(self, number: int, raw: dict):
        super().__init__(raw)
        self.number = number
        self.op: str | None = None
        self.stmt: dict | None = None           # as it was repaired
        self.changes: list[dict] = []
        self.problems: list[dict] = []
        self.missed: dict[str, str] = {}        # an asset nobody had when it was named, and what it was taken for
        self.waited = ""

    def problem(self, code: str, message: str = "", **more) -> None:
        found = {"code": code, **more, "message": message or CODES[code]}
        if found not in self.problems:
            self.problems.append(found)

    def status(self, played: bool) -> str:
        codes = {problem["code"] for problem in self.problems}
        if codes & _LOST:
            return "unresolved"
        if not played:
            return "skipped"
        return "adjusted" if codes - {"waited"} or any("from" in change for change in self.changes) else "accepted"


# ---------------------------------------------------------------------------- what the repair changed

def _plain(text: str) -> str:
    return " ".join(text.casefold().replace("_", " ").replace("-", " ").split())


def _same(was, now) -> bool:
    """Would whoever wrote the one take the other for it?"""
    if isinstance(was, bool) or isinstance(now, bool):
        return was is now
    if isinstance(was, (int, float)) and isinstance(now, (int, float)):
        try:
            return isclose(was, now, rel_tol=0.0, abs_tol=1e-4)      # (fix.num keeps four places)
        except OverflowError:
            return False
    if isinstance(was, str) and isinstance(now, str):
        if _plain(was) == _plain(now):
            return True
        tree = expr.parse(was)
        return tree is not None and tree == expr.parse(now)      # `score>=3` is written `score >= 3`
    if isinstance(was, list) and isinstance(now, list):
        return len(was) == len(now) and all(map(_same, was, now))
    return was == now


def _short_for(was, now) -> bool:
    """A lamp's colour for all there is to a lamp, or a point on the ground for one in the air: nothing in it has been changed, and the rest is filled in."""
    if isinstance(was, list) and isinstance(now, list):
        return len(was) == 2 and len(now) == 3 and _same(was, [now[0], now[2]])
    return isinstance(now, dict) and not isinstance(was, (dict, list)) and any(_same(was, each) for each in now.values())


def _differ(was, now, path: tuple = ()):
    """Every place where they do, as (path, what it was, what it is); a place that one of them has not got is given as Ellipsis."""
    if isinstance(was, dict) and isinstance(now, dict):
        for key, value in was.items():
            if key in now:
                yield from _differ(value, now[key], (*path, key))
            elif value is not None:
                yield (*path, key), value, ...
        for key, value in now.items():
            if key not in was:
                yield (*path, key), ..., value
    elif isinstance(was, dict) and isinstance(now, list) and len(now) == 1:       # one thing where there may be several
        yield from _differ([was], now, path)
    elif isinstance(was, list) and isinstance(now, list) and len(was) == len(now) and any(isinstance(each, (dict, list)) for each in was):
        for i, (one, other) in enumerate(zip(was, now)):
            yield from _differ(one, other, (*path, i))
    elif not _same(was, now):
        yield path, ... if _short_for(was, now) else was, now


def _without(value, path: tuple):
    """The same but for what is at that place."""
    key, *rest = path
    if isinstance(value, dict):
        return {k: _without(v, rest) if k == key else v for k, v in value.items() if rest or k != key}
    if isinstance(value, list) and isinstance(key, int):
        return [_without(v, rest) if i == key else v for i, v in enumerate(value)] if rest else value[:key] + value[key + 1:]
    return _without(value, rest) if rest else value       # (written as one thing, and told as the first of a list)


def _named(path: tuple) -> str:
    return "".join(f"[{part}]" if isinstance(part, int) else f".{part}" for part in path).lstrip(".")


def _told(value):
    """As JSON can say it, a number too big for it in words; and 3.0 as 3, for the checker gives back the one or the other of the same line."""
    if isinstance(value, dict):
        return {key: _told(each) for key, each in value.items()}
    if isinstance(value, list):
        return [_told(each) for each in value]
    if isinstance(value, float):
        return str(value) if not isfinite(value) else int(value) if value.is_integer() else value
    return value


def _json(stmt: dict) -> str:
    return json.dumps(_told(stmt), separators=(",", ":"), ensure_ascii=False)


# ---------------------------------------------------------------------------- the lines, as a turn plays them

class Proposed(Statements):
    """The lines of a script, each of which is told apart from the others."""

    def __init__(self, session: Session, checker, caps: Caps):
        turn = Turn.begun(session, "agent", "", caps, depth=0, locks=Held(session.world) if caps.locks else None)
        super().__init__(turn, session, checker, Playable(checker, watching=caps.play, limits=turn.limits), Nothing())
        self.caps = caps
        self.line: Line | None = None           # whose statement is being looked at
        self.of: dict[int, tuple[Line, dict]] = {}      # whose each statement is, which is held on to so that no other is ever found where it was
        self.sent: list[Sent] = []
        self.again = ""                         # the style that has just been said once more, after a `clear`
        self.closing: list[Line] = []           # who says what has to wait for the end
        self.wrote: dict[str, Line] = {}        # "rule:game_over", and who wrote it last
        self.asked = 0
        self.like: dict[tuple, list[str]] = {}
        self.strange: dict[str, str] = {}       # what each name that nobody had was taken for
        self.until = time.monotonic() + SECONDS
        self._asset, checker.asset = checker.asset, self._watched

    def put(self, line: Line) -> None:
        if time.monotonic() > self.until:
            raise Refused(413, "that takes too long to look at in one go: send a part of it")
        sent = self.play(line, True, WHO)
        self.line = line
        self._send(sent)
        self.line = None

    def _send(self, stmts: list[dict]) -> None:
        for stmt in stmts:
            line, _ = self.of.get(id(stmt), (None, None))
            if line is None:
                continue        # a note, or that it is being built: what those say is told of the line
            text = _json(shown := self._as_named(line, stmt))
            if text == self.again:
                self.sent.pop()         # it is written where it would be said again anyway: once is enough
            self.sent.append(Sent(text, (line,), "" if shown is stmt else shown["asset"]))
            self.again = text if stmt["op"] == "style" and line is not self.line else ""
        if len(self.sent) > MOST_SENT:
            raise Refused(413, f"that comes to more than {MOST_SENT} statements")

    def _play(self, raw: dict, strict: bool, source: tuple, waited: bool = False) -> list[dict]:
        before, self.line = self.line, raw
        locks = self.turn.locks
        if locks:
            locks.about = ()
        try:
            out = super()._play(raw, strict, source, waited)
            if any(entry.raw is raw for entry in self.waiting.entries):
                raw.waited = next(entry.asset for entry in reversed(self.waiting.entries) if entry.asset)
        finally:
            self.line = before
        for name in locks.about if locks else ():
            raw.problem("locked", target=name)
        if locks and locks.over and not out and raw.stmt and not raw.problems:
            raw.problem("locked", "An earlier line would have taken away what the user has locked, so nothing after it is played.")
        return out

    def _admitted(self, raw: dict, source: tuple) -> tuple[str, dict] | None:
        found = super()._admitted(raw, source)
        raw.op = canonical(raw.get("op"), True)
        if raw.op is None:
            raw.problem("unknown_op")
        elif raw.op in policy.FORBIDDEN["agent"]:
            raw.problem("not_allowed")
        elif found is None:
            self._unfit(raw)
        return found

    def _unfit(self, line: Line) -> bool:
        if self.caps.plays(line.op):
            return False
        line.problem("not_for_this_player", needs=[name for name in Caps.KNOWN if not Caps(",".join(each for each in Caps.KNOWN if each != name)).plays(line.op)])
        return True

    def _repaired(self, op: str, raw: dict, strict: bool, source: tuple) -> tuple[dict | None, list[dict]]:
        counted = self.session.world._auto
        raw.missed.clear()
        stmt, told = super()._repaired(op, raw, strict, source)
        if stmt is None:
            if told and not self._unfit(raw):
                raw.problem("refused", told[0]["text"])
                for name in filter(None, map(name_of, [raw.get("on"), *(raw["ids"] if isinstance(raw.get("ids"), list) else [])])):
                    self._there(raw, op, name)
            return stmt, told
        for note in told:
            raw.problem("noted", note["text"])
        raw.stmt = stmt
        raw.changes = self._changed(raw, stmt, counted)
        return stmt, told

    def _accepted(self, op: str, raw: dict, stmt: dict, source: tuple) -> list[dict]:
        self.of[id(stmt)] = raw, stmt
        if op in _AT_ONCE and stmt.get("id"):
            self._there(raw, op, stmt["id"])
        name = stmt.get("id") or stmt.get("name")
        if op in ("when", "stage", "var") and name:
            self.wrote[f"{'rule' if op == 'when' else op}:{name}"] = raw
        return super()._accepted(op, raw, stmt, source)

    def _say(self, stmt: dict, who: str) -> list[dict]:
        held = self.turn.fallback_say
        out = super()._say(stmt, who)
        if self.turn.fallback_say is not held:
            self.closing.append(self.line)
        elif not out:
            self.line.problem("nothing_to_tell")
        return out

    def _modelled(self, raw: dict, stmt: dict, who: str) -> None:
        """Nobody is set to work on it, and that it is wanted in detail is still said."""

    # ---- what it speaks of

    def _watched(self, value, strict: bool, scale=None) -> str | None:
        """Checker.asset, with a note of what was only taken for something."""
        name = self.checker.meant(name_of(value), scale)
        if strict or not name or self.checker.knows(name) or self.checker.catalog.alias("asset", name):
            return self._asset(value, strict, scale)
        if name not in self.strange:
            if len(self.strange) >= MOST_STRANGE:
                raise Refused(413, f"it names more than {MOST_STRANGE} assets that nobody has")
            self.strange[name] = self._asset(value, strict, scale)
        if self.line is not None:
            self.line.missed[name] = self.strange[name]
        return self.strange[name]

    def _as_named(self, line: Line, stmt: dict) -> dict:
        """What is put there by a name that nobody has keeps that name: whoever is sent it finds what to stand in for it, and nobody takes that for what was meant."""
        name = self.checker.meant(name_of(line.get("asset")), line.get("scale")) if stmt["op"] in PLACES else ""
        return {**stmt, "asset": name} if name in line.missed else stmt

    def _known(self, name: str, op: str = "") -> bool:
        """Is there something of that name, or could a rule here ever bring it?"""
        world = self.session.world
        if name in _USER or world.targets(name):
            return True
        if op == "remove" and (name in world.rules or any(key.split(":", 1)[1] == name for key in world.extras)):
            return True
        try:
            game = Game(world)
            return name in game.zones or name in game.joints or bool(game.from_whom(name))
        except Exception as exc:  # noqa: BLE001 - as in Playable.faults: a scene may hold statements no checker would have let through
            log.error("could not tell what is in this scene: %s", private.failure(exc))
            return True

    def _there(self, line: Line, op: str, name: str) -> None:
        if not self._known(name, op):
            line.problem("unknown_target", target=name, suggestions=self._alike(name))

    def _alike(self, name: str) -> list[str]:
        """What there is that it could have been meant for."""
        world = self.session.world
        return self._liked(("thing", name), lambda: difflib.get_close_matches(name, [*world.things, *world.rules, *(key.split(":", 1)[1] for key in world.extras)], 3, 0.7))

    def _liked(self, key: tuple, look) -> list[str]:
        if key not in self.like:
            self.like[key] = look() if len(self.like) < MOST_LIKE else []
        return self.like[key]

    # ---- what was done to it

    def _changed(self, raw: Line, stmt: dict, counted: int) -> list[dict]:
        """What is not as it was written (`from`), what it is now (`to`), and what it had left open (`to` alone)."""
        out: list[dict] = []
        found = list(_differ(raw, self._as_named(raw, stmt)))
        new = [(path, now) for path, was, now in found if was is ...]
        for path, was, now in found:
            change = {"field": _named(path)}
            if was is not ...:
                change["from"] = _told(was)
            if now is not ...:
                change["to"] = _told(now)
            elif beside := [_named(where) for where, value in new if where[:-1] == path[:-1] and _same(was, value)]:
                change["as"] = beside
            elif self.asked < MOST_ASKED:
                self.asked += 1
                other = self._asked_again(_without(dict(raw), path), counted)
                if other == stmt:
                    change["ignored"] = True
                elif other and (read := [_named(where) for where, _, _ in _differ(other, stmt)]):
                    change["as"] = read
            out.append(change)
        return out

    def _asked_again(self, raw: dict, counted: int) -> dict | None:
        """What the checker would have made of this instead. It is as if nobody had asked."""
        checker, world, line = self.checker, self.session.world, self.line
        kept = checker.problem, checker.remark, list(checker.missing), set(checker.made_now), world._auto
        self.line, world._auto = None, counted
        try:
            return checker.repair(raw, strict=False)
        finally:
            checker.problem, checker.remark, checker.missing, checker.made_now, world._auto = kept
            self.line = line

    # ---- once all of it is written

    def finish(self) -> None:
        """What nobody made is played as it is, the game is put right where there is one way to, and what is still wrong is told."""
        for entry in self.waiting.rest():
            self._send(self.play(entry.raw, False, entry.source))
        faults = self.playable.faults()
        mended = self.playable.mend()
        left = {fault.key for fault in self.playable.faults()}
        gone = [fault for fault in faults if fault.key not in left]
        for stmt in mended:
            key = f"{'rule' if stmt['op'] == 'when' else stmt['op']}:{stmt.get('id') or stmt.get('name')}"
            about = [fault for fault in gone if fault.owner == key or key in fault.uses] or gone
            whose = [self.wrote[key]] if key in self.wrote else [line for fault in about for line in self._whose(fault)]
            self.sent.append(Sent(_json(stmt), tuple({line.number: line for line in whose}.values()), why="; ".join(dict.fromkeys(fault.why for fault in about))))
        for fault in faults:
            for line in self._whose(fault):
                line.problem("impossible" if fault.key in left else "mended", fault.why, kind=fault.kind, target=fault.name, of=fault.owner)
        if self.closing:
            self.sent.append(Sent(_json(self.turn.fallback_say), tuple(self.closing)))
        self._settle()

    def _settle(self) -> None:
        """The script in the order in which it would be played if it were sent as it now is: what waits for an asset that nobody has comes last."""
        if not any(each.lacks for each in self.sent):
            return
        waiting, first, last = Waiting(WHO), [], []
        for each in self.sent:
            stmt = json.loads(each.text)
            if waits := each.lacks or waiting.holds(WHO, stmt["op"], stmt):
                waiting.add(WHO, stmt["op"], stmt, each.lacks)
            (last if waits else first).append(each)
        self.sent = first + last

    def _whose(self, fault) -> list[Line]:
        """Who wrote what can never happen; or, of a rule that was there before, what has spoilt it."""
        return [self.wrote[fault.owner]] if fault.owner in self.wrote else [self.wrote[key] for key in sorted(fault.uses) if key in self.wrote]

    def judge(self, line: Line, played: bool) -> None:
        """What can only be told of a line now that everything is there that is going to be."""
        said = json.dumps(line.stmt) if line.missed else ""
        for name, got in line.missed.items():
            if self.checker.knows(name):
                if got != name or f'"{name}"' not in said:
                    line.problem("asset_comes_later", asset=name, stands_in=got if got != name else None)
            else:
                line.problem("unknown_asset", asset=name, stands_in=got if got != name else None,
                             suggestions=self._liked(("asset", name), lambda: [each for each, _ in _suggested(self.checker.catalog, name, None)[:5]]))
        stmt = line.stmt or {}
        if played and stmt.get("op") in ("joint", "fx", "zone") and self.session.world.extras.get(f"{stmt['op']}:{stmt['id']}") is stmt:
            for name in filter(None, joints.ends(stmt) if stmt["op"] == "joint" else (stmt.get("on"),)):
                if isinstance(name, str):
                    self._there(line, stmt["op"], name)
        for problem in line.problems:
            if problem["code"] == "unknown_target" and self._known(problem["target"], line.op or ""):
                problem.update(code="target_comes_later", message=CODES["target_comes_later"])
                problem.pop("suggestions", None)
        if played:
            if line.waited and self.checker.knows(line.waited):
                line.problem("waited", asset=line.waited)
        elif not line.problems and not self._unfit(line):
            line.problem("overtaken" if line.waited else "nothing_usable")


# ---------------------------------------------------------------------------- the whole of it

def _written(text: str) -> dict | None:
    """The line as a statement, if it is one, and no deeper than any there is."""
    raw = parse_line(text)
    within, depth = [raw], 0
    while within and depth <= DEEPEST:
        within = [each for value in within if isinstance(value, (dict, list)) for each in (value.values() if isinstance(value, dict) else value)]
        depth += 1
    return None if within else raw


def read(body: bytes) -> tuple[str, str]:
    """The script and the place it is for, out of the request."""
    try:
        said = json.loads(body)
    except (ValueError, RecursionError):
        said = None
    if not isinstance(said, dict) or not isinstance(said.get("script"), str) or not isinstance(said.get("scene"), (str, type(None))):
        raise Refused(400, 'send {"script": "...", "scene": "..."}, each one statement a line; `scene` may be left out')
    script, scene = said["script"], said.get("scene") or ""
    lines = script.split("\n")
    if len(script) > MOST_LETTERS or len(lines) > MOST_LINES:
        raise Refused(413, f"a script has at most {MOST_LINES} lines and {MOST_LETTERS} letters")
    if long := next((number for number, line in enumerate(lines, 1) if len(line) > LONGEST), None):
        raise Refused(413, f"line {long} is longer than {LONGEST} letters")
    if len(scene.encode("utf-8", "replace")) > saves.MAX_BYTES or sum(1 for line in scene.split("\n") if line.strip()) > saves.MAX_STATEMENTS:
        raise Refused(413, f"a scene has at most {saves.MAX_STATEMENTS} statements and {saves.MAX_BYTES} bytes")
    return script, scene


def _played(proposed: Proposed, script: str) -> list[dict]:
    """What there is to tell of each line, once all of them have been played."""
    lines: list[Line] = []
    for number, text in enumerate(script.split("\n"), 1):
        if not text.strip():
            continue
        raw = _written(text)
        lines.append(Line(number, raw or {}))
        if raw is None:
            lines[-1].problem("not_a_statement")
        else:
            proposed.put(lines[-1])
    proposed.finish()
    becomes: dict[int, list[int]] = {line.number: [] for line in lines}
    for number, sent in enumerate(proposed.sent, 1):
        for line in sent.of:
            becomes[line.number].append(number)
    told = []
    for line in lines:
        now = becomes[line.number]
        proposed.judge(line, bool(now))
        told.append({"line": line.number, "op": line.op, "status": line.status(bool(now)), "becomes": now, "changes": line.changes, "problems": line.problems})
    return told


def check(catalog: Catalog, header: str | None, script: str, scene: str = "") -> dict:
    """What would become of each line, for the player with those capabilities, or one that has them all when none are told."""
    caps = Caps(",".join(Caps.KNOWN) if header is None else header)
    library = caps.library(catalog)
    session = Session("check")
    stood = saves.restore(session, scene.encode("utf-8", "replace"), library)
    proposed = Proposed(session, caps.checker(library, session.world), caps)
    try:
        told = _played(proposed, script)
    except Refused:
        raise
    except Exception as exc:  # noqa: BLE001 - of what the checker has let through nothing does this; a scene is taken as it is given
        if not stood:
            raise
        log.warning("a scene that cannot be built on: %s", private.failure(exc))
        raise Refused(400, "something in that scene is not as a player keeps it: a scene is made of lines of `script` from this check, or of a saved place") from exc
    count = Counter(each["status"] for each in told)
    return {
        "catalog_version": catalog.version,
        "negotiated": header is not None,
        "ok": not count["skipped"] and not count["unresolved"],
        "counts": {status: count[status] for status in STATUS},
        "scene": {"statements": stood, "left_out": sum(1 for line in scene.split("\n") if line.strip()) - stood},
        "lines": told,
        "added": [{"line": number, "of": [line.number for line in sent.of], "why": sent.why} for number, sent in enumerate(proposed.sent, 1) if sent.why],
        "script": "\n".join(sent.text for sent in proposed.sent),
        "about": {"status": STATUS, "changes": CHANGES, "codes": {code: CODES[code] for code in sorted({problem["code"] for line in told for problem in line["problems"]})}},
    }


def answer(catalog: Catalog, header: str | None, body: bytes) -> bytes:
    """The whole of a request, in a thread of its own."""
    return json.dumps(check(catalog, header, *read(body)), separators=(",", ":"), ensure_ascii=False, allow_nan=False).encode()


_in_hand: set[object] = set()


async def answered(catalog: Catalog, header: str | None, body: bytes) -> bytes:
    if len(_in_hand) >= MOST_WAITING:
        raise Refused(503, "too many scripts are being checked: try again in a moment")
    _in_hand.add(mine := object())
    try:
        return await asyncio.get_running_loop().run_in_executor(CHECKING, answer, catalog, header, body)
    finally:
        _in_hand.discard(mine)
