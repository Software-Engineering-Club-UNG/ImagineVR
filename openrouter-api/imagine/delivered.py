"""Whether what they asked for is there.

A place can be well written and its game can be won, and still the boat they wanted to drive is missing. So what a request says
outright (brief.py: how many of what, who and what is to be there, what they want to do with it, what there is to be none of, what is
to stay) is held against what was sent and what the headset said became of that (feedback.py), with no model call. There are three
answers: it is there, it is missing, or that is not known yet; and each comes with the ids that show it.

It is missing when the headset said so of the thing itself, or when nothing here could be it by any name. All else is not known: that
the headset has not spoken yet, that an older one never does, or that something here may well be it and is called otherwise. A false
alarm is worse than a miss, and of what is a matter of taste nothing is said at all.

What was there once and went is no gap: they took it away, or their game did. So whatever the headset has confirmed is done with
(`Item.settled`), and is never missed again.
"""

from __future__ import annotations

import copy
import json
import logging
import math
import re
import time
from dataclasses import dataclass, field, replace
from typing import NamedTuple

from . import brief, exact, feedback, parts, private, which
from .brief import Fact
from .catalog import words

log = logging.getLogger("imagine.delivered")

MET, MISSING, UNKNOWN = "met", "missing", "not known yet"
BUILDS = 3              # requests that were cut short and may still be gone on with
MOST = 16               # things asked for that are remembered of one place
TOLD = 3                # of what is missing, how many are named
FIXED = ("count", "one")        # what can be missing in such a way that adding something puts it right
OFFER = ' Say "add what is missing" and I will try once more.'

_ONES = {word: n for n, word in enumerate(brief._ONES.split()[:19], 2)} | {"thirty": 30, "forty": 40, "fifty": 50, "sixty": 60}
_TIMES = {"dozen": 12, "hundred": 100, "thousand": 1000}
_LIMITED = re.compile(rf"^{brief._LIMIT}\s+", re.I)
_NOT_ITS_NAME = brief._roots("""red blue green yellow white black brown pink purple orange teal gold golden silver grey gray dark light bright big large huge giant
    small little tiny tall short long old new more extra additional other nice pretty beautiful real single only just exactly about roughly least most""")

# what they want to do with it
_VERBS = {
    "ride": r"ride|riding|drive|driving|fly|flying|sail|sailing|steer|steering|pilot|piloting|row|rowing|board|get\s+(?:in|into|on|onto)|climb\s+into",
    "talk": r"(?:talk|talking|speak|speaking|chat|chatting)(?:\s+(?:to|with))?",
    "hold": r"hold|holding|pick\s+up|grab|carry|carrying|throw|throwing|wield|swing",
    "use": r"play|playing|ring|press|push|pull|use|hit|strike|open|operate|work"}
_LIKE_THAT = {"ride": r"rid(?:e)?able|driv(?:e)?able|flyable|sail(?:e)?able", "talk": r"talking", "hold": r"throwable|holdable|grabbable",
              "use": r"playable|usable|working|interactive|function(?:al|ing)"}
_CAN = r"(?:i|we|you|they|the\s+player|players|people)\s+(?:can|could)\s+(?:actually\s+|really\s+|all\s+)?"
_AFTER = {does: re.compile(rf"\s*,?\s*(?:(?:that|which|who|whom)\s+)?(?:{_CAN}|(?:for\s+(?:me|us)\s+)?to\s+)(?:{verbs})\b", re.I) for does, verbs in _VERBS.items()}
_BEFORE = {does: re.compile(rf"\b(?:let\s+(?:me|us)|{_CAN}|(?:want|like|wanna|get)(?:\s+to)?|(?:have\s+)?(?:me|us))\s*(?:{verbs})\s+(?:(?:around\s+)?(?:in|on|with)\s+)?$", re.I) for does, verbs in _VERBS.items()}
_SO = {does: re.compile(rf"\b(?:{adjective})\b", re.I) for does, adjective in _LIKE_THAT.items()}

# "with a wizard", and not "a story about a wizard", "dressed as a wizard", "make me a wizard"
_ASKED = re.compile(r"(?:^|[.!?;:,]|\b(?:and|plus|with|add|build|make|create|spawn|put|place|include|including|want|need|meet|fight|against|by|where|containing|holding"
                    r"|(?:give|bring|get|build|spawn|find)\s+(?:me|us)|there\s+(?:is|are|should\s+be)|there['’]s)\b)\s*$", re.I)
# belongs to something, and so to its model: nobody here can count the wheels of a cart
_OF_A_WHOLE = brief._roots("""wheel leg arm hand head eye ear tail wing horn window door doorway room floor storey story level wall side corner step stair engine
    propeller mast seat button drawer window chimney roof bedroom bathroom button string pedal blade point life round turn lap player colour color""")
_ROLES = brief._roots("""shopkeeper barkeep bartender innkeeper blacksmith customer lawyer judge host guide teacher student wizard witch knight princess prince king
    queen villain hero captain sailor pirate merchant trader villager farmer guard soldier sheriff cowboy ninja samurai doctor nurse chef cook waiter fisherman
    detective policeman monk priest thief vampire zombie ghost skeleton alien robot astronaut keeper gardener librarian scientist engineer mechanic driver goalkeeper goalie""")
_ANYONE = frozenset(("person", "woman", "child"))
_BEASTS = frozenset(("people", "animals"))
_CARRY = frozenset(("vehicles", "animals"))         # what the headset lets them get on where it stands (ObjectSystem.Rideable)
_MAY_FLY = re.compile(r"balloon|ufo|saucer|rocket|ship|lander|dragon|carpet|broom|cloud|bird")      # and it lets them on whatever flies when ridden, too
_HOSTILE = frozenset(("chase", "attack", "shoot"))
_ON_A_ROAD = {"traffic": "car vehicle truck bus taxi van", "walkers": "person people man woman pedestrian", "buildings": "house building shop tower"}


class Need(NamedTuple):
    """One thing they said outright, as it can be looked for."""
    kind: str                       # "count", "one", "never" or "keep", as brief.py has them
    said: str                       # in their words
    noun: str
    does: str = ""                  # what they want to do with it: "ride", "talk", "hold" or "use"
    least: int = 1                  # how many there are to be, all told
    before: int = 0                 # and how many of those stood already
    sure: bool = True               # it is said so plainly that, with nothing like it here, it is missing
    kept: tuple = ()                # of what is to stay: the things that are meant

    @property
    def what(self) -> str:
        """Without the "a" or the "exactly" before it, and without what they want to do with it."""
        said = re.sub(r"^(?:an?|the|my|our)\s+", "", _LIMITED.sub("", self.said), flags=re.I)
        return " ".join((_SO[self.does].sub("", said) if self.does else said).split())

    @property
    def words(self) -> frozenset:
        return frozenset(brief._root(word) for word in words(self.what) if word not in _ONES and word not in _TIMES and not word.isdigit()) - _NOT_ITS_NAME


class Found(NamedTuple):
    need: Need
    state: str
    ids: tuple = ()                 # what shows it: the things that are it, or those that failed
    have: int = 0                   # how many there are, as far as anybody knows
    why: str = ""                   # what the headset said of those that are not there


@dataclass
class Item:
    """Something they asked for, for as long as it is not known to be there."""
    need: Need
    had: dict = field(default_factory=dict)     # what was it once, and how many each came to: what is gone of that was taken away
    settled: bool = False                       # it was there, or it is no longer to be
    told: bool = False                          # that it is missing
    tried: bool = False                         # it has been asked for once more, by itself (rest.py)
    left: bool = False                          # and they were told that it did not help
    build: parts.Build | None = None            # the request it was asked for in
    new: bool = True                            # asked for in this turn, and not in one before it


# ---------------------------------------------------------------------------- what they asked for

def _number(said: str) -> int:
    """The least that "exactly four", "about a dozen" or "at most five" comes to; 0 where none at all would do."""
    limit = _LIMITED.match(said + " ")
    limit = " ".join(limit[0].lower().split()) if limit else ""
    n, times = 0, 1
    for word in _LIMITED.sub("", said).lower().split()[:4]:
        n = n or (int(word) if word.isdigit() else _ONES.get(word, 0))
        times *= _TIMES.get(word, 1)
        if word in ("pair", "couple"):
            n = 2
    n = max(math.ceil((n or 1) * times * (0.5 if said.lower().startswith("half ") else 1)), 1)
    if limit in ("at most", "up to", "fewer than", "less than", "no more than"):
        return 0
    return n + 1 if limit == "more than" else math.ceil(n * 0.7) if limit in ("about", "roughly") else n


def _wants(text: str, match: re.Match | None, said: str) -> str:
    """What they want to do with what they speak of there."""
    for does in _VERBS:
        if _SO[does].search(said) or match and (_AFTER[does].match(text, match.end()) or _BEFORE[does].search(text[:match.start()])):
            return does
    return ""


def needs(text: str, facts: list[Fact], world, catalog) -> list[Need]:
    """What of a request can be looked for afterwards. `world` is the place as it is before anything is built."""
    text = brief.unquoted(text)
    changes = bool(world.things) and bool(_CHANGES.search(text)) or brief.takes_away(text)
    found = []
    for fact in facts:
        if fact.kind == "keep":
            kept = tuple(brief.ids(world, fact))
            if kept:
                found.append(Need("keep", fact.said, fact.noun, kept=kept))
            continue
        if fact.kind == "never":
            found.append(Need("never", fact.said, fact.noun))
            continue
        if changes or not fact.noun:
            continue        # "turn three of the trees into rocks": what is said of a number is not what there is to be
        match = re.search(r"\s+".join(map(re.escape, fact.said.split())), text)
        does = _wants(text, match, fact.said)
        sure = bool(does or match and _ASKED.search(text[:match.start()])) and fact.noun not in _OF_A_WHOLE
        need = Need(fact.kind, fact.said, fact.noun, does, _number(fact.said) if fact.kind == "count" else 1, sure=sure)
        if need.least and (fact.kind == "count" and not fact.stands or _ADDS.search(text)):
            stood = sum(many(world.things[key]) for key in _its(world, need, catalog)[0])
            need = need._replace(least=need.least + stood, before=stood)
        found.append(need)
    return found


_CHANGES = re.compile(r"\b(?:replace|swap|exchange|turn|change|transform|convert|move|instead|into|paint|colou?r|make\s+(?:the|them|it|all|my|these|those|that|this))\b", re.I)
_NEVER_MIND = re.compile(r"\b(?:forget|never\s*mind|skip|cancel|leave\s+out|no\s+need|don['’]?t\s+(?:need|want|bother))\b", re.I)
_ADDS = re.compile(r"\b(?:add|another|more|extra|additional)\b", re.I)


# ---------------------------------------------------------------------------- and what there is of it

def _entry(catalog, asset) -> dict:
    return (catalog.get("asset", asset) if catalog and isinstance(asset, str) else None) or {}


def _names(world, key: str, thing: dict, catalog) -> list[str]:
    """What a thing goes by. (A sign that says "welcome to the tower" is no tower.)"""
    asset = thing.get("asset")
    known = [] if asset in world.made else _entry(catalog, asset).get("aliases", [])
    return [name for name in (key, asset, thing.get("name"), thing.get("label"), *known) if isinstance(name, str) and len(words(name)) <= 4]


def _is(need: Need, names: list[str]) -> bool | None:
    """Whether something of these names is what they said: None when it may be."""
    called = [brief._roots(name) - _DIGITS for name in names if which._head(name) == need.noun]
    if any(need.words <= own for own in called):
        return True
    if called:      # a "trash can" is no watering can as far as the names go, but a "can" may be one
        return None if any(own - need.words for own in called) else True
    return None if any(_like(need.noun, name) for name in names) else False


_DIGITS = frozenset(map(str, range(100)))


def _like(noun: str, text: str) -> bool:
    """Whether the word is in there at all, if only as a part of one: a speedboat is a boat."""
    return bool(re.search(re.escape(noun) if len(noun) > 3 else rf"(?<![a-z]){re.escape(noun)}", text.lower()))


def _its(world, need: Need, catalog) -> tuple[list[str], list[str]]:
    """The things here that are it, and those that may be."""
    sure, maybe = [], []
    for key, thing in world.things.items():
        is_it = is_one(world, key, thing, need, catalog)
        if is_it is not False:
            (sure if is_it else maybe).append(key)
    return sure, maybe


def is_one(world, key: str, thing: dict, need: Need, catalog) -> bool | None:
    """Whether this is it: None when it may be."""
    is_it = _is(need, _names(world, key, thing, catalog))
    if not is_it and _like(need.noun, " ".join(filter(None, (thing.get("persona"), thing.get("sign"), *(_entry(catalog, thing.get("asset")).get("tags", [])))))):
        is_it = True if thing.get("persona") and _like(need.noun, thing["persona"]) else None
    return is_it


def _elsewhere(world, need: Need) -> bool:
    """Whether it may be here as something else than a thing of its own: a part of a model, of the interior or of a road, or what a rule brings."""
    roads = [[road, [usual for key, usual in _ON_A_ROAD.items() if road.get(key)]] for name, road in world.extras.items() if name.startswith("road:")]
    parts = [[part.get(key) for key in ("id", "role", "asset")] for name, model in world.models.items() if not _is(need, [name]) for part in model["parts"]]
    return _brought(world, need) or _like(need.noun, json.dumps([parts, world.structure, roads, world.globals.get("ride")]))


def _brought(world, need: Need) -> bool:
    return _like(need.noun, json.dumps(world.brought))


def many(thing: dict) -> int:
    said = thing.get("count" if thing["op"] == "scatter" else "repeat")
    return said if isinstance(said, int) else 1


def stands(world, key: str) -> bool | None:
    """Whether the headset has said that this stands: None as long as it has not spoken of it."""
    came, by = world.came.get(key), world.source.get(key)
    if came is not None and came.missing:
        return False
    return True if by is not None and (by == feedback.AS_TOLD or by[0] < world.sure) else None


def _got_there(world, key: str) -> bool | None:
    """Whether the headset has come to it, whatever became of it then."""
    came = world.came.get(key)
    return came.did != "lost" if came is not None else stands(world, key)


def kind(world, asset, catalog) -> str:
    """What the headset takes an asset for (Maker.cs, Library.cs)."""
    made = world.made.get(asset)
    if made:
        return {"vehicle": "vehicles", "flyer": "vehicles", "animal": "animals", "person": "people"}.get(made["kind"], "made")
    return _entry(catalog, asset).get("category", "")


def allows(world, key: str, does: str, catalog, thing: dict | None = None) -> bool | None:
    """Whether they can do that with this thing: None when it is not known here."""
    thing = thing or world.things[key]
    asset = thing.get("asset")
    if does == "ride":
        return True if kind(world, asset, catalog) in _CARRY else None if _MAY_FLY.search(str(asset)) else False
    if does == "talk":
        return bool(thing.get("persona") or thing.get("name"))
    if does == "hold":
        entry = _entry(catalog, asset)
        return True if thing["op"] == "give" or thing.get("physics") or asset not in world.made and entry.get("holdable") else None
    for name, rule in world.rules.items():
        if rule.get("event") in ("hit", "press", "grab", "use", "near", "strike", "collide", "enter") and key in world.targets(str(rule.get("target"))):
            return True
    return True if _entry(catalog, asset).get("prop") else None


def _called_so(need: Need, catalog) -> list[dict]:
    """What the library has that goes by that name."""
    return [entry for entry in (catalog.data.get("assets", []) if catalog else []) if need.noun in map(which._head, (entry["id"], *entry.get("aliases", [])))]


def living(need: Need, catalog) -> bool:
    return need.noun in _ROLES or any(entry.get("category") in _BEASTS for entry in _called_so(need, catalog))


def _known(need: Need, catalog) -> bool:
    """Whether the library has anything of the name: then a thing of that sort is called so here."""
    return bool(_called_so(need, catalog))


def anyone(world, asset, catalog) -> bool:
    """Whether what this is called says nothing of who it is: any person, or a creature they made."""
    return kind(world, asset, catalog) in _BEASTS and (asset in world.made or asset in _ANYONE)


def _nobody_knows_who(world, catalog) -> bool:
    """Whether somebody or something is here of whom no name says what they are."""
    for key, thing in world.things.items():
        if anyone(world, thing.get("asset"), catalog) and not _ROLES & brief._roots(" ".join(str(thing.get(k) or "") for k in ("asset", "name", "label", "persona")) + " " + key):
            return True
    return False


def _as_many(need: Need, short: int, others: list[Need], world, catalog) -> bool:
    """Whether as many as are wanting stand here of some one sort that was made for this, or put together of plain shapes: four "turrets" may be the four towers."""
    if short < 2:
        return False
    sorts: dict = {}
    for key, thing in world.things.items():
        asset = thing.get("asset")
        if not (asset in world.made or _entry(catalog, asset).get("primitive")) or any(is_one(world, key, thing, other, catalog) for other in others):
            continue
        sort = asset if asset in world.made else brief._roots(key) - _DIGITS
        sorts[sort] = sorts.get(sort, 0) + _amount(world, key)
    return max(sorts.values(), default=0) >= short


def check(need: Need, world, catalog, had: dict = {}, others: list[Need] = []) -> Found:
    """What has become of one thing they asked for. `had`: what it was before, and how many each of those came to. `others`: what else they asked for."""
    if need.kind == "keep":
        gone = tuple(key for key in need.kept if key not in world.things)
        return Found(need, MISSING, gone, len(need.kept) - len(gone)) if gone else Found(need, MET, need.kept, len(need.kept))
    its, maybe = _its(world, need, catalog)
    if need.kind == "never":
        there = [key for key in its if not _not_there(world, key, need)]
        if need.noun in brief._FIGHTS:
            there += [key for key, thing in world.things.items() if thing.get("behavior") in _HOSTILE and key not in there]
        if there:       # (where that is, nobody here can say: "no trees in the courtyard")
            return Found(need, UNKNOWN if brief._WHERE.search(need.said) else MISSING, tuple(there), len(there))
        return Found(need, UNKNOWN if maybe or _elsewhere(world, need) else MET, tuple(maybe))
    lives = living(need, catalog)
    if lives:          # a wizard's tower is no wizard
        maybe = [key for key in maybe if kind(world, world.things[key].get("asset"), catalog) in _BEASTS]
    if need.does in ("ride", "talk"):
        riding = world.globals.get("ride") if need.does == "ride" else None
        if riding and _is(need, _names(world, "ride", riding, catalog)) is not False:
            on = stands(world, "ride")
            return Found(need, UNKNOWN if on is None else MET if on else MISSING, ("ride",), 1, _why(world, ["ride"]))
        able = {key: allows(world, key, need.does, catalog) for key in (*its, *maybe)}
        its, maybe = [key for key in its if able[key]] or [key for key in maybe if able[key]], [key for key in able if able[key] is None]
        if need.does == "ride":         # something they made to be driven and call otherwise may be it
            maybe += [key for key, thing in world.things.items() if key not in able and thing.get("asset") in world.made and allows(world, key, "ride", catalog)]
        if able and not its and not maybe:      # a boat at the dock that is there to be looked at
            return Found(need, UNKNOWN if riding or _brought(world, need) else MISSING, tuple(able))
        if riding and not its:          # they are in or on something, whatever it is called: a rollercoaster is ridden in its car
            return Found(need, UNKNOWN, tuple(maybe))
    failed = [key for key in its if _not_there(world, key, need)]
    here = {key: _amount(world, key, had.get(key, 0)) for key in its if key not in failed}
    taken = sum(n for key, n in had.items() if key not in world.things or (came := world.came.get(f"thing:{key}")) and came.did == "gone")
    have, ids = sum(here.values()) + taken, (*here, *failed)
    if have >= need.least:
        sure = taken + sum(n for key, n in here.items() if stands(world, f"thing:{key}"))
        able = need.does not in ("hold", "use") or not here or any(allows(world, key, need.does, catalog) for key in here)
        return Found(need, MET if sure >= need.least and able else UNKNOWN, ids, have)
    if failed or any((came := world.came.get(f"thing:{key}")) and came.stand is not None for key in here):       # the headset has said what became of it
        return Found(need, MISSING, ids, have, _why(world, [f"thing:{key}" for key in (*failed, *here)]))
    likely = sum(_amount(world, key) for key in maybe if stands(world, f"thing:{key}") is not False)
    if not need.sure or have + likely >= need.least or (_brought if need.does == "ride" else _elsewhere)(world, need) or _as_many(need, need.least - have, others, world, catalog):
        return Found(need, UNKNOWN, (*ids, *maybe), have)
    certain = have > need.before or need.does == "ride" or lives and not _nobody_knows_who(world, catalog) or need.kind == "count" and not lives and _known(need, catalog)
    return Found(need, MISSING if certain else UNKNOWN, ids, have)


def _amount(world, key: str, had: int = 0) -> int:
    """How many of this there are: as many as the headset says, else as there were to be, before they had some of it taken away."""
    came = world.came.get(f"thing:{key}")
    return came.stand if came is not None and came.stand is not None else max(many(world.things[key]), had)


def _not_there(world, key: str, need: Need) -> bool:
    """Whether the headset has said that this does not stand, or that something else does in its place: a block with its name on is no boat."""
    came = world.came.get(f"thing:{key}")
    return stands(world, f"thing:{key}") is False or came is not None and came.did == "instead" and (came.used in ("", "cube") or _is(need, [came.used]) is False)


def _why(world, keys: list[str]) -> str:
    said = [came for key in keys if (came := world.came.get(key))]
    return next((came.why for came in said if came.why), "there was room for no more" if any(came.stand is not None for came in said) else "")


# ---------------------------------------------------------------------------- remembered from one turn to the next

class Wanted:
    """What they asked for of this place that is not known to be there yet."""

    def __init__(self, items: list[Item] | None = None, builds: list[parts.Build] | None = None):
        self.items = items or []
        self.builds = builds or []              # what is being built, last, and before it what was cut short and may still be gone on with
        self.offered: float | None = None       # when the last words they heard were the offer to bring what is missing

    def asked(self, text: str, facts: list[Fact], loose: bool, world, catalog, small: bool = False) -> "Wanted":
        """With another request: what it takes back is no longer wanted, and what it asks for is."""
        named, wanted = brief._roots(brief.unquoted(text)), needs(text, facts, world, catalog)
        again = {need.noun for need in wanted}

        def holds(need: Need) -> bool:
            return need.noun not in again and not (loose and need.kind == "count") and not (need.noun in named and (named & brief._HOW_MANY or _NEVER_MIND.search(text)))

        kept = [replace(item, new=False) for item in self.items if not item.settled and holds(item.need)]
        for build in self.builds:
            build.heard(named)
        build = parts.Build(text, () if small else parts.read(text), small)
        going = [one for one in self.builds if not (one.over or one.small)]
        return Wanted((kept + [Item(need, build=build) for need in wanted])[-MOST:], [*going, build][-BUILDS:])

    def begins(self, world, catalog) -> None:
        """Another turn, and the headset has said what became of the ones before it. (What has been there, and is taken away now, is not missed.)"""
        self.look(world, catalog)
        self.builds = [build for build in self.builds if not build.over]
        for build in self.builds:
            build.settle(world, lambda key: _got_there(world, key) is not False)

    def asks(self, build: parts.Build) -> list[Need]:
        """What one request asked for outright."""
        return [item.need for item in self.items if item.build is build]

    def cleared(self) -> None:
        """Another place is begun: what was asked for of the one before went with it, and nothing of this one stood there."""
        self.items = [Item(item.need._replace(least=item.need.least - item.need.before, before=0), build=item.build) for item in self.items if item.new and item.need.kind != "keep"]
        self.builds = [build for build in self.builds if not build.settled]

    def nothing_came(self) -> None:
        """The turn that has just asked for some of it was only answered, or turned down in words: that is not wanted of a place."""
        self.items = [item for item in self.items if not item.new]
        self.builds = [build for build in self.builds if build.settled]

    def stopped(self, was, now, catalog) -> "Wanted":
        """The headset was stopped partway. `was` is all that had been written, `now` what there is of that: the rest was not taken away by them, it never came."""
        left = copy.deepcopy(self)      # the turn that was stopped may still be on its way to finding that out
        left.look(was, catalog)
        here = feedback.standing(now)
        for item in left.items:
            item.had = {key: n for key, n in item.had.items() if key in now.things or key not in was.things or stands(was, f"thing:{key}")}
            item.tried = item.tried and item.left       # that was no try, if it was cut short
        for build in left.builds:
            build.settle(was, lambda key: key in here if (got := _got_there(was, key)) is None else got)
        left.builds = [build for build in left.builds if not build.over]
        return left

    def look(self, world, catalog) -> list[Found]:
        """What has become of all of it. Asked again with nothing changed, it says the same."""
        found = []
        for item in self.items:
            if item.settled:
                continue
            one = check(item.need, world, catalog, item.had, [other.need for other in self.items if other.need.noun != item.need.noun])
            for key in one.ids:
                if key in world.things and not _not_there(world, key, item.need):
                    item.had.setdefault(key, _amount(world, key))
            item.settled = one.state == MET and item.need.kind in FIXED
            found.append(one)
        return found

    def told(self, world, catalog) -> str:
        """What is missing, in the last words of a turn: each thing once, and once more if it was tried again and did not help."""
        found = self.look(world, catalog)
        if found:
            log.info("of what they asked for: %s", private.content("; ".join(f"{one.need.said}: {one.state} ({', '.join(one.ids) or 'nothing'})" for one in found)))
        # (what was cut short is not missing: it is still to come)
        coming = [item.need for item in self.items if item.build and not item.build.over and any(item.build is build for build in self.builds)]
        news = {one.need: one for one in found if one.state == MISSING and one.need not in coming}
        new = [item for item in self.items if item.need in news and not item.told]
        again = [item for item in self.items if item.need in news and item.tried and not item.left]
        for item in new:
            item.told = True
        for item in again:
            item.left = True
        for item in self.items:
            item.settled = item.settled or item.need.kind in ("never", "keep")      # that was about what was built there and then
        said = sentence([news[item.need] for item in new])
        if any(item.need.kind in FIXED and not item.tried for item in new):
            self.offered = time.monotonic()
            said += OFFER
        cut, still = next((build for build in reversed(self.builds) if not (build.over or build.told or build.small)), None), ""
        if cut:
            cut.told = True
            self.offered = time.monotonic()
            still = ("" if cut.open else "What you asked for before was cut short. ") + cut.offer(cut.open)
        return " ".join(filter(None, (said, no_help([news[item.need] for item in again]), still)))

    def missing(self, world, catalog) -> list[tuple[Item, Found]]:
        """What is known not to be there and could be brought."""
        return [(item, one) for one in self.look(world, catalog) if one.state == MISSING and one.need.kind in FIXED for item in self.items if item.need is one.need]


# ---------------------------------------------------------------------------- what they are told

def gap(one: Found) -> str:
    """What is not there: "only 2 of the four watering cans", "no boat you can ride"."""
    need = one.need
    can = {"ride": " you can ride", "talk": " you can talk to"}.get(need.does, "")
    if need.kind == "one" or need.least - need.before == 1:
        return f"no {re.sub(r'^(?:one|single)[ ]', '', need.what)}{can}"
    have = one.have - need.before
    return f"{f'only {have}' if have > 0 else 'none'} of the {need.what}{can}"


def _listed(what: list[str]) -> str:
    return " and ".join(filter(None, (", ".join(what[:-1]), what[-1])))


def _gaps(missing: list[Found]) -> str:
    gaps = [gap(one) for one in missing if one.need.kind in FIXED]
    return _listed(gaps[:TOLD] + ["more like it"] if len(gaps) > TOLD else gaps) if gaps else ""


def no_help(missing: list[Found]) -> str:
    """When what was missing has been asked for once more, and still is."""
    why = next((one.why for one in missing if one.why), "")
    return f"I tried once more and still find {_gaps(missing)}{f' ({why})' if why else ''}. I leave it at that: ask for it somewhere else, or in another way." if missing else ""


def sentence(missing: list[Found]) -> str:
    gaps = _gaps(missing)
    said = [f"What you asked for is not all here: I find {gaps}."] if gaps else []
    for one in missing:
        if one.need.kind == "never":
            said.append(f"You wanted no {one.need.said}, and there is {exact.plain(one.ids[0])}.")
        elif one.need.kind == "keep":
            said.append(f"{one.need.said[:1].upper()}{one.need.said[1:]} did not stay as it was.")
    return " ".join(said)
