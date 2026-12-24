"""In-memory sessions. Nothing is stored on disk."""

from __future__ import annotations

import asyncio
import time
from collections import deque

from . import config
from .brief import Fact
from .delivered import Wanted
from .language import WorldState
from .preview import Proposal
from .which import Choice


class Session:
    def __init__(self, session_id: str):
        self.id = session_id
        self.world = WorldState()
        self.history: deque[tuple[str, str]] = deque(maxlen=6)  # (user text, assistant reply)
        self.asked: tuple[Fact, ...] = ()   # what they said outright of this place that is still so (brief.py)
        self.wanted = Wanted()              # what they asked for that is not known to be there yet (delivered.py)
        self.choice: Choice | None = None   # what they have been asked and have not answered yet (which.py)
        self.proposal: Proposal | None = None       # what they were shown before it is made, and may say yes to (preview.py)
        self.lock = asyncio.Lock()  # one turn at a time
        self.last_active = time.monotonic()
        self.heard = 0      # the last request whose account of what became of things was taken (feedback.py), by the headset's count
        self._turn_times: deque[float] = deque(maxlen=config.TURNS_PER_MINUTE)
        self._event_times: deque[float] = deque(maxlen=config.EVENTS_PER_MINUTE)

    def touch(self) -> None:
        self.last_active = time.monotonic()

    def allow_turn(self) -> bool:
        """Simple sliding-window rate limit."""
        now = time.monotonic()
        if len(self._turn_times) == self._turn_times.maxlen and now - self._turn_times[0] < 60:
            return False
        self._turn_times.append(now)
        return True

    def allow_event(self) -> bool:
        """
        A world may call the director back when something happens in its story. A rule that fires
        every second must not become a model call every second: a few a minute, and never two close together.
        """
        now = time.monotonic()
        if self._event_times and now - self._event_times[-1] < config.EVENT_GAP_SECONDS:
            return False
        if len(self._event_times) == self._event_times.maxlen and now - self._event_times[0] < 60:
            return False
        self._event_times.append(now)
        return True

    @property
    def talk(self) -> dict[str, deque[tuple[str, str]]]:
        """What has been said with each character. The world keeps it, and lets it go with the character."""
        return self.world.talk

    def spoken_with(self, who: str) -> deque[tuple[str, str]]:
        if who not in self.talk:
            if len(self.talk) > 24:
                self.talk.pop(next(iter(self.talk)))
            self.talk[who] = deque(maxlen=8)
        return self.talk[who]

    def reset(self) -> None:
        self.world = WorldState()
        self.history.clear()
        self.asked = ()
        self.wanted = Wanted()
        self.choice = self.proposal = None


class SessionStore:
    def __init__(self):
        self._sessions: dict[str, Session] = {}
        self._next_sweep = 0.0

    def find(self, session_id: str) -> Session | None:
        """The session of that id, unless this server has none: it was never here, or went with a restart or for want of use."""
        now = time.monotonic()
        self._sweep(now)
        session = self._sessions.get(session_id)
        if session is None:
            return None
        if self._idle(session, now):        # it may be long before all are next looked over, and it is gone already
            del self._sessions[session_id]
            return None
        session.touch()
        return session

    def get(self, session_id: str) -> Session:
        return self.find(session_id) or self.create(session_id)

    def create(self, session_id: str) -> Session:
        """A new session, for one who has just asked for it and found none."""
        session = self._sessions[session_id] = Session(session_id)
        return session

    async def reset(self, session_id: str) -> None:
        session = self.find(session_id)
        if session:
            async with session.lock:
                session.reset()
                session.touch()

    def forget(self, session_id: str) -> None:
        """As if it had never been here. A turn in it that is not over yet keeps it to itself."""
        self._sessions.pop(session_id, None)

    @staticmethod
    def _idle(session: Session, now: float) -> bool:
        return session.last_active < now - config.SESSION_IDLE_SECONDS and not session.lock.locked()

    def _sweep(self, now: float) -> None:
        """
        Lets go of the idle ones nobody has asked after. That means looking at every session there is, so it
        is done only now and then, and not by every request.
        """
        if now < self._next_sweep:
            return
        self._next_sweep = now + config.SESSION_SWEEP_SECONDS
        for sid in [s for s, sess in self._sessions.items() if self._idle(sess, now)]:
            del self._sessions[sid]

    def __len__(self) -> int:
        return len(self._sessions)
