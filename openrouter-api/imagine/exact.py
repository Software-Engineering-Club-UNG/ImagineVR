"""Exact changes to what already stands, for a headset that says it can play them (`edits-v1`).

A label, a sign or a light can be taken off again. A field left out of a `modify` says nothing about it, so one that is to
go is sent as null, whichever way the model wrote it: `"unset":["light"]`, `"light":false`, `"label":""`. An older headset is
never sent one, and would read past it.

One still thing can be moved and turned by so much (`move`, `turn`). That goes to the headset as it was said, with the way the
user faced, and is worked out there and here alike: what is remembered on both sides is where the thing came to, in the
statement that put it there, and never that it was moved. Said twice it moves twice, and played again it is where it was.

Several can be stood in a row (`arrange`): the first and the last named stay, the others go between them with the same room
between each and the next. How much room each takes only the headset knows, and so it is the one to say where they came to.

A new thing can be put `on` another that stands still. Only the headset knows what that looks like from above, so it finds the
place and says where that is (feedback.py); what is remembered here is what it stands on and how far from the middle of it.
"""

from __future__ import annotations

import math

from . import feedback, joints
from .fix import ground, name_of, num, pick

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
    return name.removeprefix("own_").replace("_", " ")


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
    if thing.get("path") or thing.get("motion") in ("orbit", "drift") or _alive(thing):
        return None, "it moves by itself"
    entry = checker.catalog.get("asset", thing["asset"]) or {}
    if thing.get("physics") and (entry.get("prop") or entry.get("primitive")):
        return None, "it is loose, and lies wherever it was last pushed"
    return ids[0], ""


def _alive(thing: dict) -> bool:
    return (thing.get("behavior") or "still") != "still" or any(thing.get(k) for k in ("persona", "name", "says"))


def move(checker, raw: dict, out: dict) -> None:
    """`move` [right, up, ahead] in metres as the user faces now, and `turn` in degrees, clockwise from above: of one thing, or of none."""
    by, turn = ground(raw.get("move"), -checker.limit, checker.limit), num(raw.get("turn", raw.get("rotate")), -360, 360)
    by = by if by and any(by) else None
    if not by and not turn:
        return
    name, why = steady(checker, out["id"])
    if name and joined(checker.world, name):
        why = "something is joined to it"
    elif name in checker.world.things:
        was, now = (at(checker.world, thing) for thing in (standing(checker.world, name), shifted(checker.world, name, by, turn, checker.frame)))
        if math.hypot(now[0], now[2]) > max(checker.reach + 5, math.hypot(was[0], was[2])):
            why = "that is past the edge of this place"
    if why:
        checker.remark = f"{plain(out['id']).capitalize()} was not moved: {why}."
        return
    out["move"], out["turn"] = by, turn or None


def row(checker, raw: dict) -> dict | None:
    """An `arrange`, of three or more single still things in order; or None, and the user told why, with all of them left where they are."""
    said = raw.get("ids") or raw.get("id") or []
    names = [name for name in map(name_of, said if isinstance(said, list) else [said]) if name][:40]
    ids, why = [], "" if len(names) > 2 else "it takes a first, a last and something between them"
    for name in names if not why else ():
        one, why = steady(checker, name)
        if one and joined(checker.world, one):
            why = "something is joined to it"
        elif one in ids:
            why = "it was named twice"
        if why:
            why = f"{plain(name)}: {why}"
            break
        ids.append(one)
    if why:
        checker.problem = f"Nothing was lined up: {why}."
        return None
    return {"ids": ids}


def joined(world, name: str) -> bool:
    return any(name in joints.ends(s) for key, s in world.extras.items() if key.startswith("joint:"))


def onto(checker, raw: dict, out: dict) -> bool:
    """
    A spawn that is to stand `on` something: that one thing, and the `offset` from the middle of its top along its own sides.
    False when there is no such thing or it is none to stand anything on, and the user is told: nothing is put anywhere else.
    """
    name = name_of(raw.get("on"))
    if not name:
        return True
    under, why = steady(checker, name)
    if under and out["id"] in _below(checker.world, under):
        why = "that is standing on it already"
    elif under and _alive(out):
        why = "whoever walks about stands on the ground"
    if why:
        checker.problem = f"{plain(out['id']).capitalize()} was not put on {plain(name)}: {why}."
        return False
    by = ground(raw.get("offset"), -checker.limit, checker.limit)
    out["on"], out["offset"] = under, [by[0], 0.0, by[2]] if by and (by[0] or by[2]) else None
    out["room"] = checker.world.things.get(under, {}).get("room")
    for key in ("at", "place", "distance", "height", "repeat", "step", "ring", "path", "loop"):
        out[key] = None
    return True


def _below(world, name: str) -> list[str]:
    """A thing, what it stands on, what that stands on, and so on."""
    found: list[str] = []
    while name and name not in found:
        found.append(name)
        name = world.things.get(name, {}).get("on")
    return found


def unsettled(world, name: str) -> None:
    """A thing was moved or is of another size, and what stands on it with it: only the headset can say where they are now."""
    for key in [name, *(k for k in world.things if name in _below(world, k))]:
        feedback.placed(world, key)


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
    under = _under(world, thing)
    if under and not _is_point(thing.get("at")):        # the headset has not said yet: it is somewhere on top of that
        here, by = at(world, under), _to_world([0.0, 0.0, heading(world, under) - (_room(world) if under.get("room") else 0.0)], thing.get("offset") or [0.0, 0.0, 0.0])
        return [a + b for a, b in zip(here, by)]
    here = thing["at"] if _is_point(thing.get("at")) else _stands(thing)
    return here if thing.get("room") else _to_world(thing.get("frame"), here)


def spot(world, thing: dict) -> list[float]:
    """Where a spawn stands in the world's own metres, in a room too."""
    from .language import _to_world
    here, inside = at(world, thing), world.structure
    room = next((r for r in (inside or {}).get("rooms", []) if r["id"] == thing.get("room")), None)
    if room is None:
        return here
    middle = _to_world(inside.get("frame"), inside.get("at") or [0.0, 0.0, 0.0])
    return _to_world([middle[0], middle[2], _room(world)], [here[0] + room["center"][0], here[1], here[2] + room["center"][2]])


def _under(world, thing: dict) -> dict | None:
    """What it stands on, as that stands now, if that is here."""
    name = thing.get("on")
    return standing(world, name) if name in world.things and thing["id"] not in _below(world, name) else None


def heading(world, thing: dict) -> float:
    """Which way a spawn is turned, in the world."""
    from .language import _faces, _to_user
    under, own = _under(world, thing), thing.get("frame")
    if under:
        return heading(world, under) + thing.get("rot_y", 0.0)
    if thing.get("room"):
        return _room(world) + thing.get("rot_y", 0.0)
    return (own[2] if own else 0.0) + _faces(thing, _to_user(own, at(world, thing))) + thing.get("rot_y", 0.0)


def shifted(world, name: str, by: list[float] | None, turn: float | None, frame: list[float] | None) -> dict:
    """The statement of a thing once it has been moved and turned, as the headset writes it down (`Put` in ObjectSystem.Exact.cs)."""
    from .language import _faces, _to_user, _to_world
    thing = standing(world, name)
    room, own = thing.get("room"), thing.get("frame")
    was = at(world, thing)
    x, y, z = _to_world([0.0, 0.0, (frame[2] if frame else 0.0) - (_room(world) if room else 0.0)], by or [0.0, 0.0, 0.0])
    now = [was[0] + x, was[1] + y, was[2] + z]
    if not room:
        now = _to_user(own, now)
    out = {k: v for k, v in thing.items() if k not in ("place", "distance", "height", "on", "offset")}
    out["at"] = [round(v, 4) + 0.0 for v in now]
    # what is not a plain shape was turned to face the user from where it stood: it goes on facing the way it did
    square = _room(world) if room else (own[2] if own else 0.0) + _faces(thing, now)
    out["rot_y"] = round((heading(world, thing) + (turn or 0.0) - square + 180) % 360 - 180, 4)
    return out
