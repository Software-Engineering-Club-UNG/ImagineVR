"""Things that are to stay as they are until the user says otherwise.

"Lock the clock tower" sets `locked` on the statement that put it there, with a `modify` that only this module writes. So the
headset has it in its saves and tells a server that has forgotten the place, an older one of either goes on as if it said
nothing, and no model can lock or unlock anything: the checker lets no `locked` through.

What holds it is `Locks.within`, asked of each statement before it stands, whoever wrote it, as `Area.within` is: a change to
several things is made to those that are not locked, and what would take a locked one away with all the rest (a `clear`, another
interior) ends what is built in this turn. The headset holds it too (Locks.cs), for a server that knows nothing of locks. The
rules of the game do as they always did, and so do loading, undoing and starting over, which are the user's own.

Only a request that begins with it, of something that stands here, is taken for this. "Lock the door", "unlock the chest" and
"lock the dragon in the castle" are the game's; "lock the chest as it is" is not.
"""

from __future__ import annotations

import re
from typing import NamedTuple

from . import brief, exact, joints, which
from .area import made_of
from .catalog import words

CAPABILITY = "locks-v1"

# what has a lock of its own, or is locked on to
_GAMES = brief._roots("""door doors doorway gate gates gateway hatch window chest safe vault box crate drawer cabinet cupboard wardrobe locker cage cell
    prison jail padlock lock trunk treasure drawbridge portal car truck van bus vehicle bike phone computer terminal target aim camera screen wheel brake""")
_OWN = r"(?:(?:both|all|each|every)(?:\s+(?:one\s+)?of)?(?:\s+(?:the|my|our|these|those))?|the|my|our|this|that|these|those)"
_WHAT = rf"(?:(?P<which>{_OWN})\s+)?(?P<what>{brief._PHRASE}(?:\s+\d+)?)"
_FIRM = r"(?:\s+(?:(?P<firm>as\s+(?:it\s+is|they\s+are)|in\s+place|(?:against|for|from)\s+(?:any\s+|more\s+|further\s+|all\s+)*(?:changes?|edits?|editing|changing|being\s+changed))|now|please|too|again))*"
_START = re.compile(rf"^\s*{brief._POLITE}(?P<act>lock|unlock)\s+{_WHAT}", re.I)
_MORE = re.compile(rf"\s*(?:,|,?\s*\band)\s+{_WHAT}(?={_FIRM}\s*(?:$|[.!?,]|\band\b))", re.I)
_END = re.compile(rf"{_FIRM}\s*(?:(?P<over>[.!?]*\s*$)|(?:,|[.!;]|,?\s*\b(?:and|then)\b))", re.I)
_IT = re.compile(rf"^\s*{brief._POLITE}unlock\s+(?:it|that|this|them|those|these){_FIRM}[\s.!?]*$", re.I)
_THANKS = re.compile(r"[\s,]*\b(?:please|now|thanks|thank\s+you)[\s.!?]*$", re.I)
_EVERY = frozenset(("everything", "all"))
_SEVERAL = re.compile(r"both|all|each|every|these|those", re.I)


def family(name: str) -> str:
    """What a thing is a piece of, or itself: `castle` for `castle.flag`."""
    return name.split(".", 1)[0]


class Locks:
    """What a turn may not change (see area.py for the other such limit)."""

    def __init__(self, world, done: str = ""):
        self.world = world
        self.done = done                    # what they had locked or unlocked with the first words of this request
        self.left: dict[str, None] = {}     # what they asked to have changed and is locked
        self.over = False                   # it would have gone with all the rest: nothing more is built in this turn

    def held(self) -> list[str]:
        """What is locked here, by the names of whole things."""
        return list(dict.fromkeys(family(key) for key, thing in self.world.things.items() if thing.get("locked")))

    def within(self, stmt: dict, asked: bool = False, trial: bool = False) -> list[dict]:
        """As much of a repaired statement as is about nothing that is locked. What is left out of what they `asked` for is remembered, to be told."""
        held = self.held()
        if not held or self.over:
            return [stmt] if not held else []
        done, left = self._judged(stmt, frozenset(held))
        if asked or self.over:
            self.left.update(dict.fromkeys(left))
        return done

    def _judged(self, stmt: dict, held: frozenset) -> tuple[list[dict], list[str]]:
        op, world = stmt["op"], self.world
        name = stmt.get("id") or stmt.get("name") or ""
        if op in ("spawn", "scatter", "give"):
            return ([], [family(name)]) if family(name) in held else ([stmt], [])
        if op in ("clear", "structure") or op == "remove" and world.structure and world.structure["id"] == name:
            goes = list(dict.fromkeys(family(key) for key, thing in world.things.items() if family(key) in held and (op == "clear" or thing.get("room"))))
            self.over = bool(goes)
            return ([], goes) if goes else ([stmt], [])
        if op == "make":
            kinds = made_of(world, name)
            left = [family(key) for key, thing in world.things.items() if thing.get("asset") in kinds and family(key) in held]
            return ([], left) if left else ([stmt], [])
        if op == "arrange":
            free = [key for key in stmt["ids"] if family(key) not in held]
            left = [family(key) for key in stmt["ids"] if family(key) in held]
            return ([stmt] if not left else [{**stmt, "ids": free}] if len(free) > 2 else []), left
        if op == "joint":
            left = [family(end) for end in joints.ends(stmt) if family(end) in held]
            return ([], left) if left else ([stmt], [])
        if op not in ("modify", "remove") or op == "modify" and name == "ride" or op == "remove" and name not in world.things and _of_the_game(world, name):
            return [stmt], []
        found = world.targets(name)
        left = [family(key) for key in found if family(key) in held]
        if not left:
            return [stmt], []
        free = [key for key in found if family(key) not in held]
        # (what is said of a thing is said of its pieces, and not to be said twice)
        return [{**stmt, "id": key} for key in free if not any(key.startswith(other + ".") for other in free)], left

    def tell(self, frame=None) -> str:
        """What each writer is told."""
        held = self.held()
        if not held:
            return f"\n\n({self.done} Do the rest of what they say.)" if self.done else ""
        return (f"\n\nLOCKED BY THEM: {', '.join(held[:40])}. {self.done + ' ' if self.done else ''}These stay exactly as they are. A line that would change, replace, move or remove one, or write the `make` it is made by anew, "
                "is not played, and after a `clear` or another `structure` that would take one away nothing is. To give others of its kind another look, `make` that under a new name and `spawn` those again with it. "
                "Build beside them as you like. Only they can unlock one, by saying so; if this asks to change one, the `say` tells them that.")

    def told(self) -> str:
        """What they are told of what was left as it was, or "" when nothing was."""
        if not self.left:
            return ""
        many, how = len(self.left) > 1, f'"{_unlocking(list(self.left))}"'
        them = _listed(self.left)
        if self.over:
            return f"{them[0].upper() + them[1:]} {'are' if many else 'is'} locked, and this would have taken {'them' if many else 'it'} away, so I went no further. Say {how} first, and ask again."
        return f"{them[0].upper() + them[1:]} {'are' if many else 'is'} locked, so I left {'them as they were' if many else 'it as it was'}. Say {how} to change {'them' if many else 'it'}."


def _the(name: str) -> str:
    plain = exact.plain(name)
    return plain if plain[-1:].isdigit() else "the " + plain        # "tower 2"


def _of_the_game(world, name: str) -> bool:
    return name in world.rules or any(key.split(":", 1)[1] == name for key in world.extras)


def _listed(names) -> str:
    said = [_the(name) for name in names][:5]
    more = len(names) - len(said)
    said += [f"{more} more"] if more > 0 else []
    return ", ".join(said[:-1]) + " and " + said[-1] if len(said) > 1 else said[0]


def _unlocking(names: list[str]) -> str:
    if len(names) > 1:
        return "unlock everything"
    return f"unlock {_the(names[0])}" + (" for changes" if _the_games(exact.plain(names[0])) else "")


def _the_games(what: str) -> bool:
    return brief.noun_of(what) in _GAMES


# ---------------------------------------------------------------------------- what they say

class Step(NamedTuple):
    """What comes of a request that begins with locking or unlocking something."""
    ids: tuple[str, ...] = ()       # what is locked, or is no longer, by the names of whole things
    lock: bool = True
    say: str = ""                   # what they are told, when that is all they ask for
    done: str = ""                  # and what the model is told, when it is not

    def statements(self) -> list[dict]:
        return [{"op": "modify", "id": key, "locked": self.lock or None} for key in self.ids]


def _named(world, checker, own: str, what: str, among: list[str]) -> tuple[list[str], bool]:
    """The whole things that these words could be said of, and whether they are said of all of those: else it is one of them, and it cannot be told which."""
    name, noun = "_".join(words(what)), brief.noun_of(what)
    # castle_wall and castle_gate are the castle, but tower_2 and tower_left are other towers
    parts = [key for key in among if key == name or key.startswith(name + "_") and which._head(key) != noun]
    if parts:
        return parts, True
    said, found = brief._roots(what), []
    for key in among:
        thing = world.things.get(key) or next(thing for piece, thing in world.things.items() if family(piece) == key)
        called = [str(value) for value in (key, thing.get("asset"), thing.get("name"), thing.get("label")) if value and len(words(str(value))) <= 5]
        if noun in map(which._head, called) and said <= brief._roots(" ".join(called)):
            found.append(key)
    if len(found) > 1 and own.lower() in ("this", "that"):
        seen = which._seen(tuple(option for option in which._options(world, checker, what) or () if option.id in found))
        found = [key for key in found if key in seen] or found
    return found, len(found) < 2 or bool(_SEVERAL.match(own) or brief._about(what, several=True))


def read(text: str, checker) -> Step | None:
    """What a request that begins with "lock ..." or "unlock ..." comes to, or None for one that is not about this."""
    world, text = checker.world, _THANKS.sub("", brief.unquoted(text))
    if brief.LATER.search(text):
        return None
    every = list(dict.fromkeys(family(key) for key, thing in world.things.items() if thing["op"] != "give"))
    held = Locks(world).held()
    if _IT.match(text) and len(held) == 1:
        return _done(held, held, held, False)
    match = _START.match(text)
    if match is None:
        return None
    lock, items = match["act"].lower() == "lock", [match]
    while more := _MORE.match(text, items[-1].end()):
        items.append(more)
    end = _END.match(text, items[-1].end())
    if end is None:
        return None
    ids: list[str] = []
    called: list[str] = []
    for item in items:
        own, what = item["which"] or "", re.sub(r"\s+down$", "", item["what"].lower())
        among = every if lock else held
        if what in _EVERY:
            found, sure = among, True
        elif _the_games(what) and not end["firm"]:
            return None
        else:
            found, sure = _named(world, checker, own, what, among)
        if not found:
            return None
        if not sure:
            return Step(say=f"That could be {' or '.join(map(_the, found[:5]))}, so I {'' if lock else 'un'}locked none of them. Say which one.")
        ids += [key for key in found if key not in ids]
        called += [what] if len(found) > 1 and what not in _EVERY and not _SEVERAL.match(own) and not brief._about(what, several=True) else found
    # what they called it does to unlock it, but for "that one", which is another by then
    theirs = _unlocking(called) if any((item["which"] or "").lower() in ("this", "that", "these", "those") for item in items) else ""
    name = re.sub(r"\s+down$", "", text[match.end("act"):items[-1].end()].strip(), flags=re.I)
    return _done(ids, called, held, lock, theirs or f"unlock {name}" + (" for changes" if end["firm"] and any(map(_the_games, called)) else ""), end["over"] is not None)


def _done(ids: list[str], called: list[str], held: list[str], lock: bool, how: str = "", over: bool = True) -> Step:
    """`called`: what they call it all, where that is one name for several things. `how`: what unlocks it."""
    new = tuple(key for key in ids if (key in held) != lock)
    them, many = _listed(called), len(called) > 1
    if not over:
        return Step(new, lock, done=f"What they say of {'locking' if lock else 'unlocking'} is done already, with {them}.")
    said = them[0].upper() + them[1:]
    if not lock:
        return Step(new, lock, f"{said} {'are' if many else 'is'} unlocked, and can be changed again.")
    if not new:
        return Step(new, lock, f"{said} {'are' if many else 'is'} locked already.")
    return Step(new, lock, f"{said} {'are' if many else 'is'} locked. I'll leave {'them' if many else 'it'} exactly as {'they are' if many else 'it is'} until you say \"{how}\".")
