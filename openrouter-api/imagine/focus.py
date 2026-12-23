"""What one call is shown of a world too big to show whole.

A world that fits is shown as it always was, every statement of it. When it does not fit, what bears most on the request
is shown word for word and the rest is summed up by kind, place and id: each thing still has its name, so it can be
changed or spoken of. This only ever reads the world, and takes it as it is: a saved place may hold statements no checker
would have let through. What is left out of one prompt is still there, for the checker, for the headset and for the next
prompt that asks after it.

What matters is worked out as a distance, the least first. It starts from what the request names and what stands round
that, then from what is held and near, what was changed lately, and what the game is about now; and it goes on from each
to what it speaks of (a rule to its door) and what speaks of it (a key to its rule), one step further each time. What is
said of many at once is said of each of them less: "the key" is one thing, "the houses" is a crowd, which its summary
covers and a `modify` reaches by name.
"""

from __future__ import annotations

import heapq
import math
import re
from collections import defaultdict
from typing import Iterable, NamedTuple

from . import names
from .catalog import _STOP, _stem, words
from .fix import num

HEAD = ("(There is more here than can be shown. What is above bears most on this request and is word for word; what follows is "
        "there too, summed up. Change or remove it by its id as usual, and do not build it again.)")
SUMMARY = 0.2               # the share of the room that is kept for the rest, summed up
ROOM_FOR_MORE = 40          # letters kept for "(and 120 more)"

# where each kind of reason starts, in steps
NAMED, NEW, ROUND_IT, LAST_TIME, HELD, NEAR, LATELY, GAME = 0.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 6.0
_OTHERWISE = {"road": 6.0, "scatter": 7.0, "var": 8.0, "when": 8.0, "stage": 9.0, "made": 9.0, "sound": 9.0}
FAR = 30.0
METRES = 8.0                # to a step
_PROSE = frozenset(("op", "text", "name", "label", "sign", "persona", "says", "goal", "image", "event", "act"))
_NAME = re.compile(r"[a-z_][a-z0-9_]*")
_NUMBERED = re.compile(r"(.*?)(0|[1-9]\d*)")
_ROOM = re.compile(r"\broom (\w+)")


class View(NamedTuple):
    text: str
    shown: int              # statements shown word for word
    of: int                 # and how many there are
    over: int = 0           # letters more than there was room for
    missed: tuple = ()      # what the request named that there was no room to show


class Look:
    """What a call needs of the world, and how many letters there are to say it in. `view` is what came of it."""

    def __init__(self, most: int, said: str, before: str = "", lately: Iterable[str] = ()):
        self.most = most                # letters for all that the call is told but its instructions; 0 for no limit
        self.said = said                # what was asked now, and the time before
        self.before = before
        self.lately = frozenset(lately)     # the names of what this very turn has made or changed
        self.view: View | None = None

    def at(self, world, frame, user_state: str, play_state: str, beside: int) -> str:
        """The world as this call is shown it, `beside` everything else it is told."""
        room = max(self.most - beside, 0) if self.most else None
        self.view = view(world, room, frame, user_state, play_state, self)
        return self.view.text


def view(world, room: int | None, frame=None, user_state: str = "", play_state: str = "", look: Look | None = None) -> View:
    entries = world.entries(frame)
    of = sum(bool(key) for key, _, _ in entries)
    whole = world.page([line for _, _, line in entries], user_state, play_state)
    if room is None or len(whole) <= room or not of:
        return View(whole, of, of, max(len(whole) - room, 0) if room is not None else 0)
    always = [line for key, _, line in entries if not key]
    left = room - len(world.page([*always, HEAD], user_state, play_state)) - 1
    kept_back = max(int(left * SUMMARY), ROOM_FOR_MORE)
    steps, wanted = _steps(world, entries, user_state, play_state, look or Look(0, ""))
    ranked = sorted((e for e in entries if e[0]), key=lambda e: steps[e[0]])      # those as near as each other stay in the order they were built
    chosen: set[str] = set()
    left -= kept_back
    for key, _, line in ranked:
        if len(line) < left:
            chosen.add(key)
            left -= len(line) + 1
    rest = _summed([e for e in ranked if e[0] not in chosen], left + kept_back, {key for key, came in world.came.items() if came.missing})
    text = world.page([line for key, _, line in entries if not key or key in chosen] + [HEAD, *rest], user_state, play_state)
    return View(text, len(chosen), of, max(len(text) - room, 0), tuple(sorted(k.split(":", 1)[1] for k in wanted - chosen)))


# ---------------------------------------------------------------------------- what matters

def _terms(text: str) -> list[str]:
    """The names that might be in what somebody said: each word, and two or three together."""
    said = words(text)
    single = [w for w in said if w not in _STOP and len(w) > 2]
    return list(dict.fromkeys(single + ["_".join(said[i:i + n]) for n in (2, 3) for i in range(len(said) - n + 1)]))


def _spoken_of(stmt: dict) -> tuple[set[str], set[str]]:
    """Every word of a statement that could be a name, and those that may name a whole group."""
    found: set[str] = set()
    left = [stmt]
    while left:
        value = left.pop()
        if isinstance(value, dict):
            left += [v for k, v in value.items() if k not in _PROSE]
        elif isinstance(value, (list, tuple)):
            left += value
        elif isinstance(value, str):
            found.update(_NAME.findall(value.lower()))
    groups: set[str] = set()
    try:
        if "id" in stmt:
            names.renamed(stmt, str, lambda name: groups.add(name) or name, str, str)
    except (TypeError, ValueError, AttributeError, KeyError):
        pass        # out of shape: the words in it will have to do
    return found, groups - {"any"}


def _spot(stmt: dict) -> list | None:
    """Where something stands, or begins, as the user sees it."""
    if stmt.get("room"):
        return None
    line = next((stmt[key] for key in ("path", "along", "points") if isinstance(stmt.get(key), list) and stmt[key]), None)
    at = stmt.get("at") or stmt.get("around") or (line[0] if line else None)
    return at if isinstance(at, list) and len(at) == 3 and all(num(v, -1e6, 1e6) is not None and not isinstance(v, str) for v in at) else None


def _away(stmt: dict, here: str) -> float:
    """How far something is from the user, in steps, or how much it matters where there is no saying."""
    if stmt.get("room"):
        return NEAR if stmt["room"] == here else NEAR + 5
    if stmt["op"] == "give":
        return NEAR
    at = _spot(stmt)
    if at:
        return NEAR + math.hypot(at[0], at[2]) / METRES
    return NEAR + num(stmt.get("distance"), 0, 1e6, 4.0) / METRES if stmt["op"] == "spawn" else FAR


def _steps(world, entries, user_state: str, play_state: str, look: Look) -> tuple[dict[str, float], set[str]]:
    """How far each statement is from what this call is about, and which of them the request names outright."""
    things = {key: stmt for key, stmt, _ in entries if key}
    things.update({"part:" + part: {"op": "part"} for part in world.parts()})      # always shown, and there to lead on from
    called: dict[str, set[str]] = defaultdict(set)          # a name -> what has it
    worded: dict[str, set[str]] = defaultdict(set)          # a word -> what has it in its name, or in what is written on it
    for key, stmt in things.items():
        name = key.split(":", 1)[1]
        called[name].add(key)
        for text in (name, *(str(stmt.get(field) or "") for field in ("name", "label", "sign", "goal"))):
            for word in words(text):
                worded[_stem(word)].add(key)
    groups: dict[str, set[str]] = {}

    def stand_for(name: str) -> set[str]:
        """What a name means where it may mean a group: what has it, else whatever the headset would take it for."""
        if name in called:
            return called[name]
        if name not in groups:
            groups[name] = {"thing:" + found for found in world.targets(name)}
        return groups[name]

    steps = {key: _OTHERWISE.get(key.split(":", 1)[0], FAR) for key in things}
    # a rule about something matters as much as that does; one about anybody or anything is the game itself
    steps.update({key: FAR for key, stmt in things.items() if stmt["op"] == "when" and stmt.get("target", "any") not in ("any", "player")})
    wanted: set[str] = set()

    def start(found: set[str], base: float) -> None:
        far = base + math.log2(len(found)) if found else 0.0
        for key in found:
            steps[key] = min(steps[key], far)
        if base == NAMED and len(found) == 1:
            wanted.update(found)

    here = _ROOM.search(user_state)
    for key, stmt in things.items():
        if key.startswith(("thing:", "zone:", "fx:", "road:")):
            steps[key] = min(steps[key], _OTHERWISE["scatter"] if stmt["op"] == "scatter" and "around" not in stmt and not stmt.get("room")
                             else _away(stmt, here.group(1) if here else ""))
    for text, base in ((look.said, NAMED), (look.before, LAST_TIME)):
        for term in _terms(text):
            start(stand_for(term), base)
            start(worded.get(_stem(term), set()), base)
    for text, base in ((user_state, HELD), (play_state, GAME)):
        for word in set(_NAME.findall(text.lower())) - _STOP:
            start(called.get(word, set()), base)
            if base == HELD:        # what is in their hands is told by its asset
                start({key for key, stmt in things.items() if stmt["op"] == "give" and stmt.get("asset") == word}, base)
    # what did not turn out as it was asked is what they are likely to speak of; what a reply that broke off never brought may be a crowd
    lost = {key for key, came in world.came.items() if came.did == "lost" and key in things}
    start(lost, LAST_TIME)
    steps.update({key: min(steps[key], LAST_TIME) for key in world.came if key in things and key not in lost})
    together: dict[int, set[str]] = defaultdict(set)        # what one statement spoke of, however many: they are as late as each other
    for name, when in world.edits.items():
        together[when].add(name)
    for age, when in enumerate(sorted(together, reverse=True)):
        found = {key for name in together[when] for key in called.get(name, ())}
        if together[when] & look.lately:
            start(found, NEW)
        else:
            steps.update({key: min(steps[key], LATELY + age / 10) for key in found})

    for spot in [_spot(things[key]) for key in wanted]:
        for key, stmt in things.items() if spot else ():
            at = _spot(stmt)
            if at:
                steps[key] = min(steps[key], ROUND_IT + math.hypot(at[0] - spot[0], at[2] - spot[2]) / METRES)

    # and from each to what it speaks of, and what speaks of it
    beside: dict[str, list[tuple[str, float]]] = defaultdict(list)
    speakers: dict[str, set[str]] = defaultdict(set)
    for key, stmt in things.items():
        said, may_be_groups = _spoken_of(stmt)
        for name in said | may_be_groups:
            found = (stand_for(name) if name in may_be_groups else called.get(name, set())) - {key}
            for other in found:
                beside[key].append((other, 1 + math.log2(len(found))))
                speakers[other].add(key)
    for key, those in speakers.items():
        beside[key] += [(other, 1 + math.log2(len(those))) for other in those]
    heap = [(far, key) for key, far in steps.items()]
    heapq.heapify(heap)
    while heap:
        far, key = heapq.heappop(heap)
        if far > steps[key]:
            continue
        for other, step in beside[key]:
            if far + step < steps[other]:
                steps[other] = far + step
                heapq.heappush(heap, (far + step, other))
    return steps, {key for key in wanted if not key.startswith("part:")}


# ---------------------------------------------------------------------------- the rest, summed up

def _ids(found: list[str]) -> str:
    """tree_1..tree_40, old_oak: every one of them, and no longer than it has to be."""
    runs: dict[str, list[int]] = defaultdict(list)
    out = []
    for name in found:
        numbered = _NUMBERED.fullmatch(name)
        if numbered:
            runs[numbered.group(1)].append(int(numbered.group(2)))
        else:
            out.append(name)
    for stem, numbers in runs.items():
        numbers.sort()
        first = 0
        for i in range(1, len(numbers) + 1):
            if i == len(numbers) or numbers[i] != numbers[i - 1] + 1:
                run = numbers[first:i]
                out += [f"{stem}{run[0]}..{stem}{run[-1]}"] if len(run) > 2 else [f"{stem}{n}" for n in run]
                first = i
    return ", ".join(out)


def _group(entry, cell: float, missing: set[str]) -> tuple:
    """What a statement is summed up with: others of its kind, and in the same part of the world."""
    key, stmt, _ = entry
    kind = key.split(":", 1)[0]
    label = str(stmt.get("asset")) if kind == "thing" else {"when": "rule", "made": "asset you made"}.get(kind, kind)
    if stmt["op"] == "scatter":
        label = "scatter of " + label
    if key in missing:
        label += " NOT THERE"
    if stmt.get("room"):
        return label, f"in {stmt['room']}", None
    at = _spot(stmt)
    if not cell or not at:
        return label, "", None
    return label, "", (round(at[0] / cell), round(at[2] / cell))


def _line(label: str, where: str, part, members: list, whole: bool) -> str:
    if part is not None:
        spots = [_spot(stmt) for _, stmt, _ in members]
        where = "near [%d,0,%d]" % (round(sum(p[0] for p in spots) / len(spots)), round(sum(p[2] for p in spots) / len(spots)))
    head = " ".join(filter(None, (str(len(members)), label, where)))
    return f"({head}: {_ids([key.split(':', 1)[1] for key, _, _ in members])})" if whole else f"({head})"


def _summed(rest: list, room: int, missing: set[str] = frozenset()) -> list[str]:
    """Lines for what is not shown, no longer than `room` together: by kind and district, as fine as fits, else the nearest and a count."""
    if not rest:
        return []
    for cell in (80.0, 400.0, 0.0):
        groups: dict[tuple, list] = defaultdict(list)
        for entry in rest:
            groups[_group(entry, cell, missing)].append(entry)
        lines = [_line(*what, members, True) for what, members in groups.items()]
        if sum(len(line) + 1 for line in lines) <= room:
            return lines
    out: list[str] = []
    more = 0
    room -= ROOM_FOR_MORE
    for (what, members), line in zip(groups.items(), lines):
        short = line if len(line) < room else _line(*what, members, False)
        if len(short) < room:
            out.append(short)
            room -= len(short) + 1
        else:
            more += len(members)
    return out + ([f"(and {more} more)"] if more else [])
