"""A place that was asked for in parts, and how far it got when it was cut short.

"A village, an orchard and a market" are written one after another, each whole before the next is begun and each under ids that
begin with its own word. When the user stops that, or time runs out, what is done can be told from what is not: a part is done when
the next was begun and nothing of it was lost on the way. That is settled once, from what stood when it was cut short, and not looked
at again: whatever they change or take away afterwards is as they want it, and is no reason to build it a second time.

Nothing here begins by itself. They are told once what is still to come, and it comes when they say so: see rest.py.
"""

from __future__ import annotations

import re
from typing import Iterable, NamedTuple

from . import brief, feedback
from .fix import name_of

MOST = 6                # parts that are kept track of
LETTERS = 600           # of a request that is told again

_ADDED = r"(?:(?:after\s+that|afterwards|finally|lastly|next|then|also|plus|with|and|followed\s+by)\s+)*"
_ASKED = r"(?:build|make|create|add|put|place|plant|spawn|bring|get|give|have|want|need|like|with|of|containing|including|has|set\s+up)"
_TAIL = r"(?:with|of|in|on|at|by|near|beside|behind|for|from|that|which|where|full|under|around|next|to|between|along|over|above|inside|outside|here|there|please|too|as\s+well)"
_ITEM = rf"(?P<said>(?:{brief._NUMBER}|an?|some|another)\s+(?P<what>{brief._PHRASE})(?P<tail>(?:\s+{_TAIL}\b.*)?))\s*"
_FIRST = re.compile(rf"\s*(?:.*?\b{_ASKED}\s+(?:(?:me|us|in|up|down|here|there)\s+)*)??{_ITEM}", re.I | re.S)
_NEXT = re.compile(rf"\s*{_ADDED}{brief._POLITE}(?:{_ASKED}\s+(?:(?:me|us|in|up|down|here|there)\s+)*)?{_ITEM}", re.I | re.S)
_BARE = re.compile(rf"\s*{brief._POLITE}(?P<said>(?P<what>{brief._WORD}))(?P<tail>)\s*", re.I)       # "a village, orchard and market"
_WHOLE = brief._roots("world place game scene land level map area environment somewhere room setting")     # "a world with a village, an orchard ..."
LOOKS = brief._roots("""red orange yellow green blue purple pink black white brown grey gray gold golden silver big small tiny huge giant tall short long wide
    dark bright light cold warm hot wet dry old new empty quiet loud shiny scary spooky cozy cosy pretty beautiful fast slow round square soft hard""")
_ALTERS = re.compile(r"\b(?:replace|swap|turn|change|transform|convert|move|instead|into|paint|remove|delete)\b", re.I)


class Part(NamedTuple):
    said: str           # "an orchard with bees", in their words
    noun: str           # the stem of what it is
    word: str           # and what its ids begin with

    @property
    def the(self) -> str:
        what = re.sub(r"^(?:an?|some|another)\s+", "", self.said, flags=re.I)
        return "the " + re.sub(rf"\s+{_TAIL}\b.*$", "", what, flags=re.I | re.S)


def _part(match: re.Match | None) -> Part | None:
    if match is None:
        return None
    noun = brief._about(match["what"])
    word = next((word for word in match["what"].lower().split() if brief._root(word) == noun), "")
    word = name_of(word)
    said = re.sub(r"\s+(?:please|too|as\s+well|here|there)$", "", brief._clean(match["said"]), flags=re.I)
    return Part(said[:80], noun, word) if word else None


def read(text: str) -> tuple[Part, ...]:
    """The parts a request lists, or none when it is not plainly a list of things to build."""
    text = re.sub(r"[\s,]+please\W*$", "", brief.unquoted(text), flags=re.I)
    if _ALTERS.search(text):
        return ()
    best: list[Part] = []
    run: list[Part] = []
    before, bare = "", 0
    for said in re.split(r"[,.;!?\n]+|\b(?:and|then)\b", text):
        if not said.strip():
            continue
        part = _part(_NEXT.fullmatch(said)) if run else None
        if part is None:
            first = _FIRST.fullmatch(said)
            part = _part(first) if not brief.LATER.search(before + said) else None
            if part and part.noun in _WHOLE:
                part = _part(_FIRST.fullmatch(first["tail"].strip()))
            other = _BARE.fullmatch(said) if run and not part else None
            if other and brief._roots(said).isdisjoint(LOOKS) and not re.search(r"\s", run[0].the[4:]) and run[0].the[4:] in run[0].said[-len(run[0].the[4:]):]:
                part, bare = _part(other), bare + 1
            else:
                run, bare = [], 0
        run = [*run, part] if part else []
        best = run if len(run) > len(best) and (not bare or len(run) > 2) else best
        before += said + " "
    nouns = {part.noun for part in best}
    return tuple(best) if 2 <= len(best) <= MOST and len(nouns) == len(best) else ()


def tell(parts: Iterable[Part]) -> str:
    """How whoever builds it is to go about it, so that wherever it ends what stands is whole."""
    listed = "; ".join(f"{part.said} (`{part.word}_`)" for part in parts)
    return f"\n\nASKED FOR IN PARTS: {listed}. Write one whole before you begin the next, and begin the ids of what belongs to it with its word." if listed else ""


def _all(world):
    """All that may be of a part, in the order it was written: what the headset's word on it goes by, its id, and what else it is called."""
    for key in world.source:
        kind, _, name = key.partition(":")
        if kind == "thing" and name in world.things:
            thing = world.things[name]
            yield key, name, " ".join(str(thing.get(k) or "") for k in ("asset", "name", "label"))
        elif kind in ("road", "made"):
            yield key, name, ""
        elif kind == "structure" and world.structure:
            yield key, str(world.structure.get("id") or ""), ""


def plain(name: str) -> str:
    """An id without the letter that a writer's was given when it was taken (names.py)."""
    return re.sub(r"^[dpm]\d*_(?=.)", "", name)


class Build:
    """One request to build something, for as long as it may still be gone on with."""

    def __init__(self, text: str, listed: tuple[Part, ...] = (), small: bool = False):
        self.text, self.parts, self.small = text, listed, small
        self.closed: set[str] = set()           # the nouns of the parts that are done, or not wanted any more
        self.had: dict[str, str] = {}           # what has stood here, and as what: when it is gone, they took it away
        self.wrote: set[str] = set()            # what has been written for it, by the names feedback.py has for things, or as what was done to one
        self.begins()

    def begins(self) -> None:
        self.written = False        # whoever leads has written all it had to
        self.over = False           # and the turn came to its end
        self.settled = False        # it was cut short, and how far it had got is known
        self.told = False           # and so do they
        self.since = False          # they have asked for something else since then

    def of(self, name: str, called: str = "") -> Part | None:
        """The part a thing belongs to, by the first word of its id, or else by what it is."""
        first = brief._roots(plain(name).split("_", 1)[0])
        return next((part for part in self.parts if part.noun in first), None) or \
            next((part for part in self.parts if part.noun in brief._roots(f"{plain(name)} {called}")), None)

    @property
    def open(self) -> list[Part]:
        return [part for part in self.parts if part.noun not in self.closed]

    def heard(self, named: frozenset[str]) -> None:
        """They speak of a part by itself: whatever comes of that is what they want of it."""
        self.since = True
        spoken_of = {part.noun for part in self.open if part.noun in named}
        self.closed |= spoken_of
        self.over = self.over or bool(spoken_of) and not self.open

    def finish(self, only: frozenset[str] = frozenset()) -> None:
        """The turn that was to bring these, or all of it, has come to its end."""
        self.closed |= only or {part.noun for part in self.parts}
        self.over = not self.open
        self.settled = not self.over

    def left(self, world) -> list[Part]:
        """What is still to come, as far as is known here, when the writing has just been cut short."""
        done, _ = self.done(world, lambda key: True)
        return [part for part in self.open if part.noun not in done]

    def done(self, world, came) -> tuple[set[str], bool]:
        """The parts that are done, and whether anything of it was lost. `came` says whether what goes by a key has ever stood here."""
        its: dict[str, list[bool]] = {}         # in the order they were begun
        lost = False
        for key, name, called in _all(world):
            there, part = came(key), self.of(name, called)
            lost = lost or not there
            # (they may all be modelled before the first is begun: only after that does a model say that its part is under way)
            if part and part.noun not in self.closed and (its or not key.startswith("made:")):
                its.setdefault(part.noun, []).append(there)
        latest = None if self.written else next(reversed(its), None)
        done = {noun for noun, there in its.items() if noun != latest and all(there)}
        # what is called otherwise than they called it nobody can tell from what was never written
        return self.closed | done | ({part.noun for part in self.parts if part.noun not in its} if self.written else set()), lost

    def settle(self, world, came) -> None:
        """It was cut short, and this is how far it had got. `world` is all that was written."""
        if self.settled:
            return
        self.closed, lost = self.done(world, came)
        self.had.update({key: thing.get("asset") or "" for key, thing in world.things.items() if came(f"thing:{key}")})
        self.wrote = {key for key in self.wrote if ":" not in key and key not in feedback.SINGLE or came(key)}
        self.over = self.over and not lost
        self.settled = True

    def offer(self, left: list[Part]) -> str:
        """What they are told of it once. (Of what is not a list of parts there is nothing to name.)"""
        if not left:
            return 'Say "continue" and I will go on with it.'
        said = [part.the for part in left]
        listed = " and ".join(filter(None, (", ".join(said[:-1]), said[-1])))
        many = len(left) > 1 or left[0].word.endswith("s") and not left[0].word.endswith("ss")
        return f'{listed[0].upper()}{listed[1:]} {"are" if many else "is"} still to come: say "continue" and I will go on with {"them" if many else "it"}.'
