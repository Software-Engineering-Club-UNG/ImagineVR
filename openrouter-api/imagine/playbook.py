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
             r"|(bring back|go back to|take me back to) (my|our|the (last|saved))\b"),
    # ("make it a race" or "turn this into a maze" is a new thing to do, and is not one of these)
    ("edit", r"(make|turn|paint|colou?r) (it|them|that|this|everything|the \w+)\b(?! (into|a|an)\b)"
             r"|(change|remove|hide|stop|get rid of|take away)\b"
             r"|(let|get) me (get )?out( of (the|this|that|my) \w+)?$|get out\b"
             r"|((a bit|a little|much) )?(faster|slower|bigger|smaller|brighter|darker|louder|quieter|higher|lower)\b"),
)
_PLAIN = tuple((what, re.compile(how)) for what, how in _PLAIN)
_POLITE = re.compile(r"^((please|ok|okay|hey|now|so|um|can you|could you|would you|i want to|i d like to) )+")


def intent(text: str) -> str:
    """"save", "help" or "edit" for a request that plainly is one, from its words; otherwise "build"."""
    said = _POLITE.sub("", " ".join(words(text or "")) + " ").strip()
    for what, how in _PLAIN:
        # a long or two-part sentence may well ask for something new after the small thing it opens with
        if how.match(said) and (what != "edit" or (len(said.split()) <= 8 and not {"and", "then"} & set(said.split()))):
            return what
    return "build"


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

    def nearest(self, text: str, most: int = 2) -> list[Example]:
        """The examples most like a request. None at all when nothing is like it: no example is better than a wrong one."""
        said = {_stem(w) for w in words(text or "")} - _ASKING
        if not said or most <= 0 or intent(text) != "build":
            return []
        scored = []
        for example in self.examples:
            score = 2.0 * len(said & example.words) + 1.0 * len(said & (example.ask_words - example.words))
            hits = said & (example.words | example.ask_words)
            if score >= 2.0 and not (len(hits) == 1 and hits <= _WEAK) and example.render():
                scored.append((score, example))
        scored.sort(key=lambda pair: -pair[0])
        return [example for _score, example in scored[:most]]

    def render(self, text: str, most: int = 2) -> str:
        found = self.nearest(text, most)
        return HEADING + "\n\n" + "\n\n".join(e.render() for e in found) if found else ""
