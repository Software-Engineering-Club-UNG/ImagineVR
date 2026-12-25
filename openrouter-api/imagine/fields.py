"""What each field of a statement may hold, found by asking the checker.

There is no second list of the language to keep in step with the first. A statement is written the least way it can be (`SAID`),
one of its fields is given what no field could hold as it is (a number past any limit, two words, every word there is), and what
the checker makes of that is what the field takes. Which fields there are is seen by which it looks for. So this is as true as
the checker is, for whichever headset and library that was made; test_guide.py sees to it that whatever it looks for is found.

What comes out for a field is a piece of JSON Schema. Four `format`s are the language's own: `name` (lower case, digits and _),
`asset` (an id of the library or the name of a `make`), `color` (#RRGGBB) and `sum` (expr.py). `with` says what else has to be
there for the field to mean anything, `otherwise` what it takes when that is, `maximum_on` how a limit grows with the ground,
and `needs`, when it is asked for, which capabilities a headset has to have for it.
"""

from __future__ import annotations

from . import air, exact, expr, joints, language, prefs, saves, sculpt, structures, style, v3
from .catalog import KINDS, Catalog

_HUGE = 1e12
_MANY = 500
JUNK, SUM = "Zq  zq", "zq + 1"
_NOTHING = object()

# the place it is all said of, so that what is about a thing, a room or a door has one to be about
_PLACE = (
    {"op": "structure", "id": "zhouse", "rooms": [{"id": "zhall", "size": [8, 8]}, {"id": "zden", "size": [6, 6]}]},
    {"op": "spawn", "id": "zbox", "asset": "bench", "at": [0, 0, 3]}, {"op": "spawn", "id": "zchest", "asset": "bench", "at": [2, 0, 3]},
    {"op": "spawn", "id": "zstool", "asset": "bench", "at": [4, 0, 3]}, {"op": "spawn", "id": "zcart", "asset": "car", "at": [0, 0, 9], "path": [[0, 0, 9], [9, 0, 9]]},
)
_CALLED = {"zbox": "the id of a thing", "zcart": "the id of a thing with a `path`", "zhall": "the id of a room", "zhouse_exit": "the id of a door", "zpit": "the id of a zone"}
_LINE = [[0, 0, 1], [1, 0, 1]]

# Every kind of statement, first as little as it can say, and then what is to be added for more of its fields to mean something.
SAID: dict[str, tuple[dict, ...]] = {
    "say": ({"text": "hi"},), "think": ({"text": "hi"},), "speak": ({"text": "hi"},), "narrate": ({"text": "hi"},),
    "clear": ({},), "sky": ({"stars": 1},), "fog": ({},), "light": ({"intensity": 1},), "weather": ({"wind": 1}, {"type": "rain"}), "ambience": ({"loop": "forest"},),
    "physics": ({},), "player": ({"speed": 1},), "terrain": ({"height": 1}, {"regions": [{"at": [0, 3]}]}), "sculpt": ({},),
    "style": ({"look": "brass"},), "story": ({"title": "One"},), "music": ({"tempo": 90},), "sfx": ({"name": "ping", "layers": [{}]},),
    "make": ({"name": "gadget", "parts": [{"shape": "cube"}]}, {"kind": "tool"}),
    "structure": ({"rooms": [{"id": "zhall"}, {"id": "zden"}]},), "door": ({"id": "zhouse_exit"},),
    "spawn": ({"asset": "cube"}, {"pattern": "dots"}, {"repeat": 3}, {"step": [1, 0, 0]}, {"path": _LINE}, {"behavior": "chase"}, {"on": "zbox"}),
    "scatter": ({"asset": "cube"}, {"pattern": "dots"}, {"behavior": "chase"}, {"room": "zhall"}),
    "give": ({"asset": "cube"},), "ride": ({"asset": "car"},), "modify": ({"id": "zbox", "tint": "#FFFFFF"}, {"id": "ride"}, {"id": "zcart"}),
    "remove": ({"id": "zbox"},), "arrange": ({"ids": ["zbox", "zchest", "zstool"]},),
    "road": ({}, {"points": _LINE}, {"shape": "grid"}), "zone": ({}, {"on": "zbox"}), "fx": ({"kind": "fire"}, {"on": "zbox"}),
    "joint": ({"a": "zbox"}, {"kind": "hinge"}, {"kind": "slider"}, {"kind": "rope"}, {"kind": "spring"}, {"kind": "hinge", "motor": 9}),
    "var": ({"name": "score"},), "hud": ({"objective": "Win"},), "stage": ({"id": "one", "goal": "Win"}, {"id": "", "goal": ""}),
    "when": ({"event": "start", "do": [{"act": "burst"}]}, {"event": "every"}, {"event": "near"}, {"event": "enter", "zone": "zpit"}, {"event": "collide"},
             {"event": "becomes", "test": "score > 1"}),
    "saves": ({"act": "load", "name": "home"}, {"act": "rename"}), "prefs": ({"act": "add", "text": "quiet", "to": "loud"}, {"act": "change"}),
}
# the objects inside those, likewise; one in a list is the last of it
_INSIDE: dict[str, tuple[dict, ...]] = {
    "make.parts": ({"shape": "cube"}, {"pattern": "dots"}, {"repeat": 3}, {"step": [1, 0, 0]}, *({"shape": shape} for shape in ("lathe", "slab", "tube", *v3.BUILT))),
    "make.parts.anim": ({"bob": 1},), "make.fires": ({},), "make.strike": ({},), "terrain.regions": ({"at": [0, 3]},), "structure.rooms": ({},),
    "spawn.light": ({},), "scatter.light": ({},), "modify.light": ({},), "do.light": ({},), "road.traffic": ({},), "road.walkers": ({},), "road.buildings": ({},),
    "zone.effect": ({"kill": True},), "hud.board": ({},), "sfx.layers": ({},),
}
_LISTS = frozenset(("make.parts", "terrain.regions", "structure.rooms", "sfx.layers"))
# what an action cannot do without
_ACTS: dict[str, tuple[dict, ...]] = {
    "set": ({"var": "score"},), "add": ({"var": "score"},), "banner": ({"text": "hi"},), "objective": ({"text": "Win"},), "teleport": ({"to": "zbox"},), "give": ({"asset": "cube"},), "enable": ({"rule": "pop"},),
    "disable": ({"rule": "pop"},), "speak": ({"text": "hi"},), "narrate": ({"text": "hi"},), "door": ({"id": "zhouse_exit"},), "modify": ({"target": "zbox", "tint": "#FFFFFF"},),
    "direct": ({"note": "hi"},), "ride": ({"asset": "car"},), "spawn": ({"asset": "cube"}, {"pattern": "dots"}), "explode": ({},),
}
_SPELT = frozenset(("make.parts.name", "make.fires.projectile"))        # other words for an asset: every guess at one is a search of the whole library
_ACTIONS = frozenset(("when.do", "stage.enter"))

_ASSET = {"type": "string", "format": "asset"}
_NAME = {"type": "string", "format": "name"}
_SUM = {"type": "string", "format": "sum", "maxLength": expr.MAX_LENGTH}
_COLOR = {"type": "string", "format": "color"}
_BOOL = {"type": "boolean"}
_POINT = {"type": "array", "items": {"type": "number"}, "minItems": 3, "maxItems": 3}
_SIDE = {"enum": list(structures.SIDES)}
# What the checker answers in another field than it was asked in, or only to what makes sense: here is what it is, with something it takes of each kind.
# It is told of only to a player for whom that counts, and test_guide.py holds that there is such a one.
ELSEWHERE: dict[str, tuple[dict, ...]] = {
    "structure.at": ((_POINT, [3, 0, 3]),), "structure.windows": ((_BOOL, True), ({"type": "array", "items": _SIDE}, ["east"])), "structure.enter": ((_BOOL, True), (_NAME, "zden")),
    "structure.entry": ((_NAME, "zden"),), "structure.rooms.door": ((_BOOL, False),), "structure.rooms.height": (({"type": "number", "minimum": 2.2, "maximum": 12}, 5),),
    "structure.rooms.windows": ((_BOOL, True), ({"type": "array", "items": _SIDE}, ["east"])), "style.palette": (({"type": "object", "fields": dict.fromkeys(style.ROLES, _COLOR)}, {"main": "#B08D57"}),),
    "door.id": ((_NAME, "zhouse_exit"),), "arrange.ids": (({"type": "array", "items": _NAME, "minItems": 3, "maxItems": 40}, ["zbox", "zchest", "zstool"]),),
    "modify.move": ((_POINT, [1, 0, 0]),), "modify.unset": (({"type": "array", "items": {"enum": list(exact.DECORATIONS)}}, ["label"]),), "do.near": (({"enum": ["player"]}, "player"),),
    **{f"{where}.key": (({"type": "string", "pattern": v3.KEY.pattern}, "F#m"),) for where in ("music", "do")},
    **{f"{where}.chords": (({"type": "array", "items": {"type": "string", "pattern": v3.CHORD.pattern}, "maxItems": 8}, ["Am", "F"]),) for where in ("music", "do")},
}


class _Written(dict):
    """A statement, or an object in one, that notes which of its fields are looked for."""

    def __init__(self, *args):
        super().__init__(*args)
        self.sought: dict[str, None] = {}

    def get(self, key, default=None):
        self.sought.setdefault(key)
        return super().get(key, default)

    def __getitem__(self, key):
        self.sought.setdefault(key)
        return super().__getitem__(key)

    def __contains__(self, key):
        self.sought.setdefault(key)
        return super().__contains__(key)


def _words(catalog: Catalog) -> list[tuple[str, ...]]:
    """Every list of words the language has a name for, and those of the library; the longest first."""
    found = [tuple(catalog.ids(kind)) for kind in KINDS if kind != "asset"]
    for module in (language, v3, air, exact, joints, prefs, saves, sculpt, structures, style):
        found += [value for name, value in vars(module).items()
                  if name.isupper() and "OPS" not in name and isinstance(value, tuple) and value and all(isinstance(word, str) for word in value)]
    return sorted(dict.fromkeys(found), key=len, reverse=True)


def _is_number(value) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def _plain(value):
    """215 for 215.0, all through."""
    if isinstance(value, dict):
        return {key: _plain(each) for key, each in value.items()}
    if isinstance(value, list):
        return [_plain(each) for each in value]
    return int(value) if isinstance(value, float) and value.is_integer() else value


def sample(field: dict):
    """Something that field takes, and does not have already."""
    field = {**field, **field.get("anyOf", [{}])[0]}
    if "enum" in field:
        return next((word for word in field["enum"] if word != field.get("default")), None)
    kind = field.get("type")
    if kind == "array":
        return [sample(field["items"]) if field["items"] != {"see": "actions"} else {"act": "burst"}] * field.get("minItems", 1)
    if kind == "object":
        name = next(iter(field["fields"]))
        return {name: sample(field["fields"][name])}
    return {"number": field.get("maximum", 1), "integer": field.get("maximum", 1), "boolean": True}.get(kind) or {"color": "#123456", "asset": "barrel", "sum": SUM, "name": "zq"}.get(field.get("format"), "zq")


class Fields:
    """One player's checker, and what it says of each field; `lesser` are the players that lack one thing each, by what it is."""

    def __init__(self, caps, catalog: Catalog, lesser: dict | None = None):
        self.checkers = {size: self._checker(caps, catalog, size) for size in (v3.SIZES if caps.play else v3.SIZES[:1])}
        self.lesser = {name: self._checker(less, catalog) for name, less in (lesser or {}).items()}
        self.words = _words(caps.library(catalog))
        self.unknown: list[str] = []        # looked for, and nothing it was given told what it is
        self.nothing: set[str] = set()      # looked for, and no word does anything there: another word for a field, most of them

    @staticmethod
    def _checker(caps, catalog: Catalog, size: str = "normal") -> language.Checker:
        catalog = caps.library(catalog)
        checker = caps.checker(catalog, language.WorldState(catalog))
        for stmt in ({"op": "terrain", "type": "flat", "size": size}, *_PLACE):
            checker.check(stmt)
        return checker

    def of(self, op: str) -> dict:
        """`fields`, which of them are `required`, and `one_of` which there has to be."""
        return _plain(self._object({"op": op, **SAID[op][0]}, (), SAID[op], op))

    def acts(self) -> dict[str, dict]:
        """The same for everything a rule or a stage can do."""
        found = {}
        for act in v3.ACTIONS:
            first, *more = _ACTS.get(act, ({},))
            said = ({"act": act, **first}, *more)
            rule = {"op": "when", "event": "start"}

            def does(checker, stmt={**rule, "do": [said[0]]}, act=act) -> bool:
                return any(action["act"] == act for action in (checker.repair(stmt) or {}).get("do", []))

            if does(self.checkers["normal"]):
                self.nothing.clear()        # the same word is a field of one and not of another
                found[act] = _plain(self._object(rule, ("do", -1), said, "do") | self._needs(does))
        return found

    def events(self) -> dict[str, dict]:
        """What a rule can wait for, and what it has to say beside the event."""
        found = {}
        for event in v3.EVENTS:
            for also in ({}, {"zone": "zpit"}, {"test": "score > 1"}):
                def waits(checker, stmt={"op": "when", "event": event, "do": [{"act": "burst"}], **also}, event=event) -> bool:
                    return (checker.repair(stmt) or {}).get("event") == event

                if waits(self.checkers["normal"]):
                    found[event] = ({"required": list(also)} if also else {}) | self._needs(waits)
                    break
        return found

    # ---- one object

    def _object(self, whole: dict, into: tuple, said: tuple[dict, ...], where: str) -> dict:
        first, *more = said
        fields: dict[str, dict] = {}
        for also in ({}, *more):
            base = {**first, **also}
            needs = {name: _CALLED.get(value, value) if isinstance(value, str) else value for name, value in also.items() if value != ""}
            for key in self._sought(whole, into, base):
                if key == "op" or key == "act" and into or f"{where}.{key}" in _SPELT:
                    continue
                told = self._teller(whole, into, base, key)
                if key in fields and self._still(told, fields[key]):
                    continue
                found = self._field(told, self._put(whole, into, base), (*into, key), f"{where}.{key}")
                other = {name: value for name, value in needs.items() if name != key}
                if found and self.lesser and key not in fields:
                    values = [value for _, value in ELSEWHERE.get(f"{where}.{key}", ())] or found.get("enum") or ([True, False] if found == _BOOL else [sample(found)])
                    without = {name: said for name, said in base.items() if name != key}
                    found = found | self._needs(lambda checker: any(self._counts(checker, self._put(whole, into, without), self._put(whole, into, {**without, key: value})) for value in values))
                if found and key not in fields:
                    fields[key] = found | ({"with": other} if other else {})
                elif found and other and found != {name: value for name, value in fields[key].items() if name not in ("with", "otherwise")}:
                    fields[key].setdefault("otherwise", []).append({"with": other, **found})
        return {"fields": fields, **self._required(whole, into, first, fields)}

    def _required(self, whole: dict, into: tuple, first: dict, fields: dict) -> dict:
        """What it cannot do without, and of which fields there has to be one."""
        required, one_of = [], []
        for key in sorted(first.keys() - {"op", "act"}):
            without = {k: v for k, v in first.items() if k != key}
            if self._made(self._put(whole, into, without), into) is None:
                others = [other for other in fields if other != key and self._made(self._put(whole, into, {**without, other: sample(fields[other])}), into)]
                if others:
                    one_of += [key, *others]
                else:
                    required.append(key)
        return {**({"required": required} if required else {}), **({"one_of": one_of} if one_of else {})}

    def _needs(self, takes) -> dict:
        """Which capabilities a player cannot lack, by who `takes` it: every player that lacks one thing is asked."""
        needs = [name for name, checker in self.lesser.items() if not takes(checker)] if self.lesser and takes(self.checkers["normal"]) else []
        return {"needs": needs} if needs else {}

    @staticmethod
    def _counts(checker, without: dict, stmt: dict) -> bool:
        """Whether that comes to anything it would not without."""
        def made(raw: dict) -> dict:
            return {name: value for name, value in (checker.repair(raw) or {}).items() if name != "id" or "id" in raw}      # (one it was not given is another each time)

        return made(stmt) != made(without)

    def _made(self, stmt: dict, into: tuple, size: str = "normal") -> dict | None:
        """The object at that place in what the checker makes of a statement."""
        out = self.checkers[size].repair(stmt)
        for step in into:
            try:
                out = out[step]
            except (KeyError, IndexError, TypeError):
                return None
        return out if isinstance(out, dict) else None

    @staticmethod
    def _put(whole: dict, into: tuple, inner: dict) -> dict:
        """The whole statement with that object at that place in it."""
        if not into:
            return inner if isinstance(inner, _Written) or "op" not in whole else {"op": whole["op"], **inner}
        step, rest = into[0], into[1:]
        return [*(whole or [])[:-1], Fields._put((whole or [{}])[-1], rest, inner)] if isinstance(step, int) else {**whole, step: Fields._put(whole.get(step) or {}, rest, inner)}

    def _sought(self, whole: dict, into: tuple, base: dict) -> list[str]:
        noted = _Written(base if into else {"op": whole["op"], **base})
        self.checkers["normal"].repair(self._put(whole, into, noted))
        return list(noted.sought)

    def _teller(self, whole: dict, into: tuple, base: dict, key: str):
        """Whoever says what comes of a value for that field: _NOTHING, when it is as if nothing had been said."""
        without = {k: v for k, v in base.items() if k != key}

        def made(value=_NOTHING, size: str = "normal"):
            stmt = self._put(whole, into, without if value is _NOTHING else {**without, key: value})
            answer = (self._made(stmt, into, size) or {}).get(key)
            return _NOTHING if answer is None else answer

        quiet = made()

        def told(value, size: str = "normal"):
            answer = made(value, size)
            told.seen = told.seen or answer is not _NOTHING and answer != quiet
            return _NOTHING if not _is_number(value) and type(answer) is type(quiet) and answer == quiet else answer

        def counts(value) -> bool:
            return self._counts(self.checkers["normal"], self._put(whole, into, without), self._put(whole, into, {**without, key: value}))

        told.quiet, told.seen, told.counts = quiet, False, counts
        return told

    # ---- one field

    @staticmethod
    def _still(told, was: dict) -> bool:
        """Whether a field takes here what it is known to take elsewhere."""
        kind = was.get("anyOf", [was])[0]
        if kind.get("type") in ("number", "integer"):
            return told(_HUGE) in (kind["maximum"], _NOTHING)
        return len(kind.get("enum", JUNK)) > 3

    def _field(self, told, whole: dict, into: tuple, where: str) -> dict | None:
        """`whole` is a statement with that field in it, at `into`."""
        key = into[-1]
        if where in _INSIDE:
            return self._nested(told, whole, into, where)
        if where in _ACTIONS:
            most = told([{"act": "burst"}] * _MANY)
            return {"type": "array", "items": {"see": "actions"}, "maxItems": len(most)}
        if where in ELSEWHERE:
            kinds = [kind for kind, value in ELSEWHERE[where] if told.counts(value)]
            return {"anyOf": kinds} if len(kinds) > 1 else kinds[0] if kinds else None
        if key in ("asset", "assets", "shoots"):
            one, several = told("barrel") == "barrel", told(["barrel"]) == ["barrel"]
            return {"type": "array", "items": _ASSET, "maxItems": len(told(self.checkers["normal"].catalog.ids("asset")[:_MANY]))} if several else _ASSET if one else None
        kinds = self._numbers(told)
        if not kinds or kinds[0]["type"] == "array":
            kinds += self._texts(told)
        elif told(SUM) == SUM:
            kinds.append(_SUM)
        if told(True) is True or told(False) is False:
            kinds.append(_BOOL)
        if not any(kind["type"] in ("number", "integer", "string") or kind.get("maxItems", 0) > 3 for kind in kinds) and (told.seen or where not in self.nothing):
            kinds += self._listed(told)
        if not kinds:
            if told.seen:
                self.unknown.append(where)
            self.nothing.add(where)
            return None
        out = kinds[0] if len(kinds) == 1 else {"anyOf": kinds}
        return out if told.quiet is _NOTHING or key == "id" else {**out, "default": told.quiet}

    def _nested(self, told, whole: dict, into: tuple, where: str) -> dict | None:
        one, listed = _INSIDE[where][0], where in _LISTS
        if told([one] if listed else one) is _NOTHING and told.quiet is _NOTHING:
            return None
        inner = {"type": "object", **self._object(whole, (*into, -1) if listed else into, _INSIDE[where], where)}
        if listed:
            return {"type": "array", "items": inner, "maxItems": len(told([{**one, "id": f"{into[-1]}_{i}"} for i in range(_MANY)]))}
        also = [_BOOL] if told(True) is not _NOTHING else [_COLOR] if told("#123456") is not _NOTHING else []
        return {"anyOf": [inner, *also]} if also else inner

    def _numbers(self, told) -> list[dict]:
        out = []
        said = [n for n in map(told, (-_HUGE, 0, _HUGE)) if n is not _NOTHING]
        if said and all(map(_is_number, said)):
            span = self._span(said if len(said) > 1 else [0, *said], lambda size: told(_HUGE, size))     # (none of it at all is then to say nothing)
            out.append(span | {"type": "integer"} if isinstance(told((span["minimum"] + span["maximum"]) / 2 + 0.25), int) else span)
        for listed in (False, True):        # one place or size, or a line of them
            lists = []
            for n in (2, 3):
                def ends(end: float, size: str = "normal", n=n) -> list:
                    answer = told([[end] * n] * _MANY if listed else [end] * n, size)
                    first = answer[0] if listed and isinstance(answer, list) and answer else answer
                    return first if isinstance(first, list) and all(map(_is_number, first)) else []

                if ends(_HUGE) and ends(-_HUGE):
                    lists.append({"type": "array", "items": self._span([*ends(-_HUGE), *ends(_HUGE)], lambda size: max(ends(_HUGE, size))), "minItems": n, "maxItems": n})
            if lists:
                one = {**lists[0], "maxItems": lists[-1]["maxItems"]}       # [x, z] or [x, y, z]
                return [*out, {"type": "array", "items": one, "maxItems": len(told([[0.0] * one["maxItems"]] * _MANY))} if listed else one]
        return out

    def _span(self, said: list, at) -> dict:
        span = {"type": "number", "minimum": min(said), "maximum": max(said)}
        most = {size: at(size) for size in self.checkers}
        return span | ({"maximum_on": most} if len(set(most.values())) > 1 else {})

    @staticmethod
    def _texts(told) -> list[dict]:
        words = told(JUNK)
        if words in ("Zq zq", "zq_zq"):
            return [{**({"type": "string"} if words == "Zq zq" else _NAME), "maxLength": len(told("a" * 5000))}]
        if told(SUM) == SUM:
            return [_SUM]
        if told("#123456") == "#123456":
            return [_COLOR]
        if any(told(name) == name for name in _CALLED):
            return [_NAME]
        many = told([f"{JUNK} {i}" for i in range(_MANY)])
        if isinstance(many, list) and many and str(many[0]).lower().startswith(("zq zq", "zq_zq")):
            return [{"type": "array", "items": _NAME if many[0].startswith("zq_zq") else {"type": "string"}, "maxItems": len(many)}]
        return []

    def _listed(self, told) -> list[dict]:
        """One of some words, or several of them."""
        for several in (False, True):
            tried: dict[str, bool] = {}

            def takes(word: str) -> bool:
                if word not in tried:
                    tried[word] = word == told.quiet or told([word] if several else word) == ([word] if several else word)
                return tried[word]

            taken: dict[str, None] = {}
            for words in self.words:
                if not set(words) <= taken.keys() and (takes(words[0]) or takes(words[-1])):
                    taken.update((word, None) for word in words if takes(word))
            if taken and taken.keys() != {told.quiet}:
                return [{"type": "array", "items": {"enum": list(taken)}, "maxItems": len(told(list(taken)))} if several else {"enum": list(taken)}]
        return []
