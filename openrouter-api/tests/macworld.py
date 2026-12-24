"""The Mac's Unity app, as far as docs/hosted-play.md goes: whether it may step its world. It knows nothing else of the service."""

from __future__ import annotations


class Lease:
    """Leave to step the world, on the world's own clock in ms."""

    def __init__(self):
        self.until = 0
        self._sent: dict[int, int] = {}
        self._last = 0          # the last renewal that was answered, or that no answer to counts for any more

    def renew(self, n: int, now: int) -> dict:
        self._sent[n] = now
        return {"k": "renew", "n": n, "t": now}

    def came(self, said: dict) -> None:
        n = said["n"]
        if n > self._last and n in self._sent:
            self.until, self._last = self._sent[n] + said["for_ms"], n
        self._sent = {each: at for each, at in self._sent.items() if each > self._last}

    def over(self) -> None:
        """The room is not active, or the Mac slept. What was asked before counts for nothing."""
        self.until = 0
        self._last = max([self._last, *self._sent])
        self._sent.clear()

    def holds(self, now: int) -> bool:
        return now < self.until
