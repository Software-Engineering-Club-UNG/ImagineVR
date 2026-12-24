"""Looking in the library, for a program that would otherwise make what is there already (`GET /v1/agent/assets`).

What a name means is decided as it is for a statement (`Checker.asset`): it is an id, or an alias that belongs to one asset alone. That
is the `exact` answer and there may be none. Whatever else shares words with what was asked is a suggestion, is listed apart and says by
its `match` why it is there, so that nobody takes the nearest thing for the thing. What the catalog does not tell is null, never a guess.

A page is the place in the list and two short marks: of the library as it was, and of what was asked. When either is another now the
page is refused, and says which: going on would skip some and show others twice.
"""

from __future__ import annotations

import difflib
import hashlib
import json
import re

from . import v3
from .catalog import _STOP, Catalog, words
from .delivered import _CARRY, _MAY_FLY
from .fix import name_of
from .turn import Caps
from .which import _head

LONGEST = 80            # letters in what is asked for
MOST, USUAL = 50, 20    # assets in a page
NEARLY = 0.82           # how alike two spellings are to be taken for the same word, as Catalog.nearest has it
MATCHES = {
    "id": "It is called that.",
    "alias": "It alone is also called that.",
    "shared_alias": "Several are called that, so the name means none of them: use the id of the one that is meant.",
    "plural": "It is called that, but for the number or an article.",
    "kind": "It is a thing of that kind, though not that one: another lamp, for a desk lamp.",
    "words": "Its names, its tags or its category share a word with that, and it may be something else altogether.",
    "spelling": "Its name is spelt nearly so.",
}
_ORDER = list(MATCHES)
_PAGE = re.compile(r"(\d{1,6})\.([0-9a-f]{12})\.([0-9a-f]{12})")


class Refused(ValueError):
    """What was asked cannot be answered. `status` is what that is over HTTP."""

    def __init__(self, status: int, why: str):
        super().__init__(why)
        self.status = status


def _mark(*of) -> str:
    return hashlib.sha256(json.dumps(of, ensure_ascii=False).encode()).hexdigest()[:12]


def described(entry: dict, caps: Caps, negotiated: bool) -> dict:
    """What there is to know of an asset before it is used again. null is what the catalog does not say."""
    size, action, plain = entry.get("size_m"), entry.get("held_action"), bool(entry.get("primitive"))
    category = entry.get("category")
    return {
        "id": entry["id"],
        "about": entry.get("desc"),
        "category": category,
        "aliases": list(entry.get("aliases", [])),
        "tags": list(entry.get("tags", [])),
        "size_m": {"height": size if isinstance(size, (int, float)) and not isinstance(size, bool) else None, "width": None, "depth": None},
        "plain_shape": plain,
        "does": {
            "held": bool(entry.get("holdable")),
            "loose": bool(entry.get("prop")),
            "action": action,
            "effect": entry.get("held_effect"),
            "use": entry.get("use"),
            "light": True if action == "light" else None,
            "boarded": True if category in _CARRY else None if category is None or _MAY_FLY.search(entry["id"]) else False,
            "shows_picture": plain and caps.gen,
        },
        **({} if negotiated or int(entry.get("since", 0)) < 3 else {"needs": [v3.CAPABILITY]}),
    }


ABOUT = {
    "size_m": "At scale 1, in metres. null is not known, and not told by any other field. A plain shape has none: its `scale` is its size.",
    "does": "held: the player can take it. loose: it can be pushed and thrown. action: what the trigger does with it in hand, and effect: what comes of that. light: it is one, "
            "to carry; null when that is not known. boarded: the player can get on it where it stands. shows_picture: it takes an `image`.",
    "needs": "The capabilities a player has to have for it; every other asset is in every player's library.",
    "exact": "The one asset that a statement with this name would use, or null. Only this one is what was asked for.",
    "suggestions": "Others with something of the name, each with why. None of them is what was asked for.",
    "match": MATCHES,
}


def _exact(catalog: Catalog, name: str) -> tuple[str | None, str]:
    """The id a statement's `asset` comes to when it is written so, and by what."""
    if catalog.has("asset", name):
        return name, "id"
    return catalog.alias("asset", name) if name else None, "alias"


def _forms(word: str) -> frozenset[str]:
    """The word, and whatever it could be the plural of. (`brief._root` is too coarse to say so of: mars is no mare.)"""
    ends = (("s", ""), ("es", ""), ("ies", "y"), ("ves", "f"), ("ves", "fe"))
    return frozenset((word, *(word[:-len(end)] + one for end, one in ends if len(word) > len(end) + 1 and word.endswith(end) and not word.endswith("ss"))))


def _match(entry: dict, name: str, said: list[frozenset[str]]) -> tuple[str, int] | None:
    """Why this asset is worth telling of when that is asked for, and how much of it is in what it is called."""
    called = [entry["id"], *entry.get("aliases", [])]
    if name in map(name_of, called):
        return "shared_alias", 0
    names = [[_forms(word) for word in words(each)] for each in called]
    if any(len(each) == len(said) and all(map(frozenset.intersection, each, said)) for each in names):
        return "plural", 0
    by_name = {form for each in names for word in each for form in word}
    about = by_name.union(*(_forms(word) for each in (*entry.get("tags", []), entry.get("category") or "") for word in words(each)))
    shared = 2 * sum(bool(word & by_name) for word in said) + sum(bool(word & about) for word in said)
    if not shared:
        return None
    return "kind" if said[-1] & by_name and _head(name) in map(_head, called) else "words", shared


def _suggested(catalog: Catalog, name: str, but: str | None) -> list[tuple[str, str]]:
    """The other assets with something of that name, the likeliest first; those that are equally likely in the library's own order."""
    said = [_forms(word) for word in words(name) if word not in _STOP] or [_forms(word) for word in words(name)]
    entries = [catalog.get("asset", each) for each in catalog.ids("asset") if each != but]
    found = [(entry["id"], *match) for entry in entries if (match := _match(entry, name, said))]
    if not found and not but:
        alike = [(entry["id"], max(difflib.SequenceMatcher(None, name, name_of(each)).ratio() for each in (entry["id"], *entry.get("aliases", [])))) for entry in entries]
        found = [(each, "spelling", ratio) for each, ratio in alike if ratio >= NEARLY]
    return [(each, match) for each, match, _ in sorted(found, key=lambda one: (_ORDER.index(one[1]), -one[2]))]


def _missing(whole: Catalog, mine: Catalog, name: str) -> dict:
    """Why nothing is exactly that."""
    there, _ = _exact(whole, name)
    if there and not mine.has("asset", there):
        return {"why": "not_for_this_player", "needs": [v3.CAPABILITY]}
    return {"why": "several" if any(name in map(name_of, mine.get("asset", each).get("aliases", [])) for each in mine.ids("asset")) else "unknown"}


def _player(catalog: Catalog, header: str | None) -> tuple[Caps, Catalog]:
    caps = Caps(",".join(Caps.KNOWN) if header is None else header)
    return caps, caps.library(catalog)


def lookup(catalog: Catalog, header: str | None, asset: str) -> dict:
    """The asset with exactly that id. An alias is not one, and says whose it is."""
    caps, mine = _player(catalog, header)
    if len(asset) > LONGEST:
        raise Refused(400, f"an asset's id has at most {LONGEST} letters")
    if mine.has("asset", asset):
        return {"catalog_version": catalog.version, "negotiated": header is not None, "exact": described(mine.get("asset", asset), caps, header is not None), "about": ABOUT}
    name = name_of(asset)
    whose, _ = _exact(mine, name)
    return {"catalog_version": catalog.version, "negotiated": header is not None, "exact": None, **({"why": "alias", "of": whose} if whose else _missing(catalog, mine, name))}


def search(catalog: Catalog, header: str | None, asked: str = "", category: str = "", limit: str = "", page: str = "") -> dict:
    """What a name means in that player's library, and a page of what else there is of it; with no name, a page of the library."""
    caps, mine = _player(catalog, header)
    negotiated = header is not None
    if len(asked) > LONGEST or len(category) > LONGEST:
        raise Refused(400, f"ask for a thing in at most {LONGEST} letters")
    most = int(limit) if limit.isdecimal() and len(limit) < 4 else 0 if limit else USUAL
    if not 1 <= most <= MOST:
        raise Refused(400, f"a page has 1 to {MOST} assets")
    name = name_of(asked)
    if asked.strip() and not name:
        raise Refused(400, "there are no letters or digits in what was asked for")
    kinds = sorted({entry["category"] for each in mine.ids("asset") if (entry := mine.get("asset", each)).get("category")})
    if category and category not in kinds:
        raise Refused(400, f"there is no such category; there are {', '.join(kinds)}")

    library = _mark(catalog.version, [mine.get("asset", each) for each in mine.ids("asset")])
    question = _mark(name, category, negotiated, mine is catalog)
    start = 0
    if page:
        told = _PAGE.fullmatch(page)
        if not told or told[3] != question:
            raise Refused(400, "that page is not one of this search")
        if told[2] != library:
            raise Refused(409, "the library has changed since that page was given: search again from the start")
        start = int(told[1])

    exact, match = _exact(mine, name)
    others = _suggested(mine, name, exact) if name else [(each, None) for each in mine.ids("asset")]
    others = [(each, why) for each, why in others if not category or mine.get("asset", each).get("category") == category]
    end = start + most
    return {
        "catalog_version": catalog.version,
        "negotiated": negotiated,
        **({"exact": {**described(mine.get("asset", exact), caps, negotiated), "match": match} if exact else None, **({} if exact else _missing(catalog, mine, name))} if name else {}),
        "total": len(others),
        "suggestions" if name else "assets": [{**described(mine.get("asset", each), caps, negotiated), **({"match": why} if why else {})} for each, why in others[start:end]],
        "next": f"{end}.{library}.{question}" if end < len(others) else None,
        **({} if page else {"about": ABOUT, "categories": kinds}),
    }
