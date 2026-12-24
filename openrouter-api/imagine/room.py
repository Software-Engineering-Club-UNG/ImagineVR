"""
The room that this Mac keeps for one headset: who has the seat, whether the world may go on, and until when. docs/hosted-play.md, "The room"
and "The lease".

Nothing here listens, sends or waits. Whoever has the carrier says what has come and calls `look` ten times a second; what is to be said is
put into `out`, for a connection of a headset or for `WORLD`. Time comes from a `Clock`, so that a test can move it.
"""

from __future__ import annotations

import secrets
import sys
import time
from collections.abc import Callable

from .wire import History

SILENCE = 5.0           # so long without a fresh beat, and the headset is gone
KEPT = 60.0             # so long the seat is kept for it
ENTERING = 30.0         # so long the first way in may take
PANEL = 1800.0          # so long the code and the QR are shown
WORLD_GONE = 5.0        # so long the world may be away
TRACKED = 1.0           # how old the last pose with a head in it may be
SLEPT = 2.0             # by so much more has the one clock moved than the other when the Mac was asleep
LATE = 0.25             # we were late ourselves, and what has come has to be read first
READING = 0.5           # which may take so long
LEASE_MS = 1000
LAST = {"left": 10.0, "ended": 10.0, "too_late": 10.0, "world_gone": 10.0, "stopping": 2.0}         # so long the last save may take. Whoever was forgotten gets none

WORLD = "world"         # the Mac's Unity app, as somebody to say something to
SEATED = ("connected", "active", "suspended", "recovering", "ending")

WORDS = {
    "wrong_version": "Install the matching app and headset build.", "wrong_catalog": "Install the matching app and headset build.", "lacks": "Install the matching app and headset build.",
    "not_pairing": "Open pairing on the Mac.", "wrong_code": "That code wasn't right. Look at the Mac for a new one.",
    "wrong_proof": "Show a new code on the Mac.", "expired": "Show a new code on the Mac.",
    "wait": "There were too many wrong codes. Wait a little, or scan the QR code.", "busy": "Somebody else is pairing just now. Try again in a moment.",
    "unknown_device": "This Mac doesn't know this headset any more. Pair again.", "forgotten": "This Mac doesn't know this headset any more. Pair again.",
    "occupied": "Someone else is playing on this Mac.", "replaced": "This headset has connected again.",
    "left": "You left the world on the Mac.", "ended": "The Mac ended the session.", "world_gone": "The world on the Mac was closed.", "stopping": "ImagineVR on the Mac is closing.",
    "too_late": "The Mac waited a minute and closed the room.", "silent": "The Mac heard nothing from the headset.",
    "too_long": "Something went wrong between the headset and the Mac.", "too_many": "Something went wrong between the headset and the Mac.", "too_fast": "Something went wrong between the headset and the Mac.",
    "out_of_order": "Something went wrong between the headset and the Mac.", "not_understood": "Something went wrong between the headset and the Mac.",
    "not_ready": "Put the headset on first.", "not_tracked": "The headset doesn't know where it is. Look around for a moment.", "world_not_ready": "The world on the Mac isn't ready yet.",
    "not_saved": "The Mac couldn't write that down. Look whether its disk is full, then try again.",
    "too_slow": "The world didn't get here in time. Try again.", "too_big": "This world is too big to be sent to the headset.", "not_now": "That can't be done just now.",
}


class Refused(Exception):
    """Whoever asked is told why, and nothing has changed."""

    def __init__(self, code: str, **more):
        super().__init__(code)
        self.code, self.more = code, more


def bye(code: str, **more) -> dict:
    return {"k": "bye", "code": code, "message": WORDS[code], **more}


class Clock:
    """
    Two clocks, in seconds. `now` goes on while the Mac sleeps, `awake` stands still in it. `now` is from when this was made: a Mac that has
    been on for fifty days would say more milliseconds than a headset can read.
    """

    def __init__(self):
        self._begun = self._goes_on()

    def now(self) -> float:
        return self._goes_on() - self._begun

    if sys.platform == "darwin":
        def _goes_on(self) -> float:
            return time.clock_gettime(time.CLOCK_MONOTONIC)

        def awake(self) -> float:
            return time.clock_gettime(time.CLOCK_UPTIME_RAW)
    elif hasattr(time, "CLOCK_BOOTTIME"):
        def _goes_on(self) -> float:
            return time.clock_gettime(time.CLOCK_BOOTTIME)

        def awake(self) -> float:
            return time.monotonic()
    else:       # Windows: that one goes on, and nothing in the library stands still
        def _goes_on(self) -> float:
            return time.monotonic()

        awake = _goes_on


class Room:
    def __init__(self, clock: Clock | None = None):
        self._clock = clock or Clock()
        self.state, self.why = "closed", None
        self.room, self.epoch = "", 0
        self.out: list[tuple[object, dict]] = []        # to whom, and what
        self.past: list[dict] = []                      # what became of it while somebody had the seat, for the trace
        self.authority: str | None = None               # whose world it is. It is kept a while when they are away
        self.here = False                               # and whether they are here
        self.g, self.rev, self.tick = 0, 0, 0           # of the last commit that was taken
        self._whose: str | None = None                  # the participant whose world it is, also after they have gone. None: there is nothing of anybody's in it
        self.history = History()
        self._world_until: float | None = None
        self._panel_until: float | None = None
        self._closes = False                            # the door is to be shut when nobody has the seat any more
        self.last: Callable[[], bool] = lambda: False   # keeping.py: whether something is to be handed over before the end
        self.parting: Callable[[], dict] = dict         # and what whoever leaves is told of it
        self._looked, self._looked_awake = self._clock.now(), self._clock.awake()
        self._reading_until = self._looked
        self.stands = "nothing"                 # what is in the world: "nothing", only the "workshop", or something of "theirs"
        self._free()

    def _free(self) -> None:
        self.device = self.participant = self.trace = None
        self.conn: object = None                # the connection that has the seat, whatever that is to whoever has the carrier
        self.passes = ""                        # what lets its other requests in, for this epoch
        self.entered = False                    # whether the wearer has ever been in the world
        self._beat_at, self._beat_n = 0.0, 0
        self._worn, self._tracked_at = False, None
        self._until: float | None = None        # the seat is kept, or the way back open, until then
        self._ending: float | None = None       # and until then the last save may still go over
        self._entering: float | None = None
        self._step: str | None = None           # who is awaited on the way in: "world" or "headset"
        self.wants_snapshot = False
        self._at, self._holding = 0, {}         # what it has already, and what is in its hands
        self._goal = (0, 0)

    @property
    def e(self) -> int:
        """The epoch, or 0 while the seat is free."""
        return self.epoch if self.device else 0

    @property
    def takes_commits(self) -> bool:
        """The world goes, or says what it had still to say. Else it stands."""
        return self.state == "active" or self._step == "world"

    # ---- what is said

    def _say(self, to: object, said: dict) -> None:
        if to is not None:
            self.out.append((to, said))

    def _tell(self, to: object, new_epoch: bool = False) -> None:
        said = {"k": "room", "e": self.e, "state": self.state, "why": self.why, "left_ms": self.left_ms(), "g": self.g, "rev": self.rev, "tick": self.tick}
        if self.stands == "workshop":
            said["workshop"] = True
        if to is WORLD:
            said |= {"room": self.room, "participant": self.participant, "trace": self.trace}
        elif new_epoch:
            said["pass"] = self.passes
        self._say(to, said)

    def _note(self) -> None:
        if self.trace is not None:
            self.past.append({"trace": self.trace, "epoch": self.epoch, "g": self.g, "rev": self.rev, "state": self.state, "why": self.why})

    def _to(self, state: str, why: str | None = None, new_epoch: bool = False) -> None:
        self.state, self.why = state, why
        self._note()
        self._tell_world()
        self._tell(self.conn, new_epoch)

    def _tell_world(self) -> None:
        if self.here:
            self._tell(WORLD)

    def no(self, to: object, code: str, of: int = 0) -> None:
        """It is not done, and the connection goes on."""
        self._say(to, {"k": "no", "e": self.e, "of": of, "code": code, "message": WORDS[code]})

    def left_ms(self) -> int | None:
        return max(0, round((self._until - self._clock.now()) * 1000)) if self._until is not None and self.state in ("suspended", "recovering") else None

    # ---- what the app does

    def open(self) -> None:
        if self.state == "closed":
            self.room = secrets.token_hex(8)
            self._to("waiting")

    def close(self, why: str = "ended") -> None:
        """At once, or when the last save has gone over."""
        self._panel_until, self._closes = None, True
        self.end(why)
        if self.state != "ending":
            self._shut()

    def _shut(self) -> None:
        self._closes = False
        if self.state != "closed":
            self._to("closed")

    def show(self) -> None:
        """The panel with the code is open."""
        self.look()
        if self.state in SEATED:
            raise Refused("occupied")
        if self.state == "waiting":
            self._panel_until = self._clock.now() + PANEL
            self._to("pairing")

    def hide(self) -> None:
        if self.state == "pairing":
            self._panel_until = None
            self._to("waiting")

    def end(self, why: str) -> None:
        """Whoever has the seat has it no more: at once, or when what is still to be saved has gone over to them. Nothing else goes on until then."""
        if self.state not in SEATED:
            return
        until = self._clock.now() + LAST.get(why, 0.0)
        if self.state == "ending":
            if why == "forgotten":
                self.why = why
                self.over()
            elif why == "stopping":
                self._ending = min(self._ending, until)
            return
        self._until = self._entering = self._step = self._world_until = None
        self._to("ending", why)
        if why in LAST and self.last():
            self._ending = until
        else:
            self.over()

    def over(self) -> None:
        """And now they have it no more."""
        why = self.why
        self._say(self.conn, bye(why, **self.parting()))
        self._free()
        self.room = secrets.token_hex(8)
        self._to("waiting", why)
        if self._closes:
            self._shut()

    # ---- the seat

    def admit(self, conn: object, device: str) -> None:
        """
        This device has shown who it is, and has the seat from now on or again. What it is told is in the attributes; it does not come by `out`.
        """
        self.look()
        if self.state == "closed":
            raise Refused("stopping")
        if self.device not in (None, device):
            raise Refused("occupied")
        if self.state == "ending":          # it has let go of the connection by which it could still have saved
            why = self.why
            self.over()
            raise Refused(why)
        before, now = self.conn, self._clock.now()
        if self.device is None:
            self._panel_until = None
            self.device, self.participant, self.trace = device, secrets.token_hex(8), secrets.token_hex(8)
        elif self.state in ("active", "recovering"):
            self._suspend("closed", now)
        if before is not None:
            self._say(before, bye("replaced"))
        self.conn, self._beat_at, self._beat_n, self._worn, self._tracked_at = conn, now, 0, False, None
        self._anew()
        if self.entered:
            self.state, self.why = "recovering", None
        else:
            self.state, self.why, self._until = "connected", None, None
        self._note()
        self._tell_world()

    def _anew(self) -> None:
        self.epoch += 1
        self.passes = secrets.token_urlsafe(32)
        self._entering = self._step = None

    def _suspend(self, why: str, since: float) -> None:
        """Nothing moves any more, and the seat is kept: from the first loss on, however often it is lost again on the way back."""
        if self._until is None:
            self._until = since + KEPT
        self._entering = self._step = None
        self._to("suspended", why)

    def lost(self, conn: object) -> None:
        """The connection is gone, however that came."""
        self.look()
        if conn is not self.conn or conn is None:
            return
        self.conn = None
        if self.state == "ending":
            self.over()
        elif self.state != "suspended":
            self._suspend("closed", self._clock.now())

    def beat(self, conn: object, n: int, ready: bool) -> bool:
        """Whether that was a sign of life. One that is old or repeated is none."""
        self.look()
        if conn is not self.conn or conn is None or n <= self._beat_n:
            return False
        self._beat_at, self._beat_n, self._worn = self._clock.now(), n, ready
        if not ready and self.state in ("active", "recovering"):
            self._suspend("not_ready", self._beat_at)
        return True

    def pose(self, conn: object, tracked: bool) -> None:
        if tracked and conn is self.conn:
            self._tracked_at = self._clock.now()

    def leave(self, conn: object) -> None:
        if conn is self.conn:
            self.end("left")

    # ---- into the world, and back into it

    def enter(self, conn: object, g: int, rev: int, holding: dict, n: int = 0) -> None:
        self.look()
        if conn is not self.conn or conn is None:
            return
        if self.state in ("active", "ending"):
            return self.no(conn, "not_now", n)
        if not self._worn:
            return self.no(conn, "not_ready", n)
        if self._tracked_at is None or self._clock.now() - self._tracked_at >= TRACKED:
            return self.no(conn, "not_tracked", n)
        if not self.here or self._whose not in (None, self.participant):        # nobody is let into what somebody else has left there
            return self.no(conn, "world_not_ready", n)
        if self.state == "suspended":       # the connection held, so nobody was admitted anew
            self._anew()
            self._to("recovering", None, new_epoch=True)
        elif self.state == "connected":
            self._entering = self._clock.now() + ENTERING
        self._at, self._holding = rev, holding
        self._prepare(g != self.g or self.history.after(rev, self.rev) is None)

    def _prepare(self, snapshot: bool) -> None:
        self._step, self.wants_snapshot, self._whose = "world", snapshot, self.participant
        self._say(WORLD, {"k": "prepare", "e": self.epoch, "holding": self._holding, "snapshot": snapshot})

    def ready(self, g: int, rev: int, tick: int) -> list[str] | None:
        """The world has said all that it had to say, and stands: the commits that the headset lacks, if it needs no snapshot. None: nobody waits for that."""
        self.look()
        if self._step != "world" or (g, rev) != (self.g, self.rev):
            return None
        lacking = [] if self.wants_snapshot else self.history.after(self._at, rev)
        if lacking is None:         # what it had kept was more than can be told one by one
            self._prepare(True)
            return None
        self._step, self._goal, self.tick = "headset", (g, rev), tick
        return lacking

    def too_big(self) -> None:
        """The world cannot be sent, so nobody gets into it."""
        if self._step == "world" and self.wants_snapshot:
            self._step = self._entering = None
            self.no(self.conn, "too_big")

    def applied(self, conn: object, g: int, rev: int) -> None:
        self.look()
        if conn is self.conn and self._step == "headset" and (g, rev) == self._goal:
            self.entered, self._until, self._entering, self._step = True, None, None, None
            self._to("active")

    def resync(self, why: str) -> None:
        """The headset has lost the thread, and begins again where the world is now."""
        if self.state not in ("active", "recovering"):
            return
        self._step = None
        if self._until is None:
            self._until = self._clock.now() + KEPT
        self._say(self.conn, {"k": "resync", "e": self.epoch, "why": why})
        self._to("recovering", why)

    # ---- the world

    def world(self, authority: str, g: int, rev: int) -> tuple[int, int]:
        """The Mac's app is here with its world. What we have of it already, or 0 and 0."""
        self.look()
        if self.here:
            raise Refused("busy")
        same = authority == self.authority and g == self.g and rev >= self.rev
        if not same:
            if self.entered:
                self.end("world_gone")
            if self.state == "ending":          # what the one before has put down goes over first
                raise Refused("busy")
            self.authority, self.g, self.rev, self.tick, self._whose = authority, g, rev, 0, None
            self.history.clear()
            self.stands = "nothing" if (g, rev) == (1, 0) else "theirs"       # of what was not seen being made, nothing is taken for granted
        self.here, self._world_until = True, None
        if same and self.entered and self.conn is not None and self.state != "ending":
            self._say(self.conn, {"k": "resync", "e": self.epoch, "why": "world_lost"})
        self._tell(WORLD)
        return (self.g, self.rev) if same else (0, 0)

    def world_lost(self) -> None:
        self.look()
        self.here = False
        if self._entering is not None:
            self._entering = self._step = None
            self.no(self.conn, "world_not_ready")
        if self.entered and self.state != "ending":
            self._world_until = self._clock.now() + WORLD_GONE
            if self.state in ("active", "recovering"):
                self._suspend("world_lost", self._clock.now())

    def new_world(self, g: int, why: str, n: int = 0) -> bool:
        """Another world has taken the place of the one there was."""
        self.look()
        if g != self.g + 1:
            self.no(WORLD, "out_of_order", n)
            return False
        self.g, self.rev, self.tick, self._step = g, 0, 0, None
        self._whose = None if why == "reset" else self.participant or self._whose
        self.stands = "nothing" if why == "reset" else "theirs"
        self.history.clear()
        if self.state in ("active", "recovering") or self._entering is not None:
            self._say(self.conn, {"k": "world", "e": self.epoch, "g": g, "why": why})
        if self.state == "active":
            self._until = self._clock.now() + KEPT
            self._to("recovering", "new_world")
        return True

    def take(self, g: int, prev: int, rev: int, tick: int, text: str = "") -> str | None:
        """Why this commit is not taken, or None. While the world stands there are none, but for those it had kept, on the way back."""
        self.look()
        if not self.takes_commits:
            return "not_now"
        if (g, prev, rev) != (self.g, self.rev, self.rev + 1):
            return "out_of_order"
        self.rev, self.tick = rev, tick
        self.history.add(rev, text)
        return None

    def lease(self, n: int, t: int) -> dict | None:
        """Leave to go on for a second more, or None. There is no other way to have it."""
        self.look()
        if self.state != "active" or not self.here:
            return None
        return {"k": "lease", "e": self.epoch, "n": n, "t": t, "at": round(self._clock.now() * 1000), "for_ms": LEASE_MS, "g": self.g, "rev": self.rev}

    # ---- time

    def look(self) -> None:
        """What has become of it since the last time. Every other method begins with this, so nothing is ever done with a seat that was lost."""
        now, awake = self._clock.now(), self._clock.awake()
        passed, slept = now - self._looked, now - self._looked - (awake - self._looked_awake) > SLEPT
        self._looked, self._looked_awake = now, awake
        if passed > LATE:       # whoever was late cannot say that nothing has come
            self._reading_until = now + READING
        if self.state in SEATED and self.conn is not None:
            silent = self._beat_at + SILENCE
            if slept and self.state in ("active", "recovering"):
                self._suspend("slept", min(now, silent))
            if now >= silent and now >= self._reading_until:
                self._say(self.conn, bye("silent"))
                self.conn = None
                if self.state == "ending":
                    self.over()
                elif self.state != "suspended":
                    self._suspend("silent", silent)
        if self._ending is not None and now >= self._ending:
            self.over()
        elif self._until is not None and now >= self._until:
            self.end("too_late")
        elif self._world_until is not None and now >= self._world_until:
            self.end("world_gone")
        elif self._entering is not None and now >= self._entering:
            self._entering = self._step = None
            self.no(self.conn, "too_slow")
        if self._panel_until is not None and now >= self._panel_until:
            self.hide()
