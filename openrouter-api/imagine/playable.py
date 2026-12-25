"""Can the game that has just been written be played?

Every statement of a game can be right and the game still be impossible: a win that waits for `frame` to pass the
most it may ever be, a rule about a zone nobody made, a stage nothing leads to. That only shows once everything is
written, so when a turn has built all it is going to, `Playable` looks at the whole of it (what this turn wrote, what
had waited for an asset, what was there already), puts right what can only be put right one way, has the model
asked once about the rest, and sees to it that the closing words do not promise what is not so.

Only what is certain counts: a false alarm about a game that works is worse than a miss. So as much as can be is
supposed. `Facts` is everything that could ever become so: how far each counter could go, who could turn up, which
stages could be reached. A rule that could not run even then never will. Where somebody may still be asked to go on
with it (a `direct` note calls the director back, a character can hand things over), what is missing may yet come.
"""

from __future__ import annotations

import copy
import difflib
import logging
import re
from typing import Iterable, NamedTuple

from . import expr, names, policy, private, targets, v3
from .possible import ANY, INF, YES_OR_NO, Span, only, possible, value

log = logging.getLogger("imagine.playable")

ASK = """THE GAME ABOVE CANNOT BE PLAYED AS IT IS. These parts of it can never happen:
{faults}

Put that right, and nothing else. Write only `when`, `var`, `zone`, `stage` or `spawn` lines, {most} at most. One with an id
that is there already takes the place of that one, so write it whole and change as little as you can. No `think`, no `say`."""
MOST = 6                # statements a repair may write
TOKENS = 2000           # and the most it may write to say them
SPOKEN = 320            # letters of a `say` (language.py)

CLOSED, TALK, DIRECTED = 0, 1, 2      # who may yet add to it: nobody, a character spoken to, the director called back
_LOOPS = frozenset(("loop", "oval", "ring", "figure8"))
_USER = frozenset(("user", "me", "you", "self", "myself", "hero", "me_the_user", "the_player", "the_user"))
_HURTS = frozenset(("hurt", "die"))
# events that can happen while the rule for them is still running, before `once` has marked it used
_AT_ONCE = frozenset(("hurt", "die", "hit", "stage"))
_NO_SUBJECT = frozenset(("becomes", "every", "start"))        # the target is only where it is done, and needs not be there
# what a rule does that the game may turn on; that a banner is never shown is not worth a word
_MATTERS = frozenset(("win", "lose", "stage", "set", "add", "score", "spawn", "give", "take", "remove", "respawn", "reset", "door",
                      "teleport", "enable", "disable", "direct", "ride", "damage", "heal", "launch", "explode"))
_OF_THE_SKY = {"hour": Span(0.0, 24.0), "night": YES_OR_NO, "wind": Span(0.0)}
# what grows on the ground by itself (World.DressGround)
_COVER = ("tall_grass", "flower_patch", "rock", "fern", "mushroom", "seashell", "ice_crystal")
_TURNED = {"<": ">", ">": "<", "<=": ">=", ">=": "<=", "==": "==", "!=": "!="}
_WAITS = {">": "go past {}", ">=": "reach {}", "<": "go below {}", "<=": "come down to {}", "==": "be {}", "!=": "be anything but {}"}


class Fault(NamedTuple):
    """Something in a game that can never happen."""
    owner: str              # "rule:game_over" or "stage:wave_2"
    kind: str               # counter, contradiction, always, target, zone, door, stage, health, or event
    name: str               # the counter, the thing that is not there, the condition
    why: str                # exactly, for the log and the model
    plain: str              # for the user
    uses: frozenset = frozenset()       # statements it comes from beside its owner: "var:frame"

    @property
    def key(self) -> tuple:
        return self.owner, self.kind, self.name

    def __str__(self) -> str:
        return '{} "{}": {}'.format(*self.owner.split(":", 1), self.why)

    def logged(self) -> str:
        """What sort of fault, in what sort of statement; and which, for whoever may see that."""
        return f"{self.owner.split(':', 1)[0]} ({self.kind}): {private.content(self)}"


class Now:
    """What was there before this turn, and how far the game had got (X-Play-State: "score 3; stage wave_2; health 80/100")."""

    def __init__(self, world=None, play_state: str = ""):
        self.old = statements(world) if world else {}
        self.marked = world.globals.get("hud", {}).get("at") if world else None     # what the objective in view was about
        self.brought = set(world.brought) if world else set()
        self.values: dict[str, float | str] = {}
        self.stage = ""
        self.health = 0.0
        for said in (play_state or "").split("; "):
            name, _, what = said.strip().partition(" ")
            if name == "objective":
                break
            if name == "stage":
                self.stage = what
            elif name == "health":
                self.health = _number(what.split("/")[-1]) or 0.0
            elif name and what:
                number = _number(what)
                self.values[name] = what if number is None else number
        # the headset tells of sixteen counters at most: with fewer, one that is not among them is not there
        self.whole = not self.old or bool(play_state) and len(self.values) < 16


def _number(text: str) -> float | None:
    try:
        return float(text)
    except ValueError:
        return None


def statements(world) -> dict[str, dict]:
    """The world's game, each statement under a name of its own."""
    return {**{"rule:" + key: rule for key, rule in world.rules.items()}, **world.extras}


def _no_mark(owner: str, name: str) -> Fault:
    """An objective is about something that is nowhere. The wearer is told nothing of it: no mark shows, and the words stay."""
    return Fault(owner, "mark", name, f"its objective marks `{name}`, and nothing in the world is called that: no mark will show", "the goal has no mark")


def bounds(counter: dict | None) -> tuple[float, float]:
    """How far the headset lets a counter go (DefineVar in PlaySystem.cs)."""
    counter = counter or {}
    most = counter.get("max")
    if most is None:
        most = max(1.0, counter.get("value") or 0.0) if counter.get("as") == "bar" else INF
    return counter.get("min", -INF), most


def _spelt(tree) -> str:
    return "`" + expr.write(tree) + "`"


def _count(n: float) -> str:
    return f"{n:g}" if abs(n) < 1e6 else str(int(n))


def _said(name: str) -> str:
    return name.replace("_", " ")


def _asked(tree) -> Iterable[tuple]:
    """Every counter an expression reads and every question it asks of the world."""
    if tree[0] == "var" or tree[0] == "call" and tree[1] in expr.WORLD:
        yield tree
    elif tree[0] not in ("num", "text"):
        for part in tree[2] if tree[0] == "call" else tree[1:]:
            yield from _asked(part)


def _simple(tree) -> tuple[str, str, float] | None:
    """`frame > 10`, or `10 < frame`, as (">", "frame", 10)."""
    if tree[0] in _TURNED:
        if tree[1][0] == "var" and tree[2][0] == "num":
            return tree[0], tree[1][1], tree[2][1]
        if tree[2][0] == "var" and tree[1][0] == "num":
            return _TURNED[tree[0]], tree[2][1], tree[1][1]
    return None


# ---------------------------------------------------------------------------- the game, and what could come of it

class Game:
    """One world's rules and stages. It is only looked at."""

    def __init__(self, world, now: Now | None = None):
        self.world = world
        self.now = now or Now()
        kinds: dict[str, dict[str, dict]] = {"var": {}, "zone": {}, "stage": {}, "road": {}, "joint": {}, "fx": {}}
        for key, stmt in world.extras.items():
            kind, name = key.split(":", 1)
            kinds[kind][name] = stmt
        self.counters, self.zones, self.stages, self.roads, self.joints = (kinds[k] for k in ("var", "zone", "stage", "road", "joint"))
        self.does = {"rule:" + key: rule["do"] for key, rule in world.rules.items()}
        self.does.update({"stage:" + key: stage.get("enter", []) for key, stage in self.stages.items()})
        self.doors = {door["id"] for door in (world.structure or {}).get("doors", [])}
        self.things = self._things()
        self.library = targets.library_of(world.catalog) if world.catalog is not None else None
        self._called: list[tuple[str, str, str]] | None = None      # id, asset and who brings it, of each thing: worked out when first asked
        self._from: dict[tuple, set[str]] = {}
        self._trees: dict[str, tuple | None] = {}
        self.open = TALK if world.cast() else CLOSED
        self.alive = self.grown()
        if self.open != DIRECTED and self._doing(self.alive, "direct"):
            self.open = DIRECTED
            self.alive = self.grown()

    def fresh(self, key: str) -> bool:
        """Was this written since the turn began?"""
        if key == "hud:hud":
            return self.world.globals.get("hud", {}).get("at") != self.now.marked
        stmt = self.world.rules.get(key[5:]) if key.startswith("rule:") else self.world.extras.get(key)
        return stmt is not None and self.now.old.get(key) is not stmt

    def tree(self, text) -> tuple | None:
        if text not in self._trees:
            self._trees[text] = expr.parse(text)
        return self._trees[text]

    def _things(self) -> dict[str, tuple[dict, str]]:
        """Everything that is there or may be put there: id -> (what is known of it, who puts it there or "")."""
        world = self.world
        out = {key: (thing, "") for key, thing in (*world.brought.items(), *world.things.items())}
        for owner in filter(self.fresh, self.does):     # an old rule may have run already; what this turn's bring is there once they do
            for key, thing in v3.brought({"do": self.does[owner]}).items():
                if key not in world.things and key not in self.now.brought:
                    out.pop(key, None)
                    out[f"{owner}/{key}"] = (thing, owner)
        if "ride" in world.globals:
            out["ride"] = (world.globals["ride"], "")
        ground = world.globals.get("terrain", {})
        if ground and ground.get("type") != "flat":
            out.update({f"ground.{asset}": ({"asset": asset}, "") for asset in _COVER})
        for key, road in self.roads.items():
            on_it = [*_listed(road, "traffic", ("car",)), *_listed(road, "walkers", ("person", "woman", "child")),
                     *_listed(road, "buildings", ("shop", "apartment_block", "office_block", "house")), *(["street_lamp"] if road.get("lamps") else [])]
            out[key] = ({"asset": "road"}, "")
            out.update({f"{key}_{asset}": ({"asset": asset}, "") for asset in on_it})
        house = world.structure
        if house:
            for name in [house["id"], *(part["id"] for kind in ("rooms", "doors") for part in house.get(kind) or [] if part.get("id"))]:
                out.setdefault(name, ({"asset": name}, ""))
        for owner, actions in self.does.items():
            for action in actions:
                if action["act"] == "ride" and action["asset"] != "none":
                    out[f"{owner}/{action['asset']}"] = ({"asset": action["asset"]}, owner)
        return out

    def from_whom(self, name: str, by=targets.names) -> set[str]:
        """Who puts something of this name in the world: "" for what is there already. `by`: when a thing goes by a name."""
        if (name, by) not in self._from:
            if self._called is None:
                self._called = [(key.rsplit("/", 1)[-1], self.library.stands_as({"id": key, **thing}, self.world.made) if self.library else str(thing.get("asset")), owner)
                                for key, (thing, owner) in self.things.items()]
            whole = name.split(".", 1)[0]       # a piece of something: `robot.head`
            meant = self.library.meant(whole, self.world.made) if self.library else None
            self._from[name, by] = {owner for group, asset, owner in self._called if by(whole, group, asset, meant)}
        return self._from[name, by]

    def grown(self, given: Iterable[str] = ()) -> set[str]:
        """The rules that could run and the stages that could be reached, those `given` among them whether they could or not."""
        alive = set(given)
        while True:
            facts = Facts(self, alive)
            more = {owner for owner in self.does if owner not in alive and not facts.trouble(owner)}
            if not more:
                return alive
            alive |= more

    def _doing(self, alive: set[str], act: str) -> bool:
        """Could any of these ever do that?"""
        facts = Facts(self, alive)
        return any(action["act"] == act and facts.may(owner, action) for owner in alive for action in self.does[owner])

    def ends(self) -> set[str]:
        """The ways it is written to end. An open-ended place has none, and needs none."""
        return {action["act"] for actions in self.does.values() for action in actions} & {"win", "lose"}

    def lost(self) -> bool:
        """Is there a win in it, and no way to any?"""
        return "win" in self.ends() and not self._doing(self.alive, "win")

    def faults(self) -> list[Fault]:
        """
        What can never happen, each where the fault lies: a win that waits for a counter that waits for a zone nobody made
        is one fault, the zone. So first what could not happen even if all the rest did; then, supposing that put right,
        what still waits for itself, one at a time.
        """
        all_of_it = Facts(self, set(self.does))
        found: list[Fault] = []
        given: set[str] = set()
        for owner in self.does:
            if owner not in self.alive and (trouble := all_of_it.trouble(owner)):
                found += trouble
                given.add(owner)
        while len(alive := self.grown(given)) < len(self.does):
            left = [owner for owner in self.does if owner not in alive]
            first = next((owner for owner in left if owner.startswith("stage:")), left[0])
            found += Facts(self, alive).trouble(first)
            given.add(first)
        for owner in self.does:
            found += all_of_it.slips(owner)
        marked = [("stage:" + key, stage.get("at")) for key, stage in self.stages.items()] + [("hud:hud", self.world.globals.get("hud", {}).get("at"))]
        found += [_no_mark(owner, name) for owner, name in marked if name and not all_of_it.marked(name)]
        return [fault for fault in list({fault.key: fault for fault in reversed(found)}.values())[::-1] if not self._taken_away(fault)]

    def _taken_away(self, fault: Fault) -> bool:
        """Was what is missing spoken of after the rule about it was written? Then it was there, and is gone because it was to go."""
        edits = self.world.edits
        return fault.kind in ("target", "mark") and edits.get(fault.name, 0) > edits.get(fault.owner.split(":", 1)[1], 0)


def _listed(road: dict, key: str, usual: tuple) -> Iterable[str]:
    return road[key].get("assets") or usual if key in road else ()


class Facts:
    """What could ever be so in a game, if of its rules and stages only these ever ran."""

    def __init__(self, game: Game, alive: set[str]):
        self.game, self.alive = game, alive
        self.on = {owner[6:] for owner in alive if owner.startswith("stage:")}
        self.health = self._health()
        self.spans: dict[str, Span | None] = {}
        self._reckon()
        self.reached = self._reach()

    # ---- who and what is there

    def there(self, name: str | None, by=targets.names) -> bool:
        """Could there be a thing of that name?"""
        return not name or name == "any" or self.game.open != CLOSED or any(not owner or owner in self.alive for owner in self.game.from_whom(name, by))

    def somewhere(self, name: str | None) -> bool:
        return name == "player" or name in self.game.zones or name in self.game.joints or self.there(name)

    def marked(self, name: str) -> bool:
        """Could there be something for a mark of that name to show?"""
        return name in self.game.zones or self.there(name, targets.marks)

    def zone(self, name: str | None) -> bool:
        """Could anything ever be in that zone? One fixed to a thing is nowhere without it."""
        zone = self.game.zones.get(name)
        return self.game.open == DIRECTED or zone is not None and self.somewhere(zone.get("on"))

    def _health(self) -> Span:
        most = max(self.game.world.globals.get("player", {}).get("health") or 0.0, self.game.now.health)
        return Span(0.0) if self.game.open == DIRECTED else Span(0.0, most)

    # ---- how far each counter goes

    def _reckon(self) -> None:
        game = self.game
        writes: dict[str, list[tuple]] = {}
        for owner in game.does:
            if owner not in self.alive:
                continue
            rule = game.world.rules.get(owner[5:]) if owner.startswith("rule:") else None
            often = INF
            if rule and rule["event"] not in _AT_ONCE:
                often = 1.0 if rule.get("once") or rule["event"] == "start" else rule.get("times", INF)
            for action in game.does[owner]:
                act = action["act"]
                if act in ("set", "add"):
                    writes.setdefault(action["var"], []).append((act, None if "text" in action else game.tree(action.get("to" if act == "set" else "by", 1.0)), often))
                elif act in ("score", "win", "lose"):
                    name = {"win": "wins", "lose": "losses"}.get(act, act)
                    writes.setdefault(name, []).append(("add", ("num", action.get("add", 1.0)), often))
        if self._circuit():
            for name in ("lap", "lap_time", "best_lap"):
                writes.setdefault(name, []).append(("add", ("num", 1.0), INF))
        for name in {*game.counters, *writes, *game.now.values}:
            self.spans[name] = only(0.0)
        for turn in range(16):
            before, now = self.spans, {name: self._span(name, writes.get(name, ())) for name in self.spans}
            if turn > 5:        # still growing: it will go on for ever
                for name, span in now.items():
                    was = before[name]
                    if span and was and span != was:
                        now[name] = self._kept(name, Span(-INF if span.lo < was.lo else span.lo, INF if span.hi > was.hi else span.hi))
            self.spans = now
            if now == before:
                break

    def _kept(self, name: str, span: Span) -> Span:
        lo, hi = bounds(self.game.counters.get(name))
        return Span(min(max(span.lo, lo), hi), min(max(span.hi, lo), hi))

    def _span(self, name: str, writes: Iterable[tuple]) -> Span | None:
        counter = self.game.counters.get(name)
        if counter and "text" in counter:
            return None
        if self.game.open != CLOSED:
            return self._kept(name, ANY)
        span = self._start(name, counter)
        up = down = 0.0
        for act, tree, often in writes:
            got = value(tree, self._look()) if tree else None
            if act == "set" and not isinstance(got, Span) or span is None:
                return None
            got = got if isinstance(got, Span) else ANY
            if act == "set":
                span = span.join(got)
            else:
                up += max(got.hi, 0.0) * often if got.hi > 0 else 0.0
                down += min(got.lo, 0.0) * often if got.lo < 0 else 0.0
        if span is None:
            return None
        span = self._kept(name, span)
        rate = (counter or {}).get("rate", 0.0)
        if rate < 0 and counter.get("as") == "time" and not down:
            return self._kept(name, Span(min(span.lo, 0.0), span.hi + up))       # a clock stops at nothing
        return self._kept(name, Span(span.lo + down - (INF if rate < 0 else 0.0), span.hi + up + (INF if rate > 0 else 0.0)))

    def _start(self, name: str, counter: dict | None) -> Span | None:
        now = self.game.now
        declared = only(counter.get("value") or 0.0) if counter else None
        if counter and self.game.fresh("var:" + name):
            return declared
        if name in now.values:      # or what it starts from, should the world have been emptied since
            was = now.values[name]
            return None if isinstance(was, str) else only(was).join(declared or only(0.0))
        return only(0.0) if not counter and now.whole else ANY

    def _circuit(self) -> bool:
        return any(road.get("checkpoints") and (road.get("loop") if "points" in road else road.get("shape") in _LOOPS) for road in self.game.roads.values())

    # ---- what a condition is told

    def _look(self, stages: Iterable[str] | None = None, early: bool = False):
        """
        What the headset could answer (Var and World in PlaySystem.cs), in one of these stages. `early`: or could have before
        the rest of the game was there, when every counter and every count is 0.
        """
        def look(tree):
            found = self._stage(stages) if tree == ("var", "stage") else self._var(tree[1]) if tree[0] == "var" else self._world(tree[1], tree[2])
            if early and isinstance(found, Span):
                found = found.join(only(9999.0 if tree[1] == "dist" else 0.0))
            return found
        return look

    def _stage(self, stages: Iterable[str] | None):
        return None if self.game.open != CLOSED else frozenset(self.on | {""} if stages is None else stages)

    def _var(self, name: str) -> Span | None:
        if name in ("time", "health"):
            return Span(0.0) if name == "time" else self.health
        if name in self.spans:
            return self.spans[name]
        return _OF_THE_SKY.get(name) or (only(0.0) if self.game.open == CLOSED and self.game.now.whole else ANY)

    def _world(self, function: str, args: list) -> Span:
        named = [a[1] if a[0] in ("var", "text") else None for a in args]
        first = named[0] if named else None
        if function == "dist":
            return Span(0.0) if all(map(self.somewhere, named)) else only(9999.0)
        if function == "inside":
            return YES_OR_NO if self.zone(first) and all(map(self.somewhere, named[1:])) else only(0.0)
        if function in ("holding", "riding"):
            return YES_OR_NO if self.there(first) else only(0.0)
        if first == "player" or not named:
            return self.health if function == "health" else ANY if function in ("speed", "height") else only(0.0)     # the user is not counted
        if not (self.somewhere(first) if function == "height" else self.there(first)):
            return only(0.0)
        return ANY if function == "height" else Span(0.0)

    def _conditions(self, owner: str, action: dict | None = None) -> list[tuple[tuple, bool]]:
        """What must hold at the moment it runs, and at that same moment for one of the things it does."""
        rule = self.game.world.rules.get(owner[5:], {}) if owner.startswith("rule:") else {}
        written = [rule.get("test"), rule.get("if"), (action or {}).get("if")]
        return [(tree, True) for tree in map(self.game.tree, (w for w in written if w)) if tree]

    def _when(self, owner: str) -> Iterable[str] | None:
        """The stages it could run in. None: any there are."""
        if owner.startswith("stage:"):
            return (owner[6:],)
        stage = self.game.world.rules[owner[5:]].get("stage")
        return (stage,) if stage else None

    def may(self, owner: str, action: dict) -> bool:
        """When it runs, could it do this?"""
        return "if" not in action or possible(self._conditions(owner, action), self._look(self._when(owner)))

    # ---- which stages can be reached

    def leads(self, owner: str, go: str) -> set[str]:
        """Where a `stage` action could take the story from there."""
        if go != "next":
            return {go}
        return {self.game.stages.get(stage, {}).get("next") for stage in self._when(owner) or self.on} - {None}

    def _reach(self) -> set[str]:
        stages, now = self.game.stages, self.game.now
        if self.game.open != CLOSED:
            return set(stages)
        out = set(list(stages)[:1]) | self.game.world.went | {now.stage}        # the headset begins at the first it is told of
        if not now.stage:
            out |= {stage for stage in stages if not self.game.fresh("stage:" + stage)}       # nobody said how far they had got
        if "next" in self.game.world.went:
            out |= {stage.get("next") for stage in stages.values()}
        for stage in self.on & stages.keys():
            if "timeout" in stages[stage]:
                out.add(stages[stage].get("fail") or stages[stage].get("next"))
        for owner in self.alive:
            for action in self.game.does[owner]:
                if action["act"] == "stage" and self.may(owner, action):
                    out |= self.leads(owner, action["go"])
        return out & stages.keys()

    # ---- what stands in the way

    def trouble(self, owner: str) -> list[Fault]:
        """Why this rule never runs, or this stage is never reached. Nothing: it could."""
        kind, name = owner.split(":", 1)
        if kind == "stage":
            if name in self.reached:
                return []
            return [Fault(owner, "stage", name, "nothing ever leads to it: no `stage` action goes there and no reachable stage has it as its `next`",
                          f"nothing leads on to the part called {_said(name)}")]
        rule = self.game.world.rules[name]
        found = self._event(owner, rule)
        stage = rule.get("stage")
        if stage and stage not in self.on and self.game.open == CLOSED:
            found.append(self._no_stage(owner, stage) if stage not in self.game.stages else Fault(
                owner, "stage", stage, f"stage `{stage}` is never reached", f"nothing leads on to the part called {_said(stage)}"))
        wanted, look = self._conditions(owner), self._look(self._when(owner))
        if not possible(wanted, look):
            found += self._why(owner, wanted, look)
        elif rule["event"] == "becomes" and not stage and wanted and not possible([(wanted[0][0], False)], self._look(early=True)):
            found.append(Fault(owner, "always", rule["test"], f"`{rule['test']}` is always true, and `becomes` fires only when it turns true",
                               "it waits for something to change that is so from the start"))
        return found

    @staticmethod
    def _no_stage(owner: str, stage: str) -> Fault:
        return Fault(owner, "no_stage", stage, f"there is no stage `{stage}`", f"there is no part called {_said(stage)}")

    def _no_thing(self, owner: str, name: str) -> Fault:
        if name in self.game.zones:
            return Fault(owner, "target", name, f"`{name}` is only a zone, and this needs a thing", f"{_said(name)} is a place and not a thing")
        return Fault(owner, "target", name, f"nothing in the world is called `{name}`, and nothing ever brings one", f"there is no {_said(name)} here")

    def _no_zone(self, owner: str, name: str) -> Fault:
        on = self.game.zones.get(name, {}).get("on")
        if on:
            return Fault(owner, "target", on, f"zone `{name}` is fixed to `{on}`, and nothing in the world is called that", f"there is no {_said(on)} here",
                         frozenset(("zone:" + name,)))
        return Fault(owner, "zone", name, f"there is no zone `{name}`", f"the place it waits for, {_said(name)}, is not there")

    @staticmethod
    def _no_health(owner: str) -> Fault:
        return Fault(owner, "health", "player", 'the user has no health, so nothing hurts them: that takes {"op":"player","health":100}', "you cannot be hurt here")

    def _event(self, owner: str, rule: dict) -> list[Fault]:
        """Could what it waits for ever happen?"""
        event, target, zone, game = rule["event"], rule["target"], rule.get("zone"), self.game

        def never(why: str, plain: str) -> list[Fault]:
            return [Fault(owner, "event", event, why, plain)]

        found = [] if not zone or self.zone(zone) else [self._no_zone(owner, zone)]
        if event in _NO_SUBJECT:
            return found
        if event == "near":
            if target == "any":
                return found + never("`near` has no `target`, and is never near nothing in particular", "it never says what to come near to")
            return found if self.somewhere(target) else [*found, self._no_thing(owner, target)]
        if event == "stage":
            if target == "any" or game.open != CLOSED or any(targets.names(target, stage, stage, None) for stage in self.on):
                return found
            return [*found, self._no_stage(owner, target)]
        if event in ("dawn", "dusk"):
            if not game.world.globals.get("sky", {}).get("cycle") and game.open != DIRECTED:
                return found + never(f"the time of day stands still, so there is no {event}: that takes a `sky` with a `cycle`", "the time of day stands still here")
            return found if target in ("any", "player") else [*found, self._no_thing(owner, target)]
        if event == "lap":
            if not self._circuit() and game.open != DIRECTED:
                return found + never("there is no circuit: that takes a closed `road` with `checkpoints`", "there is no circuit to go round")
            if target in ("any", "player") or any(targets.names(target, road, road, None) for road in game.roads):
                return found
            return found + never(f"a lap is the user's or the road's, never `{target}`'s", "it waits for a lap by something that does not drive round")
        if event == "snap":
            kinds = {key: joint.get("kind", "weld") for key, joint in game.joints.items()}
            if game.open == DIRECTED or any(targets.names(target, key, kind, None) for key, kind in kinds.items()):
                return found
            return found + never("there is no such joint to snap", "nothing here is joined that could come apart")
        if target == "player":
            return [*found, self._no_health(owner)] if event in _HURTS and not self.health.hi else found
        return found if self.there(target) else [*found, self._no_thing(owner, target)]

    def slips(self, owner: str) -> list[Fault]:
        """What it does that comes to nothing, though it runs."""
        found: list[Fault] = []
        game, look = self.game, self._look(self._when(owner))
        settled = self._conditions(owner)
        runs = possible(settled, look)
        for action in game.does[owner]:
            act, target, who, to = action["act"], action.get("target"), action.get("who"), action.get("to")
            if act == "objective" and action.get("at") and runs and not self.marked(action["at"]):
                found.append(_no_mark(owner, action["at"]))
            if act not in _MATTERS and act != "modify":
                continue
            if runs and "if" in action and not self.may(owner, action):
                found += self._why(owner, self._conditions(owner, action), look, f"its `{act}` is never done: ")
            named = [target, who, to if act == "teleport" and isinstance(to, str) else None, action.get("at") if isinstance(action.get("at"), str) else None]
            found += [self._no_thing(owner, name) for name in named if name and name != "ride" and not self.somewhere(name)]
            if act in ("damage", "heal") and who == "player" and not self.health.hi:
                found.append(self._no_health(owner))
            if act == "stage" and action["go"] != "next" and action["go"] not in game.stages and game.open == CLOSED:
                found.append(self._no_stage(owner, action["go"]))
            if act == "door" and action["id"] not in game.doors and game.open != DIRECTED:
                found.append(Fault(owner, "door", action["id"], f"there is no door `{action['id']}`" + (": there are " + ", ".join(sorted(game.doors)) if game.doors else ""),
                                   f"the door it opens, {_said(action['id'])}, is not there"))
        return found

    # ---- saying why

    def _why(self, owner: str, wanted: list[tuple[tuple, bool]], look, start: str = "") -> list[Fault]:
        """The smallest parts of these conditions that are impossible by themselves; else that they contradict each other."""
        parts = [part for want in wanted for part in _together(*want)]
        bad = [part for part in parts if not possible([part], look)]
        if not bad:
            pairs = ((a, b) for i, a in enumerate(parts) for b in parts[i + 1:])
            clash = next((pair for pair in pairs if not possible(pair, look)), parts)
            both = " and ".join(_spelt(tree if want else ("not", tree)) for tree, want in clash)
            return [Fault(owner, "contradiction", both, f"{start}{both} can never be true together", "two of its conditions can never be true together")]
        found: list[Fault] = []
        for tree, want in bad:
            if tree[0] in ("and", "or"):        # neither way of getting it is open
                for side in tree[1:]:
                    found += self._why(owner, [(side, want)], look, start)
            else:
                found += self._never(owner, tree if want else ("not", tree), look, start)
        return found

    def _never(self, owner: str, tree: tuple, look, start: str) -> list[Fault]:
        missing: list[Fault] = []
        for asked in _asked(tree):
            if asked[0] == "call":
                named = [a[1] for a in asked[2] if a[0] in ("var", "text")]
                if asked[1] == "inside" and not self.zone(named[0] if named else None):
                    missing.append(self._no_zone(owner, named.pop(0)))
                here = self.somewhere if asked[1] in ("dist", "inside", "height") else self.there
                missing += [self._no_thing(owner, name) for name in named if name != "player" and not here(name)]
            if not self.health.hi and (asked == ("var", "health") or asked[:2] == ("call", "health") and asked[2] in ([], [("var", "player")])):
                missing.append(self._no_health(owner))
        if missing:
            return [fault._replace(why=f"{start}{_spelt(tree)} can never be true: {fault.why}") for fault in missing]
        ends = [self._ends(asked, look(asked)) for asked in _asked(tree)]
        why = f"{start}{_spelt(tree)} can never be true: " + ("; ".join(end for end in ends if end) or "it contradicts itself")
        counters = [asked[1] for asked in _asked(tree) if asked[0] == "var"]
        plain, simple = "it waits for something its counters can never come to", _simple(tree)
        if simple and isinstance(span := look(("var", simple[1])), Span):
            op, name, wanted = simple
            label = self.game.counters.get(name, {}).get("label") or _said(name)
            limit = span.hi if wanted >= span.hi else span.lo
            plain = f"it waits for {label} to {_WAITS[op].format(_count(wanted))}, and {label} " + (
                f"never changes from {_count(limit)}" if span.lo == span.hi else f"{'stops at' if limit == span.hi else 'never goes below'} {_count(limit)}")
        return [Fault(owner, "counter", ", ".join(dict.fromkeys(counters)) or expr.write(tree), why, plain, frozenset("var:" + name for name in counters))]

    def _ends(self, asked: tuple, span) -> str:
        """`frame` goes no higher than 10 (its `max`)"""
        name = _spelt(asked)
        if isinstance(span, frozenset):
            return name + " is only ever " + (" or ".join(f"'{stage}'" for stage in sorted(span - {""})) or "empty") + ", in quotes"
        if not isinstance(span, Span) or span == ANY:
            return ""
        if span.lo == span.hi:
            return f"{name} is always {_count(span.lo)}" + ("" if asked[0] == "call" else " (nothing changes it)")
        lo, hi = bounds(self.game.counters.get(asked[1])) if asked[0] == "var" else (-INF, INF)
        ends = [f"no lower than {_count(span.lo)}" + (" (its `min`)" if span.lo == lo else "")] if span.lo > -INF else []
        ends += [f"no higher than {_count(span.hi)}" + (" (its `max`)" if span.hi == hi else "")] if span.hi < INF else []
        return f"{name} goes " + " and ".join(ends)


def _together(tree: tuple, want: bool) -> list[tuple[tuple, bool]]:
    """What must all be as wanted for this to be."""
    if tree[0] == "not":
        return _together(tree[1], not want)
    if tree[0] == "and" and want or tree[0] == "or" and not want:
        return _together(tree[1], want) + _together(tree[2], want)
    return [(tree, want)]


# ---------------------------------------------------------------------------- putting it right

class Playable:
    """The game of one turn, watched over from its start to its closing words."""

    def __init__(self, checker, play_state: str = "", watching: bool = True, limits: tuple = ()):
        self.checker = checker
        self.world = checker.world
        self.watching = watching
        self.limits = limits        # the only part of the place that may be changed (area.py), and what may not (locks.py)
        self.now = Now(self.world, play_state)

    def _game(self, world=None) -> Game:
        return Game(world or self.world, self.now)

    def faults(self) -> list[Fault]:
        """
        What this turn wrote that can never happen. An old rule whose target the user has just had taken away is as they
        wanted it, and what was already wrong before has been said.
        """
        if not self.watching or not self.world.rules and not any(key.startswith("stage:") for key in self.world.extras) and not self.world.globals.get("hud", {}).get("at"):
            return []
        try:
            game = self._game()
            return [fault for fault in game.faults() if any(map(game.fresh, (fault.owner, *fault.uses)))]
        except Exception as exc:  # noqa: BLE001 - a saved place may hold statements no checker would have let through: what cannot be read is not called broken
            log.error("could not tell whether this game can be played: %s", private.failure(exc))
            return []

    def mend(self, written: list[dict] | None = None) -> list[dict]:
        """
        Puts right what can only be put right one way, after what the model has `written` to that end, if it was asked.
        Each is tried on a copy of the world and looked at again: nothing is sent that does not leave fewer faults
        than there were and no new one. These are the statements to send; the world remembers them.
        """
        better = self._rewritten(written) if written and self.faults() else []
        out = self._tried(better) or [stmt for alone in better for stmt in self._tried([alone])]
        for _ in range(MOST):       # each trial looks at the whole game again, and other turns are waiting
            for fault in self.faults()[:MOST]:
                fixed = next(filter(None, map(self._tried, self._fixes(fault))), None)
                if fixed:
                    log.info("put right: %s", fault.logged())
                    out += fixed
                    break
            else:
                break
        return out

    def ask(self) -> str:
        """
        What the model is asked, once, of what is left. Nothing when there is nothing to ask: a goal without its mark is told with
        the rest, but by itself it is not worth a request that somebody pays for and waits for.
        """
        faults = self.faults()
        if all(fault.kind == "mark" for fault in faults):
            return ""
        for fault in faults:
            log.warning("this game cannot be played as written: %s", fault.logged())
        return ASK.format(faults="\n".join(f"- {fault}" for fault in faults[:MOST]), most=MOST) if faults else ""

    def held(self, before: dict | None, stmt: dict) -> dict | None:
        """
        A `say` that must wait for the end of the turn, for what it announces cannot work as it stands. None when it can
        be said now. (What is missing may be the next line: at the end it is known.) `before` is one that waits already.
        """
        if not self.watching or not before and all(fault.kind == "mark" for fault in self.faults()):
            return None
        return {**stmt, "text": before["text"] + _fitting(stmt, SPOKEN - len(before["text"]))} if before else stmt

    def told(self, closing: dict | None) -> dict | None:
        """The last words of the turn. They may have been written by somebody who thought it would work: then they say what does not."""
        faults = [fault for fault in self.faults() if fault.kind != "mark"]     # a goal without its mark is no fault for the wearer
        if not faults:
            return closing
        for fault in faults:
            log.warning("left as it is: %s", fault.logged())
        plain = "; and ".join(dict.fromkeys(fault.plain for fault in faults[:2])) + ("; and there is more like it" if len(faults) > 2 else "")
        if self._game().lost():
            warning = f"The place is built, but the game in it can't be won yet: {plain}."
            text = warning + _fitting(closing, SPOKEN - len(warning))
        else:
            warning = f"One thing here won't work yet: {plain}."
            text = (_fitting(closing, SPOKEN - len(warning)) + " " + warning).strip()
        return {**(closing or {"op": "say"}), "text": text[:SPOKEN]}

    # ---- on trial

    def _tried(self, stmts: list[dict]) -> list[dict]:
        """These statements, played, if they make things better. None of them, and nothing changed, if not."""
        if any(limit.within(stmt, trial=True) != [stmt] for limit in self.limits for stmt in stmts):
            return []       # half of what puts it right puts nothing right
        if not stmts:
            return []
        trial = _copy(self.world)
        for stmt in stmts:
            trial.apply(stmt)
        was, now = self._game(), self._game(trial)
        # a game is not mended by taking its end away
        if not {fault.key for fault in now.faults()} < {fault.key for fault in was.faults()} or was.ends() - now.ends():
            return []
        for stmt in stmts:
            for limit in self.limits:
                limit.within(stmt)
            self.checker.commit(stmt)
        return stmts

    def _rewritten(self, written: list[dict]) -> list[dict]:
        """What the model wrote, repaired, and only what a repair may do: it takes nothing away and stands nothing in the place of what is there."""
        out: list[dict] = []
        self.checker.called = str       # it was shown the world as it is, not by the names a pass had for its things
        for raw in written:
            stmt = self.checker.repair(raw, strict=False)
            self.checker.problem = None
            if stmt is None or len(out) >= MOST or not policy.may_write("repair", stmt["op"], self.world) or not policy.may_play("repair", stmt, self.world):
                log.info("not a repair's to do: %s", private.content(raw))
                continue
            stmt.pop("image", None)
            out.append(self._again(stmt))
        return out

    def _again(self, stmt: dict) -> dict:
        """The statement in place of one that is there, without what the headset would begin again: the stage they are in, the count they have reached."""
        key = f"{stmt['op']}:{stmt.get('id') or stmt.get('name')}"
        old = self.now.old.get(key)
        if stmt["op"] == "stage" and key in self.world.extras:
            return {k: v for k, v in stmt.items() if k != "first"}
        if stmt["op"] == "var" and old and stmt.get("value") == old.get("value") and isinstance(self.now.values.get(stmt["name"]), float):
            return {**stmt, "value": self.now.values[stmt["name"]]}
        return stmt

    # ---- the one safe way to put something right, where there is one

    def _fixes(self, fault: Fault) -> Iterable[list[dict]]:
        game = self._game()
        if fault.kind == "health":
            yield [{"op": "player", "health": 100.0}]
        elif fault.kind == "counter":
            yield self._recounted(fault, game)
        elif fault.kind == "target" and fault.name in _USER:
            yield self._renamed(fault.name, "player")
        elif fault.kind in ("target", "zone"):
            if fault.name in game.zones or fault.kind == "zone" and game.from_whom(fault.name):
                return      # it is there and is something else: the name is right
            _, spoken = names.in_world(self.world)
            free = [key for key in (game.zones if fault.kind == "zone" else self.world.things)
                    if key not in spoken and self.world.things.get(key, {}).get("asset") not in spoken]
            yield self._renamed(fault.name, _nearest(fault.name, free))
        elif fault.kind == "door":
            yield self._pointed("door", "id", fault.name, _nearest(fault.name, game.doors))
        elif fault.kind in ("no_stage", "stage"):
            orphans = [key for key in game.stages if "stage:" + key not in game.alive]
            if fault.kind == "no_stage":
                yield self._pointed("stage", "go", fault.name, _nearest(fault.name, game.stages) or (orphans[0] if len(orphans) == 1 else None))
            elif orphans == [fault.name]:
                yield self._led_on(fault.name, game)

    def _recounted(self, fault: Fault, game: Game) -> list[dict]:
        """
        A counter that stops where the game waits for it to go on. The user is shown "of 10", so ten is how many there
        are: counted from 1 the end is one past it, and it is the stop that is wrong; counted from 0 the end is at it.
        """
        stmt = self.world.rules.get(fault.owner[5:]) if fault.owner.startswith("rule:") else self.world.extras[fault.owner]
        counter = game.counters.get(fault.name)
        if not counter or not stmt:
            return []
        lo, hi = bounds(counter)
        first = counter.get("value") or 0.0
        steps = {action.get("by", 1.0) for actions in game.does.values() for action in actions if action["act"] == "add" and action["var"] == fault.name}
        freed = False

        def mended(tree):
            nonlocal freed
            simple = _simple(tree)
            if simple and simple[1] == fault.name:
                op, name, n = simple
                if op == "<" and n == lo or op == ">" and n == hi and first == 0:
                    return (op + "=", ("var", name), ("num", n))
                freed = freed or first == 1 and steps == {1.0} and (op == ">" and n == hi or op in (">=", "==") and n == hi + 1)
                return tree
            return tree if tree[0] in ("num", "text", "var", "call") else (tree[0], *map(mended, tree[1:]))

        def reread(part: dict) -> dict:
            return {**part, **{key: expr.write(mended(expr.parse(part[key]))) for key in ("test", "if") if part.get(key)}}

        new = reread(stmt)
        for key in ("do", "enter"):
            if key in new:
                new[key] = [reread(action) for action in new[key]]
        if new != stmt:
            # a clock written just now has been running since: it starts again, or it may be past the moment the rule waits for
            started = [counter] if counter.get("rate") and not self.now.old.get("var:" + fault.name) else []
            return [*started, self._again(new)]
        if not freed or self.now.old.get("var:" + fault.name) and fault.name not in self.now.values:
            return []       # (sent again it starts again, so not unless it is known how far it had got)
        rest = {k: v for k, v in counter.items() if k != "max"}
        return [self._again({**rest, "max": hi + 1} if counter.get("as") == "bar" else rest)]

    def _renamed(self, old: str, new: str | None) -> list[dict]:
        """Everything the game says of `old`, said of `new`."""
        return self._changed(lambda stmt: names.renamed(stmt, str, lambda name: new if name == old else name, str, str)) if new else []

    def _pointed(self, act: str, key: str, old: str, new: str | None) -> list[dict]:
        """Every action that goes to a door or a stage that is not there, sent to the one it must have meant; so with what is said of a stage elsewhere."""
        def change(stmt: dict) -> dict:
            out = {k: [{**a, key: new} if a["act"] == act and a.get(key) == old else a for a in v] if k in ("do", "enter") else v for k, v in stmt.items()}
            return {**out, **{k: new for k in ("stage", "next", "fail") if act == "stage" and out.get(k) == old}}
        return self._changed(change) if new else []

    def _changed(self, change) -> list[dict]:
        done = [(stmt, change(stmt)) for stmt in statements(self.world).values() if stmt["op"] in ("when", "stage", "zone")]
        return [self._again(new) for stmt, new in done if new != stmt]

    def _led_on(self, orphan: str, game: Game) -> list[dict]:
        """One stage nothing leads to, and one rule that goes `next` from the stage written just before it, which says nothing of what is next."""
        order = list(game.stages)
        before = order[order.index(orphan) - 1] if order.index(orphan) else None
        ends = [rule for rule in self.world.rules.values() if rule.get("stage") == before and not game.stages.get(before, {}).get("next")
                and any(a["act"] == "stage" and a["go"] == "next" for a in rule["do"])]
        if not before or len(ends) != 1:
            return []
        return [{**ends[0], "do": [{**a, "go": orphan} if a["act"] == "stage" and a["go"] == "next" else a for a in ends[0]["do"]]}]


def _copy(world):
    """A world that can be tried things on. The statements are the same ones: nothing that is tried changes one."""
    out = copy.copy(world)
    for key, kept in vars(world).items():
        if isinstance(kept, (dict, set)):
            setattr(out, key, kept.copy())
    return out


def _nearest(name: str, among: Iterable[str]) -> str | None:
    """The one of these that must have been meant: the same words and more, or fewer, or misspelt. None when there are two."""
    def words(text: str) -> set[str]:
        return {targets._stem(word) for word in text.split("_") if word}

    def like(other: str) -> bool:
        mine, its = words(name), words(other)
        apart = mine ^ its
        if any(len(word) < 3 or word.isdigit() for word in apart):
            return False        # ledge_a is not ledge_b
        return mine <= its or its <= mine or difflib.SequenceMatcher(None, name, other).ratio() >= 0.8
    found = [other for other in among if other != name and like(other)]
    return found[0] if len(found) == 1 else None


def ending(closing: dict | None, words: str) -> dict:
    """The last words of a turn, and then these."""
    words = words[:SPOKEN]
    return {**(closing or {"op": "say"}), "text": (_fitting(closing, SPOKEN - len(words) - 1) + " " + words).strip()}


def _fitting(closing: dict | None, room: int) -> str:
    """As many whole sentences of it as there is room for, after a space."""
    out = ""
    for sentence in re.findall(r"\S.*?(?:[.!?]+(?=\s|$)|$)", closing["text"] if closing else ""):
        if len(out) + len(sentence) + 1 > room:
            break
        out += " " + sentence
    return out
