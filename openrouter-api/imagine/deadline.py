"""When a turn has to be over. One of these is made as it arrives, and every wait in it is a part of the same time."""

from __future__ import annotations

import asyncio
from typing import Awaitable, TypeVar

from . import config

T = TypeVar("T")


class Deadline:
    def __init__(self, seconds: float):
        self._loop = asyncio.get_running_loop()
        self._at = self._loop.time() + seconds
        self._last = seconds * config.OPTIONAL_SHARE

    @property
    def left(self) -> float:
        return max(self._at - self._loop.time(), 0.0)

    @property
    def passed(self) -> bool:
        return self.left <= 0

    def closing(self, after: float = 0.0) -> bool:
        """Too little is left, or will be `after` so many seconds, to begin anything but the answer itself: it would be paid for and cut off."""
        return self.passed or self.left - after < self._last

    async def wait(self, awaitable: Awaitable[T]) -> T:
        """What it comes to, or asyncio.TimeoutError when there is no time left to find out (it is then cancelled)."""
        return await asyncio.wait_for(awaitable, self.left)
