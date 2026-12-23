"""The rest of what they asked for, once they say that it is to come.

Four watering cans were asked for and two found room. When they say "add what is missing", what is missing is worked out anew from
the place as it is then (delivered.py), so that nothing old is put right: what has been moved, added or taken away since they were
told is as they left it. Then one writer is asked for that and nothing else, and what it writes is held to it (`Rest.allowed`): two
more cans, under ids of their own, and not a change to anything that stands. Nobody dresses the place or makes a game of it anew.

It is tried once. If that does not help either they are told why, and it is left at that. And it never begins by itself.
"""

from __future__ import annotations

import re
import time

from . import brief, delivered, which
from .delivered import Found, Item, Need, Wanted
from .waiting import spoken_of

MARK = "m"              # what an id begins with when the one it was given is taken (names.py)

_BRING = r"(?:add|put(?:\s+in)?|bring(?:\s+(?:me|in))?|give\s+me|place|spawn|build|make|create|get(?:\s+me)?|finish|complete|fix|try)"
_NUMBER = rf"(?P<number>\d{{1,3}}|{brief._ONES.replace(' ', '|')})"
_TAIL = r"(?:[\s,]+(?:please|now|then|too|also|as\s+well|again|there|here|for\s+me|instead))*\W*"
_MISSING = tuple(re.compile(rf"{brief._POLITE}{how}{_TAIL}", re.I) for how in (
    rf"{_BRING}\s+(?:in\s+)?(?:what(?:ever)?|all|everything)(?:\s+that)?(?:['’]?s|\s+is|\s+was)?\s+(?:still\s+)?missing",
    rf"{_BRING}\s+the\s+(?:{_NUMBER}\s+)?missing\s+(?P<what>{brief._PHRASE}|ones?)",
    rf"{_BRING}\s+the\s+(?:other|remaining)\s+(?:{_NUMBER}\s+)?(?P<what>{brief._PHRASE}|ones?)",
    rf"{_BRING}\s+the\s+(?:other|remaining|missing)\s+{_NUMBER}",
    rf"{_BRING}\s+the\s+rest\s+of\s+(?:the|my)\s+(?P<what>{brief._PHRASE})"))
# these mean it only when it is what they have just been offered
_YES = re.compile(rf"(?:(?:yes|yeah|yep|ok|okay|sure|please|alright|all\s+right)\W+)*(?:yes|yeah|yep|ok|okay|sure|please(?:\s+do)?|go\s+ahead|go\s+on|do\s+(?:it|that|so)|try(?:\s+(?:it|that))?(?:\s+(?:again|once\s+more))?"
                  rf"|(?:add|fix|finish|bring)\s+(?:it|that|them|him|her|those))(?:\s+(?:please|then|thanks|thank\s+you))?\W*", re.I)
_ANYTHING = brief._roots("one thing part piece item bit stuff rest")
_OF_THEM = frozenset(("op", "id", "name", "persona", "says", "voice", "label"))

ASK = """

ONLY WHAT IS MISSING. Of what they asked for, this is not there:
{missing}
Write that now, and nothing else: under new ids, near what it belongs to, where there is room for it. Everything that stands stays as
and where it is, for they may have moved it since: no line may change, take away or write again any of it, or the sky and the ground.
What you have made can be used again by its name; `make` none of it again. Then one short `say`."""


class Rest:
    """What a turn is to bring, and all that it may do."""

    def __init__(self, missing: list[tuple[Item, Found]], world, catalog):
        self.items = [item for item, _ in missing]
        self.found = [found for _, found in missing]
        self.catalog = catalog
        self.left = {one.need: max(one.need.least - one.have, 1) for one in self.found}
        self.made = {name for name in world.made if not (came := world.came.get(f"made:{name}")) or not came.missing}
        self.brought: set[str] = set()

    @property
    def about(self) -> str:
        """In words, for whoever chooses what the writer is told of the language."""
        return ", ".join(f"{one.need.what} {one.need.does}".strip() for one in self.found)

    def tell(self) -> str:
        return ASK.format(missing="\n".join(map(self._line, self.found)))

    def _line(self, one: Found) -> str:
        need, there = one.need, ", ".join(one.ids[:8])
        wants = {"ride": " that they can get on and drive (a vehicle or an animal of the CATALOG, or a `make` of kind `vehicle`)", "talk": " with a `persona`, to talk to"}.get(need.does, "")
        if need.does == "talk" and one.ids:
            return f"- {need.said}{wants}: give {one.ids[0]} a `name` and a `persona` with `modify`"
        if need.does == "ride" and one.ids:
            return f"- {need.said}{wants}: {there} cannot be driven, and stays"
        short = self.left[need]
        return (f"- {need.said}: {short} more{f', beside {there}' if one.have else ''}" if need.kind == "count" else f"- {need.said}{wants}") + (f" ({one.why})" if one.why else "")

    def makes_anew(self, name: str) -> bool:
        """Whether an asset is there to be used already."""
        return name in self.made

    def allowed(self, stmt: dict, world) -> dict | None:
        """The statement as far as it brings what is missing, or None when it does not. (An id that is taken has been given another by now: see names.py.)"""
        op, name = stmt["op"], stmt.get("id") or stmt.get("name") or ""
        if op in ("say", "think", "make"):
            return stmt
        if op == "ride":
            need = next((need for need in self.left if need.does == "ride" and self.left[need] > 0), None)
            if need is None or "ride" in world.globals or not stmt.get("asset") or stmt["asset"] == "none":
                return None
            self.left[need] = 0
            return stmt
        if op == "modify":
            silent = next((one.need for one in self.found if one.need.does == "talk" and name in one.ids and self.left[one.need] > 0), None)
            if silent and stmt.get("persona"):
                self.left[silent] = 0
                return {key: value for key, value in stmt.items() if key in _OF_THEM}
            return stmt if name in self.brought else None
        if op in ("spawn", "scatter", "give"):
            stmt = self._as_many(stmt, world)
            if stmt:
                self.brought.add(name)
            return stmt
        # a rule, a zone or a flame, if it is about what has just been brought
        return stmt if op in ("when", "zone", "fx", "joint") and self.brought & {*spoken_of(stmt)} else None

    def _as_many(self, stmt: dict, world) -> dict | None:
        need = next((need for need, left in self.left.items() if left > 0 and self._is(need, stmt, world)), None)
        if need is None:
            return None
        n = min(delivered.many(stmt), self.left[need])
        self.left[need] -= n
        if stmt["op"] == "scatter":
            return {**stmt, "count": n}
        return {**stmt, "repeat": n} if n > 1 else {key: value for key, value in stmt.items() if key not in ("repeat", "step", "ring")}

    def _is(self, need: Need, stmt: dict, world) -> bool:
        called = delivered.is_one(world, stmt["id"], stmt, need, self.catalog) is not False
        if need.does in ("ride", "talk") and not delivered.allows(world, stmt["id"], need.does, self.catalog, stmt):
            return False
        # (a trawler for a boat to drive, or Merlin for a wizard: nobody here would know the one for the other)
        return called or need.kind == "one" and (need.does == "ride" and stmt["asset"] in world.made or delivered.living(need, self.catalog) and delivered.anyone(world, stmt.get("asset"), self.catalog))


def _wanted(text: str, missing: list[tuple[Item, Found]]) -> list[tuple[Item, Found]] | None:
    """Which of what is missing they ask for; None when they speak of something else."""
    match = next(filter(None, (how.fullmatch(text.strip()) for how in _MISSING)), None)
    if match is None:
        return None
    said = match.groupdict()
    what = brief.noun_of(said["what"]) if said.get("what") and not brief._roots(said["what"]) <= _ANYTHING else ""
    found = [each for each in missing if not what or each[1].need.noun == what]
    number = said.get("number") and delivered._number(said["number"])
    if number and number != sum(max(one.need.least - one.have, 1) for _, one in found):
        return None         # "the other three doors" are three they have in mind, and not these
    return found if found or not what else None


def hears(wanted: Wanted, text: str, world, catalog) -> Rest | str | None:
    """What is to be brought now, if they ask for what is missing; or what they are told, when there is nothing to do; None for any other request."""
    offered, wanted.offered = wanted.offered, None
    just_now = offered is not None and time.monotonic() - offered <= which.SECONDS and _YES.fullmatch(text.strip())
    if not just_now and not any(how.fullmatch(text.strip()) for how in _MISSING):
        return None
    missing = wanted.missing(world, catalog)
    asked = missing if just_now else _wanted(text, missing)
    if asked is None:
        return None
    again = [each for each in asked if not each[0].tried]
    if again:
        return Rest(again, world, catalog)
    if asked:
        for item, _ in asked:
            item.left = True
        return delivered.no_help([one for _, one in asked])
    return "Nothing is missing any more, as far as I can tell." if any(item.told for item in wanted.items) else None
