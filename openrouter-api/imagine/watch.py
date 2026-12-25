"""Session-scoped Watch and Play-along permissions for hosted play (#286).

Every fresh session defaults to Host only (watch=False, help=False, mischief=False, rover=False). Only the
current Quest wearer connection may grant or revoke access; desktop routes have no grant path.
Revoking Watch, disconnecting, changing identity, replacing the world or ending the session
immediately clears all permissions and increments the grant version so stale packets fail.
"""

from __future__ import annotations

from collections import deque

ALLOWED_CATEGORIES = frozenset(("help", "mischief", "rover"))
MOST_SEEN_IDS = 256


class Watch:
    def __init__(self) -> None:
        self._trace: str | None = None
        self._epoch = 0
        self._g = 0
        self._watch = False
        self._help = False
        self._mischief = False
        self._rover = False
        self._version = 0
        self._seen: deque[str] = deque()
        self._seen_set: set[str] = set()

    @property
    def state(self) -> dict:
        return {
            "watch": self._watch,
            "help": self._help,
            "mischief": self._mischief,
            "rover": self._rover,
            "version": self._version,
            "g": self._g,
        }

    @property
    def active(self) -> bool:
        return self._watch

    def follow(self, trace: str | None, epoch: int, g: int, seated: bool) -> bool:
        """Update against room state. Returns True if a permission was revoked and peers must be told."""
        had_any = self._watch or self._help or self._mischief or self._rover
        if trace != self._trace:
            self._trace, self._epoch, self._g = trace, epoch, g
            self._watch = self._help = self._mischief = self._rover = False
            self._version = 0
            self._clear_seen()
            return had_any
        changed = False
        if had_any and (epoch != self._epoch or g != self._g or not seated):
            self._watch = self._help = self._mischief = self._rover = False
            self._version += 1
            self._clear_seen()
            changed = True
        self._epoch, self._g = epoch, g
        return changed

    def set(self, trace: str | None, epoch: int, g: int, *, watch: bool, help_: bool = False, mischief: bool = False, rover: bool = False) -> bool:
        """Apply a wearer-supplied permission state. Returns True if state changed."""
        if trace is None or trace != self._trace:
            return False
        if not watch:
            help_ = False
            mischief = False
            rover = False
        if (watch, help_, mischief, rover, epoch, g) == (self._watch, self._help, self._mischief, self._rover, self._epoch, self._g):
            return False
        self._epoch, self._g = epoch, g
        self._watch, self._help, self._mischief, self._rover = watch, help_, mischief, rover
        self._version += 1
        if not watch:
            self._clear_seen()
        return True

    def allows_action(
        self,
        *,
        category: str,
        trace: str | None,
        epoch: int,
        g: int,
        version: int,
        event_id: str | None,
        expires_ms: float | None,
        now_ms: float,
        consume: bool = False,
    ) -> tuple[bool, str | None]:
        """Validate a Play-along action both when queued (consume=False) and at execution (consume=True)."""
        if category not in ALLOWED_CATEGORIES:
            return False, "forbidden_category"
        if not self._watch:
            return False, "watch_off"
        if category == "help" and not self._help:
            return False, "help_off"
        if category == "mischief" and not self._mischief:
            return False, "mischief_off"
        if category == "rover" and not self._rover:
            return False, "rover_off"
        if trace != self._trace or epoch != self._epoch or g != self._g:
            return False, "wrong_scope"
        if version != self._version:
            return False, "stale_grant"
        if expires_ms is not None and now_ms > expires_ms:
            return False, "expired"
        if not isinstance(event_id, str) or not event_id or len(event_id) > 80:
            return False, "bad_event_id"
        if event_id in self._seen_set:
            return False, "replayed"
        if consume:
            self._record_seen(event_id)
        return True, None

    def _record_seen(self, event_id: str) -> None:
        if len(self._seen) >= MOST_SEEN_IDS:
            old = self._seen.popleft()
            self._seen_set.discard(old)
        self._seen.append(event_id)
        self._seen_set.add(event_id)

    def _clear_seen(self) -> None:
        self._seen.clear()
        self._seen_set.clear()
