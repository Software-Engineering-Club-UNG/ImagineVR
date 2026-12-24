"""What it means when the provider does not answer: whether to ask again, what the player is told, and what is known of it.

Everything that asks OpenRouter for something goes by this: the calls of a turn (turn._model_lines), pictures and voices
(`asked`). What its answers mean is from its documentation, https://openrouter.ai/docs/api_reference/errors-and-debugging and
https://openrouter.ai/docs/api_reference/limits, as they were on 2026-12-23.

Asking again is for a request that was certainly never begun: one that was turned away with a status of its own, or that
never left this machine. OpenRouter answers 200 as soon as a provider has taken a request, before the first word, and a
provider may go on with, and charge for, one that nobody listens to any more. So whatever stops after that is not asked again
by itself, and nor is one that was sent and got no answer at all: that it said nothing does not show that it did nothing.
That is so for a silent provider too. It used to be asked a second time, so that one that hangs would not lose the turn; but
nobody can tell it from one that is slow and is paid, the connections that had gone dead in an idle pool are not used again
after five seconds, and OpenRouter itself goes to another provider when one does not begin. They are told, and may ask again.
"""

from __future__ import annotations

import asyncio
import json
import math
import random
import re
import time
from email.utils import parsedate_to_datetime
from typing import Awaitable, Callable, NamedTuple, TypeVar

import httpx

T = TypeVar("T")


class Kind(NamedTuple):
    """One way in which there is no answer. The name goes to the headset and the app, which may have words or a page of their own for it."""
    name: str
    say: str                        # what is wrong and what to do, for the player
    helps: bool = True              # whether it may go better if they ask again and change nothing
    pause: float | None = None      # how long it is left alone before it is asked again, when it names no time itself; None: it is not
    waits: bool = False             # whether it is asked again after the time that it names
    lasts: float | None = 0         # for how many seconds nothing will be built after this; None: until something is changed; 0: that is not known
    everywhere: bool = False        # it is about the key, the account or the line, and not about the one model


KEY_REJECTED = Kind("key_rejected", "The AI provider doesn't accept the OpenRouter key that is set here. Put in one that works, then ask again.",
                    helps=False, lasts=None, everywhere=True)
OUT_OF_CREDIT = Kind("out_of_credit", "The AI account has no credit left, or its key has reached its limit. Add credit or raise the limit at openrouter.ai, then ask again.",
                     helps=False, lasts=None, everywhere=True)
MODEL_UNAVAILABLE = Kind("model_unavailable", "The AI model that is set here can't be used. Choose another one in the settings, then ask again.", helps=False, lasts=None)
REFUSED = Kind("refused", "The AI provider won't take this request. Ask for something else, or choose another model in the settings.", helps=False)
BUSY = Kind("busy", "The AI is getting too many requests right now. Wait a minute, then ask again.", waits=True, lasts=60)
PROVIDER_DOWN = Kind("provider_down", "The AI provider isn't working right now. Ask again in a few minutes.", pause=1.0, waits=True, lasts=60)
NO_NETWORK = Kind("no_network", "I can't reach the AI. Check the internet connection of the computer that ImagineVR runs on, then ask again.", pause=1.0, lasts=60, everywhere=True)
TOO_SLOW = Kind("too_slow", "The AI took too long to answer. Try again.")
BROKE_OFF = Kind("broke_off", "I couldn't get an answer from the AI. Try again.")
NO_KEY = Kind("no_key", "There's no AI key here any more, so I can't build anything. Put in an OpenRouter key, then ask again.",
              helps=False, lasts=None, everywhere=True)
# not the provider's doing: it was not asked, because of the limit on what may be spent (spending.py)
SPENDING_LIMIT = Kind("spending_limit", "That could cost more than the spending limit still allows, so I haven't asked the AI. Raise the limit in the settings, then ask again.", helps=False)
PRICE_UNKNOWN = Kind("price_unknown", "I don't know what the AI model that is set here costs, so with a spending limit I can't ask it. "
                     "Choose a model with a known price or turn the limit off, then ask again.", helps=False)
KINDS = (KEY_REJECTED, OUT_OF_CREDIT, MODEL_UNAVAILABLE, REFUSED, BUSY, PROVIDER_DOWN, NO_NETWORK, TOO_SLOW, BROKE_OFF, NO_KEY, SPENDING_LIMIT, PRICE_UNKNOWN)

STAYS = "What's built so far stays"
# what stopped partway, of the kinds that can only be told so
_PARTWAY = {TOO_SLOW: "The AI took too long and stopped partway.", BROKE_OFF: "I lost my connection to the AI partway through."}

JITTER = 0.5                # so that the calls of one turn, turned away together, do not all come back together
SOON = 10 * 60              # a limit that is over later than this is used up, and not a matter of waiting: the free models have one for the day

_STATUS = {
    400: REFUSED, 401: KEY_REJECTED, 402: OUT_OF_CREDIT, 403: REFUSED, 404: MODEL_UNAVAILABLE,
    408: TOO_SLOW, 413: REFUSED, 422: REFUSED, 429: BUSY,
    500: PROVIDER_DOWN, 502: PROVIDER_DOWN,         # the model is down, or its answer made no sense
    503: PROVIDER_DOWN,                             # nobody offers that model now to somebody with these settings
    504: TOO_SLOW, 524: TOO_SLOW,                   # it was with the provider for too long: that may have been paid for
    529: BUSY,                                      # the provider has too much to do
}
# the same in a stream that had begun, where there is no status: error.metadata.error_type
_TYPES = {
    "authentication": 401, "payment_required": 402, "permission_denied": 403, "content_policy_violation": 403, "refusal": 403, "not_found": 404,
    "timeout": 504, "rate_limit_exceeded": 429, "provider_unavailable": 502, "provider_overloaded": 529, "server": 500, "unmapped": 500,
}
_NOT_A_MODEL = re.compile(r"not a valid model|no endpoints found|model not found|no such model", re.I)       # a mistyped name is a 400


class LLMError(Exception):
    """
    No answer, or only a part of one. `taken`: a provider may have begun on it, so it may have been paid for.
    What the message quotes of the provider is content (private.py): it goes to no player, and into no log by itself.
    """

    def __init__(self, message: str = "", kind: Kind = BROKE_OFF, wait: float | None = None, taken: bool = True):
        super().__init__(message)
        self.kind, self.wait, self.taken = kind, wait, taken


class LLMTimeout(LLMError):
    """It was reached, and then said nothing for too long."""

    def __init__(self, message: str = "", kind: Kind = TOO_SLOW, wait: float | None = None, taken: bool = True):
        super().__init__(message, kind, wait, taken)


def _error_of(body: str | dict) -> dict:
    try:
        error = (json.loads(body) if isinstance(body, str) else body).get("error")
    except (ValueError, AttributeError):
        return {}
    return error if isinstance(error, dict) else {"message": str(error)} if error else {}


def _seconds(headers) -> float | None:
    """How long it asks to be left alone: `Retry-After` in seconds or as a date, else `X-RateLimit-Reset` in milliseconds since 1970."""
    after, reset = headers.get("retry-after"), headers.get("x-ratelimit-reset")
    try:
        if after:
            wait = float(after) if re.fullmatch(r"\s*\d+(\.\d+)?\s*", after) else parsedate_to_datetime(after).timestamp() - time.time()
        elif reset:
            wait = float(reset) / 1000 - time.time()
        else:
            return None
    except (ValueError, TypeError, OverflowError):
        return None
    return max(wait, 0.0) if math.isfinite(wait) else None


def turned_away(status: int, headers, body: str | dict, message: str) -> LLMError:
    """What a status other than 200 comes to."""
    error = _error_of(body)
    about = error.get("metadata") if isinstance(error.get("metadata"), dict) else {}
    kind = _STATUS.get(status) or (PROVIDER_DOWN if status >= 500 else REFUSED)
    wait = _seconds(headers)
    limit = str(about.get("limit_source") or "")
    if status == 400 and _NOT_A_MODEL.search(str(error.get("message") or "")):
        kind = MODEL_UNAVAILABLE
    elif status == 402 and limit == "openrouter_in_flight_budget":
        kind = BUSY                 # there is credit: it is set aside for what is being answered now
    elif status == 403 and limit:
        kind = OUT_OF_CREDIT        # a budget that somebody has set
    elif status == 429 and wait is not None and wait > SOON:
        kind = OUT_OF_CREDIT
    if str(headers.get("x-should-retry") or "").lower() == "false":
        wait = None                 # this one is too big for the limit, however long one waits
    return (LLMTimeout if kind is TOO_SLOW else LLMError)(message, kind, wait, taken=kind is TOO_SLOW)


def gone_wrong(chunk: dict, message: str) -> LLMError:
    """What an error among the words of an answer comes to. It had been taken, so it may have been paid for whatever it says."""
    error = _error_of(chunk)
    about = error.get("metadata") if isinstance(error.get("metadata"), dict) else {}
    code = error.get("code")
    status = code if isinstance(code, int) and code in _STATUS else _TYPES.get(str(about.get("error_type") or ""))
    kind = _STATUS.get(status, BROKE_OFF)
    return (LLMTimeout if kind is TOO_SLOW else LLMError)(message, kind)


def unanswered(exc: httpx.HTTPError, message: str) -> LLMError:
    """What it comes to when there was no answer at all."""
    if isinstance(exc, (httpx.ConnectError, httpx.ConnectTimeout, httpx.PoolTimeout, httpx.ProxyError)):
        return LLMError(message, NO_NETWORK, taken=False)
    if isinstance(exc, httpx.TimeoutException):
        return LLMTimeout(message)
    return LLMError(message)


def again_in(failure: LLMError) -> float | None:
    """In how many seconds the same may be asked once more, or None: never by itself. Whether there is the time for that is the caller's to say."""
    kind = failure.kind
    if failure.taken:
        return None
    wait = failure.wait if kind.waits and failure.wait is not None else kind.pause
    return None if wait is None else wait + random.uniform(0, JITTER)


def told(failure: LLMError | None, begun: bool, offer: str = "") -> tuple[str, Kind]:
    """What the player hears when the answer did not come, or not all of it. No failure means that time ran out."""
    kind = failure.kind if failure is not None else TOO_SLOW
    if not begun:
        return kind.say, kind
    if kind in _PARTWAY:
        return f"{_PARTWAY[kind]} {STAYS}{'. ' + offer if offer else '; try again.'}", kind
    return f"{kind.say} {STAYS}.{' ' + offer if offer else ''}", kind


class Known:
    """
    What the last answers say of the provider. Nobody is asked anything to find out, so at first nothing is known. That it has
    built something is the only thing that shows that it can: a key that is accepted and a model that is listed do not.
    """

    def __init__(self):
        self.forget()

    def forget(self) -> None:
        """Another key: what was learned with the last one is worth nothing."""
        self._everywhere: tuple[Kind | None, float] | None = None       # what went wrong, or None when nothing did, and when
        self._models: dict[str, tuple[Kind | None, float]] = {}

    def worked(self, model: str) -> None:
        self._everywhere = self._models[model] = (None, time.monotonic())

    def accepted(self) -> None:
        """The key is good. That says nothing of any model."""
        self._everywhere = (None, time.monotonic())

    def failed(self, model: str, kind: Kind) -> None:
        if kind is REFUSED:
            return                  # that was about what was asked
        if kind.everywhere:
            self._everywhere = (kind, time.monotonic())
            self._models = {name: entry for name, entry in self._models.items() if entry[0] is not None}       # that they worked was before this
        else:
            self._models[model] = (kind, time.monotonic())

    def tell(self, model: str, connected: bool) -> dict:
        """
        Whether something asked of `model` now would be built: `ready`, `not_ready` or `unknown`, `why` when it is not ready,
        what that means in words, and how many seconds ago it was learned.
        """
        if not connected:
            return {"state": "not_ready", "why": NO_KEY.name, "message": "There is no key for the AI provider.", "seconds": None}
        now, its = time.monotonic(), self._models.get(model)
        for kind, when in filter(None, (self._everywhere, its)):
            if kind is not None and (kind.lasts is None or now - when < kind.lasts):
                return {"state": "not_ready", "why": kind.name, "message": kind.say, "seconds": round(now - when)}
        if its is None and self._everywhere is None:
            return {"state": "unknown", "why": "not_asked", "message": "Nothing has been asked of the AI yet.", "seconds": None}
        kind, when = its or self._everywhere
        if kind is not None:
            state, why, message = "unknown", kind.name, "The last thing asked of the AI did not come through. It is not known whether the next will."
        elif its:
            state, why, message = "ready", None, "The AI is answering."
        else:
            state, why, message = "unknown", "key_accepted", "Key accepted, model selected."
        return {"state": state, "why": why, "message": message, "seconds": round(now - when)}


known = Known()


def anew() -> None:
    """Another key, or none. Whoever asked with the last one took hold of `known` before that, and what they still find out is noted where nobody looks."""
    global known
    known = Known()


async def asked(once: Callable[[], Awaitable[T]], model: str, seconds: float) -> T:
    """What is asked beside the calls of a turn, a picture or a voice: once, and once more by the same rule if that can be done in `seconds`."""
    until = time.monotonic() + seconds
    again = False
    while True:
        noted = known       # with this key
        try:
            answer = await once()
            noted.worked(model)
            return answer
        except (httpx.HTTPError, LLMError) as exc:
            failure = exc if isinstance(exc, LLMError) else unanswered(exc, f"network error: {type(exc).__name__}")
            noted.failed(model, failure.kind)
            wait = None if again else again_in(failure)
            if wait is None or time.monotonic() + wait >= until:
                raise failure from (exc if failure is not exc else None)
        again = True
        await asyncio.sleep(wait)
