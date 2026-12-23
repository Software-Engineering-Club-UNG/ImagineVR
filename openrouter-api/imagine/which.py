"""Which one is meant, when they want one thing gone and there are several it could be.

"Remove the tower" between two towers is answered with a question before any model is asked, so that nothing is taken away
and there is nothing to undo. The question says where each stands as they see it, and what they answer is taken for one of
those, by its id: "the nearer one" is the one that was nearer when it was asked, wherever they look by then. If one of them
has gone or changed since, or it was long ago, or they have spoken of something else, they are asked again. What is no answer
leaves all of them standing.

Only what plainly is such a request is asked about: one thing, by a name that several have, and nothing more said of it. "The
red tower", "the tower on the left", "both towers", "tower 2" and all else go on as they came. And only where the question
can be put: of things that live, move or lie loose nobody here knows where they are by now.
"""

from __future__ import annotations

import math
import re
import time
from typing import NamedTuple

from . import brief, exact
from .catalog import words

SECONDS = 120.0         # an answer that comes later than this is asked for again
MOST_TOLD = 3           # how many are described
SURE = 0.5              # metres by which one has to be the nearer

_WHAT = rf"(?:(?P<which>the|that|this|my|our)\s+)?(?P<what>{brief._PHRASE})"
_OFF = r"(?:away|down|out)"
_GONE = (re.compile(rf"{brief.START}(?:remove|delete|erase|demolish|destroy|scrap|get\s+rid\s+of|(?:take|tear|knock|pull|throw|clear)\s+{_OFF})\s+{_WHAT}", re.I),
         re.compile(rf"{brief.START}(?:take|tear|knock|pull|throw|clear)\s+{_WHAT}", re.I))
_INSTEAD = (re.compile(rf"{brief.START}(?:replace|swap|exchange)(?:\s+out)?\s+{_WHAT}\s+(?:with|for|by)\b", re.I),
            re.compile(rf"{brief.START}(?:turn|change|transform|convert)\s+{_WHAT}\s+into\b", re.I))
_PARTICLE = re.compile(r"\s+(?:away|down|out|off|completely|entirely|altogether)$", re.I)
_OVER = re.compile(r"\s*(?:$|[.!?;,]|(?:and|then|please|now|too|also|instead|but)\b)", re.I)
_SAYS_WHICH = re.compile(r"\s*[,.;]\s*(?:(?:on|in|at|by|not|near|behind)\b|(?:the|that|this)\b[^,.;]*\bones?\b)", re.I)
# what ends an id and says only which of several it is: tower_2, tower_left, tower_b
_TAIL = frozenset("left right north south east west front back near far middle one two three first second third big small main old new".split())

_NO = re.compile(r"(?:no|nope|nah)?\W*(?:never\s*mind(?:\s+(?:that|it))?|cancel(?:\s+(?:that|it))?|forget\s+(?:it|that|about\s+it)|neither(?:\s+of\s+(?:them|those))?|none(?:\s+of\s+(?:them|those))?"
                 r"|(?:leave|keep)\s+(?:it|them|both|all)(?:\s+(?:both|all))?(?:\s+(?:alone|there|be|standing))?|do\s*n['’]?t(?:\s+(?:do\s+it|do\s+that|bother))?|stop(?:\s+(?:it|that))?|nothing|not\s+now|no|nope|no\s+thank(?:s|\s+you))"
                 r"(?:\W+(?:please|thanks|thank\s+you))?\W*", re.I)
_YES = frozenset("yes yeah yep sure correct exactly".split())
_I_SAY = re.compile(r"\s*i\s*(?:['’]?\s*(?:d|ll)|would|will)?\s+(?:go\s+(?:with|for)|say|pick|choose)\s+", re.I)
# these say something else as often: "right!", "go back"
_LOOSE = frozenset(("right", "all right", "alright", "both right", "back"))
_SAID = frozenset("""the one ones please um uh er ok okay no i mean meant want is it its s to me my you on in at of that this side hand just sorry well
    remove delete erase demolish destroy get rid take tear knock pull throw down away replace swap ll m d there thing number them they those these""".split()) | _YES
_NEAR = frozenset("near nearer nearest close closer closest".split())
_FAR = frozenset("far farther farthest further furthest".split())
_AHEAD = frozenset("front ahead straight".split())
_BEHIND = frozenset("behind back".split())
_ALL = frozenset(("both", "all"))
# "the red one", "not the left one": meant for an answer, though nobody here can say which that is
_TRIED = re.compile(r"(?:(?:no|um|uh|ok|okay|well|i\s+mean|it\s*['’]?s)\W+)*(?:the|that|this|not)\b(?!.*\b(?:is|are|was|were|looks?|needs?|should|has|have|can|could)\b)", re.I)
_COUNTED = {"first": 1, "1st": 1, "1": 1, "second": 2, "2nd": 2, "2": 2, "third": 3, "3rd": 3, "3": 3}


class Option(NamedTuple):
    """One of those it could be, as it was when they were asked."""
    id: str
    thing: dict
    spot: tuple             # in the world's own metres
    x: float                # and from where they stood: to their right,
    z: float                # and ahead
    names: frozenset        # the words it goes by

    @property
    def far(self) -> float:
        return math.hypot(self.x, self.z)

    @property
    def angle(self) -> float:
        """How far to their right it is, in degrees."""
        return math.degrees(math.atan2(self.x, self.z))


class Choice(NamedTuple):
    """A question that waits for its answer."""
    text: str                       # the request it is about
    what: str                       # "tower"
    options: tuple[Option, ...]     # the nearest first
    asked: float
    past: bool = False              # they have spoken of something else since: an answer now is asked for again


class Bound(NamedTuple):
    """What a turn may do to things that could have been meant: only what was `chosen` may go."""
    what: str
    among: frozenset
    chosen: tuple = ()
    said: str = ""

    def tell(self) -> str:
        if not self.chosen:
            return f"\n\n(You had asked which {self.what} they meant. This is no answer to that: every {self.what} stays.)"
        rest = sorted(self.among - set(self.chosen))
        return (f'\n\nWHICH ONE: you asked which {self.what} they mean, and they said "{self.said}": {", ".join(self.chosen)}. Do what they ask to '
                + (f"that and to no other: {', '.join(rest)} stay{'s' if len(rest) == 1 else ''} as it is." if rest else "all of these."))

    def allowed(self, stmt: dict, world) -> dict | None:
        """The statement, or None when it would take away one they did not choose. A `remove` of the wrong one is of the one they chose."""
        op, spared = stmt["op"], self.among - set(self.chosen)
        name = stmt.get("id")
        if op in ("spawn", "scatter", "give"):
            return None if name in spared else stmt
        if op == "modify" and stmt.get("count") == 0:
            return None if spared.intersection(world.targets(name)) else stmt
        if op != "remove" or not (name in self.among or name not in world.things and self.among.intersection(world.targets(name))):
            return stmt
        meant = name if name in self.chosen else self.chosen[0] if len(self.chosen) == 1 else None
        return {**stmt, "id": meant} if meant in world.things else None


class Step(NamedTuple):
    """What comes of a request before anybody else is asked about it."""
    say: str = ""                       # what they are told, and then the turn is over
    choice: Choice | None = None        # the question that is, or that still waits
    text: str = ""                      # the request to go on with, when what they said is the answer to a question about it
    bound: Bound | None = None


# ---------------------------------------------------------------------------- what they ask for

def _head(name: str) -> str:
    """What a name is a name for: north_tower and tower_2 are towers, and a tower_door is a door."""
    said = words(name)
    while len(said) > 1 and (said[-1] in _TAIL or said[-1].isdigit() or len(said[-1]) == 1):
        said.pop()
    return brief._root(said[-1]) if said else ""


def _named(world, what: str) -> list[str]:
    """The single things here that this could be said of: of that kind, with every word of it in what they are called."""
    noun, said = brief.noun_of(what), brief._roots(what)
    found = []
    for key, thing in world.things.items():
        came = world.came.get(f"thing:{key}")
        if thing["op"] != "spawn" or thing.get("repeat", 1) > 1 or came and came.missing or "." in key:
            continue
        # (a sign that says "welcome to the tower" is none)
        called = [str(value) for value in (key, thing.get("asset"), thing.get("name"), thing.get("label")) if value and len(words(str(value))) <= 4]
        if noun in map(_head, called) and said <= brief._roots(" ".join(called)):
            found.append(key)
    return found


def _wanted(text: str) -> tuple[str, str] | None:
    """The one thing they want gone or something else in place of, in their words, and how they point at it ("the", "that", ""); None when it is not plainly that."""
    text = brief.unquoted(text)
    if brief.LATER.search(text):
        return None
    for how in (*_GONE, *_INSTEAD):
        for match in how.finditer(text):
            what = _PARTICLE.sub("", match["what"]).lower()
            if how is _GONE[1] and what == match["what"].lower():
                continue        # "take the sword" takes nothing away
            if how in _GONE and (not _OVER.match(text, match.end()) or _SAYS_WHICH.match(text, match.end())):
                continue
            # several, or one that is spoken of more than once
            if brief._about(what, several=True) or [brief._root(word) for word in words(text)].count(brief.noun_of(what)) > 1:
                continue
            return what, (match["which"] or "").lower()
    return None


def _options(world, checker, what: str) -> tuple[Option, ...] | None:
    """All it could be, the nearest first; None when it is not known of each where it stands."""
    from .language import _to_user
    found = []
    for key in _named(world, what):
        if exact.steady(checker, key)[0] is None:
            return None
        thing = world.things[key]
        spot = exact.spot(world, exact.standing(world, key))
        x, _, z = _to_user(checker.frame, spot)
        found.append(Option(key, thing, tuple(round(v, 2) for v in spot), x, z, brief._roots(" ".join(str(thing.get(k) or "") for k in ("id", "asset", "name", "label", "sign")))))
    return tuple(sorted(found, key=lambda option: option.far))


# ---------------------------------------------------------------------------- what they are asked

def _side(angle: float) -> str:
    side = "right" if angle > 0 else "left"
    turn = abs(angle)
    return ("straight ahead" if turn <= 3 else f"ahead, a little to your {side}" if turn <= 20 else f"ahead on your {side}" if turn < 65
            else f"on your {side}" if turn <= 115 else f"behind you on the {side}" if turn < 165 else "behind you")


def _told(options: tuple[Option, ...]) -> list[str]:
    """Each of them, so that it can be told from the others: by what is written on it, what it is, and where it stands."""
    def differs(key: str) -> bool:
        return len({str(option.thing.get(key)) for option in options}) > 1

    def one(option: Option, places: int) -> str:
        thing = option.thing
        name = next((f'"{thing[key]}"' for key in ("name", "label", "sign") if thing.get(key) and differs(key)), "")
        kind = f"the {exact.plain(thing['asset'])}" if differs("asset") and not name else name or "the one"
        room = f" in the {exact.plain(thing['room'])}" if thing.get("room") and differs("room") else ""
        return kind + room + (" right where you stand" if option.far < 0.5 else f" {option.far:.{places}f} m {_side(option.angle)}")

    plain = [one(option, 0) for option in options]
    return plain if len(set(plain)) == len(plain) else [one(option, 1) for option in options]


def _ask(text: str, what: str, options: tuple[Option, ...], why: str = "") -> Step:
    if not options:
        return Step(f"There is no {what} here any more, so there is nothing left to do.")
    told, choice = _told(options), Choice(text, what, options, time.monotonic())
    if len(options) == 1:
        said = f"{why}There is only {told[0]} now. Is that the {what} you mean? Say yes, or never mind."
    else:
        more = len(told) - MOST_TOLD
        listed = ", ".join(told[:MOST_TOLD]) + f", or one of {more} further off" if more > 0 else ", ".join(told[:-1]) + " or " + told[-1]
        ways = ("the nearer one" if len(options) == 2 else "the nearest one", "the left one", "the first one")
        said = f'{why}Which {what} do you mean: {listed}? Say "{next(way for way in ways if answer(choice, way, None))}", or never mind.'
    return Step(said[:320], choice)


# ---------------------------------------------------------------------------- and what they answer

def _seen(options: tuple[Option, ...]) -> set[str]:
    """The one they are looking at, when it is plainly that one."""
    ahead = sorted(options, key=lambda option: abs(option.angle))
    return {ahead[0].id} if ahead and abs(ahead[0].angle) <= 15 and (len(ahead) == 1 or abs(ahead[1].angle) - abs(ahead[0].angle) >= 15) else set()


def _first(options: tuple[Option, ...], by, sure: float) -> set[str]:
    ranked = sorted(options, key=by)
    return {ranked[0].id} if len(ranked) == 1 or by(ranked[1]) - by(ranked[0]) >= sure else set()


def _beside(options: tuple[Option, ...], side: int) -> set[str]:
    """The one on that side: the only one that was said to be, or, of several ahead of them, the outermost."""
    there = {option.id for option in options if option.angle * side > 3}
    return there if len(there) == 1 else _first(options, lambda option: -side * option.angle, 5.0) if all(abs(option.angle) < 90 for option in options) else set()


def answer(choice: Choice, text: str, now: tuple[Option, ...] | None) -> tuple[str, ...] | None:
    """
    The ids of what they mean by this, none when it is an answer that does not settle it, and None when it is no answer at all.
    `now`: the options from where they stand and look at this moment, which only "that one" goes by.
    """
    text = _I_SAY.sub("", text.replace("’", "'")).lower()
    said, options, kind = words(text), choice.options, brief._roots(choice.what)
    if not said or len(said) > 12:
        return None
    if " ".join(said) in _LOOSE:
        return ()
    pointed = re.search(rf"\b(?:that|this)(?:\s+(?:one|{re.escape(choice.what)}))?\W*$", text)
    common = frozenset.intersection(*(option.names for option in options)) if len(options) > 1 else frozenset()
    found: list[set[str]] = []
    strange = False
    for before, word, after in zip(["", *said], said, [*said[1:], ""]):
        root = brief._root(word)
        if before == "number" and word in ("one", "two", "three"):
            word = str(("one", "two", "three").index(word) + 1)
        if (before, word) == ("one", "second") or word == "close" and after not in ("one", "to") or word == "all" and not (kind | {"them", "those", "these"}).intersection(map(brief._root, said)) and len(said) > 1:
            strange = True      # "one second", "close it", "that's all"
        elif word in _NEAR:
            found.append(_first(options, lambda option: option.far, SURE))
        elif word in _FAR:
            found.append(_first(options, lambda option: -option.far, SURE))
        elif word in ("left", "right"):
            found.append(_beside(options, 1 if word == "right" else -1))
        elif word in _AHEAD:
            found.append({option.id for option in options if abs(option.angle) < 65})
        elif word in _BEHIND:
            found.append({option.id for option in options if abs(option.angle) > 115})
        elif word in _COUNTED:
            found.append({option.id for option in options[_COUNTED[word] - 1:_COUNTED[word]]})
        elif word in _ALL:
            found.append({option.id for option in options})
        elif word in _SAID or root in kind:
            continue
        elif root in frozenset().union(*(option.names for option in options)) - common:
            found.append({option.id for option in options if root in option.names})
        else:
            strange = True
    if strange:
        return () if len(said) <= 8 and _TRIED.match(text.strip()) and {"one", *words(choice.what)}.intersection(said) else None
    if found:
        settled = set.intersection(*found)
        every = len(settled) == len(options) and any(word in _ALL for word in said)
        return tuple(option.id for option in options if option.id in settled) if len(settled) == 1 or every else ()
    if len(options) == 1 and (_YES | {"ok", "okay"}).intersection(said):
        return (options[0].id,)
    if pointed:
        return tuple(_seen(now or ()) & {option.id for option in options})
    # "yes" and "it" say nothing of which; and the request over again is one of its own
    return () if not kind & brief._roots(text) and (_YES | {"one", "it", "that", "this"}).intersection(said) else None


def _as_shown(choice: Choice, now: tuple[Option, ...] | None) -> bool:
    """Whether all of them, and no others, are there as they were when they were asked about."""
    def here(options) -> dict:
        return {option.id: (option.thing, option.spot) for option in options}
    return now is not None and here(now) == here(choice.options) and not choice.past and time.monotonic() - choice.asked <= SECONDS


def hear(choice: Choice | None, text: str, checker) -> Step:
    """What they said, with `choice` the question they had been asked last, if any."""
    world = checker.world
    if choice:
        now = _options(world, checker, choice.what)
        if _NO.fullmatch(text.strip()):
            return Step(f"All right, every {choice.what} stays." if len(choice.options) > 1 else f"All right, the {choice.what} stays.")
        ids = answer(choice, text, now)
        if ids is not None:
            if now is None:
                return Step(f"I can't tell any more where every {choice.what} is, so I left them all. Tell me again which one, and what to do with it.")
            if not _as_shown(choice, now):
                return _ask(choice.text, choice.what, now, "That was a while ago, or something has changed since I asked. ")
            if not ids:
                return _ask(choice.text, choice.what, now, "I can't tell from that which one. ")
            return Step(text=choice.text, bound=Bound(choice.what, frozenset(option.id for option in choice.options), ids, " ".join(text.split())[:60]))
    wanted = _wanted(text)
    options = _options(world, checker, wanted[0]) if wanted else None
    sure = wanted and (wanted[1] in ("that", "this") and _seen(options or ()) or not wanted[1] and "_".join(words(wanted[0])) in world.things)
    if options and len(options) > 1 and not sure:
        return _ask(text, wanted[0], options)
    if choice and not (brief.takes_away(text) and set(words(text)) & {*words(choice.what), "one", "it", "them", "all", "everything", "every", "that", "this", "those", "these", "here", "area", "place"}):
        waits = choice._replace(past=True) if time.monotonic() - choice.asked <= SECONDS else None
        return Step(choice=waits, bound=Bound(choice.what, frozenset(option.id for option in choice.options)))
    return Step()
