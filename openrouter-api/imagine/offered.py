"""The models that OpenRouter offers: which of them can be used here, what they cost, and what to take instead of one that has gone.

The list is GET /models (https://openrouter.ai/docs/api/api-reference/models/list-all-models-and-their-properties, as it was on
2026-12-23). It is free, needs no key and is sent none, and is fetched only when somebody asks for that. The last good one is kept in
the folder that `keep_in` names, for when there is no network, and says how old it is. That a model is on it does not
show that a given key may use it. Nothing here chooses a model: what has gone is reported, with something to put in its place.
"""

from __future__ import annotations

import asyncio
import contextlib
import json
import logging
import os
import time
from datetime import datetime, timezone
from decimal import Decimal, InvalidOperation
from pathlib import Path
from typing import NamedTuple

import httpx

from . import config, private, provider
from .budget import Price

log = logging.getLogger("imagine.offered")

# what each may have to write at most, in tokens (turn.py)
WRITES = {"builder": 7000, "modelling": config.CRAFT_TOKENS, "detail": 4500, "characters": 700}
READS = 14_000              # and read: what a prompt comes to that needs every section, before the world
RECOMMENDED = "anthropic/claude-haiku-5.5"
STALE_SECONDS = 24 * 3600
MOST_BYTES = 32_000_000     # the list has about a million
FILE = "models.json"
WHY = {
    "not_offered": "OpenRouter doesn't offer this model any more.", "expired": "OpenRouter doesn't offer this model any more.",
    "batch_only": "This model only answers in batches, hours later.", "not_text": "This model doesn't take or write text alone.",
    "no_chat": "This model can't be talked to the way ImagineVR does.",
    "reads_too_little": "This model can't read as much as ImagineVR has to tell it.", "writes_too_little": "This model can't write enough in one go.",
}


class Offer(NamedTuple):
    id: str
    name: str
    price: Price | None         # None: the provider does not say, or it depends on where it sends the request
    context: int | None         # tokens that it reads and writes in one request
    writes: int | None          # of which it writes at most
    why: str                    # why it can be used for nothing here, or ""
    thinks: bool                # it cannot be told not to think first, so its first line comes later
    made: int                   # when it was, in seconds since 1970
    expires: str | None

    def why_not(self, role: str) -> str:
        """Why it cannot be used for that, or ""."""
        if self.why:
            return self.why
        if self.expires and self.expires <= datetime.now(timezone.utc).date().isoformat():
            return "expired"
        if self.writes is not None and self.writes < WRITES[role]:
            return "writes_too_little"
        return "reads_too_little" if self.context is not None and self.context < READS + WRITES[role] else ""


class List(NamedTuple):
    offers: dict[str, Offer]
    fetched: float              # in seconds since 1970
    gone: dict[str, Offer]      # what was on one before it and is on this one no more: what it cost is what another is held against


_list: List | None = None
_failed: provider.Kind | None = None        # why the last attempt to fetch another came to nothing
_folder: Path | None = None
_fetching: asyncio.Task | None = None


def _million(value) -> float | None:
    """Their price for one token as ours for a million. What is not there, negative (it depends) or no number is not known; nothing is nothing."""
    try:
        amount = Decimal(str(value))
    except InvalidOperation:
        return None
    return float(amount * 1_000_000) if amount.is_finite() and amount >= 0 else None


def _price(row: dict) -> Price | None:
    """A price that changes with the time of day is taken at its dearest; one that changes with the length, as it is (`above`)."""
    def read(entry: dict, base: Price | None = None) -> Price | None:
        reads, writes = _million(entry.get("prompt")), _million(entry.get("completion"))
        if reads is None or writes is None:
            return None
        cached, kept = _million(entry.get("input_cache_read")), _million(entry.get("input_cache_write"))
        each = entry.get("request")
        fee = _million(each) if each is not None else 0.0
        return None if fee is None else Price(reads, writes, reads if cached is None else cached, reads if kept is None else kept, base.each if base else fee / 1_000_000)

    price = read(row)
    if price is None:
        return None
    above = []
    for entry in row.get("overrides") or []:
        other = read(entry, price)
        if other is None:
            return None
        longer = entry.get("min_prompt_tokens")
        if isinstance(longer, int):
            above.append((longer, other))
        else:
            price = Price(*(max(pair) for pair in zip(price[:5], other[:5])))
    return price._replace(above=tuple(sorted(above, key=lambda each: each[0])))


def _offer(row: dict) -> Offer:
    shape = row.get("architecture") or {}
    top = row.get("top_provider") or {}
    routes = row.get("endpoints")
    takes, gives = shape.get("input_modalities") or [], shape.get("output_modalities") or []
    why = "batch_only" if row["id"].endswith(":batch") else "not_text" if "text" not in takes or gives != ["text"] \
        else "no_chat" if isinstance(routes, list) and "/api/v1/chat/completions" not in routes else ""

    def count(value) -> int | None:
        return value if isinstance(value, int) and not isinstance(value, bool) and value > 0 else None

    expires = row.get("expiration_date")
    return Offer(row["id"], str(row.get("name") or row["id"])[:120], _price(row.get("pricing") or {}), count(top.get("context_length")) or count(row.get("context_length")),
                 count(top.get("max_completion_tokens")), why, bool((row.get("reasoning") or {}).get("mandatory")), count(row.get("created")) or 0,
                 expires[:10] if isinstance(expires, str) else None)


def read(text: str | bytes) -> dict[str, Offer]:
    """The list as OpenRouter sends it. A row that makes no sense is passed over; a list with nothing in it to use is an error."""
    offers = {}
    for row in json.loads(text)["data"]:
        try:
            offer = _offer(row)
        except (KeyError, TypeError, AttributeError, ValueError):
            continue
        offers[offer.id] = offer
    if not any(not offer.why for offer in offers.values()):
        raise ValueError("there is no model in it that could be used")
    return offers


def keep_in(folder: Path) -> None:
    """Keeps the list there from now on, and begins with the one that is."""
    global _folder, _list
    _folder = folder
    try:
        kept = json.loads((folder / FILE).read_text(encoding="utf-8"))
        offers, gone = ({row["id"]: _kept(row) for row in kept[name]} for name in ("offers", "gone"))
        _list = List(offers, float(kept["fetched"]), gone) if offers else None
    except FileNotFoundError:
        _list = None
    except Exception as exc:  # noqa: BLE001 - whatever is wrong with it, it is only a copy
        log.warning("the list of models that was kept cannot be read, so there is none until it is fetched: %s", private.failure(exc))
        _list = None


def _kept(row: dict) -> Offer:
    price = row["price"]
    return Offer(**{**row, "price": price and Price(*price[:5], above=tuple((at, Price(*dearer[:5])) for at, dearer in price[5]))})


def _keep() -> None:
    if _folder is None or _list is None:
        return
    made = _folder / (FILE + ".new")
    try:
        rows = {name: [offer._asdict() for offer in getattr(_list, name).values()] for name in ("offers", "gone")}
        with made.open("w", encoding="utf-8") as file:
            json.dump({"fetched": _list.fetched, **rows}, file)
            file.flush()
            os.fsync(file.fileno())
        made.replace(_folder / FILE)
    except OSError as exc:
        with contextlib.suppress(OSError):
            made.unlink()
        log.warning("the list of models could not be kept: %s", type(exc).__name__)


async def refresh() -> bool:
    """Fetches the list, once however many ask for it at once. If that comes to nothing the last one stays, and says that it is old."""
    global _fetching
    if _fetching is None or _fetching.done():
        _fetching = asyncio.create_task(_fetch())
    return await asyncio.shield(_fetching)


async def _fetch() -> bool:
    global _list, _failed
    try:
        async with httpx.AsyncClient(timeout=httpx.Timeout(30.0, connect=8.0)) as client:
            async with client.stream("GET", config.OPENROUTER_BASE + "/models", headers={"X-Title": "ImagineVR"}) as response:
                body = bytearray()
                async for chunk in response.aiter_bytes():
                    body.extend(chunk)
                    if len(body) > MOST_BYTES:
                        raise ValueError("it is too long to be the list")
                if response.status_code != 200:
                    raise provider.turned_away(response.status_code, response.headers, "", f"models HTTP {response.status_code}")
        offers = await asyncio.to_thread(read, bytes(body))
    except Exception as exc:  # noqa: BLE001 - a list that is no list is as good as none
        failure = exc if isinstance(exc, provider.LLMError) else provider.unanswered(exc, "") if isinstance(exc, httpx.HTTPError) else None
        _failed = failure.kind if failure else provider.PROVIDER_DOWN
        log.warning("the list of models could not be fetched: %s", private.failure(exc))
        return False
    before = {**_list.gone, **_list.offers} if _list else {}
    _list, _failed = List(offers, time.time(), {id: offer for id, offer in before.items() if id not in offers}), None
    await asyncio.to_thread(_keep)
    log.info("the list of models has %d, of which %d can be used here", len(offers), sum(not offer.why for offer in offers.values()))
    return True


def forget() -> None:
    global _list, _failed, _folder, _fetching
    _list = _failed = _folder = _fetching = None


# ---------------------------------------------------------------------------- what is on it

def state() -> dict:
    """`none`, `fresh`, or `stale` (a day old, or the last attempt at another failed) and `why`."""
    if _list is None:
        return {"state": "none", "fetched": None, "why": _failed.name if _failed else None, "count": 0}
    old = _failed is not None or time.time() - _list.fetched > STALE_SECONDS
    return {"state": "stale" if old else "fresh", "fetched": datetime.fromtimestamp(_list.fetched, timezone.utc).isoformat(timespec="seconds"),
            "why": _failed.name if _failed else None, "count": len(_list.offers)}


def find(model: str) -> Offer | None:
    return _list.offers.get(model) if _list else None


def thinks(model: str) -> bool:
    """Whether it is known that this one cannot be told not to: it turns away whoever tries."""
    offer = find(model)
    return bool(offer and offer.thinks)


def why_not(model: str, role: str) -> str | None:
    """Why this one cannot be used for that, "" when it can, and None when there is no list to go by."""
    if _list is None:
        return None
    offer = _list.offers.get(model)
    return offer.why_not(role) if offer else "not_offered"


def prices() -> dict[str, Price]:
    return {offer.id: offer.price for offer in _list.offers.values() if offer.price} if _list else {}


def shown(price: Price | None) -> dict | None:
    """In US dollars for a million tokens, or None: not known."""
    if price is None:
        return None
    return {"in": price.read, "out": price.write, "cached_in": price.cached, "each_request": price.each,
            "above": [{"tokens": at, "in": dearer.read, "out": dearer.write} for at, dearer in price.above]}


def row(offer: Offer) -> dict:
    return {"id": offer.id, "name": offer.name, "price": shown(offer.price), "context": offer.context, "writes": offer.writes, "thinks_first": offer.thinks, "expires": offer.expires,
            "roles": [role for role in WRITES if not offer.why_not(role)], "why_not": offer.why_not("characters") or None, "recommended": offer.id == RECOMMENDED}


def listed() -> list[dict]:
    """All of them, those that can be used first, and of those the newest first."""
    return [row(offer) for offer in sorted(_list.offers.values(), key=lambda offer: (bool(offer.why_not("characters")), -offer.made, offer.id))] if _list else []


def _worth(price: Price) -> float:
    """What a build costs with it, more or less: it reads some ten times what it writes."""
    return 10 * price.read + price.write


def instead(model: str, role: str) -> dict | None:
    """
    What could be used in place of that one: something of the same maker that is known to be no dearer than it was, or the one that is recommended. It is
    only said, never chosen, and `dearer` is None when nobody knows whether it is.
    """
    last = _list and (_list.offers.get(model) or _list.gone.get(model))
    was = last.price if last else None
    usable = [offer for offer in _list.offers.values() if offer.id != model and offer.price and not offer.why_not(role)] if _list else []
    maker = model.split("/")[0]
    same = [offer for offer in usable if was and offer.id.split("/")[0] == maker and _worth(offer.price) <= _worth(was)]
    found = max(same, key=lambda offer: (_worth(offer.price), offer.made)) if same else next((offer for offer in usable if offer.id == RECOMMENDED), None)
    return found and {"id": found.id, "name": found.name, "price": shown(found.price), "dearer": _worth(found.price) > _worth(was) if was else None}


