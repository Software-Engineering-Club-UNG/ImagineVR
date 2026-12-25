"""What things are called when several calls write at once.

Each extra call names its things without seeing what the others are naming theirs, and the headset is
generous about names: a rule about `pins` is about `pins_1` too, and `car` is about `car_door`
(Rules.Names). So two calls that both think of `car` would replace each other's car, or shoot at it.

The rule that prevents it: **the first word of a name belongs to whoever used it first**, and what was in
the world before the extra calls began belongs to the world. A thing whose first word is taken is given
one of the writer's own (`d_car`, `p_car`: what its prompt asks for anyway). Two writers' names then never
share a first word, and so can neither be equal nor be read as one group.

Every name is worked out on repaired statements, so `Car`, `car!` and `car` are one name here as they are to
the headset. A `Writer` remembers what its names became, and everything it writes afterwards follows: rules,
what they do, their expressions, joints, zones that go along with things.
"""

from __future__ import annotations

from itertools import count
from typing import Callable, Iterable

from . import expr
from .fix import shorten

GIVES_ID = frozenset(("spawn", "scatter", "give", "road", "zone", "fx", "when", "joint"))
# names every call uses for the same thing
_EVERYONES = frozenset(("any", "all", "none", "player", "user", "me", "self", "ride", "world", "ground", "next"))

Named = Callable[[str], str]


def renamed(stmt: dict, own: Named, ref: Named, make: Named, asset: Named) -> dict:
    """
    A repaired statement with every name in it passed through one of these: `own` for the id it gives, `ref` for a thing
    it speaks of, `make` for the asset it defines, `asset` for one it uses. The statement given is left alone.
    """
    op, out = stmt["op"], dict(stmt)

    def assets(value):
        return {**value, "assets": [asset(a) for a in value["assets"]]} if isinstance(value, dict) and value.get("assets") else value

    if op == "make":
        out["name"] = make(out["name"])
        out["parts"] = [{**p, "asset": asset(p["asset"])} if p.get("asset") else p for p in out["parts"]]
        if out.get("fires", {}).get("shoots"):
            out["fires"] = {**out["fires"], "shoots": asset(out["fires"]["shoots"])}
        return out
    if isinstance(out.get("id"), str) and op != "door" and op != "stage":
        out["id"] = own(out["id"]) if op in GIVES_ID else ref(out["id"])
    if isinstance(out.get("asset"), str):
        out["asset"] = asset(out["asset"])
    for key in ("on", "a", "to", "target", "with", "zone", "strike"):
        if isinstance(out.get(key), str):
            out[key] = ref(out[key])
    if op == "arrange":
        out["ids"] = [ref(name) for name in out["ids"]]
    if op in ("hud", "stage") and isinstance(out.get("at"), str):      # what an objective is about; anywhere else `at` is a position
        out["at"] = ref(out["at"])
    for key in ("test", "if"):
        if out.get(key):
            out[key] = expr.renamed(out[key], ref)
    for key in ("traffic", "walkers", "buildings"):
        if key in out:
            out[key] = assets(out[key])
    for key in ("do", "enter"):
        if isinstance(out.get(key), list):
            out[key] = [_action(a, own, ref, asset) for a in out[key]]
    return out


def _action(action: dict, own: Named, ref: Named, asset: Named) -> dict:
    act, out = action.get("act"), dict(action)
    sums = act in ("set", "add")
    for key in ("target", "who", "rule", "to", "at", "by"):
        if isinstance(out.get(key), str):
            out[key] = expr.renamed(out[key], ref) if sums else ref(out[key])
    if isinstance(out.get("id"), str) and act != "door":
        out["id"] = own(out["id"]) if act == "spawn" else ref(out["id"])
    if isinstance(out.get("asset"), str):
        out["asset"] = asset(out["asset"])
    if out.get("if"):
        out["if"] = expr.renamed(out["if"], ref)
    return out


def in_world(world) -> tuple[set[str], set[str]]:
    """The names the world has given things, and the ones its rules and joints speak of (some of them assets')."""
    given: set[str] = set()
    spoken: set[str] = set()

    def noted(found: set[str]) -> Named:
        return lambda name: found.add(name) or name

    for stmt in [*world.things.values(), *world.rules.values(), *world.extras.values(), *filter(None, [world.globals.get("hud")])]:
        renamed(stmt, noted(given), noted(spoken), str, str)
    if world.structure:
        given.add(world.structure["id"])
        given.update(part["id"] for key in ("rooms", "doors") for part in world.structure.get(key) or [] if part.get("id"))
    return given, spoken


def first_word(name: str) -> str:
    return name.split("_", 1)[0]


class Names:
    """
    The names of one turn, shared by the calls that write at once. `given` are those of things there already, `spoken` others
    already in use, `made` the assets that have been made; `known` says whether a name is that of any asset there is.
    """

    def __init__(self, given: Iterable[str], spoken: Iterable[str], made: Iterable[str], known: Callable[[str], bool]):
        self.given = set(given)
        self.known = known
        self.words: dict[str, Writer | None] = {first_word(n): None for n in (*self.given, *spoken)}     # whose each is; None: the world's
        self.made: dict[str, Writer | None] = {n: None for n in made}                                    # who defined each asset


class Writer:
    """One of those calls: what it called its things, and what they are called in the world."""

    def __init__(self, names: Names, mark: str):
        self.names, self.mark = names, mark
        self.ids: dict[str, str] = {}         # what it wrote -> what the world has
        self.taken: set[str] = set()          # every id of its own in the world, the ones it did not think of itself too
        self.assets: dict[str, str] = {}      # likewise for assets; only those that had to be renamed
        self._mine(mark)

    def resolve(self, stmt: dict, named: bool = True) -> dict:
        """The statement as the world is to have it. `named` is false when its id was made up for it and nothing will ever speak of it."""
        return renamed(stmt, self.define if named else self._give, self.refer, self.make, self.asset)

    def called(self, name: str) -> str:
        """What the world calls the thing or the group it has given that name, if it has; any other name is left as it is."""
        return self.ids.get(name) or name not in self.names.given and self._group(name) or name

    def _group(self, name: str) -> str | None:
        """`pins`, and it wrote pins_1 and pins_2: what those now begin with."""
        for mine, final in self.ids.items():
            tail = mine[len(name):]
            if mine.startswith(name + "_") and final.endswith(tail):
                return final[:-len(tail)]
        return None

    def define(self, name: str) -> str:
        if name not in self.ids:
            self.ids[name] = self._give(name)
        return self.ids[name]

    def refer(self, name: str) -> str:
        """
        The thing it means: its own of that name, else the one the world had when it was shown it, else a kind of thing
        (`zombies`), else one it has yet to write.
        """
        if name in self.ids:
            return self.ids[name]
        if "." in name:       # a piece of something: `robot.head`
            whole, piece = name.split(".", 1)
            return self.refer(whole) + "." + piece
        if name in _EVERYONES or name in self.names.given:
            return name
        if name in self.assets:
            return self.assets[name]
        group = self._group(name)
        if group:
            return group
        if any(other.startswith(name + "_") for other in self.names.given) or self._mine(name) or self.names.known(name):
            return name
        return self.define(name)

    def make(self, name: str) -> str:
        """An asset it defines. One that somebody else defined is somebody else's: theirs is not remodelled."""
        if self.names.made.setdefault(name, self) is not self and name not in self.assets:
            self.assets[name] = self._fresh(name, self.names.made)
            self.names.made[self.assets[name]] = self
        return self.asset(name)

    def asset(self, name: str) -> str:
        return self.assets.get(name, name)

    def is_anothers(self, asset: str) -> bool:
        """Whether somebody who writes at the same time defined it, and this one did not: then what it calls by that name is something else."""
        return self.names.made.get(asset) not in (None, self) and asset not in self.assets

    def _mine(self, name: str) -> bool:
        return self.names.words.setdefault(first_word(name), self) is self

    def _give(self, name: str) -> str:
        final = name if self._mine(name) and name not in self.taken else self._fresh(name, self.taken)
        self.taken.add(final)
        return final

    def _fresh(self, name: str, taken) -> str:
        for n in count(1):
            word = self.mark if n == 1 else f"{self.mark}{n}"
            final = shorten(f"{word}_{name}")
            if self._mine(word) and final not in taken:
                return final
