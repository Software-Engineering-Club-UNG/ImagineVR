"""When a turn has to be over. One of these is made as it arrives, and every wait in it is a part of the same time."""

from __future__ import annotations

import asyncio
from typing import Awaitable, TypeVar

T = TypeVar("T")


class Deadline:
    def __init__(self, seconds: float):
        self._loop = asyncio.get_running_loop()
        self._at = self._loop.time() + seconds

    @property
    def left(self) -> float:
        return max(self._at - self._loop.time(), 0.0)

    @property
    def passed(self) -> bool:
        return self.left <= 0

    async def wait(self, awaitable: Awaitable[T]) -> T:
        """What it comes to, or asyncio.TimeoutError when there is no time left to find out (it is then cancelled)."""
        return await asyncio.wait_for(awaitable, self.left)
