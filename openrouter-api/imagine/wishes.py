"""
What the wearer asks for: each wish is one turn of the builder and is paid for once, whatever the network does. docs/hosted-play.md, "Saying
and building".

Like the room, this listens to nothing and waits for nothing. Whoever has the connections says what has come and calls `look` ten times a
second; what is to be said goes into the room's `out`, so that it stays in one order with all else, and what became of it into `past`, for the
trace. It is kept here and nowhere else, and is gone when the wearer is.
"""

from __future__ import annotations

import hashlib
import json
from collections import Counter, deque
from collections.abc import Callable
from typing import NamedTuple

from . import config, prefs
from .research import Grant
from .room import WORLD, Clock, Refused, Room
from .traces import SPENT

OPEN = 8                    # that are not over yet, those on their way counted
MOST = 10_000               # of one participant, all in all
HANGS = 30.0                # so long the world may say nothing about a wish that waits for it
TOLD, TOLD_BYTES, TOLD_OF = 128, 65_536, 32         # of the last 32 wishes the last lines
AT_ONCE = 16                # lines in answer to one question: eight wishes asked after together must not be more than a headset can be told
ENDS = ("done", "stopped", "failed")
DRAFTS = ("check", "unsure")             # why a wish of spoken words is over when they are only shown
DRAFT_KEEPS = 600.0                       # seconds: after longer than that they are not built unsaid
WORKSHOP = b'{"workshop":true}'      # for the words of a wish: the workshop is asked for (workshop.py)
FREE = dict.fromkeys(SPENT, 0)
FOR_THE_WEARER = ("transcript", "think", "note", "say", "error", "prefs", "saves")       # the world gets no more than their name
NOT_THE_WORLD = (*FOR_THE_WEARER, "ready", "status", "done")

WORDS = {
    "not_now": "The world on the Mac stands still just now. This is sent as soon as it goes on.", "full": "Wait until something is built, or take one back.",
    "reused": "Something went wrong between the headset and the Mac.", "unknown": "I don't know what became of that. It may have cost something. Say it again if you still want it.",
    "nothing_said": "There were no words in that.", "bad_sound": "That recording can't be read. Say it again.", "wish_too_long": "That was too long. Say it in less than thirty seconds.",
    "not_heard": "I didn't catch that. Hold the button and say it again.", "not_made_out": "I couldn't make out what you said. Say it again.",
    "too_often": "That was a lot at once. Wait a moment, then say it again.", "nobody_there": "They are no longer here, so nobody heard that. Say it again.",
    "lost_place": "The Mac keeps losing this place, so that was not done. Nothing here is lost: say it again in a moment.",
    "check": "Build it, say it again, or never mind.", "unsure": "I'm not sure that I heard that right.",
    "stale": "That was not built: too much has happened since. Say it again.",
    "lacks": "Install the matching app and headset build.", "not_empty": "Something of yours is already in this world, so the workshop stays closed. Empty the world first, then try again.",
    "begun": "That is being built already.", "old_world": "Another world has taken the place of this one.", "broke": "Something went wrong on the Mac. What's built so far stays; try again.",
}


class Words(NamedTuple):
    """What was said, as it came."""
    kind: str               # audio/wav or application/json
    data: bytes
    to: str = ""            # a character's id, or the builder
    preferences: str = ""
    check: str = ""         # show it first: always, or when the recogniser is unsure
    checked: str = ""       # the wish in which these words were shown, and the wearer has said to build them

    @property
    def digest(self) -> bytes:
        more = (self.check.encode(), self.checked.encode()) if self.check or self.checked else ()
        return hashlib.sha256(b"\0".join((self.kind.encode(), self.to.encode(), self.data, *more))).digest()

    @property
    def text(self) -> str:
        """Of a recording nothing: that is found out later."""
        return "" if self.kind == "audio/wav" else str(json.loads(self.data).get("text") or "")

    @property
    def workshop(self) -> bool:
        return self.kind == "application/json" and self.data == WORKSHOP


class Wish:
    def __init__(self, request: str, by: str, words: Words | None = None, grant: Grant | None = None):
        self.request, self.by = request, by
        self.grant = grant
        self.words, self.digest = words, words.digest if words else None
        self.to = words.to if words else ""
        self.checked = words.checked if words else ""
        self.workshop = bool(words and words.workshop)
        self.state, self.code, self.message = "heard", None, None
        self.tries = 0                          # how often the world has asked for its turn and was answered
        self.trying = self.begun = False        # it is being looked at; its answer has begun
        self.stopping = False                   # nobody wants it any more, and the world has not said yet what stays
        self.written = False                    # the answer is over, one way or another
        self.cut: Callable[[], None] | None = None          # tells whoever does the turn that it is over
        self.lines, self.last_built = 0, 0      # of the answer, and which was the last that builds
        self.pending: deque[tuple[int, dict]] = deque()     # for the wearer, when the world has got so far
        self.problem: tuple[str, str] | None = None         # the code and the words of what went wrong
        self.i, self.told, self.told_bytes = 0, deque(), 0
        self.line, self.landed, self.g, self.rev = 0, 0, None, None         # how far the world is
        self.ready: dict | None = None          # what is told when all that it names stands
        self.asked = self.calls = 0             # requests that a provider has taken or may have, and all that were sent
        self.drafted: tuple[int, int, float] | None = None      # words that were shown and not built: the world, the epoch and when
        self.built = ""                         # the wish that has built them since
        self.quiet = 0.0                        # so long nothing has come from the world, when something should
        self.begun_at = 0.0
        self.spent: dict | None = None          # what its turns cost, as far as they have said
        self.summed = self.costed = False       # its end has been written down, and that with what it cost

    @property
    def over(self) -> bool:
        return self.state in ENDS

    @property
    def in_hand(self) -> bool:
        return not self.over and (self.trying or self.begun)

    def turn(self) -> dict:
        return {"request": self.request, "by": self.by, "state": self.state, "code": self.code, "message": self.message, "told": self.i, "landed": self.landed, "asked": self.asked, "g": self.g, "rev": self.rev, **({"workshop": True} if self.workshop else {})}


class Wishes:
    def __init__(self, room: Room, clock: Clock, left: Callable[[str], None] = lambda participant: None):
        """`left`: that wearer has gone, and whatever else is kept of what they said goes too."""
        self.room, self._clock, self._left = room, clock, left
        self.past: list[dict] = []
        self._looked = clock.now()
        self._out: dict[str, tuple[Wish, str, int]] = {}            # turns that have not said what they cost, also of who has gone
        self._anew()

    def _anew(self) -> None:
        self.participant, self._trace, self._epoch = self.room.participant, self.room.trace, self.room.epoch
        self._all: dict[str, Wish] = {}
        self._coming: Counter[str] = Counter()          # whose words are on their way
        self._begun: deque[float] = deque()             # when, in the last minute

    def _open(self) -> list[Wish]:
        """In the order in which they were said."""
        return [wish for wish in self._all.values() if not wish.over]

    def _new(self) -> list[str]:
        """On their way, and never heard of before."""
        return [request for request in self._coming if request not in self._all]

    # ---- time

    def look(self) -> None:
        """Whose wishes these are, and whether one of them hangs. Every other method begins with this."""
        self.room.look()
        now = self._clock.now()
        passed, self._looked = min(now - self._looked, 1.0), now        # who was late cannot say that nothing has come
        if self.room.participant != self.participant:
            self._forget()
        self._epoch = self.room.epoch
        if self.room.state != "active":
            return
        for wish in self._awaited():
            wish.quiet += passed
            if wish.quiet >= HANGS:
                self._over(wish, "stopped" if wish.stopping else "failed", None if wish.stopping else "broke")

    def _awaited(self) -> list[Wish]:
        """About which the world should say something."""
        waiting = self._open()
        awaited = [wish for wish in waiting if wish.stopping or wish.begun and wish.written]
        if waiting and not any(wish.in_hand or wish.stopping for wish in waiting):
            awaited.append(waiting[0])
        return awaited

    def _forget(self) -> None:
        for wish in self._open():
            self._mark(wish, "turn_over", **self._sum(wish, "stopped", self.room.why))
            if wish.cut is not None and not wish.written:
                wish.cut("headset_gone")
        had = self.participant
        self._anew()
        if had is not None:
            self._left(had)

    # ---- saying

    def _to_headset(self, said: dict, always: bool = False) -> None:
        """`always`: it is an answer. All else is for a world that goes, and is asked after when it does again."""
        if self.room.conn is not None and (always or self.room.state == "active"):
            self.room.out.append((self.room.conn, said))

    def _to_world(self, kind: str, wish: Wish) -> None:
        if self.room.here:
            more = {}
            if kind == "wish":
                more["to"] = wish.to or None
                if wish.workshop:
                    more["workshop"] = True
                if wish.checked:
                    more["checked"] = wish.checked
            self.room.out.append((WORLD, {"k": kind, "request": wish.request, **more}))

    def _is(self, wish: Wish, state: str, always: bool = False) -> None:
        if wish.state != state:
            wish.state = state
            self._to_headset({"k": "turn", **wish.turn()}, always)

    def _tell(self, wish: Wish, stmt: dict) -> None:
        wish.i += 1
        size = len(json.dumps(stmt))
        wish.told.append((wish.i, stmt, size))
        wish.told_bytes += size
        while len(wish.told) > TOLD or wish.told_bytes > TOLD_BYTES:
            wish.told_bytes -= wish.told.popleft()[2]
        self._to_headset({"k": "told", "request": wish.request, "i": wish.i, "s": stmt})

    def _mark(self, wish: Wish, event: str, **details) -> None:
        self.past.append({"trace": self._trace, "event": event, "epoch": self._epoch, "g": wish.g or self.room.g, "rev": wish.rev, "request": wish.request, "attempt": max(wish.tries, 1), **details})

    def _sum(self, wish: Wish, outcome: str, code: str | None) -> dict:
        """With what it cost, if that is known: nothing was asked for it, or its turn is over. Else `spent` tells it."""
        cost = FREE if not wish.calls else None if wish.request in self._out else wish.spent
        wish.summed, wish.costed = True, cost is not None
        return {"seconds": round(self._clock.now() - wish.begun_at, 3) if wish.begun else None, "outcome": outcome, "code": code, "calls": wish.calls, **(cost or {})}

    def spent(self, request: str, cost: dict) -> None:
        """A turn is over, and this is what it cost."""
        if (out := self._out.pop(request, None)) is None:
            return
        wish, trace, epoch = out
        wish.spent = {name: round((wish.spent or FREE)[name] + cost[name], 6) for name in SPENT}
        if wish.summed and not wish.costed:         # it was stopped, or whoever it was for has gone, while the turn was still out
            wish.costed = True
            self.past.append({"trace": trace, "event": "spent", "epoch": epoch, "g": wish.g or 0, "rev": wish.rev, "request": request, "attempt": max(wish.tries, 1), **wish.spent})

    def _over(self, wish: Wish, state: str, code: str | None = None, message: str | None = None, theirs: bool = False) -> None:
        """`theirs`: the world has said so itself. Else it is told."""
        wish.code, wish.message = code, message or (WORDS.get(code) if code else None)
        self._mark(wish, "turn_over", **self._sum(wish, state, code))
        self._cut(wish)
        wish.words = wish.ready = None
        wish.pending.clear()
        self._is(wish, state, always=wish.stopping)
        if not theirs:
            self._to_world("stop", wish)
        for old in [each for each in self._all.values() if each.over and each.told][:-TOLD_OF]:
            old.told.clear()

    @staticmethod
    def _cut(wish: Wish) -> None:
        if wish.cut is not None and not wish.written:
            wish.written = True
            wish.cut("new_world" if wish.code == "old_world" else "stopped")

    # ---- the words

    def comes(self, request: str) -> None:
        """Its words are on their way, and have a place. `went` gives that back, whatever became of them."""
        self.look()
        if request not in self._all and request not in self._coming and (len(self._open()) + len(self._new()) >= OPEN or len(self._all) >= MOST):
            raise Refused("full")
        self._coming[request] += 1

    def went(self, request: str) -> None:
        if self._coming[request] <= 1:
            del self._coming[request]
        else:
            self._coming[request] -= 1

    def claim(self, request: str, words: Words, grant: Grant | None = None) -> dict:
        """The words are all there. How it is with this wish now, the first time and every other."""
        self.look()
        if self.room.state != "active":
            raise Refused("not_now")
        wish = self._all.get(request)
        if wish is None:
            if words.workshop:
                self._may_have_the_workshop(request)
            if words.checked:
                self._build_draft(words.checked, request)
            wish = self._all[request] = Wish(request, "wearer", words, None if grant and prefs.asks(words.text) else grant)
            self._to_world("wish", wish)
        elif wish.digest is None and wish.over:         # it was taken back before it was here
            wish.digest = words.digest
        elif wish.digest != words.digest:
            raise Refused("reused")
        return wish.turn()

    def _build_draft(self, checked: str, request: str) -> None:
        """Words that were shown are built once, and only as long as what they were said to is still there (#185)."""
        draft = self._all.get(checked)
        if draft is None or draft.drafted is None or draft.built:
            raise Refused("stale")
        g, epoch, at = draft.drafted
        if g != self.room.g or epoch != self.room.epoch or self._clock.now() - at > DRAFT_KEEPS:
            raise Refused("stale")
        draft.built = request

    def _may_have_the_workshop(self, request: str) -> None:
        """It clears the place, so it takes nobody's: nothing stands, or only the workshop, and nothing of theirs is on its way."""
        if self.room.stands == "theirs" or any(each != request for each in self._new()) or any(not each.workshop for each in self._open()):
            raise Refused("not_empty")
        if self._open():
            raise Refused("begun")

    # ---- the turn, asked for by the world

    def begins(self, request: str, cut: Callable[[], None], event: bool = False, grant: Grant | None = None) -> Words | None:
        """The words, or None for what the world asks by itself. Refused: it does not begin."""
        self.look()
        wish = self._all.get(request)
        if wish is not None:
            wish.quiet = 0.0
        if self.room.state != "active":
            raise Refused("not_now")
        if event and wish is None and len(self._all) < MOST:
            wish = self._all[request] = Wish(request, "world", grant=grant)
        if wish is None or wish.over or wish.stopping or event != (wish.by == "world"):
            raise Refused("unknown")
        if wish.in_hand:
            raise Refused("begun")
        if wish.workshop and self.room.stands == "theirs":          # a world that was brought may have come since it was asked for
            self._over(wish, "failed", "not_empty", theirs=True)
            raise Refused("unknown")
        now = self._clock.now()
        while self._begun and now - self._begun[0] >= 60:
            self._begun.popleft()
        if not event and not wish.tries and not wish.words.checked:     # asked once more it is the same one, and so is what was shown first
            if len(self._begun) >= config.TURNS_PER_MINUTE:
                self._over(wish, "failed", "too_often", theirs=True)
                raise Refused("too_often")
            self._begun.append(now)
        wish.trying, wish.cut, wish.begun_at = True, cut, now
        wish.tries += 1
        self._out[request] = wish, self._trace, self._epoch
        return wish.words

    def research(self, request: str) -> tuple[Grant | None, int]:
        wish = self._all.get(request)
        return (wish.grant, wish.tries) if wish else (None, 0)

    def goes(self, request: str) -> bool:
        """Its answer begins. False: it is not wanted any more."""
        wish = self._all.get(request)
        if wish is None or wish.over or wish.stopping:
            return False
        wish.trying, wish.begun = False, True
        if wish.workshop:
            self.room.stands = "workshop"
        self._is(wish, "transcribing" if wish.words is not None and wish.words.kind == "audio/wav" else self._asked_of())
        return True

    @staticmethod
    def _asked_of() -> str:
        """Claude is waited for until it takes the job (#325); a model is at work at once."""
        return "waiting" if config.BY_CLAUDE else "asking"

    def turned_down(self, request: str, status: int) -> None:
        """The builder did not take it. Nothing was asked of anybody."""
        self._out.pop(request, None)
        wish = self._all.get(request)
        if wish is None or wish.over:
            return
        wish.trying, wish.cut = False, None
        if wish.by == "world" and status in (409, 429):
            del self._all[request]      # the story is told as fast as it can be, or only once its place is known: nobody has heard of this one
            return
        if wish.stopping or status == 409 and wish.tries < 2:
            return              # the world says what stays; or it tells the builder what stands, and asks once more
        self._over(wish, "failed", {409: "lost_place", 429: "too_often"}.get(status, "broke"), theirs=True)

    def wrote(self, request: str, stmt: dict) -> dict | None:
        """A line of the answer, as the world gets it. None: nobody wants any more of it."""
        wish = self._all.get(request)
        if wish is None or wish.written or wish.over or wish.stopping:
            return None
        wish.lines += 1
        op, bare = stmt["op"], stmt
        if op == "status" and stmt.get("by") == "claude" and not wish.landed:
            self._is(wish, "waiting" if stmt["state"] == "waiting" else "asking")
        if op == "transcript":
            self._mark(wish, "transcribed", seconds=round(self._clock.now() - wish.begun_at, 3), outcome="heard" if stmt["text"] else "not_heard")
            self._tell(wish, stmt)
            if stmt["text"]:
                self._is(wish, self._asked_of())
        elif op in FOR_THE_WEARER:
            wish.pending.append((wish.lines, stmt))
        elif op == "ready":
            wish.ready = stmt
        elif op not in NOT_THE_WORLD:
            wish.last_built = wish.lines
        if op in FOR_THE_WEARER:
            bare = {"op": op}
        private = op == "prefs" and stmt.get("act") != "applied" or op == "transcript" and prefs.asks(stmt["text"]) or wish.lines == 1 and wish.words is not None and prefs.asks(wish.words.text)
        if private:
            wish.grant = None
            return {**bare, "private": True}
        return bare

    def written(self, request: str) -> None:
        """Nothing more of it is to come."""
        if (wish := self._all.get(request)) is not None:
            wish.written, wish.quiet = True, 0.0

    # ---- a provider

    def asks(self, request: str | None, participant: str, who: str) -> int | None:
        """Before each request to a provider: which it is of this wish, 0 when the world stands and it has to wait, None when nobody wants it. No `request`: it is for a line of a rule."""
        self.look()
        wish = self._all.get(request) if request else None
        if participant != self.participant or request and (wish is None or wish.stopping or wish.state in ("stopped", "failed")):
            return None
        if self.room.state != "active":
            return 0
        if wish is None:
            self.past.append({"trace": self._trace, "event": "dispatched", "epoch": self._epoch, "g": self.room.g, "call": 1, "who": who})
            return 1
        wish.asked += 1
        wish.calls += 1
        self._mark(wish, "dispatched", call=wish.calls, who=who)
        return wish.calls

    def answers(self, request: str | None, call: int, who: str) -> None:
        """The first word of it."""
        if wish := self._all.get(request):
            self._mark(wish, "first_token", call=call, who=who)

    def by_other(self, request: str | None, who: str) -> None:
        """Somebody who is no provider has taken it: it is written down, and nothing was asked that could cost."""
        if wish := self._all.get(request):
            self._mark(wish, "dispatched", call=1, who=who)

    def turned_away(self, request: str | None) -> None:
        """The provider did not take it, so it has cost nothing."""
        if wish := self._all.get(request):
            wish.asked -= 1

    # ---- what the world says of it

    def word(self, request: str) -> None:
        """It is at work on it."""
        if wish := self._all.get(request):
            wish.quiet = 0.0

    def played(self, request: str, line: int, landed: int, usable: bool, over: str | None, code: str | None, g: int, rev: int) -> None:
        self.look()
        wish = self._all.get(request)
        if wish is not None and not wish.workshop and landed > 0 and g == self.room.g:
            self.room.stands = "theirs"         # something of theirs is in it, whatever was there before
        if wish is None or wish.over:
            if over is None:            # nobody waits for it, and it may be of somebody who has gone
                self._to_world("stop", wish or Wish(request, "world"))
            return
        wish.quiet = 0.0
        wish.line = max(wish.line, min(line, wish.lines))
        if landed > wish.landed:
            wish.landed, wish.g, wish.rev = landed, g, rev
            if wish.begun:
                self._is(wish, "building")
        if usable and wish.ready is not None:
            more = not wish.written or wish.last_built > wish.line          # else the last words say as much
            self._tell(wish, {"op": "ready", **({"text": wish.ready.get("text")} if more else {})})
            wish.ready = None
        while wish.pending and wish.pending[0][0] <= wish.line:
            self._hears(wish, wish.pending.popleft()[1])
        if over is not None and wish.problem is not None and wish.problem[0] in DRAFTS:
            wish.drafted = self.room.g, self.room.epoch, self._clock.now()
            self._over(wish, "stopped", *wish.problem, theirs=True)          # nobody was asked, and nothing is changed
        elif over == "done" and wish.problem is not None:
            self._over(wish, "failed", *wish.problem, theirs=True)
        elif over is not None:
            known = code if code in WORDS else None
            self._over(wish, over, "broke" if over == "failed" and known is None else known, theirs=True)

    def _hears(self, wish: Wish, stmt: dict) -> None:
        if stmt["op"] == "error" or stmt["op"] == "say" and stmt.get("kind"):
            wish.problem = (stmt.get("kind") or "broke", stmt.get("message") or stmt.get("text") or WORDS["broke"])
        else:
            self._tell(wish, stmt)

    def here(self) -> None:
        """The world is here again, and may have missed something."""
        for wish in self._open():
            self._to_world("stop" if wish.stopping else "wish", wish)

    def new_world(self, request: str | None) -> None:
        """Another has taken the place of the one there was. `request`: the wish that it came of, which goes on as those do that wait."""
        self.look()
        for wish in self._open():
            if request is None or wish.request != request and wish.in_hand:
                self._over(wish, "stopped", "old_world")

    # ---- what the headset says of it

    def ask(self, request: str, had: int) -> None:
        """How it is with it, and what they have not been told."""
        self.look()
        wish = self._all.get(request)
        if wish is None:
            self._to_headset({"k": "turn", **Wish(request, "wearer").turn(), "state": "unknown", "code": "unknown", "message": WORDS["unknown"]}, always=True)
            return
        for i, stmt, _size in [each for each in wish.told if each[0] > had][:AT_ONCE]:
            self._to_headset({"k": "told", "request": request, "i": i, "s": stmt}, always=True)
        self._to_headset({"k": "turn", **wish.turn()}, always=True)

    def stop(self, request: str | None) -> None:
        """One, or None: all there are, also those whose words are still on their way."""
        self.look()
        for each in [request] if request is not None else [*(wish.request for wish in self._open()), *self._new()]:
            wish = self._all.get(each)
            if wish is None:
                if len(self._all) >= MOST:
                    continue
                wish = self._all[each] = Wish(each, "wearer")
            if wish.over:
                self._to_headset({"k": "turn", **wish.turn()}, always=True)
                continue
            waits, wish.stopping, wish.quiet = not wish.in_hand, True, 0.0
            if waits:
                self._over(wish, "stopped", theirs=wish.digest is None)         # the world has not heard of that one
            else:
                self._cut(wish)
                self._to_world("stop", wish)
