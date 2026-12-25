"""What a name in a `modify` means, decided as the headset decides it.

The model may say `pins` for pins_1 and pins_2, or `zombies` for every one of an asset. The headset
works out which things that is (`Targets` in ObjectSystem.Modify.cs, `Names` in Rules.cs, the lookup
by name in Library.cs and Assets.Bodies.cs) and changes those; this does the same with the things the
server remembers, so that the next prompt says what they now see. shared/target-cases.json is one
table that both halves are held to.
"""

from __future__ import annotations

import re
from functools import lru_cache

# the globes (`BodyRecipe`): any of them answers to "planet", and a plain `planet` labelled Mars is the red one
_BODIES = frozenset(("planet", "earth", "rocky_planet", "cloudy_planet", "red_planet", "gas_giant", "ice_planet", "moon", "sun", "ringed_planet"))
_APART = re.compile(r"[ _\-':,.]+")
_MOST_LISTED = 4096


def _stem(word: str) -> str:
    """As the headset stems (`Library.Stem`), which is not quite as catalog.py does."""
    if len(word) > 5 and word.endswith("ies"):
        return word[:-3] + "y"
    if len(word) > 4 and word.endswith("ie"):
        return word[:-2] + "y"
    if len(word) > 4 and word.endswith("es"):
        return word[:-2]
    if len(word) > 3 and word.endswith("s"):
        return word[:-1]
    return word


def _stems(text: str) -> list[str]:
    return [_stem(w) for w in re.split("[ _]", text)]


class Library:
    """The headset's asset list, looked up by name the way the headset does it."""

    def __init__(self, catalog):
        shapes = [(name, [], ["shape", "primitive", "block"]) for name in catalog.primitives]
        listed = [(e["id"], e.get("aliases", []), e.get("tags", [])) for e in catalog.data.get("assets", []) if "id" in e]
        self.ids = {name for name, _, _ in shapes + listed}
        self.rows = [self._row(*entry) for entry in shapes + listed]
        self.bodies = [(name, aliases) for name, aliases, _ in listed if name in _BODIES and name != "planet"]
        self._listed: dict[str, tuple] = {}     # what a name that is no id was found to be: it is asked again for every thing there is

    @staticmethod
    def _row(name: str, aliases=(), tags=()):
        return (name, _stems(name), {a.replace(" ", "_") for a in aliases}, [s for text in (*tags, *aliases) for s in _stems(text)])

    def find(self, name: str, made=()) -> str | None:
        """`Library.FindAsset`: the asset of that name, else the nearest by alias and shared words."""
        raw = str(name).strip().lower().replace(" ", "_").replace("-", "_")
        if raw in self.ids or raw in made:
            return raw
        listed = self._listed.get(raw)
        if listed is None:
            if len(self._listed) >= _MOST_LISTED:
                self._listed.clear()
            listed = self._listed[raw] = self._likest(raw, self.rows, None, 0.0)
        return self._likest(raw, [self._row(m) for m in made if m not in self.ids], *listed)[0]

    @staticmethod
    def _likest(raw: str, rows: list, best: str | None, best_score: float) -> tuple:
        """The one of these that is more like it than `best`, or that, and how like it is."""
        query = {_stem(w) for w in raw.split("_") if w}
        for asset, own, spelled, other in rows:
            score = 100.0
            if raw not in spelled:
                hits = sum(w in query for w in own)
                score = 3.0 * hits + 1.5 * sum(w in query for w in other)
                if score > 0:
                    score -= 0.1 * (len(own) - hits)
            if score > best_score:
                best, best_score = asset, score
        return best, best_score

    def body(self, name: str | None) -> str | None:
        """`BodyNamed`: the whole name, else its last word that is one: "The Sun", "planet_mars", "Earth's moon"."""
        words = [w for w in _APART.split(str(name or "").lower()) if w]
        for said in [" ".join(words), *reversed(words)]:
            if not said or said in ("planet", "world", "globe"):
                continue
            for sure in (lambda e: e[0].replace("_", " ") == said, lambda e: e[1][:1] == [said], lambda e: said in e[1]):
                found = next((e[0] for e in self.bodies if sure(e)), None)
                if found:
                    return found
        return None

    def meant(self, name: str, made=()) -> str | None:
        """`Library.Meant`: the asset a name in a rule or a `modify` stands for."""
        found = self.find(name, made)
        return self.body(name) or found if found in _BODIES else found

    def stands_as(self, thing: dict, made=()) -> str:
        """The asset the headset has this thing down as: a name it does not know is a cube, a planet called Mars is Mars."""
        asset = str(thing.get("asset") or "cube")
        found = self.find(asset, made) or "cube"
        if found not in _BODIES:
            return found
        named = self.body(asset)
        if named is None and found == "planet":
            named = self.body(thing.get("label")) or self.body(thing.get("id"))
        return named or found


@lru_cache(maxsize=8)
def library_of(catalog) -> Library:
    return Library(catalog)


def names(target: str, group: str, asset: str, meant: str | None) -> bool:
    """`Rules.Names`, for a thing (the user is never one): is `target` a name for it?"""
    if target == "any":
        return True
    if target == "player":
        return False
    if target in (group, asset) or group.startswith((target + "_", target + ".")):
        return True
    return meant is not None and (meant == asset or meant == "planet" and asset in _BODIES) or target in asset


def marks(target: str, group: str, asset: str, meant: str | None) -> bool:
    """
    `Rules.Marks`: is it what an objective marks by this name? That is narrower: the key taken, no mark goes over to the cellar's
    key. Only what a rule makes without giving it a name goes by what it is.
    """
    if group == target or group.startswith((target + "_", target + ".")):
        return True
    return group.startswith("rule_spawn_") and (target == asset or meant is not None and (meant == asset or meant == "planet" and asset in _BODIES))


def targets(name: str, things: dict[str, dict], catalog=None, made=()) -> list[str]:
    """That id and its "id.part" pieces; only when there are none, everything the name could be said of."""
    if not name:
        return []
    exact = [key for key in things if key == name or key.startswith(name + ".")]
    if exact or not things:
        return exact
    library = library_of(catalog) if catalog is not None else None
    meant = library.meant(name, made) if library else None
    return [key for key, thing in things.items()
            if names(name, key, library.stands_as(thing, made) if library else str(thing.get("asset") or ""), meant)]


def resized(thing: dict, to):
    """The `scale` a thing has after a `modify` gave it one (`Resized` in ObjectSystem.Modify.cs)."""
    was = thing.get("scale")
    if isinstance(to, list):
        return to
    if isinstance(was, list) and len(was) == 3:
        return [round(v * to, 3) for v in was]      # stretched: a number says how many times bigger, so it keeps its shape
    if isinstance(was, list) and len(was) == 2:
        a, b = was
        # the spread a scatter is given when none is said is about 1 as a factor, not half way between its ends
        size = a / 0.8 if abs(b * 0.8 - a * 1.25) < 0.01 * b else (a + b) / 2
        k = to / max(size, 0.001)                   # a scatter keeps its spread of sizes, about the new one
        return [round(v * k, 3) for v in was]
    if was is None and thing.get("op") == "scatter" and not thing.get("room") and thing.get("arrange") != "rows":
        return [round(to * 0.8, 3), round(to * 1.25, 3)]        # the sizes a scatter is given when none is said (ObjectSystem.cs)
    return to
