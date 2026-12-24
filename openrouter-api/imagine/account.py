"""Whether OpenRouter takes the key, and what that key may still spend.

GET /key (https://openrouter.ai/docs/api/reference/limits, as it was on 2026-12-23) is free and asked with the key itself, and only when
somebody says so. What comes back is told as what it means: the name of the key has a piece of the key in it, and is
neither passed on nor written down. The amounts are the budget of that one key. What is left on the account is another matter, which only
a key for managing the account may ask, and nobody is asked for one.
"""

from __future__ import annotations

import logging
import math

import httpx

from . import config, private, provider

log = logging.getLogger("imagine.account")

SECONDS = 15.0


class Changed(Exception):
    """There is another key now, or none, and nothing was found out about it."""


def _amount(value) -> float | None:
    good = isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)
    return round(max(float(value), 0.0), 6) if good else None


def _budget(data: dict) -> dict:
    """`limit` is None for a key that has none of its own."""
    resets = data.get("limit_reset")
    return {"limit": _amount(data.get("limit")), "left": _amount(data.get("limit_remaining")), "resets": resets if resets in ("daily", "weekly", "monthly") else None}


async def check() -> dict:
    """`accepted`, or how it went wrong (provider.py), in words, and the key's budget where there is one to tell."""
    key, noted = config.OPENROUTER_API_KEY, provider.known
    kind, budget = None if key else provider.NO_KEY, None
    if key:
        try:
            async with httpx.AsyncClient(timeout=SECONDS) as client:
                response = await client.get(config.OPENROUTER_BASE + "/key", headers={"Authorization": f"Bearer {key}", "X-Title": "ImagineVR"})
            if response.status_code != 200:
                raise provider.turned_away(response.status_code, response.headers, "", f"key HTTP {response.status_code}")
            budget = _budget(response.json()["data"])
            kind = provider.OUT_OF_CREDIT if budget["left"] == 0 else None
        except provider.LLMError as exc:
            # nothing was asked of a model, so there is nothing that could be wrong with one
            kind = provider.PROVIDER_DOWN if exc.kind in (provider.MODEL_UNAVAILABLE, provider.REFUSED) else exc.kind
        except httpx.HTTPError as exc:
            kind = provider.unanswered(exc, "").kind
        except (ValueError, KeyError, TypeError, AttributeError) as exc:
            log.warning("what came back about the key makes no sense: %s", private.failure(exc))
            kind = provider.PROVIDER_DOWN
    if config.OPENROUTER_API_KEY != key:
        raise Changed
    if kind is None:
        noted.accepted()
    elif kind.everywhere:
        noted.failed("", kind)
    log.info("the key was looked at: %s", kind.name if kind else "accepted")
    return {"result": kind.name if kind else "accepted", "message": kind.say if kind else "Key accepted, model selected.", "budget": budget}
