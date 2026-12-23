"""In-memory sessions. Nothing is stored on disk."""

from __future__ import annotations

import asyncio
import time
from collections import deque

from . import config
from .language import WorldState


class Session:
    def __init__(self, session_id: str):
        self.id = session_id
        self.world = WorldState()
        self.history: deque[tuple[str, str]] = deque(maxlen=6)  # (user text, assistant reply)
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


class SessionStore:
    def __init__(self):
        self._sessions: dict[str, Session] = {}

    def find(self, session_id: str) -> Session | None:
        """The session of that id, unless this server has none: it was never here, or went with a restart or for want of use."""
        self._sweep()
        session = self._sessions.get(session_id)
        if session is not None:
            session.touch()
        return session

    def get(self, session_id: str) -> Session:
        session = self.find(session_id)
        if session is None:
            session = self._sessions[session_id] = Session(session_id)
        return session

    async def reset(self, session_id: str) -> None:
        session = self._sessions.get(session_id)
        if session:
            async with session.lock:
                session.reset()
                session.touch()

    def _sweep(self) -> None:
        cutoff = time.monotonic() - config.SESSION_IDLE_SECONDS
        for sid in [s for s, sess in self._sessions.items() if sess.last_active < cutoff and not sess.lock.locked()]:
            del self._sessions[sid]

    def __len__(self) -> int:
        return len(self._sessions)
