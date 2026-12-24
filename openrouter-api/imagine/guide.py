"""The guide: what a player can be sent, for a program that has never read the prompts (`GET /v1/agent/guide`).

It is made for one player, by asking the same checker that player's statements go through (fields.py), so it cannot promise what
would be dropped. Without word of a player it tells of the whole language, and says of everything which capabilities it needs.
The words are in described.py, the examples here. Making one takes some seconds, and it changes only with the catalog, the
settings or the player: it is made once for each and kept.

A picture there will not be is said in one of two ways: `player_cannot_show` when the headset has no use for one, and
`generation_off` when it has and this server makes none.
"""

from __future__ import annotations

import hashlib
import json
from concurrent.futures import ThreadPoolExecutor
from functools import lru_cache

from . import LANGUAGE_VERSION, config, described, gen, policy, proposed, structures, tts, v3
from .catalog import Catalog
from .fields import SAID, Fields
from .turn import Caps

SHAPE = 1           # of the guide itself: raised when somebody who read the last would misread this one
MOST_KEPT = 24      # one a kind of player there is; whoever asks for made-up ones only makes the oldest go
SCHEMA = {
    "name": "Lower case letters, digits and _.",
    "asset": "The id of an asset in the library, or the name of a `make` written before.",
    "color": "#RRGGBB",
    "sum": "A small sum or test over the counters and the world: `throws >= 2 or standing(pins) == 0`.",
    "one_of": "At least one of these has to be there.",
    "with": "What has to be there too for the field to mean anything.",
    "otherwise": "What the field takes when that is there.",
    "maximum_on": "The maximum on ground of each `size`.",
    "needs": "The capabilities a player has to have for it.",
    "for_agents": "Whether a line that is not the player's own asking may do it.",
    "unavailable": "The player could, and this server does not now: generation_off, or model_offline.",
}
REPAIR = ("A number out of range is brought to the nearest that is allowed, a word that is not one of those listed is taken for one that is or left out, and an asset that "
          "does not exist becomes the nearest there is, unless a `make` for it follows. A statement with nothing left to play is dropped.")

_ROOM = {"op": "structure", "id": "cabin", "rooms": [{"id": "den", "size": [5, 6]}]}
_BENCH = {"op": "spawn", "id": "seat", "asset": "bench", "at": [0, 0, 4]}
# For each operation the least that shows it, after whatever it cannot do without. Every player that has the operation takes it as it is.
EXAMPLES: dict[str, tuple[dict, ...]] = {
    "say": ({"text": "Your island. Take the sword."},), "think": ({"text": "A small island: palms, a chest."},), "sky": ({"preset": "golden_hour"},), "fog": ({"density": 0.4},),
    "light": ({"intensity": 1.2},), "terrain": ({"type": "hills", "material": "grass"},), "sculpt": ({"mode": "dig", "at": [0, 0, 8], "radius": 3, "depth": 1.5},),
    "weather": ({"type": "snow", "intensity": 0.6},), "ambience": ({"loop": "forest"},), "physics": ({"gravity": 0.2},), "player": ({"scale": 0.1},), "clear": ({"keep": ["sky"]},),
    "style": ({"look": "brass and walnut", "palette": {"main": "#B08D57"}},),
    "make": ({"name": "toadstool", "kind": "thing", "parts": [{"shape": "cylinder", "position": [0, 0.2, 0], "scale": [0.1, 0.4, 0.1], "color": "#F2E8D5"},
                                                              {"shape": "dome", "position": [0, 0.4, 0], "scale": [0.5, 0.3, 0.5], "color": "#C0302A"}]},),
    "structure": ({"id": "cabin", "rooms": [{"id": "den", "size": [5, 6]}], "enter": True},), "door": (_ROOM, {"id": "cabin_exit", "state": "open"}),
    "spawn": ({"id": "well", "asset": "well", "at": [0, 0, 6]},), "scatter": ({"id": "pines", "asset": "pine_tree", "count": 12, "area": "around"},),
    "give": ({"asset": "sword"},), "ride": ({"asset": "car"},), "modify": (_BENCH, {"id": "seat", "tint": "#C0302A"}),
    "arrange": (_BENCH, {**_BENCH, "id": "second", "at": [2, 0, 5]}, {**_BENCH, "id": "third", "at": [5, 0, 4]}, {"ids": ["seat", "second", "third"]}),
    "remove": (_BENCH, {"id": "seat"}), "road": ({"id": "main", "kind": "street", "shape": "straight", "length": 60},), "fx": ({"id": "smoke", "kind": "smoke", "at": [4, 2, 9]},),
    "sfx": ({"name": "ping", "layers": [{"wave": "sine", "freq": 880, "dur": 0.4, "vol": 0.6}]},), "music": ({"mood": "calm"},),
    "joint": (_BENCH, {"id": "swing", "kind": "rope", "a": "seat", "to": [0, 4, 4], "length": 3}), "zone": ({"id": "goal", "shape": "sphere", "at": [0, 1, 9], "radius": 1},),
    "var": ({"name": "coins", "value": 0, "label": "Coins"},), "hud": ({"objective": "Find the key"},), "stage": ({"id": "one", "goal": "Find the key", "first": True},),
    "when": ({"id": "pop", "event": "hit", "target": "any", "do": [{"act": "burst", "kind": "confetti"}]},), "story": ({"title": "The Clockmaker's Debt"},),
    "speak": ({**_BENCH, "asset": "wizard"}, {"id": "seat", "text": "You're late."}), "narrate": ({"text": "The tide goes out."},),
    "saves": ({"act": "save", "name": "home"},), "prefs": ({"act": "add", "text": "no spiders"},),
}


def example(op: str) -> list[dict]:
    *before, last = EXAMPLES[op]
    return [*before, {"op": op, **last}]


def _without(name: str) -> Caps:
    """A player with everything but that, and what comes with it."""
    gone = {name, structures.WIDE} if name == structures.CAPABILITY else {name}
    return Caps(",".join(each for each in Caps.KNOWN if each not in gone))


def _worded(path: str, field: dict, off: dict[str, str]) -> dict:
    """The field with its unit and what it is, and so for the fields inside it."""
    unit, words = described.FIELDS[described.key_of(path)]
    out = {"about": words, **({"unit": unit} if unit else {}), **_inside(path, field, off)}
    return out | ({"unavailable": off[path]} if path in off else {})


def _inside(path: str, piece, off: dict[str, str]):
    if isinstance(piece, list):
        return [_inside(path, each, off) for each in piece]
    if not isinstance(piece, dict):
        return piece
    return {key: {name: _worded(f"{path}.{name}", field, off) for name, field in value.items()} if key == "fields" else _inside(path, value, off) if key in ("items", "anyOf") else value
            for key, value in piece.items()}


def _less(piece, known: list[str]):
    """Without saying again of a field what its operation needs already."""
    if isinstance(piece, list):
        return [_less(each, known) for each in piece]
    if not isinstance(piece, dict):
        return piece
    needs = [name for name in piece["needs"] if name not in known] if isinstance(piece.get("needs"), list) else []
    return {key: _less(value, known) for key, value in piece.items() if key != "needs"} | ({"needs": needs} if needs else {})


def _lesser(negotiated: bool) -> dict[str, Caps]:
    return {} if negotiated else {name: _without(name) for name in Caps.KNOWN}


@lru_cache(maxsize=4)
def _found(catalog: Catalog, names: tuple[str, ...], negotiated: bool) -> tuple[dict, dict, dict]:
    """What takes the time: the operations, actions and events, as the checker of that player has them."""
    caps = Caps(",".join(names))
    asked = Fields(caps, catalog, _lesser(negotiated))
    return {op: asked.of(op) for op in SAID if caps.plays(op)}, asked.acts(), asked.events()


def build(catalog: Catalog, header: str | None) -> dict:
    """`header` is the player's `X-Client-Capabilities`, and None when nobody said anything of a player."""
    negotiated = header is not None
    caps = Caps(header if negotiated else ",".join(Caps.KNOWN))
    lesser = _lesser(negotiated)
    found, acts, events = _found(catalog, caps.names, negotiated)
    pictures = gen.enabled()
    off = {} if pictures else dict.fromkeys(("sky.image", "spawn.image", "scatter.image"), "generation_off")
    off |= {"make.refine": "model_offline"} if config.OFFLINE else {}

    operations = {}
    for op, what in found.items():
        space, about = described.OPERATIONS[op]
        needs = [name for name, less in lesser.items() if not less.plays(op)]
        operations[op] = {"about": about, **({"space": space} if space else {}), **({"needs": needs} if needs else {}), "for_agents": op not in policy.FORBIDDEN["agent"],
                          **_less(_inside(op, what, off), needs), "example": example(op)}
    rule = operations["when"].get("needs", [])
    actions = {act: _less(_inside(f"do.{act}", what, off), rule) for act, what in acts.items()}
    return {
        "guide": SHAPE,
        "language_version": LANGUAGE_VERSION,
        "catalog_version": catalog.version,
        "negotiated": negotiated,
        "about": "What this player can be sent, one JSON object a line." if negotiated else "The whole language, whoever plays it. An older player has less of it, "
                 "with fewer words and lower limits: send its X-Client-Capabilities to be told what it has.",
        "capabilities": list(caps.names),
        "server": {"model": "offline" if config.OFFLINE else "connected", "pictures": pictures, "voice": tts.enabled()},
        "pictures": "player_cannot_show" if not caps.gen else "available" if pictures else "generation_off",
        "conventions": {"units": "Metres, seconds, kilograms and degrees, unless a field's `unit` says otherwise.", "turns": described.TURNS, "spaces": described.SPACES, "repair": REPAIR},
        "schema": SCHEMA,
        "limits": {**catalog.data.get("limits", {}), **({"reach_m": v3.REACH} if caps.play else {})},
        "assets": {"count": len(caps.library(catalog).ids("asset")), "search": "/v1/agent/assets"},
        "check": {"url": "/v1/agent/check", "most_lines": proposed.MOST_LINES, "most_letters": proposed.MOST_LETTERS, "longest_line": proposed.LONGEST},
        "operations": operations,
        "actions": actions,
        "events": _less(events, rule),
    }


MAKER = ThreadPoolExecutor(1, thread_name_prefix="guide")       # one at a time, and whoever waits holds up nobody else's work
_kept: dict[tuple, tuple[bytes, str]] = {}


def _key(catalog: Catalog, header: str | None) -> tuple:
    return catalog, None if header is None else ",".join(Caps(header).names), config.OFFLINE, gen.enabled(), tts.enabled()


def kept(catalog: Catalog, header: str | None) -> tuple[bytes, str] | None:
    """The guide as it is sent, and a tag that is another as soon as anything in it is; None when it is still to be made."""
    return _kept.get(_key(catalog, header))


def make(catalog: Catalog, header: str | None) -> tuple[bytes, str]:
    """The same, made now if it has to be. For MAKER: it takes seconds."""
    key = _key(catalog, header)
    if key not in _kept:
        body = json.dumps(build(catalog, key[1]), ensure_ascii=False, separators=(",", ":")).encode()
        for old in [each for each in _kept if each[0] is not catalog] + list(_kept)[:1 - MOST_KEPT]:       # what another library had is of no use now
            _kept.pop(old, None)
        _kept[key] = (body, f'"{hashlib.sha256(body).hexdigest()[:32]}"')
    return _kept[key]
