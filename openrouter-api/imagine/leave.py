"""
Whether a provider may be asked just now. A server that a developer starts asks whenever it wants to. One that hosts looks first, as the
world may stand still, or nobody may want it any more: docs/hosted-play.md, "When the world stands".

Every request to a provider is sent within `to_ask`, whoever sends it and whatever it is for. One that is asked again is another request.
"""

from __future__ import annotations

from contextvars import ContextVar
from typing import Protocol

import httpx

from . import provider


class NotWanted(Exception):
    """Nobody wants any more what was to be asked for. No provider has heard of it."""


class Leave(Protocol):
    async def asks(self, who: str) -> int:
        """Comes back when a request may be sent, with which it is. NotWanted if it never may."""

    def answers(self, call: int, who: str) -> None:
        """The first word of that one is there."""

    def turned_away(self) -> None:
        """It was not taken, so it has cost nothing."""

    def stood(self) -> float:
        """For how many seconds nothing could go on, up to now."""

    def spent(self, cost: dict) -> None:
        """A turn is over, and its requests came to this: spending.Money.told, and how many pictures and voices were made beside them."""


of: ContextVar[Leave | None] = ContextVar("leave", default=None)       # whoever begins a job hands it on to that


class to_ask:
    def __init__(self, who: str):
        self._who, self._leave, self._call, self._heard = who, of.get(), 0, False

    async def __aenter__(self) -> to_ask:
        if self._leave is not None:
            self._call = await self._leave.asks(self._who)
        return self

    def heard(self) -> None:
        if self._leave is not None and not self._heard:
            self._leave.answers(self._call, self._who)
        self._heard = True

    async def __aexit__(self, _kind, exc, _trace) -> None:
        if isinstance(exc, httpx.HTTPError):
            exc = provider.unanswered(exc, "")
        if self._leave is not None and isinstance(exc, provider.LLMError) and not exc.taken:
            self._leave.turned_away()
