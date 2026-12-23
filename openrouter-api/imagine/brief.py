"""What a build is held to, told alike to everyone who writes a part of it.

Up to eight calls write one place, and each is told something else. What must come out of it whoever writes which part is
read here once, from the words of the request and with no model call: how many of what ("three playable bells"), what there
is to be none of ("no enemies"), and what stands already and is to stay ("keep the old oak"). Each writer is then told as
much of it as is its business: whoever adds to the place all of it, a modeller what is said of the thing it models.

Only what they say outright is read, and it is passed on in their own words. A sentence that is not plainly one of these is
left alone: every writer but the modellers has the request itself before it, and a guess would bind them all to it.

A count, a prohibition and what is to stay hold for as long as the place does (Session.asked), until the user says something
else about the same thing. What the writers thought up themselves is never among them.
"""

from __future__ import annotations

import re
from typing import NamedTuple

from . import style
from .catalog import _stem, words
from .prefs import Prefs

HEADING = "THE BRIEF. What they said outright, and it comes before any idea of your own:"
FREE = "Whatever else you add is your own choice, and not something they asked for."
MOST = 24               # facts that are remembered of one place


class Fact(NamedTuple):
    kind: str           # "count", "never", "keep", or "one": a thing asked for by itself, which only its modeller is told of
    said: str           # in their words
    noun: str           # what it is about, as the stem of a word: what is said of that later takes the place of this
    stands: bool = True     # it goes on being so once this is built. "Two more bells" does not


def _root(word: str) -> str:
    """The same for "house" and "houses", which `_stem` alone does not make of them."""
    root = _stem(word).removesuffix("e")
    return "ride" if root == "rid" != word else root         # who wants to ride wants to get rid of nothing


def _roots(text: str) -> frozenset[str]:
    return frozenset(map(_root, words(text)))


_ONES = "two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen twenty thirty forty fifty sixty"
_NUMBER = rf"(?:(?:\d{{1,4}}|{_ONES.replace(' ', '|')})(?:\s+(?:dozen|hundred|thousand))?|(?:half\s+)?an?\s+(?:dozen|hundred|thousand)|a\s+(?:pair|couple)\s+of)"
_LIMIT = r"(?:exactly|only|just|about|roughly|at\s+least|at\s+most|up\s+to|(?:no\s+)?(?:more|fewer|less)\s+than)"
_END = r"(?![\w'’-])"       # of a word, "in-ground" being one
# a phrase about a thing ends before one of these
_BREAKS = """a an the this that these those my your our his her their its it them me us i we you he she they and or nor but with without no not
    in on at by near under over around round to into onto of off for from behind beside besides between above below inside outside next like as
    is are was were be been being so then than please instead now too also has have having had should must can could will would do does don't dont
    when where while who which if because until except all both each every any some more fewer less another anywhere everywhere here there today
    tonight ever either yet again allowed whatsoever nearby just only exactly make let give add put keep leave against through across along during
    towards toward within"""
_WORD = r"[^\W_]+(?:['’-][^\W_]+)*"
_BREAK = rf"(?!(?:{'|'.join(_BREAKS.split())}|\d+|{_ONES.replace(' ', '|')}){_END})"
_PHRASE = rf"{_BREAK}{_WORD}(?:\s+{_BREAK}{_WORD}){{0,6}}"

# where somebody asks for something to be done: at the start of it, or of a part of it. "How do I ..." and "make him ..." are none
_POLITE = r"(?:(?:please|ok|okay|hey|now|so|um|well|actually|just|then|and|first|quickly|can\s+you|could\s+you|would\s+you|let['’]?s|i\s+want\s+you\s+to)\s+)*"
START = rf"(?:^|[.!?;,]|\b(?:and|then)\b)\s*{_POLITE}"
# and what is to be done then, and not now
LATER = re.compile(r"\b(?:when|whenever|if|until|unless|before|after|once|while|(?:every|each|next)\s+time)\b", re.I)

_COUNT = re.compile(rf"(?<![\w.,:#'’-])(?P<number>(?:{_LIMIT}\s+)?{_NUMBER}){_END}(?:\s+(?P<more>more|extra|additional|other|fewer|less){_END})?(?:\s+(?P<what>{_PHRASE}))?", re.I)
_ALONE = re.compile(rf"\b(?P<number>(?:only|just|exactly)\s+one|a\s+single)\s+(?P<what>{_PHRASE})", re.I)
_ONE = re.compile(rf"\ban?\s+(?P<what>{_PHRASE})", re.I)
_DEFINITE = re.compile(rf"\b(?:the|my|our|these|those)\s+(?:number\s+of\s+)?(?P<what>{_PHRASE})", re.I)

_ANY = r"(?:(?:any|an?|more|single)\s+)*"
_LISTED = rf"(?P<what>{_PHRASE}(?:(?:\s*,\s*(?:no\s+)?{_ANY}{_PHRASE})*\s*,?\s*\b(?:or|nor)\s+(?:no\s+)?{_ANY}{_PHRASE})?)"
_NEVER = re.compile(rf"\b(?:(?:no|zero)\s+(?:more\s+|single\s+)*|(?:without|avoid)\s+(?:the\s+)?{_ANY}){_LISTED}"
                    rf"|\b(?:don['’]?t|do\s+not|never)\s+(?:want|add|include|put|use|spawn|have)\s+(?:in\s+)?(?:(?:any|an?)\s+)*{_LISTED.replace('<what>', '<unwanted>')}", re.I)
_EACH = re.compile(rf"\s*(?:,|\b(?:or|nor)\b)\s*(?:(?:or|nor)\s+)?(?:no\s+)?{_ANY}", re.I)

_OWN = r"(?:the|my|our|this|that|these|those|both|all(?:\s+(?:the|my|our|these|those))?)"
_THINGS = rf"(?P<what>{_OWN}\s+{_PHRASE}(?:\s*(?:,|\band\b)\s*(?:and\s+)?{_OWN}\s+{_PHRASE})*)"
_CHANGE = r"(?:chang|mov|touch|remov|delet|replac|alter|los|break)"
_KEEP = tuple(re.compile(how, re.I) for how in (
    rf"\b(?:keep|preserve|retain)\s+{_THINGS}",
    rf"\bleave\s+{_THINGS}\s+(?:alone|as\b|where\b|there\b|in\s+place|untouched|standing)",
    rf"\b(?:don['’]?t|do\s+not|never)\s+{_CHANGE}(?:e|k|h)?\s+{_THINGS}",
    rf"\bwithout\s+{_CHANGE}ing\s+{_THINGS}",
    rf"\b(?:everything|all)\s+(?:except|but|besides|apart\s+from|other\s+than)(?:\s+for)?\s+{_THINGS}"))

# not things there can be so many of
_MEASURES = _roots("""metres meters m km kilometres kilometers cm centimetres mm feet foot ft inches miles yards seconds secs
    minutes mins hours days weeks months years degrees percent times am pm""")
# and "no, build it there" is no wish to be without anything
_NOTHING = frozenset("""problem problems way idea longer matter need one doubt worries thanks thank wonder touching changing moving removing
    build change create delete move paint remove spawn start stop take turn try wait making adding end name clue choice reason
    hurry rush sense point anything something nothing thing else""".split())
_IRREGULAR = frozenset("people men women children sheep fish deer mice geese teeth feet oxen cattle".split())
# "there is no bridge", "I see no bells": something is missing, and that is not to say it should be
_MISSING = re.compile(r"(?:\b(?:is|are|was|were)(?:\s+there)?|\b(?:there['’]?s|why|still|got|said)|\b(?:i|we|you|it|they|he|she)\s+(?:can\s+)?(?:see|hear|has|have|had|find))\s*$", re.I)
# "I don't have a hammer" says the same; "a no entry sign" is one to put up; and "where no light gets in" is a clause and no list of things
_HAVE_NOT = re.compile(r"\b(?:i|we|you|they)\s*$", re.I)
_A_SIGN = re.compile(rf"\b(?:{_OWN}|an?|one|{_ONES.replace(' ', '|')}|\d+|says?|said|saying|reads?|reading|called|named|titled|labell?ed|where|that|because|if|when)\s*$", re.I)
# nor is it to be none at all, everywhere and for good, when they go on like this
_UNLESS = re.compile(r"\s*,?\s*(?:except|until|till|unless|besides|yet|(?:other|apart|aside)\s+(?:than|from)|but\s+(?:for|one|two|three|\d+))\b|\s+(?:if|when|whenever|while|after|before|once)\b", re.I)
_WHERE = re.compile(rf"\s+(?:in|on|at|near|around|inside|outside|under|behind|by|along|between|over|above|below|beside|beyond|within)\s+(?:(?:{_OWN}|its|his|her|their|an?)\s+)?{_PHRASE}", re.I)
_WRITTEN = re.compile(r'"[^"]*"|“[^”]*”')         # on a sign, or said by somebody
# what stands before a number that asks for nothing: it says which one, or what they have been told of already
_WHICH = re.compile(rf"\b(?:{_OWN}|not|from|instead\s+of|rather\s+than|level|room|number|stage|wave|size|chapter|version|of\s+the)\s*$", re.I)
_OR_SO = re.compile(rf"(?<!from ){_NUMBER}\s*(?:or|to|-|–)\s*$", re.I)         # "2 or 3 trees" is no number
_BECOMES = re.compile(r"\b(?:to|into|but|be)\s*$", re.I)
_IT = re.compile(r"\bmake\s+(?:it|them|that)\s*$", re.I)
_HOW_MANY = _roots("more fewer less another extra add remove delete rid without no many few several number double half lose away")
_TAKES = _roots("remove delete rid clear stop kill hide less fewer away")
# "no enemies" is over when they ask for zombies, though that is another word
_FIGHTS = _roots("enemies foes villains combat fighting fights battles violence war")
_FIGHTERS = _FIGHTS | _roots("zombies monsters boss army armies soldiers attack attackers shoot shooter shooting shootout siege duel")


def _about(phrase: str, several: bool = False) -> str:
    """The word a phrase is about, or "" when `several` are counted and no word in it is of more than one ("two player game")."""
    said = phrase.lower().split()
    for word in said:
        if len(word) > 3 and word.endswith("s") and not word.endswith(("ss", "us", "is")) or word in _IRREGULAR:
            return _root(word)
    return "" if several else _root(said[-1])


def noun_of(phrase: str) -> str:
    """What "the old oak" is about, as the stem of a word."""
    return _about(re.sub(rf"^{_OWN}\s+", "", phrase, flags=re.I))


def takes_away(text: str) -> bool:
    return bool(_roots(text) & _TAKES)


def unquoted(text: str) -> str:
    """The request with nothing left, but the room it took, of what is only written or said in it."""
    return _WRITTEN.sub(lambda match: "." * len(match[0]), text or "")


def _clean(text: str) -> str:
    return " ".join(text.split())


def read(text: str) -> tuple[list[Fact], bool]:
    """What a request says outright; and whether it changes a number without saying of what ("make it five"), so that no older one is sure."""
    text = unquoted(text)
    found: list[tuple[int, Fact]] = []
    taken: list[tuple[int, int]] = []

    def add(match: re.Match, fact: Fact) -> None:
        found.append((match.start(), fact))
        taken.append(match.span())

    for how in _KEEP:
        for match in how.finditer(text):
            for what in re.split(r"\s*(?:,|\band\b)\s*(?:and\s+)?", match["what"]):
                add(match, Fact("keep", _clean(what), noun_of(what)))
    for match in _NEVER.finditer(text):
        what = match["what"] or match["unwanted"]
        first, before = what.lower().split()[0], text[:match.start()]
        if first in _NOTHING or _UNLESS.match(text, match.end()):
            continue
        if match["what"] and match[0][:2].lower() == "no" and (_MISSING.search(before) or _A_SIGN.search(before)) or re.search(r"\bhave\b", match[0], re.I) and _HAVE_NOT.search(before):
            continue
        where = _WHERE.match(text, match.end())         # "no trees in the courtyard" leaves the forest alone
        for each in _EACH.split(what):
            add(match, Fact("never", _clean(each + (where[0] if where else "")), _about(each)))

    loose = False
    spoken = [(m.start(), m["what"]) for m in _DEFINITE.finditer(text)]        # what a number that stands by itself may be of
    for match in _COUNT.finditer(text):
        before, what = text[:match.start()], match["what"] or ""
        noun = _about(what, True) if what else ""
        if what and (not noun or noun in _MEASURES or _root(what.lower().split()[0]) in _MEASURES) or _WHICH.search(before) or _OR_SO.search(before):
            if noun and noun not in _MEASURES:
                spoken.append((match.start(), what))
            continue
        becomes = bool(_BECOMES.search(before))
        if not what:
            of = max((s for s in spoken if s[0] < match.start()), default=None) if becomes else None
            if of is None:
                loose = loose or bool(_IT.search(before) or becomes and re.search(r"\binstead\b", text, re.I))
                continue
            what, noun = of[1], _about(of[1], True)
            if not noun:
                continue        # "set the speed to 5"
        if becomes:     # "three bells into five": the three were what there is
            found = [(at, fact) for at, fact in found if not (fact.kind == "count" and fact.noun == noun)]
        more = f" {match['more']}" if match["more"] else ""
        add(match, Fact("count", _clean(f"{match['number']}{more} {what}"), noun, stands=not more))
        spoken.append((match.start(), what))
    for match in _ALONE.finditer(text):
        add(match, Fact("count", _clean(match[0]), _about(match["what"])))
    for match in _ONE.finditer(text):
        if not any(start <= match.start() < end for start, end in taken):
            found.append((match.start(), Fact("one", _clean(match[0]), _about(match["what"]))))
    return [fact for _, fact in sorted(found, key=lambda each: each[0])], loose


def still(asked: tuple[Fact, ...], text: str, facts: list[Fact], loose: bool) -> tuple[Fact, ...]:
    """Of what was said before, what this request leaves as it was: what they say now of the same thing is what they mean."""
    if not asked:
        return ()
    ruled_out, left_alone = (_roots(" ".join(fact.said for fact in facts if fact.kind == kind)) for kind in ("never", "keep"))
    named = _roots(text)
    counted = {fact.noun for fact in facts if fact.kind == "count"}

    def holds(fact: Fact) -> bool:
        if fact.kind == "count":
            return not (loose or fact.noun in counted or fact.noun in named and named & _HOW_MANY)
        if fact.kind == "keep":
            return fact.noun not in named
        if fact.noun in ruled_out:
            return False        # said again, and so it is among the new ones
        wanted = named - ruled_out - left_alone
        return bool(named & _TAKES) or not (fact.noun in wanted or fact.noun in _FIGHTS and wanted & _FIGHTERS)

    return tuple(filter(holds, asked))


def ids(world, fact: Fact) -> list[str]:
    """The things here that something they said is about: those whose name, label or kind has the most of its words, and its noun."""
    said = _roots(fact.said)
    best, found = 0, []
    for key, thing in world.things.items():
        called = _roots(" ".join(str(value or "") for value in (key, thing.get("asset"), thing.get("name"), thing.get("label"))))
        score = len(said & called) if fact.noun in called else 0
        if score > best:
            best, found = score, []
        if score and score == best:
            found.append(key)
    return found


class Brief:
    """What one turn is held to. Read when it begins, and told to each writer as it is asked."""

    def __init__(self, text: str, world, asked: tuple[Fact, ...] = (), small: bool = False, given: Prefs = Prefs()):
        self.world = world
        self.small = small      # a change to one thing, by one writer who has it before them: that costs what it always did
        self.facts, self.loose = read(text)
        self.before = still(asked, text, self.facts, self.loose)
        self.prefs = given.once(text, _said(self.facts, "never"))       # theirs in every place, and so in none's memory: see prefs.py

    def wanted(self, text: str) -> str:
        """The request without what there is to be none of: "no enemies" is not answered like a request for a battle."""
        for fact in self.facts:
            text = text.replace(fact.said, " ") if fact.kind == "never" else text
        return text

    def after(self, cleared: bool) -> tuple[Fact, ...]:
        """What goes on holding in this place when the turn is over. What was said of a place that is gone went with it."""
        now = [fact for fact in self.facts if fact.stands and fact.kind != "one"]
        return tuple(([] if cleared else [*self.before]) + now)[-MOST:]

    def tell(self, who: str, turn) -> str:
        """As much as this call needs, which may be nothing."""
        return self._of_this_place(who, turn) + self.prefs.tell()

    def _of_this_place(self, who: str, turn) -> str:
        if who in ("talk", "question"):
            return ""
        lead = who in ("director", "missing")
        if lead and self.small:
            return ""
        now = [] if who == "event" else self.facts
        lines = []
        count, never = (_said(now, kind) for kind in ("count", "never"))
        if count:
            lines.append(f"- There, exactly as said: {count}." if lead else f"- There in the end, exactly as said, with what already stands above counted in: {count}. Add none beyond that.")
        if never:
            lines.append(f"- Not there in any form: {never}.")
        kept = [(fact.said, found[:8]) for fact in now if fact.kind == "keep" and (found := ids(self.world, fact))]
        if kept:
            lines.append("- Stays as it is: " + "; ".join(f"{said} ({', '.join(found)})" for said, found in kept) + "."
                         + (" If you `clear`, write it again right after, as it stands above." if lead else ""))
        before = [] if turn.cleared else [f"{'no ' if fact.kind == 'never' else 'keep ' if fact.kind == 'keep' else ''}{fact.said}"
                                          for fact in self.before if fact.kind != "keep" or ids(self.world, fact)]
        if before:
            lines.append(f"- Said before, and still so unless they {'ask for another place or ' if lead and turn.stood else ''}say otherwise now: {'; '.join(before)}.")
        if style.of(self.world):
            lines.append(f"- Built in the `style` of this place, above{', unless they ask for another' if lead and turn.stood else ''}: {style.HOW}.")
        if not lines and (lead or who == "event" or not turn.stood or turn.cleared):
            return ""
        if who != "event":
            lines.insert(0, "- This is a new place." if turn.cleared or not turn.stood
                         else "- Something stands here. Unless they ask for another place this is a change to it, and what they do not speak of stays." if lead
                         else "- This is an addition to a place that stood already: leave what was there as it is.")
        return "\n\n" + "\n".join([HEADING, *lines, FREE])

    def of(self, name: str, about: str) -> str:
        """What a modeller is told, who has not seen the request: what they said of this thing, and what there is to be none of."""
        called = _roots(f"{name} {about}")
        asked = [fact.said for fact in self.facts if fact.kind in ("count", "one") and fact.noun in called]
        never = _said([*self.before, *self.facts], "never")
        return style.told(self.world) + ("THEY ASKED FOR: " + "; ".join(asked) + ". You model one, and what is said of it holds.\n" if asked else "") + (f"NO PART OF IT, IN ANY FORM: {never}.\n" if never else "") + self.prefs.of()


def _said(facts, kind: str) -> str:
    return "; ".join(dict.fromkeys(fact.said for fact in facts if fact.kind == kind))
