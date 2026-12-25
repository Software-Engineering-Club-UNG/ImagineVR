"""What has been spent since this server started, and the limit that somebody may have set on it.

Four things are kept apart, and never added into one number without saying so: what the provider says that a request cost, what was
worked out from the provider's own count of tokens and its price list, what is only an estimate because nobody counted, and how
many requests there is no price for at all.

A limit, off unless it is set, is held to before a request is sent: the most that it could cost is set aside together with what is
under way, and one that might not fit, or whose price nobody knows, is not sent. The most is meant literally: a token is never
less than a byte, so a prompt is taken for as many tokens as it has bytes, at the dearest price that could apply. What was cut off
before anybody said what it used goes on counting at that. It is this server's own limit, and no promise of the provider's.
"""

from __future__ import annotations

import asyncio
import math
import time
from datetime import datetime, timezone
from typing import Awaitable, Callable, TypeVar

from . import provider

T = TypeVar("T")
SUMS = {"provider": "confirmed", "prices": "calculated", "estimate": "estimated"}       # how budget.py came by a cost -> what it is called here


def dollars(cost: float | None) -> float | None:
    return None if cost is None else round(cost, 6)


class Money:
    """Costs of which each is known as well as it is known."""

    def __init__(self):
        self.sums = dict.fromkeys(SUMS.values(), 0.0)
        self.unpriced = self.requests = self.read = self.wrote = 0

    def add(self, cost: float | None, how: str = "", read: int = 0, wrote: int = 0) -> None:
        self.requests += 1
        self.read += read
        self.wrote += wrote
        if cost is None:
            self.unpriced += 1
        else:
            self.sums[SUMS[how]] += cost

    def told(self) -> dict:
        return {"requests": self.requests, "in": self.read, "out": self.wrote, **{name: dollars(cost) for name, cost in self.sums.items()}, "unpriced": self.unpriced}


class Purse:
    def __init__(self):
        self.empty()

    def empty(self) -> None:
        self.since = time.time()
        self.money = Money()
        self.notes = Money()                            # of which the notes of sessions (#324): counted in `money` too
        self.last: dict | None = None                   # the last turn that was over
        self.unresolved = 0.0                           # how much more, at most, the estimates may have cost
        self._aside: dict[object, float | None] = {}    # each request under way -> the most it can cost, or None when nobody knows

    @property
    def aside(self) -> float:
        return sum(filter(None, self._aside.values()))

    def left(self, ceiling: float) -> float:
        return ceiling - sum(self.money.sums.values()) - self.unresolved - self.aside

    def admit(self, request, most: float | None, ceiling: float) -> provider.Kind | None:
        """Sets aside the most that a request can cost, or says why it may not be sent. With no ceiling (0) it always may."""
        if ceiling and most is None:
            return provider.PRICE_UNKNOWN
        if ceiling and most > self.left(ceiling):
            return provider.SPENDING_LIMIT
        self._aside[request] = most
        return None

    def settle(self, request) -> None:
        """That request (budget.Request) is over, and what it came to is known as well as it will be."""
        most = self._aside.pop(request, None)
        if not request.sent:
            return
        self.money.add(request.cost, request.cost_from, request.read, request.wrote)
        if request.cost_from == "estimate" and most is not None:
            self.unresolved += max(most - request.cost, 0.0)

    def noted(self, requests: list) -> None:
        """Those for the notes of a session, which `settle` has counted: on a line of their own as well."""
        for request in requests:
            if request.sent:
                self.notes.add(request.cost, request.cost_from, request.read, request.wrote)

    def beside(self, cost: float | None) -> None:
        """A picture or a voice. Most of them come without a word of what they cost."""
        self.money.add(cost, "provider")

    def tell(self, ceiling: float = 0.0) -> dict:
        return {"since": datetime.fromtimestamp(self.since, timezone.utc).isoformat(timespec="seconds"), "session": self.money.told(), "last_turn": self.last, "notes": self.notes.told(),
                "under_way": {"requests": len(self._aside), "at_most": dollars(self.aside), "unpriced": sum(most is None for most in self._aside.values())},
                "unresolved_at_most": dollars(self.unresolved), "ceiling": ceiling or None, "left": dollars(max(self.left(ceiling), 0.0)) if ceiling else None}


purse = Purse()


def _said(cost) -> float | None:
    good = isinstance(cost, (int, float)) and not isinstance(cost, bool) and math.isfinite(cost) and cost >= 0
    return float(cost) if good else None


async def beside(once: Callable[[], Awaitable[T]], model: str, seconds: float, cost: Callable[[T], object] = lambda answer: None) -> T:
    """What is asked of OpenRouter beside the calls of a turn, by the rule of provider.py. `cost` reads from the answer what it cost."""
    try:
        answer = await provider.asked(once, model, seconds)
    except provider.LLMError as exc:
        if exc.taken:
            purse.beside(None)
        raise
    except asyncio.CancelledError:
        purse.beside(None)
        raise
    purse.beside(_said(cost(answer)))
    return answer
