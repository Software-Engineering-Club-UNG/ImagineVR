"""Undo and redo, asked for in words.

The headset keeps the places to go back to (Saves.Undo.cs) and needs nobody for it: it has buttons for this. Said aloud it
comes through here, where it is told from a request to build, and is sent back as one `history` statement. No model is asked,
and nothing here changes: the headset tells what place it is in once it is there (`/v1/session/restore`).

Only a request that is this and nothing else is taken for it. "Undo that and make it night", "undo the last tower" and "redo
the roof in red" go on as they came. And "redo that" means this only when something has been undone, which the headset says
with each request (`X-History`: how many changes can be undone, and how many redone); else it is a wish to have it done anew.
"""

from __future__ import annotations

import re
from typing import NamedTuple

from . import brief

ALL = 99        # more than any headset keeps

_ONES = {word: n for n, word in enumerate(brief._ONES.split()[:19], 2)} | {"one": 1, "couple of": 2}
_N = rf"(?:\d{{1,2}}|{'|'.join(_ONES)})"
_POLITE = re.compile(r"^(?:(?:please|ok|okay|hey|now|so|um|uh|oh|no|oops|whoops|wait|actually|sorry|never ?mind|just|can you|could you|would you|will you|let s|i want to|i d like to|i would like to) )+")
_AFTER = re.compile(r"(?: (?:please|now|thanks|thank you|for me|again))+$")
_THING = r"(?:changes?|edits?|things?|steps?|ones?|builds?|requests?|actions?|modifications?)"
_DONE = r"(?: (?:that )?(?:you|i|we)(?: ve| have)?(?: just)? (?:did|done|made|built|changed|added|asked(?: for)?|said))?"
_LAST = rf"(?:(?:the|my|your|our|those|these) )?(?:very )?(?:last|latest|previous|most recent) (?:(?:a )?{_N} )?{_THING}{_DONE}|(?:(?:the|my|your|our) )?(?:last|previous) (?:a )?{_N}{_DONE}"
_COUNTED = rf"(?:the )?(?:a )?{_N}(?: {_THING})?|{_N} times|(?:that |it )?twice"
_EVERY = r"(?:everything|all(?: of (?:it|that|them))?|all (?:of )?(?:the|my|your|our|those|these) (?:changes|edits|things)|every (?:change|edit))" + _DONE
_WHAT = rf"(?: (?:that|it|this|{_LAST}|{_COUNTED}|{_EVERY}|what (?:you|i|we)(?: ve| have)?(?: just)? (?:did|done|made|built|changed)))"
_UNDO = re.compile(rf"(?:undo|revert|roll back|unmake){_WHAT}")
_REDO = re.compile(rf"redo{_WHAT}|bring back (?:what|the (?:last )?{_THING}|everything) (?:that )?(?:you|i|we|was|were)(?: ve| have)?(?: just)? (?:undid|undone)")
_ALL, _NUMBER = re.compile(r"\b(?:everything|all|every)\b"), re.compile(rf"\b(?:{_N}|twice)\b")
_BACK = re.compile(r"undo (?:the|that|this|my|your)(?: last)? undo(?:ing)?")
_BARE = re.compile(r"(undo|redo)(?: \1)*")


class Kept(NamedTuple):
    """How many changes the headset can undo and redo."""
    undo: int
    redo: int


def kept(header: str | None) -> Kept | None:
    """`X-History`, or None for a headset that does not know the statement."""
    said = re.fullmatch(r"\s*(\d{1,3})\s*,\s*(\d{1,3})\s*", header or "")
    return Kept(int(said[1]), int(said[2])) if said else None


def read(text: str, there: Kept | None) -> dict | None:
    """The statement for a request that is only to undo or redo something, or None."""
    if there is None:
        return None
    said = " ".join(re.sub(r"[^a-z0-9]+", " ", (text or "").lower()).split())
    said = _AFTER.sub("", _POLITE.sub("", said + " ").strip())
    if _BACK.fullmatch(said):
        return _step("redo", 1)
    if bare := _BARE.fullmatch(said):
        act, steps = bare[1], len(said.split())
    elif found := _UNDO.fullmatch(said):
        act, steps = "undo", _many(found)
    elif found := _REDO.fullmatch(said):
        act, steps = "redo", _many(found)
    else:
        return None
    if act == "redo" and not there.redo:
        return None
    return _step(act, steps)


def _step(act: str, steps: int) -> dict | None:
    return {"op": "history", "act": act, **({"steps": steps} if steps > 1 else {})} if steps else None


def _many(found: re.Match) -> int:
    if _ALL.search(found[0]):
        return ALL
    word = _NUMBER.search(found[0])
    return 1 if word is None else 2 if word[0] == "twice" else int(word[0]) if word[0].isdigit() else _ONES[word[0]]
