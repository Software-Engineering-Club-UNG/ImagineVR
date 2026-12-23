"""The rest of what they asked for, once they say that it is to come.

Four watering cans were asked for and two found room. When they say "add what is missing", what is missing is worked out anew from
the place as it is then (delivered.py), so that nothing old is put right: what has been moved, added or taken away since they were
told is as they left it. Then one writer is asked for that and nothing else, and what it writes is held to it (`Rest.allowed`): two
more cans, under ids of their own, and not a change to anything that stands. Nobody dresses the place or makes a game of it anew.

It is tried once. If that does not help either they are told why, and it is left at that.

A request that was cut short is gone on with in the same way (`Onward`), when they say "continue": what was done and what was not is
known from when it was cut short (parts.py), and all that stands, or that they took away since, is left as it is.

Neither ever begins by itself.
"""

from __future__ import annotations

import re
import time
from typing import NamedTuple

from . import brief, delivered, feedback, parts, which
from .delivered import Found, Item, Need, Wanted
from .names import Names, Writer
from .waiting import spoken_of

MARK = "m"              # what an id begins with when the one it was given is taken (names.py)

_WELL = re.compile(r"^(?:(?:ok|okay|yes|yeah|yep|sure|alright|all\s+right|please|hey|now|so|and)\W+)+", re.I)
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
_ONWARD = r"(?:continue|carry\s+on|go\s+on|keep\s+going|resume|proceed)"
_ON = re.compile(rf"{brief._POLITE}(?:(?:continue|resume)|(?:{_ONWARD}|keep(?:\s+on)?)\s+building|{_ONWARD}\s+(?:(?:with|on)\s+)?(?:it|that|this|(?:the|that|this)\s+(?:rest(?:\s+of\s+it)?|build|building|job|work)|where\s+you\s+(?:left\s+off|stopped)"
                 rf"|what\s+you\s+(?:started|were\s+(?:doing|building|making)))|(?:finish|complete|build|make|add|do|bring)\s+(?:the\s+rest(?:\s+of\s+it)?|what\s+you\s+(?:started|were\s+(?:doing|building|making)))|finish\s+building(?:\s+it)?){_TAIL}", re.I)
# these, too, mean other things when they have asked for something else since
_ON_NOW = re.compile(rf"{brief._POLITE}(?:{_ONWARD}|finish(?:\s+(?:it|that|this|up))?|don['’]?t\s+stop){_TAIL}", re.I)
_ON_WITH = re.compile(rf"{brief._POLITE}(?:{_ONWARD}\s+with|finish|complete)\s+(?P<what>the\s+{brief._PHRASE}(?:(?:\s*,|\s*,?\s+and)\s+(?:the\s+)?{brief._PHRASE})*){_TAIL}", re.I)
_ANYTHING = brief._roots("one thing part piece item bit stuff rest")
_OF_THEM = frozenset(("op", "id", "name", "persona", "says", "voice", "label"))

STAYS = """Everything that stands stays as
and where it is, for they may have moved it since: no line may change, take away or write again any of it, or the sky and the ground.
What you have made can be used again by its name; `make` none of it again. Then one short `say`."""
ASK = """

ONLY WHAT IS MISSING. Of what they asked for, this is not there:
{missing}
Write that now, and nothing else: under new ids, near what it belongs to, where there is room for it. """ + STAYS
GO_ON = """

GO ON WITH WHAT WAS CUT SHORT. They had asked for this, and only a part of it was built:
"{text}"
{state}
Write now what is still to come, and nothing else, under new ids and where there is room for it. """ + STAYS


class Rest:
    """What a turn is to bring, and all that it may do."""

    build: parts.Build | None = None        # the request it goes on with, if it does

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

    def begins(self) -> None:
        for item in self.items:
            item.tried = True

    def writer(self, names: Names) -> Writer:
        """It brings things and takes no other's place, whatever it calls them."""
        return Writer(names, MARK)

    def finish(self, changed: bool) -> None:
        """The turn has come to its end."""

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


class Again(NamedTuple):
    """Nothing at all had come of it: then it is asked for as it was the first time."""
    text: str


class Onward(Rest):
    """To go on with what was cut short: all of what is still to come of it, or only the parts they name."""

    def __init__(self, build: parts.Build, only: frozenset[str], world, catalog):
        super().__init__([], world, catalog)
        self.build, self.only = build, only
        self.stood = feedback.standing(world)
        self.there = {key: thing.get("asset") or "" for key, thing in world.things.items()}
        self.gone = {key: asset for key, asset in build.had.items() if key not in world.things or (came := world.came.get(f"thing:{key}")) and came.did == "gone"}
        self.coming = [part for part in build.open if not only or part.noun in only]
        self.begun = {part.noun: [key for key, thing in world.things.items() if build.of(key, f"{thing.get('asset')} {thing.get('name') or ''}") == part] for part in self.coming}

    @property
    def about(self) -> str:
        return self.build.text

    def tell(self) -> str:
        lines = [f"- There, and done: {part.said}." for part in self.build.parts if part not in self.coming and part.noun in self.build.closed]
        lines += [f"- Still to come: {part.said} (ids that begin with `{part.word}_`)" + (f", of which there is {', '.join(self.begun[part.noun][:8])} so far." if self.begun[part.noun] else ".") for part in self.coming]
        if not lines:
            lines.append("- What there is of it you see above. If nothing of it is wanting, write what makes it finer: what belongs beside it, and the rules of the game if it is one.")
        if self.gone:
            lines.append(f"- They took away {', '.join(list(self.gone)[:12])}: that is not to come back, under any id.")
        return GO_ON.format(text=self.build.text[:parts.LETTERS], state="\n".join(lines))

    def begins(self) -> None:
        self.build.begins()

    def writer(self, names: Names) -> Writer:
        """It goes on with the names there are, `orchard_5` after `orchard_4`: only an id that is taken is given another."""
        writer = Writer(names, MARK)
        names.words = dict.fromkeys(names.words, writer)
        writer.taken |= names.given
        return writer

    def finish(self, changed: bool) -> None:
        if changed:
            self.build.finish(self.only)
        else:       # not a line of it was written: it is as open as it was, and they know that
            self.build.settled = self.build.told = True

    def allowed(self, stmt: dict, world) -> dict | None:
        op, name, key = stmt["op"], stmt.get("id") or stmt.get("name") or "", feedback.key_of(stmt)
        if op in ("say", "think", "make"):
            return stmt
        if key is None:
            return stmt if op == "modify" and name in self.brought else None
        if op in ("spawn", "scatter", "give"):
            said, asset = parts.plain(name), stmt.get("asset") or ""
            if any(self.there.get(other) == asset or self.gone.get(other) == asset for other in {name, said}):
                return None     # written once more, or brought back
            part = self.build.of(name)
            if part and part not in self.coming:
                return None     # that part is done
            self.brought.add(name)
        elif (key in self.build.wrote if key in feedback.SINGLE and not self.build.parts else key in self.stood) or f"{key.partition(':')[0]}:{parts.plain(name)}" in self.stood:
            return None
        return stmt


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


def _onward(build: parts.Build, text: str, recent: bool) -> frozenset[str] | None:
    """The parts they want to go on with (none by name: all of it), or None when they speak of something else."""
    named = _ON_WITH.fullmatch(text)
    if named:
        nouns = frozenset(brief.noun_of(what) for what in re.split(r"\s*,\s*(?:and\s+)?|\s+and\s+", named["what"]))
        if nouns <= {part.noun for part in build.open}:
            return nouns
    vague = next(filter(None, (how.fullmatch(text) for how in _MISSING)), None)
    vague = vague and not vague.groupdict().get("number") and brief._roots(vague.groupdict().get("what") or "") <= _ANYTHING
    return frozenset() if _ON.fullmatch(text) or vague or _ON_NOW.fullmatch(text) and (recent or not build.since) or (_YES.fullmatch(text) or not text) and recent else None


def hears(wanted: Wanted, text: str, world, catalog) -> Rest | Again | str | None:
    """What is to be brought now, if they ask for what is missing or still to come; or what they are told, when there is nothing to do; None for any other request."""
    offered, wanted.offered = wanted.offered, None
    text = text.strip()
    recent = offered is not None and time.monotonic() - offered <= which.SECONDS
    just_now = recent and _YES.fullmatch(text)
    said = _WELL.sub("", text)
    build = wanted.builds[-1] if wanted.builds else None
    if build and build.settled and not (build.small and (build.wrote or build.since)):
        only = _onward(build, said, recent)
        if only is not None:
            build.over = not build.wrote
            return Onward(build, only, world, catalog) if build.wrote else Again(build.text)
    if not just_now and not any(how.fullmatch(said) for how in _MISSING):
        return None
    missing = wanted.missing(world, catalog)
    asked = missing if just_now else _wanted(said, missing)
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
