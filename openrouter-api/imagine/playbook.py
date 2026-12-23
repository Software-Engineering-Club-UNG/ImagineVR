"""Worked examples: whole requests answered well, shown to the model when it is asked for something like them.

The headset has no bowling mode and no golf mode, and must not grow one. What makes a bowling
alley come out right is knowing the method (a slippery lane, heavy pins, a rule about what is
still standing), and that is knowledge the model can be shown at the moment it is needed. So it
is kept as data: one file per example in shared/playbook, each a header line and then the
statements. Only the two nearest to a request are ever shown, which is why an example of bowling
does not teach the model to reach for pins in a forest. (A kit in the first version did exactly that.)

    {"playbook":"ten-pin bowling","ask":"take me bowling","tags":["bowl","pins","lane","strike","alley"]}
    {"op":"think","text":"..."}
    ...
"""

from __future__ import annotations

import json
import logging
import re
from pathlib import Path

from . import config
from .catalog import _STOP, _stem, words

log = logging.getLogger("imagine.playbook")

MOST_CHARACTERS = 3400       # of one example's statements, as shown
# all an example can lose and still be a whole answer: nothing refers to these
_ORNAMENT = frozenset(("music", "ambience"))
HEADING = "WORKED EXAMPLES: requests like this one, answered well. Borrow the method, never the scene: build THEIR place."

# how a request is put ("let me...", "put me...") says nothing about what is asked for
_ASKING = _STOP | frozenset("let put out".split())
# tags that turn up in any request: one of these and nothing else is not reason enough to show a whole game
_WEAK = frozenset(_stem(w) for w in """air blow car choose code free green hidden how ice idea inside land lift lock map park
    pick ride ring room safe save shot show sky stick three time track works""".split())

# requests that are not for something new to do, so no example helps: (what, how it is put)
_PLAIN = (
    ("help", r"(help|help me)$|(what|how) (can|do|should) (i|you|we)\b|how does (this|that|it) work|what (is|was) (this|that)\b"),
    ("save", r"(save|load|reload|restore|delete|erase|forget) (this|that|it|my|our)\b(?!.* from\b)"
             r"|(save|load|reload|restore|delete|erase|forget) (the )?(world|place|scene|game|level)$"
             r"|(bring back|go back to|take me back to) (my|our|the (last|saved|deleted))\b|(rename|undelete)\b"),
    ("edit", r"(remove|hide|stop|get rid of|take away)\b"
             r"|(let|get) me (get )?out( of (the|this|that|my) \w+)?$|get out\b"
             r"|turn (on|off|up|down)\b"
             r"|((a bit|a little|much) )?(faster|slower|bigger|smaller|brighter|darker|louder|quieter|higher|lower)\b"),
)
_PLAIN = tuple((what, re.compile(how)) for what, how in _PLAIN)
_POLITE = re.compile(r"^((please|ok|okay|hey|now|so|um|can you|could you|would you|i want to|i d like to) )+")

# "make ..." may change what is there or ask for something new. These are new: into something, or the whole place a something
_BECOME = re.compile(r"(make|turn|change) (.* )?into\b"
                     r"|(make|turn) (it|this|that|everything|(this|the) (place|world|room|scene)) (a|an)\b(?! (bit|little|lot)\b)")
_ALTER = re.compile(r"(make|turn|paint|colou?r|change) (?P<what>.+)")
# what is said of a thing to change it, when it is the last thing said
_CHANGED = frozenset("""red orange yellow green blue purple pink black white brown grey gray gold golden silver
    big bigger small smaller tall taller short shorter long longer wide wider huge tiny giant
    faster slower brighter darker louder quieter higher lower harder easier heavier lighter closer farther further
    stronger weaker warmer colder deeper scarier on off up down night day dark bright sunny rainy snowy foggy invisible""".split())
_REFINE = re.compile(r',\s*"refine":\s*"(?:[^"\\]|\\.)*"')
_TRAILING = frozenset("please too again now instead for me".split())
# every scene has these, whatever else is in it
_ALWAYS_THERE = frozenset(_stem(w) for w in """sky sun moon stars clouds ground floor terrain grass water weather wind rain snow fog
    light lights lighting music sound colour color place world scene everything""".split())


def standing(world) -> set[str]:
    """The words for what is in a world: the ids, names and assets of its things, and of what it has made."""
    if world is None:
        return set()
    named = list(world.made) + [key.split(":", 1)[-1] for key in world.extras]
    for thing in list(world.things.values()) + [world.globals.get("ride", {})]:
        named += [str(thing.get(key) or "") for key in ("id", "name", "asset")]
    return {_stem(w) for name in named for w in words(name)}


def _alters(said: list[str], there: set[str]) -> bool:
    """Whether "make / turn / paint / change ..." is about changing something, not asking for something new."""
    found = _ALTER.match(" ".join(said))
    if not found or _BECOME.match(found.string):
        return False
    what = found.group("what").split()
    while len(what) > 1 and what[-1] in _TRAILING:
        what.pop()
    if what[0] in ("it", "them", "everything") or what[-1] in _CHANGED or {"more", "less"} & set(what):
        return True
    if what[0] in ("the", "this", "that", "these", "those", "my"):
        what = what[1:]
    # "the X" is a change only when there is an X already: the word it opens with, or the one the phrase is about
    phrase = []
    for word in what:
        if word in ("with", "in", "on", "of", "for", "at", "by"):
            break
        phrase.append(word)
    return any(_stem(word) in there | _ALWAYS_THERE for word in phrase[:1] + phrase[-1:])


def intent(text: str, world=None) -> str:
    """"save", "help" or "edit" for a request that plainly is one, from its words and what is there; otherwise "build"."""
    said = _POLITE.sub("", " ".join(words(text or "")) + " ").split()
    # a long or two-part sentence may well ask for something new after the small thing it opens with
    small = len(said) <= 8 and not {"and", "then"} & set(said)
    for what, how in _PLAIN:
        if how.match(" ".join(said)) and (what != "edit" or small):
            return what
    return "edit" if small and _alters(said, standing(world)) else "build"


# a question about playing what is there, and not a request that is put as one ("can you...", "what about a dragon")
_QUESTION = re.compile(r"(help|help me|hint|clue)$|(give me |i need )(a |some |another )?(hint|help|clue)\b"
                       r"|((can you )?(tell|show) me |explain )?how (do|does|can|should|would|to|many|much|long|far)\b"
                       r"|((can you )?tell me )?what (can|do|does|should|must|am) (i|we|it|this|that|the)\b"
                       r"|((can you )?tell me )?what (is|s|are|was|were) (my|our|the|this|that|these|those|left|next)\b"
                       r"|((can you )?tell me )?who (is|s|are)\b")
_WHERE = re.compile(r"((can you )?tell me )?where (is|s|are|do|can|should)\b")
# with one of these at the start of any part of it, it asks for something to be done as well
_ORDER = re.compile(r"(please |just |now |also |then |can you |could you |would you |let s )*(add|build|bring|change|clear|close|create|delete|do|get rid|give|load|lock|make"
                    r"|move|open|paint|place|put|remove|replace|reset|restart|save|set|spawn|start|stop|take|teleport|turn|undo|unlock)\b")


def only_asks(text: str, world=None) -> bool:
    """
    Whether they want to be told something and nothing done. When it is not plain it is not so: an answer in place of what
    they asked for is worse than an answer from someone who could also have built.
    """
    asked = False
    for part in re.split(r"[.!?;,:\n]+|\b(?:and|then|but|so|or)\b", (text or "").lower()):
        said = " ".join(words(part))
        plain = re.sub(r"^((ok|okay|hey|please|um|well|now) )+", "", said + " ").strip()
        if not plain:
            continue
        # where a thing is can be told only of one that is there: of another it means "I don't see it"
        if _QUESTION.match(plain) or _WHERE.match(plain) and {_stem(w) for w in plain.split()} & standing(world):
            asked = True
        elif _ORDER.match(plain) or not asked:
            return False
        if re.search(r"\bfor me$", plain):
            return False
    return asked


class Example:
    def __init__(self, title: str, ask: str, tags: list[str], lines: list[str]):
        self.title = title
        self.ask = ask
        self.tags = tags
        self.lines = lines
        self.words = {_stem(w) for t in tags for w in words(t)}
        self.ask_words = {_stem(w) for w in words(ask) + words(title)} - _ASKING

    def render(self) -> str:
        """
        The whole of it, or nothing: an example cut short teaches a game with no way to end, or a rule
        about a thing that was never made. One too long goes without its ornaments, and if that is not
        enough it is not shown.
        """
        shown = "\n".join(self.lines)
        if len(shown) > MOST_CHARACTERS:
            shown = "\n".join(line for line in self.lines if _op(line) not in _ORNAMENT)
        return f'User says: "{self.ask}"\n{shown}' if len(shown) <= MOST_CHARACTERS else ""


def _op(line: str) -> str:
    try:
        return str(json.loads(line).get("op", ""))
    except (AttributeError, json.JSONDecodeError):
        return ""


class Playbook:
    def __init__(self, examples: list[Example] | None = None):
        self.examples = examples or []

    @classmethod
    def load(cls, folder: Path) -> "Playbook":
        examples = []
        if folder.is_dir():
            for path in sorted(folder.glob("*.ndjson")):
                lines = [line.strip() for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]
                try:
                    head = json.loads(lines[0])
                    title, ask, tags = str(head["playbook"]), str(head["ask"]), [str(t) for t in head["tags"]]
                except (IndexError, KeyError, TypeError, json.JSONDecodeError):
                    log.warning("playbook example %s has no header line, skipped", path.name)
                    continue
                example = Example(title, ask, tags, lines[1:])
                if not example.render():
                    log.warning("playbook example %s is over %d characters and is never shown", path.name, MOST_CHARACTERS)
                    continue
                examples.append(example)
        return cls(examples)

    def nearest(self, text: str, most: int = 2, world=None) -> list[Example]:
        """The examples most like a request. None at all when nothing is like it: no example is better than a wrong one."""
        said = {_stem(w) for w in words(text or "")} - _ASKING
        if not said or most <= 0 or intent(text, world) != "build":
            return []
        scored = []
        for example in self.examples:
            score = 2.0 * len(said & example.words) + 1.0 * len(said & (example.ask_words - example.words))
            hits = said & (example.words | example.ask_words)
            if score >= 2.0 and not (len(hits) == 1 and hits <= _WEAK) and example.render():
                scored.append((score, example))
        scored.sort(key=lambda pair: -pair[0])
        return [example for _score, example in scored[:most]]

    def render(self, text: str, most: int = 2, world=None) -> str:
        found = self.nearest(text, most, world)
        shown = HEADING + "\n\n" + "\n\n".join(e.render() for e in found) if found else ""
        return shown if config.DEPTH else _REFINE.sub("", shown)        # with no modellers, no example asks for one
