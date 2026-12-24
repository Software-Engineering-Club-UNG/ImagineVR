"""One part of the place, when what they ask for is to change that and nothing else.

"Redecorate only the market", "tidy up the kitchen", "add lamps, but only in the hall": the part is a room of the interior, a zone,
or the things that have the name, and it is found with no model call by what is here (`read`). What cannot be told surely is no
part: then they are told so, and nothing changes. The limit is of that one request.

Every writer is told of it and shown the rest as ever, to build beside; but what holds it is `Area.within`, which is asked of
each statement before it stands, whoever wrote it. A change to several things of which some are outside is made to those inside.
What all of the place shares (the sky, the ground, how a lantern is made that hangs elsewhere too, a rule that reaches out of the
kitchen) is not changed on the side: it stays, and they are told once what was left, to ask for by itself.
"""

from __future__ import annotations

import math
import re
from functools import reduce
from operator import or_
from typing import Iterable, NamedTuple

from . import air, brief, exact, feedback, names
from .catalog import words
from .playbook import _CHANGED
from .waiting import spoken_of

# ---------------------------------------------------------------------------- what they say

_NAME = rf"{brief._PHRASE}(?:\s+\d+)?"
_X = rf"(?P<x>(?:the|this|that|my|our)\s+{_NAME})"
_MORE = rf"(?P<more>(?:\s+and\s+(?:the|my|our)\s+{_NAME})*)"
# to do these to somewhere is to change what is in it
_FURNISH = r"(?:re-?decorate|decorate|re-?furnish|furnish|renovate|remodel|re-?arrange|tidy(?:\s+up)?|clean(?:\s+up|\s+out)?|clear(?:\s+out)?|empty(?:\s+out)?|dress\s+up|fill|add\s+(?:some\s+|more\s+)*details?\s+(?:to|in))"
_COLOUR = r"(?:re-?paint|paint|colou?r|make)"
_CHANGE = rf"(?:{_FURNISH}|{_COLOUR}|change|edit|modify|update|improve|re-?style|re-?work|redo|fix|alter|touch|work\s+on|refresh)"
_ONLY = r"(?:only|just)"
_IN = r"(?:in|inside|within)"
# "make the ghost appear only in the kitchen", "build a house with a clock only in the hall": that is no limit to what may be changed
_PUT = rf"{brief.START}(?:(?!make\b){_CHANGE}|add|put|place|hang|plant|scatter|set\s+up|remove|delete)\b(?:(?!\b(?:that|which|who|whose|to|so|let|make|have|it|they)\b)[^.!?;])*?"
_OVER = r"(?=\s*(?:$|[.!?;,]|(?:and|then|please|now|with|without|for|so|but|like|as|into|to\s+look)\b))"
_LIMITED = tuple(re.compile(how, re.I) for how in (
    rf"{brief.START}(?P<verb>{_CHANGE})\s+{_ONLY}\s+(?:(?P<in>{_IN})\s+)?{_X}{_MORE}{_OVER}",
    rf"{brief.START}only\s+(?P<verb>{_CHANGE})\s+{_X}{_MORE}{_OVER}",
    rf"{brief.START}(?P<verb>{_CHANGE})\s+{_X}{_MORE}\s+(?:only|alone){_OVER}",
    rf"{_PUT}\b{_ONLY}\s+(?P<in>{_IN})\s+{_X}{_MORE}{_OVER}",
    rf"{_PUT}\b(?P<in>{_IN})\s+{_X}{_MORE}\s+only{_OVER}"))
_PLAIN = re.compile(rf"{brief.START}(?P<verb>(?!fix\b|touch\b){_CHANGE})\s+{_X}{_MORE}{_OVER}", re.I)
_PUT_IN = re.compile(rf"{_PUT}\b(?P<in>{_IN})\s+{_X}{_MORE}{_OVER}", re.I)
_REST = r"(?:(?:every|any|no)thing\s+else|(?:all\s+)?the\s+rest|all\s+else)"
_AND_NO_MORE = re.compile(rf"\b(?:leave|keep)\s+{_REST}\b|\b(?:without|not|don['’]?t|do\s+not|never)\s+(?:chang|touch|mov|alter|affect)(?:e|ing)?\s+{_REST}\b|\band\s+nothing\s+else\b|\bnowhere\s+else\b|\bnothing\s+(?:else|outside)\b", re.I)
_ALSO = re.compile(rf"(?:\b(?:and|then|also)\b|[,.;])\s*(?:also\s+)?(?:{_CHANGE}|add|build|bring|close|create|delete|do|get|give|let|lock|move|open|place|put|remove|replace|set|spawn|start|stop|take|teleport|turn|unlock)\b", re.I)
# these are always a part of somewhere, so that "only change the attic" is about one that is not there
_ALWAYS = frozenset(map(brief._root, """room attic loft basement cellar kitchen bathroom toilet bedroom hall hallway corridor lobby lounge library study office
    nursery pantry larder closet garage conservatory balcony terrace patio courtyard garden backyard yard""".split()))
# somewhere, but no part of any place: "only in the dark"
_NOWHERE = frozenset(map(brief._root, """dark night day daytime morning evening afternoon noon midnight dawn dusk sunset sunrise winter summer spring autumn fall rain snow storm fog sun shade light
    air sky water wind distance background foreground middle center centre corner back front beginning end start game story world place scene future past meantime
    pond lake river stream sea ocean pool beach shore coast hill valley mountain forest wood field meadow ground grass snow cave street road way mess""".split()))
# and what the rooms themselves are, and how light it is in them, is not only what stands in one
_ITSELF = frozenset(map(brief._root, """big bigger large larger small smaller wide wider narrow narrower tall taller high higher low lower long longer short shorter huge tiny size height shape
    wall walls floor ceiling window windows door doors doorway roof stairs light lights lighting lighter dark darker bright brighter dim dimmer""".split()))
_HOW = _CHANGED | frozenset("cozy cosy cozier cosier warm warmer cold modern rustic spooky scary messy tidy clean empty fancy festive elegant dim gloomy cheerful colorful colourful nicer prettier beautiful pretty very really much more less a bit little lot and in".split())
_HERE = re.compile(r"\broom (\w+)")

# ---------------------------------------------------------------------------- what is everybody's

_WHOLE = {"clear": "the place as a whole", "sky": "the sky", "terrain": "the ground", "weather": "the weather", "ambience": "the sound of the place", "music": "the music", "physics": "gravity",
          "fog": "the fog", "light": "the daylight", "player": "you yourself", "ride": "what you ride", "hud": "the display", "style": "the style of the place", "story": "the story",
          "structure": "the rooms themselves", "stage": "the stages of the game"}
_WHOLE_ACTS = {"win": "winning the game", "lose": "losing the game", "stage": "the stages of the game", "direct": "the story", "ride": "what you ride", "music": "the music", "sculpt": "the ground",
               **dict.fromkeys(air.ACTIONS, "the weather and the light")}
_SAID = frozenset(("say", "think", "speak", "narrate", "prefs"))
_KINDS = ("road", "zone", "fx", "joint")
MOST_TOLD = 4


class Plot(NamedTuple):
    """A piece of ground, in the world's own metres."""
    x: float
    z: float
    turn: float
    size: tuple[float, float]
    round: bool = False
    tall: tuple[float, float] = (-math.inf, math.inf)       # what is on the roof of a room is not in it, or under one that is high in the air

    def holds(self, point) -> bool:
        from .language import _to_user
        x, y, z = _to_user([self.x, self.z, self.turn], point)
        if not self.tall[0] - 0.5 <= y <= self.tall[1]:
            return False
        if self.round:
            return x * x + z * z <= (self.size[0] / 2 + 0.01) ** 2
        return abs(x) <= self.size[0] / 2 + 0.01 and abs(z) <= self.size[1] / 2 + 0.01


class Area:
    """What a turn may change. What it adds there itself is part of it from then on."""

    def __init__(self, world, name: str = "", rooms: Iterable[str] = (), ids: Iterable[str] = (), zones: Iterable[str] = (), plots: Iterable[Plot] = (), near: Iterable[Plot] = ()):
        self.world, self.name = world, name
        self.rooms, self.ids, self.zones = set(rooms), set(ids), set(zones)
        self.plots = tuple(plots)       # what stands on these is in it
        self.near = tuple(near)         # and on these only what is new: round the things that are the part, there may be others
        self.added: set[str] = set()         # "thing:lamp", "var:coins", "made:stall": what this turn has put here
        self.left: dict[str, None] = {}      # what was not changed, in plain words,
        self.out: dict[str, None] = {}       # and what was not put anywhere, for it would have been outside

    def __or__(self, other: "Area") -> "Area":
        return Area(self.world, " and ".join(filter(None, (self.name, other.name))), self.rooms | other.rooms, self.ids | other.ids, self.zones | other.zones, self.plots + other.plots, self.near + other.near)

    # ---- what is in it

    def has(self, key: str) -> bool:
        """Whether a thing that stands here is part of it, all of it."""
        thing = self.world.things.get(key, {})
        if key in self.ids or f"thing:{key}" in self.added:
            return True
        if not thing or thing["op"] == "give":
            return False
        if thing.get("on") in self.world.things and thing["on"] != key:
            return self.has(thing["on"])
        return self._on(exact.standing(self.world, key), self.plots)

    def _on(self, stmt: dict, plots: tuple[Plot, ...]) -> bool:
        """Whether all of a statement lies on these pieces of ground."""
        if stmt.get("room") in self.rooms:
            return True
        spots = _spots(self.world, stmt)
        return bool(spots and plots) and all(any(plot.holds(spot) for plot in plots) for spot in spots)

    def _holds(self, kind: str, key: str) -> bool:
        """The same of a road, a zone, an effect or a joint."""
        stmt = self.world.extras[f"{kind}:{key}"]
        if f"{kind}:{key}" in self.added or kind == "zone" and key in self.zones:
            return True
        if kind == "joint":
            return all(self.has(end) for end in (stmt.get("a"), stmt.get("to")) if isinstance(end, str) and end in self.world.things)
        return self.has(stmt["on"]) if "on" in stmt else self._on(stmt, self.plots)

    def _reaches(self, rule: dict) -> list[str]:
        """What a rule is about, or does, that is not in this part, in plain words."""
        world, found, said = self.world, [], set()
        names.renamed(rule, str, lambda name: said.add(name) or name, str, str)
        written = {action["var"] for action in rule.get("do", []) if action["act"] in ("set", "add")} | ({"score"} if any(action["act"] == "score" for action in rule.get("do", [])) else set())
        for name in sorted(written):
            if f"var:{name}" in world.extras and f"var:{name}" not in self.added:
                found.append(f"the counter {exact.plain(name)}")
        for name in sorted(said - written):
            if name == "any":
                found += ["everything there is"] if rule.get("event") not in ("every", "start", "becomes") else []
            elif name in world.rules and name != rule.get("id"):
                found += [f"the rule {exact.plain(name)}"] if self.reaches_out(name) else []
            elif any(f"{kind}:{name}" in world.extras and not self._holds(kind, name) for kind in _KINDS) or any(not self.has(key) for key in world.targets(name)):
                found.append(_the(name))
        for action in rule.get("do", []):
            act = action["act"]
            if act in _WHOLE_ACTS or act == "reset" and not action.get("target"):
                found.append(_WHOLE_ACTS.get(act, "the whole game"))
            elif act == "door" and not self._door(action.get("id")):
                found.append(_the_door(world, action.get("id")))
            elif act == "spawn" and isinstance(action.get("at"), list) and not self._on({"op": "spawn", "at": action["at"], "frame": rule.get("frame")}, self.plots + self.near):
                found.append("something outside it")
        return found

    def reaches_out(self, name: str) -> bool:
        """Whether a rule that is here is not of this part alone."""
        rule = self.world.rules[name]
        return f"when:{name}" not in self.added and (bool(self._reaches(rule)) or not any(map(self.has, _things_of(self.world, rule))))

    def _door(self, name) -> bool:
        return any(door["id"] == name and door["room"] in self.rooms for door in (self.world.structure or {}).get("doors", []))

    def _shared(self, name: str) -> bool:
        """Whether something that is not of this part alone needs this thing."""
        rules = [rule for key, rule in self.world.rules.items() if name in spoken_of(rule) and self.reaches_out(key)]
        others = [stmt for key, stmt in self.world.extras.items() if name in spoken_of(stmt) and (kind := key.split(":", 1))[0] in (*_KINDS, "stage") and (kind[0] == "stage" or not self._holds(*kind))]
        return bool(rules or others)

    # ---- what may be done

    def within(self, stmt: dict, asked: bool = False, trial: bool = False) -> list[dict]:
        """
        As much of a repaired statement as is about this part, which may be nothing. What is left out of what they `asked` for is
        remembered, to be told. What stands from now on is part of it too, unless this is a `trial`.
        """
        done, left = self._judged(stmt)
        if asked:
            (self.out if isinstance(left, _Out) else self.left).update(dict.fromkeys(left))
        if not trial:
            self.added.update(filter(None, map(feedback.key_of, done)))
        return done

    def _judged(self, stmt: dict) -> tuple[list[dict], list[str]]:
        op, world = stmt["op"], self.world
        name = stmt.get("id") or stmt.get("name") or ""
        if op in _SAID or op == "saves" and stmt["act"] != "load":
            return [stmt], []
        if op == "saves":
            return [], ["another place"]
        if op in _WHOLE:
            return [], [_WHOLE[op]]
        if op == "door":
            return ([stmt], []) if self._door(name) else ([], [_the_door(world, name)])
        if op in ("make", "sfx"):
            return ([], [f"how every {exact.plain(name)} is made"]) if self._made_outside(op, name) else ([stmt], [])
        if op == "var":
            return ([], [f"the counter {exact.plain(name)}"]) if f"var:{name}" in world.extras and f"var:{name}" not in self.added else ([stmt], [])
        if op == "when":
            if name in world.rules and self.reaches_out(name):
                return [], [f"the rule {exact.plain(name)}"]
            out = self._reaches(stmt)
            return ([], [f"the rules about {out[0]}"]) if out else ([stmt], [])
        if op == "modify":
            return self._modified(stmt)
        if op == "remove":
            return self._removed(stmt)
        if op == "arrange":
            out = [key for key in stmt["ids"] if not self.has(key)]
            return ([], [_the(key) for key in out]) if out else ([stmt], [])
        if op in _KINDS:
            if f"{op}:{name}" in world.extras and not self._holds(op, name):
                return [], [_the(name)]
            ends = [end for end in (stmt.get("a"), stmt.get("to"), stmt.get("on")) if isinstance(end, str)]
            inside = all(self.has(end) for end in ends if end not in ("world", "ground")) if ends else self._on(stmt, self.plots + self.near)
            return ([stmt], []) if inside else ([], _Out([_the(name)]))
        if op == "sculpt":
            return ([stmt], []) if self._on(stmt, self.plots) else ([], [_WHOLE["terrain"]])
        # spawn, scatter, give
        if name in world.things and not self.has(name):
            return [], [_the(name)]
        if op == "give" or self._fits(stmt):
            return [stmt], []
        return [], _Out([_the(name)])

    def _fits(self, stmt: dict) -> bool:
        return self.has(stmt["on"]) if stmt.get("on") else self._on(stmt, self.plots + self.near)

    def _made_outside(self, op: str, name: str) -> bool:
        """Whether something that is not in this part is what this defines, or has it for a part, or may turn into it by a rule."""
        world = self.world
        if op == "sfx":
            return name in world.sounds and f"sound:{name}" not in self.added
        if name not in world.made or f"made:{name}" in self.added:
            return False
        kinds = made_of(world, name)
        return (any(thing.get("asset") in kinds and not self.has(key) for key, thing in world.things.items()) or world.globals.get("ride", {}).get("asset") in kinds
                or any(kinds & spoken_of(rule) and self.reaches_out(key) for key, rule in world.rules.items())
                or any(kinds & spoken_of(stmt) for key, stmt in world.extras.items() if key.startswith(("road:", "stage:"))))

    def _modified(self, stmt: dict) -> tuple[list[dict], list[str]]:
        name = stmt["id"]
        if name == "ride":
            return [], [_WHOLE["ride"]]
        found = self.world.targets(name)
        inside = [key for key in found if self.has(key)]
        if stmt.get("count") == 0:
            shared = [key for key in inside if self._shared(key)]
            inside = [key for key in inside if key not in shared]
            left = [f"{_the(key)} (something outside it needs that)" for key in shared]
        else:
            left = []
        if (stmt.get("move") or stmt.get("turn")) and inside:
            thing = self.world.things[inside[0]]
            moved = exact.shifted(self.world, inside[0], stmt.get("move"), stmt.get("turn"), stmt.get("frame"))
            if not self._on({"op": "spawn", "at": exact.spot(self.world, moved)} if thing.get("room") else moved, self.plots + self.near):
                return [], _Out([_the(name)])
        if len(inside) < len(found) - len(left):
            left.append(f"{_the(name)} outside it")
        if not found or inside == found:
            return [stmt], left
        return [{**stmt, "id": key} for key in inside], left

    def _removed(self, stmt: dict) -> tuple[list[dict], list[str]]:
        world, name = self.world, stmt["id"]
        if world.structure and world.structure["id"] == name:
            return [], [_WHOLE["structure"]]
        if name in world.rules and self.reaches_out(name):
            return [], [f"the rule {exact.plain(name)}"]
        for key in world.extras:
            kind, _, called = key.partition(":")
            if called == name and (kind in ("var", "stage") and key not in self.added or kind in _KINDS and not self._holds(kind, name)):
                return [], [_the(name)]
        found = [] if name not in world.things and (name in world.rules or any(key.split(":", 1)[1] == name for key in world.extras)) else world.targets(name)
        inside = [key for key in found if self.has(key)]
        if name in world.things and len(inside) < len(found):
            return [], [_the(name)]         # with its pieces, by one name
        free = [key for key in inside if not self._shared(key)]
        left = [f"{_the(key)} (something outside it needs that)" for key in inside if key not in free]
        if len(inside) < len(found):
            left.append(f"{_the(name)} outside it")
        return [stmt] if free == found else [{**stmt, "id": key} for key in free], left

    # ---- what is said of it

    def tell(self, frame) -> str:
        """What each writer is told."""
        from .language import _to_user
        what = [f"the room `{room}`" for room in sorted(self.rooms)] + [f"the zone `{zone}`" for zone in sorted(self.zones)]
        if self.ids:
            what.append("the things " + ", ".join(sorted(self.ids)[:24]))
        where = []
        for plot in (*self.plots, *self.near) if not self.rooms else ():
            x, _, z = _to_user(frame, [plot.x, 0.0, plot.z])
            where.append(f"{plot.size[0]:.0f} by {plot.size[1]:.0f} m round [{x:.0f},0,{z:.0f}]")
        out = (f"\n\nONLY {self.name.upper()}. They want this changed and nothing else: {'; '.join(what)}{' (' + '; '.join(where) + ')' if where else ''}. All the rest is shown for you to build beside, and stays exactly as it is, "
               "and so does what the whole place shares: sky, ground, weather, sounds, counters, rules that reach out of it, and the `make` of anything that stands elsewhere too. A line that would change any of that is not played.")
        if self.rooms:
            out += " Give every new thing its `room`. The walls, floors and lights of the rooms are the `structure`'s and stay: a thin `cube` against a wall gives it a colour, one on the floor is a rug."
        elif where:
            out += " Put new things there by exact `at`s, and a `scatter` by `along` points that lie in it."
        return out

    def told(self) -> str:
        """What they are told of what was left as it was, or "" when nothing was."""
        kept = [f"didn't {what}" for what in (f"change {_any(self.left)}" if self.left else "", f"put {_any(self.out)} outside it" if self.out else "") if what]
        return f"I kept to {self.name}, so I {' and '.join(kept)}. Ask for that by itself if you want it." if kept else ""


def made_of(world, name: str) -> set[str]:
    """What was made that is this, or has it for a part, or something that has."""
    kinds = {name}
    while more := {key for key, model in world.models.items() if key not in kinds and any(part.get("asset") in kinds for part in model["parts"])}:
        kinds |= more
    return kinds


class _Out(list):
    """What is left out because it would have been somewhere else, and not because it is."""


def _any(what: Iterable[str]) -> str:
    what = list(what)
    said = what[:MOST_TOLD] + ["more like it"] * (len(what) > MOST_TOLD)
    return ", ".join(said[:-1]) + " or " + said[-1] if len(said) > 1 else said[0]


def _the(name: str) -> str:
    return "the " + exact.plain(name)


def _the_door(world, name) -> str:
    room = next((door["room"] for door in (world.structure or {}).get("doors", []) if door["id"] == name), "")
    return f"the door of the {exact.plain(room)}" if room else "a door"


def _things_of(world, stmt: dict) -> set[str]:
    return {key for name in spoken_of(stmt) - {"any", "player"} for key in world.targets(name)}


def _spots(world, stmt: dict) -> list:
    """The points that all of a statement lies between, in the world's own metres; none when there is no saying."""
    from .language import _is_point, _stands, _to_world
    frame, op = stmt.get("frame"), stmt["op"]
    if stmt.get("room"):
        return [exact.spot(world, stmt)]
    if op == "spawn":
        first = stmt["at"] if _is_point(stmt.get("at")) else _stands(stmt)
        spots, many = [first], stmt.get("repeat", 1) - 1
        if stmt.get("path"):
            spots += stmt["path"]
        if many and _is_point(stmt.get("step")):
            spots.append([a + b * many for a, b in zip(first, stmt["step"])])
        spots += _round(first, stmt["ring"]) if many and stmt.get("ring") else []
    elif op == "scatter":
        if stmt.get("along"):
            spots = stmt["along"] if stmt.get("spread", 0) <= 3 else []
        else:       # round where they stood, as far as it says
            spots = _round([0.0, 0.0, 0.0], stmt["radius"][1]) if stmt.get("radius") and stmt.get("area") not in ("edges", "sky", "everywhere") else []
    elif op == "road":
        spots = stmt.get("points") or []
    else:
        spots = [stmt["at"]] if _is_point(stmt.get("at")) else []
        spots = _round(spots[0], stmt["radius"]) if spots and op in ("sculpt", "zone") and stmt.get("radius") else spots
    return [_to_world(frame, point) for point in spots]


def _round(middle, far: float) -> list:
    return [[middle[0] + x * far, middle[1], middle[2] + z * far] for x, z in ((1, 0), (-1, 0), (0, 1), (0, -1))]


# ---------------------------------------------------------------------------- which part they mean

def _room_area(world, room: dict) -> Area:
    x, _, z = exact.spot(world, {"op": "spawn", "id": "", "room": room["id"], "at": [0.0, 0.0, 0.0]})
    floor = world.structure.get("altitude") or 0.0
    return Area(world, _the(room["id"]), rooms=[room["id"]], plots=[Plot(x, z, exact._room(world), (room["size"][0], room["size"][2]), False, (floor, floor + room["size"][1]))])


def _zone_area(world, name: str) -> Area | None:
    from .language import _to_world
    zone = world.extras[f"zone:{name}"]
    under = zone.get("on")
    if under in world.things:
        at, turn = exact.spot(world, exact.standing(world, under)), 0.0
    elif under is None:
        at, turn = _to_world(zone.get("frame"), zone["at"]), (zone.get("frame") or [0, 0, 0])[2] + (zone.get("rot_y") or 0.0)
    else:
        return None
    size = zone.get("size")
    ground = (size[0], size[2]) if size else (2 * zone["radius"],) * 2
    return Area(world, _the(name), zones=[name], plots=[Plot(at[0], at[2], turn, ground, not size or zone.get("shape") == "sphere")])


def _things_area(world, said: frozenset, whole: bool, catalog, alone: bool = False) -> Area | None:
    """The things that have the name. `whole`: as the first part of their own ("market_stall_1") of which there are several, and not as what they are; or, `alone`, as all of it."""
    found, same = [], False
    for key, thing in world.things.items():
        own = [brief._root(word) for word in words(key)]
        starts = set(own[:len(said)]) == said and len(own) > len(said) and not own[len(said)].isdigit()
        called = brief._roots(" ".join(str(thing.get(k) or "") for k in ("asset", "name", "label"))) | set(own)
        if thing["op"] != "give" and (starts or alone and set(own) == said if whole else said <= called):
            found.append(key)
            same = same or alone and set(own) == said
    if not found or whole and len(found) < 2 and not same:
        return None
    spots = []
    for key in found:
        thing = exact.standing(world, key)
        size = ((catalog.get("asset", thing["asset"]) or {}).get("size_m") or 2) if catalog else 2
        reach = size * (thing["scale"] if isinstance(thing.get("scale"), (int, float)) else 1) / 2 + 2
        spots += [point for spot in _spots(world, thing) for point in _round(spot, reach)]
    if not spots:
        return Area(world, ids=found)
    xs, zs = [p[0] for p in spots], [p[2] for p in spots]
    return Area(world, ids=found, near=[Plot((min(xs) + max(xs)) / 2, (min(zs) + max(zs)) / 2, 0.0, (max(xs) - min(xs), max(zs) - min(zs)))])


def _called(said: frozenset, among: Iterable[str]) -> list[str]:
    """Those that have this name, and when none has just that, those that have more to theirs."""
    rooted = {name: brief._roots(name) - {"room"} for name in among}
    return [name for name, own in rooted.items() if own == said] or [name for name, own in rooted.items() if said and said < own]


def _find(world, phrase: str, user_state: str, catalog, inside: bool, limited: bool) -> Area | list[str] | None:
    """The part these words name; several names when it could be any of those; None when there is none."""
    said = words(re.sub(r"^(?:the|this|that|my|our)\s+", "", phrase, flags=re.I))
    rooms = {room["id"]: room for room in (world.structure or {}).get("rooms", [])}
    here = _HERE.search(user_state)
    here = here[1] if here else ""
    if limited and world.structure and (said == ["rooms"] or frozenset(map(brief._root, said)) == brief._roots(world.structure["id"])):
        parts = [_room_area(world, room) for room in rooms.values()]
        return Area(world, _the(world.structure["id"]), rooms=rooms, plots=[plot for part in parts for plot in part.plots],
                    near=[plot._replace(size=(plot.size[0] + 6, plot.size[1] + 6)) for part in parts for plot in part.plots])
    while said:
        if said == ["room"]:
            return _room_area(world, rooms[here]) if here in rooms else list(rooms) or None
        roots = frozenset(map(brief._root, said)) - {"room"}
        for among, area in ((rooms, lambda name: _room_area(world, rooms[name])), (world.zones(), lambda name: _zone_area(world, name))):
            found = _called(roots, among)
            if len(found) > 1 and brief._about(" ".join(said), True):       # "the bedrooms"
                every = list(filter(None, map(area, found)))
                return reduce(or_, every) if every else None
            if len(found) > 1:
                if here not in found:
                    return found
                found = [here]          # "the bedroom", said in one
            if found and (one := area(found[0])):
                also = _things_area(world, roots, True, catalog, alone=True) if among is not rooms else None
                return Area(world, one.name, one.rooms, also.ids if also else (), one.zones, one.plots) if also else one
        if roots and (found := _things_area(world, roots, inside, catalog)):
            found.name = "the " + " ".join(said)
            return found
        if said[-1] not in _HOW:
            break
        said.pop()          # "the kitchen blue"
    return None


def read(text: str, world, user_state: str = "", catalog=None) -> Area | str | None:
    """The only part this request is to change; or, when they say there is one and which it is cannot be told, what they are told; None for a request that has no such limit."""
    text = brief.unquoted(text)
    if brief.LATER.search(text):
        return None
    match = next(filter(None, (how.search(text) for how in _LIMITED)), None)
    limited = match or _AND_NO_MORE.search(text)
    if match is None:
        match = _PLAIN.search(text) or (_PUT_IN.search(text) if limited else None)
    if match is None:
        return None
    said = match.groupdict()
    verb, inside = said.get("verb") or "", bool(said.get("in"))
    phrases = [said["x"], *re.findall(rf"\band\s+((?:the|my|our)\s+{_NAME})", said["more"], re.I)]
    furnish = bool(re.fullmatch(_FURNISH, verb, re.I))
    area = None
    for phrase in phrases:
        found = _find(world, phrase, user_state, catalog, inside, bool(limited))
        if isinstance(found, list) and (limited or furnish):
            return f"That could be {' or '.join(map(_the, found[:5]))}, so I changed nothing. Ask again and say which one."
        # without an "only" it is a limit where it is a room that they name, and what is in it is all they ask about
        if not limited and (not isinstance(found, Area) or not found.rooms or _ALSO.search(text, match.end("more")) or brief._roots(text) & _ITSELF):
            return None
        if not isinstance(found, Area):
            nouns = {brief._root(word) for word in words(phrase)}
            if not (inside or furnish or limited and nouns & _ALWAYS) or nouns & _NOWHERE or inside and _things_area(world, frozenset(map(brief._root, words(phrase)[1:])), False, catalog):
                return None         # "change only the sky", "only in the dark", "birds only in the trees"
            if (inside or not furnish) and not (world.structure or world.zones()):
                return None
            known = [_the(name) for name in [*(room["id"] for room in (world.structure or {}).get("rooms", [])), *sorted(world.zones())]][:6]
            return (f"I don't know which part of this place {phrase.lower()} is, so I changed nothing. " + (f"I know {', '.join(known)}. " if known else "") + "Name a part I know, or ask again without the limit.")
        area = found if area is None else area | found
    return area
