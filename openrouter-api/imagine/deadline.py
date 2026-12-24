"""When a turn has to be over. One of these is made as it arrives, and every wait in it is a part of the same time. It stands still while the world does (leave.py)."""

from __future__ import annotations

import asyncio
from typing import Awaitable, TypeVar

from . import config, leave

T = TypeVar("T")


class Deadline:
    def __init__(self, seconds: float):
        self._loop = asyncio.get_running_loop()
        self._leave = leave.of.get()
        self._at = self._now() + seconds
        self._last = seconds * config.OPTIONAL_SHARE

    def _now(self) -> float:
        return self._loop.time() - (self._leave.stood() if self._leave is not None else 0.0)

    @property
    def left(self) -> float:
        return max(self._at - self._now(), 0.0)

    @property
    def passed(self) -> bool:
        return self.left <= 0

    def closing(self, after: float = 0.0) -> bool:
        """Too little is left, or will be `after` so many seconds, to begin anything but the answer itself: it would be paid for and cut off."""
        return self.passed or self.left - after < self._last

    async def wait(self, awaitable: Awaitable[T]) -> T:
        """What it comes to, or asyncio.TimeoutError when there is no time left to find out (it is then cancelled)."""
        if self._leave is None:
            return await asyncio.wait_for(awaitable, self.left)
        job = asyncio.ensure_future(awaitable)
        try:
            while not job.done() and not self.passed:
                await asyncio.wait({job}, timeout=self.left)        # which may be as much as before when that is over
            if not job.done():
                raise asyncio.TimeoutError
            return job.result()
        finally:
            if not job.done():
                job.cancel()
                await asyncio.gather(job, return_exceptions=True)
