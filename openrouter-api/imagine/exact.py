"""Exact changes to what already stands, for a headset that says it can play them (`edits-v1`).

A label, a sign or a light can be taken off again. A field left out of a `modify` says nothing about it, so one that is to
go is sent as null, whichever way the model wrote it: `"unset":["light"]`, `"light":false`, `"label":""`. An older headset is
never sent one, and would read past it.

One still thing can be moved and turned by so much (`move`, `turn`). That goes to the headset as it was said, with the way the
user faced, and is worked out there and here alike: what is remembered on both sides is where the thing came to, in the
statement that put it there, and never that it was moved. Said twice it moves twice, and played again it is where it was.
"""

from __future__ import annotations

import math

from . import feedback, joints
from .fix import ground, num, pick

CAPABILITY = "edits-v1"

DECORATIONS = ("label", "sign", "light")        # what can be taken off a thing and leave the thing
_NOTHING = ("", "none", "false", "null")


def cleared(raw: dict, out: dict) -> list[str]:
    """The decorations a `modify` takes off. What it also gives a new value is changed, and not taken off."""
    if out.get("id") == "ride":
        return []
    said = raw.get("unset")
    said = {pick(v, DECORATIONS) for v in (said if isinstance(said, (list, tuple)) else [said])}

    def nothing(key: str) -> bool:
        value = raw[key]
        return value is None or value is False or isinstance(value, str) and value.strip().lower() in (*_NOTHING, *(("off",) if key == "light" else ()))

    return [key for key in DECORATIONS if (nothing(key) if key in raw else key in said) or key in said and out.get(key) is None]


# ---------------------------------------------------------------------------- one thing, somewhere else

def plain(name: str) -> str:
    return name.replace("_", " ")


def steady(checker, name: str) -> tuple[str | None, str]:
    """
    The one thing a name means, if that stands still and can be put somewhere exactly, and otherwise why not. The headset has
    the last word: it knows what a rule has put there, what lives without being told to, and what has been knocked loose.
    """
    world = checker.world
    name = checker.called(name)
    ids = world.targets(name)
    if not ids:
        known = name in world.brought or name.startswith("parked_")
        return (name, "") if known else (None, f"there is nothing called {plain(name)} here")
    if len(ids) > 1:
        return None, f"{len(ids)} things go by that name ({', '.join(ids[:4])}{', ...' if len(ids) > 4 else ''}). Say which one you mean"
    thing = world.things[ids[0]]
    if thing["op"] == "give":
        return None, "it is there to be held"
    many = thing.get("count", 1) if thing["op"] == "scatter" else thing.get("repeat", 1)
    if thing["op"] == "scatter" or many > 1:
        return None, f"it is {many} things put there together, and that is done with a single one"
    if thing.get("path") or thing.get("motion") in ("orbit", "drift") or thing.get("behavior", "still") != "still" or any(thing.get(k) for k in ("persona", "name", "says")):
        return None, "it moves by itself"
    entry = checker.catalog.get("asset", thing["asset"]) or {}
    if thing.get("physics") and (entry.get("prop") or entry.get("primitive")):
        return None, "it is loose, and lies wherever it was last pushed"
    if any(ids[0] in joints.ends(s) for key, s in world.extras.items() if key.startswith("joint:")):
        return None, "something is joined to it"
    return ids[0], ""


def move(checker, raw: dict, out: dict) -> None:
    """`move` [right, up, ahead] in metres as the user faces now, and `turn` in degrees, clockwise from above: of one thing, or of none."""
    by, turn = ground(raw.get("move"), -checker.limit, checker.limit), num(raw.get("turn", raw.get("rotate")), -360, 360)
    by = by if by and any(by) else None
    if not by and not turn:
        return
    name, why = steady(checker, out["id"])
    if name in checker.world.things:
        was, now = (at(checker.world, thing) for thing in (standing(checker.world, name), shifted(checker.world, name, by, turn, checker.frame)))
        if math.hypot(now[0], now[2]) > max(checker.reach + 5, math.hypot(was[0], was[2])):
            why = "that is past the edge of this place"
    if why:
        checker.remark = f"{plain(out['id']).capitalize()} was not moved: {why}."
        return
    out["move"], out["turn"] = by, turn or None


def _room(world) -> float:
    """Which way the rooms of the interior are turned."""
    inside = world.structure or {}
    return (inside.get("frame") or [0, 0, 0])[2] + inside.get("rot_y", 0.0)


def standing(world, name: str) -> dict:
    """The statement that put a thing there, saying where the headset has it."""
    from .language import _to_user
    return feedback.moved(world.things[name], world.came.get(f"thing:{name}"), _to_user)


def at(world, thing: dict) -> list[float]:
    """Where a spawn stands: in the world's own metres, but in a room in the room's."""
    from .language import _is_point, _stands, _to_world
    here = thing["at"] if _is_point(thing.get("at")) else _stands(thing)
    return here if thing.get("room") else _to_world(thing.get("frame"), here)


def shifted(world, name: str, by: list[float] | None, turn: float | None, frame: list[float] | None) -> dict:
    """The statement of a thing once it has been moved and turned, as the headset writes it down (`Put` in ObjectSystem.Exact.cs)."""
    from .language import _faces, _to_user, _to_world
    thing = standing(world, name)
    room, own = thing.get("room"), thing.get("frame")
    was = at(world, thing)
    x, y, z = _to_world([0.0, 0.0, (frame[2] if frame else 0.0) - (_room(world) if room else 0.0)], by or [0.0, 0.0, 0.0])
    now = [was[0] + x, was[1] + y, was[2] + z]
    if not room:
        was, now = _to_user(own, was), _to_user(own, now)
    out = {k: v for k, v in thing.items() if k not in ("place", "distance", "height")}
    out["at"] = [round(v, 4) + 0.0 for v in now]
    # what is not a plain shape was turned to face the user from where it stood: it goes on facing the way it did
    faces = 0.0 if room else _faces(thing, was) - _faces(thing, now)
    out["rot_y"] = round((thing.get("rot_y", 0.0) + (turn or 0.0) + faces + 180) % 360 - 180, 4)
    return out
