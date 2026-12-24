"""What one turn asks of models: every request, what it came to, and whether there is time and room for another.

Up to eight calls are at work in one turn, and any of them may be asked again. Each is let go before it starts, against
the most that all of them could still write, so no two are given the same allowance. The call the turn stands or falls by
is always let go. The others go while the turn is not about to end, in the order of ORDER: each leaves room for the ones
before it that may still come. To ask one of them again is let go, or not, by the same rule.

Tokens are the provider's own count. A request it gave none for (cut off, failed, or a provider that does not say) is
estimated from the letters sent and received, and marked as an estimate. Money is what the provider said, else the tokens
at the prices in IMAGINE_PRICES, else unknown: None, never 0, and counted in `unpriced`.
"""

from __future__ import annotations

import json
import logging
import math
import re
import uuid
from typing import Callable, NamedTuple

from . import config, private, spending
from .provider import Kind, LLMError
from .language import STREAM_OPS

log = logging.getLogger("imagine.budget")

_REQUEST = re.compile(r"[0-9a-f]{8,32}")    # what a headset may call a request
LETTERS = 4         # to a token, roughly: only for what nobody counted
WRAPPING = 500      # tokens that a provider may put round what it is sent
# what goes without last when there is not enough for everything: what they asked for by name, something to do, the dressing, finer models.
# Then a game that cannot be played being put right (playable.py): few need it, so nothing is held back for it. It comes when
# the others are over and has what they left; when that is not enough, the user is told what does not work.
ORDER = ("missing", "play", "detail", "craft", "repair")
_NOT_AN_EDIT = frozenset(STREAM_OPS) | {"speak", "narrate", "saves", "prefs"}


class Price(NamedTuple):
    """US dollars for a million tokens."""
    read: float
    write: float
    cached: float       # for what the provider had read before
    kept: float | None = None       # for what it puts by to be read again; None: as for anything else
    each: float = 0.0               # and for the request itself, in US dollars
    above: tuple[tuple[int, "Price"], ...] = ()     # what it costs from so many tokens read on, the shortest first

    def of(self, read: int, wrote: int, cached: int = 0, kept: int = 0) -> float:
        at = next((dearer for tokens, dearer in reversed(self.above) if read >= tokens), self)
        return ((read - cached - kept) * at.read + cached * at.cached + kept * (at.read if at.kept is None else at.kept) + wrote * at.write) / 1e6 + self.each

    def most(self, read: int, wrote: int) -> float:
        """The most it can come to when no more than that is read and written, whatever of it is new, put by or known."""
        return max((read * max(at.read, at.cached, at.kept or 0) + wrote * at.write) / 1e6 for at in (self, *(dearer for tokens, dearer in self.above if read >= tokens))) + self.each


def _amount(value) -> float | None:
    """A number that can be a count or a price, or None. Nothing is not zero."""
    good = isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value) and value >= 0
    return value if good else None


def prices(text: str) -> dict[str, Price]:
    """IMAGINE_PRICES: {"model": [read, write]}, or [read, write, read from the provider's cache]."""
    try:
        table = json.loads(text) if text else {}
        entries = {model: [_amount(v) for v in row] if isinstance(row, list) else [] for model, row in table.items()}
    except (ValueError, AttributeError):
        log.warning("IMAGINE_PRICES is not a JSON object of prices: no price is known")
        return {}
    good = {model: row for model, row in entries.items() if len(row) in (2, 3) and None not in row}
    for model in entries.keys() - good.keys():
        log.warning("IMAGINE_PRICES has no usable price for %s", model)
    return {model: Price(row[0], row[1], row[-1] if len(row) == 3 else row[0]) for model, row in good.items()}


PRICES = prices(config.PRICES)


def unpriced() -> list[str]:
    """The models a limit in money keeps from being asked for anything optional, because nobody has said what they cost."""
    used = dict.fromkeys((config.MODEL, config.CRAFT_MODEL, config.PASS_MODEL))
    return [model for model in used if model not in PRICES] if config.TURN_COST else []


class Request:
    """One request to a model. Asking again is another."""

    def __init__(self, ledger: "Ledger", who: str, model: str, letters: int, most: int, core: bool, attempt: int = 1, size: int | None = None):
        self.ledger, self.who, self.model, self.letters, self.most, self.core, self.attempt, self.size = ledger, who, model, letters, most, core, attempt, size
        self.read, self.wrote = letters // LETTERS, 0
        self.cost: float | None = None
        self.cost_from = "unknown"          # or provider, prices, estimate
        self.estimated = True
        self.began, self.first, self.ended = None, None, None
        self.outcome = ""                   # ok, failed, turned away, cut off or never sent, once it is over
        self.why = ""                       # what kind of failure it was (provider.py)
        self._letters = 0
        self._usage: dict = {}

    def told(self, usage: dict) -> None:
        """What the provider says it has used, all told: said twice, it is still used once."""
        self._usage.update({k: v for k, v in usage.items() if v is not None})

    def heard(self, line: str) -> None:
        if self.first is None:
            self.first = self.ledger.now()
            self.ledger.mark("first_token")
        self._letters += len(line)

    def __enter__(self) -> "Request":
        self.began = self.ledger.now()
        return self

    def __exit__(self, kind, exc, _trace) -> None:
        self.why = exc.kind.name if isinstance(exc, LLMError) else ""
        turned_away = isinstance(exc, LLMError) and not exc.taken
        self.over("ok" if kind is None else "turned away" if turned_away else "failed" if issubclass(kind, Exception) else "cut off")

    def over(self, outcome: str) -> None:
        if self.outcome:
            return
        if self.began is None:
            outcome = "never sent"      # called off while it was still being got ready
        else:
            self.ended = self.ledger.now()
        self.outcome = outcome
        if self.sent:
            self._reckon()
        else:
            self.read, self.cost, self.estimated = 0, 0.0, False
        spending.purse.settle(self)

    @property
    def sent(self) -> bool:
        """Whether anybody began on it. If not, it is known to have cost nothing."""
        return self.outcome not in ("never sent", "turned away")

    def _reckon(self) -> None:
        read, wrote = _amount(self._usage.get("prompt_tokens")), _amount(self._usage.get("completion_tokens"))
        self.estimated = read is None or wrote is None
        self.read = self.read if read is None else int(read)
        self.wrote = math.ceil(self._letters / LETTERS) if wrote is None else int(wrote)
        details = self._usage.get("prompt_tokens_details")
        cached, kept = (int(_amount(details.get(name)) or 0) if isinstance(details, dict) else 0 for name in ("cached_tokens", "cache_write_tokens"))
        price = self.ledger.prices.get(self.model)
        said = self._reported()
        if said is not None:
            self.cost, self.cost_from = said, "provider"
        elif price is not None:
            cached = min(cached, self.read)
            self.cost = price.of(self.read, self.wrote, cached, min(kept, self.read - cached))
            self.cost_from = "estimate" if self.estimated else "prices"

    def _reported(self) -> float | None:
        cost = _amount(self._usage.get("cost"))
        if cost is None or not self._usage.get("is_byok"):
            return cost
        # with the user's own key at the provider, `cost` is only what the router takes for itself
        details = self._usage.get("cost_details")
        upstream = _amount(details.get("upstream_inference_cost")) if isinstance(details, dict) else None
        return None if upstream is None else cost + upstream

    def again(self, after: float) -> "Request | None":
        """The same asked once more, `after` so many seconds from now that this one is over, or None when there is not the time or the room for that."""
        return self.ledger.open(self.who, self.model, self.letters, self.most, self.core, self.attempt + 1, after, self.size)

    def row(self) -> dict:
        at = self.ledger.at
        return {"who": self.who, "model": self.model, "attempt": self.attempt, "outcome": self.outcome, **({"why": self.why} if self.why else {}), "in": self.read, "out": self.wrote,
                "estimated": self.estimated, "cost": _dollars(self.cost), "cost_from": self.cost_from,
                "began": at(self.began), "first": at(self.first), "ended": at(self.ended)}


def traced(request: str | None, attempt: str | None) -> tuple[str, int]:
    """What a headset says the request is and which try, as far as it is that: a name made of nothing but chance, and a small number.
    Anything else is nothing, so that no one can write into the log through a header."""
    if not request or not _REQUEST.fullmatch(request):
        return "", 0
    return request, int(attempt) if attempt and re.fullmatch(r"[1-9]", attempt) else 1


def _dollars(cost: float | None) -> float | None:
    return None if cost is None else round(cost, 6)


class Ledger:
    """The one record of a turn."""

    def __init__(self, now: Callable[[], float], tokens: int | None = None, cost: float | None = None, table: dict[str, Price] | None = None,
                 closing: Callable[[float], bool] = lambda after: False, ceiling: float = 0.0):
        self.id = uuid.uuid4().hex[:8]
        self.request, self.attempt = "", 0                 # what the headset calls what was asked, and which try this is
        self.now = now
        self.closing = closing                              # whether it is, or will be after so many seconds, too late to begin what the turn can do without (deadline.py)
        self.started = now()
        self.tokens = config.TURN_TOKENS if tokens is None else tokens      # the most it may write; 0 for no limit
        self.cost = config.TURN_COST if cost is None else cost              # and cost, in US dollars
        self.prices = PRICES if table is None else table
        self.ceiling = ceiling                              # the most that everything since the server started may cost, 0 for no limit (spending.py)
        self.blocked: Kind | None = None                    # why somebody was not asked, when it was for the money
        self.requests: list[Request] = []
        self.skipped: list[str] = []                        # who there was no room for
        self.late: list[str] = []                           # and who there was no time for, the first time or to be asked again
        self.kept: dict[str, tuple[str, int, int]] = {}     # who may still come -> (model, letters, most)
        self.asked = {"pictures": 0, "voices": 0}           # made elsewhere, after the turn if need be: counted here, not priced
        self.over: dict[str, int] = {}                      # who was told more than PROMPT_LETTERS, and by how many letters
        self.views: dict[str, dict] = {}                    # who was shown only a part of the world (focus.py), and how much
        self.marks: dict[str, float] = {}                   # when each thing first happened
        self.outcome = "abandoned"                          # until `done` is sent: the headset hung up

    # ---- room

    def open(self, who: str, model: str, letters: int, most: int, core: bool = False, attempt: int = 1, after: float = 0.0,
             size: int | None = None) -> Request | None:
        """
        Sets aside all that a request could take and lets it go, or None: there is no time for it, or no room. `after`: it is
        to wait so long first, and nobody, not even the answer itself, waits for a time in which nothing can be done any more.
        `size` is how many bytes it reads, where the letters are only how many letters: what may be spent is held to that, for the answer too.
        """
        self.kept.pop(who, None)
        if (after or not core) and self.closing(after):
            self.late.append(who)
            log.info("turn %s: no time left to begin the %s call (attempt %d)", self.id, who, attempt)
            return None
        if not core and not self._fits(who, model, letters, most):
            self.skipped.append(who)
            log.info("turn %s: no room for the %s call (attempt %d)", self.id, who, attempt)
            return None
        if config.PROMPT_LETTERS and letters > config.PROMPT_LETTERS:
            self.over[who] = letters - config.PROMPT_LETTERS
            log.warning("turn %s: the %s call is told %d letters more than the %d it may be", self.id, who, self.over[who], config.PROMPT_LETTERS)
        request = Request(self, who, model, letters, most, core, attempt, size)
        price = self.prices.get(model)
        refused = spending.purse.admit(request, price and price.most((4 * letters if size is None else size) + WRAPPING, most), self.ceiling)
        if refused:
            self.blocked = refused
            self.skipped.append(who)
            log.info("turn %s: the %s call is not made (attempt %d): %s", self.id, who, attempt, refused.name)
            return None
        self.requests.append(request)
        return request

    def _fits(self, who: str, model: str, letters: int, most: int) -> bool:
        ahead = [needs for name, needs in self.kept.items() if who not in ORDER or ORDER.index(name) < ORDER.index(who)]
        if self.tokens and sum(r.wrote if r.outcome else r.most for r in self.requests) + most + sum(m for _, _, m in ahead) > self.tokens:
            return False
        if not self.cost:
            return True
        costs = [r.cost if r.outcome else self._worst(r.model, r.letters, r.most) for r in self.requests]
        costs += [self._worst(*needs) for needs in [(model, letters, most), *ahead]]
        return None not in costs and sum(costs) <= self.cost      # what has no known price cannot be shown to fit

    def _worst(self, model: str, letters: int, most: int) -> float | None:
        price = self.prices.get(model)
        return None if price is None else price.of(letters // LETTERS, most)

    # ---- the record

    def sent(self, stmt: dict) -> None:
        """A statement is on its way to the headset."""
        op = stmt["op"]
        if op == "status":
            self.mark("first_status")
        elif op == "done":
            self.mark("done")
            self.outcome = stmt["outcome"]
        elif op not in _NOT_AN_EDIT:
            self.mark("first_edit")

    def looked(self, who: str, view) -> None:
        """What a call was shown of the world. All of it is not worth a word."""
        if view.shown < view.of:
            self.views[who] = {"shown": view.shown, "of": view.of, "missed": list(view.missed) if config.LOG_CONTENT else len(view.missed)}
            if view.missed:
                log.warning("turn %s: no room to show the %s call what it was asked about: %s", self.id, who, private.content(", ".join(view.missed)))

    def money(self) -> spending.Money:
        """What it came to so far, by how well that is known."""
        money = spending.Money()
        for request in self.requests:
            if request.outcome and request.sent:
                money.add(request.cost, request.cost_from, request.read, request.wrote)
        return money

    def mark(self, what: str) -> None:
        self.marks.setdefault(what, self.now())

    def at(self, moment: float | None) -> float | None:
        return None if moment is None else round(moment - self.started, 2)

    def summary(self) -> dict:
        for request in self.requests:
            request.over("cut off")     # one that will not hang up is not waited for
        known = [r.cost for r in self.requests if r.cost is not None]
        return {
            "turn": self.id, "outcome": self.outcome,
            **({"request": self.request, "attempt": self.attempt} if self.request else {}),
            "seconds": {what: self.at(self.marks.get(what)) for what in ("waited", "transcribed", "first_status", "first_token", "first_edit", "usable", "done")},
            "requests": len(self.requests), "retries": sum(r.attempt > 1 for r in self.requests),
            "in": sum(r.read for r in self.requests), "out": sum(r.wrote for r in self.requests),
            "estimated": sum(r.estimated for r in self.requests),
            # what is known of it; `unpriced` says how many requests are not in it
            "cost": _dollars(sum(known)) if known or not self.requests else None, "unpriced": len(self.requests) - len(known),
            "skipped": self.skipped, "late": self.late, "world": self.views, "over": self.over, **self.asked, "calls": [r.row() for r in self.requests],
        }
