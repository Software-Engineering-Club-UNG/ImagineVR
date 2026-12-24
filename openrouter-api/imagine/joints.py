"""`joint`: a thing welded, hinged, roped, sprung or slid to another thing or to a point in the world.

The headset is sent one plain shape: `id`, `kind`, `a` (the id of what is joined, and made loose), and
optionally `to` (an id, or a point), `at` (a point), `axis`, `length`, `limits`, `strength`, `motor`,
`force`, `loop`, `stiffness`, `color`. Points are written as everywhere else: as the user sees them,
height above the ground. Nothing is refused but a joint that names no thing at all.
"""

from __future__ import annotations

from .fix import color, flag, name_of, num, pick, vec

KINDS = ("weld", "hinge", "rope", "spring", "slider")
ALIASES = {"fixed": "weld", "glue": "weld", "bolt": "weld", "nail": "weld", "attach": "weld", "pin": "hinge", "axle": "hinge",
           "pivot": "hinge", "motor": "hinge", "chain": "rope", "cable": "rope", "string": "rope", "tether": "rope",
           "elastic": "spring", "bungee": "spring", "slide": "slider", "piston": "slider", "rail": "slider", "prismatic": "slider"}
OPS = {op: "joint" for op in (*KINDS, "constraint", "tie", "chain")}      # written as the statement itself
AXES = ("x", "y", "z")
STRENGTHS = {"weak": 150.0, "medium": 800.0, "strong": 4000.0}
_AXES = {"x": "x", "y": "y", "z": "z", "right": "x", "left": "x", "up": "y", "vertical": "y", "forward": "z", "horizontal": "x"}


def _kind(value) -> str | None:
    name = name_of(value)
    return name if name in KINDS else ALIASES.get(name)


def _axis(value):
    named = _AXES.get(name_of(value)) if isinstance(value, str) else None
    if named:
        return named
    out = vec(value, 3, -1, 1)
    return out if out and any(out) else None


def joint(checker, raw: dict) -> dict | None:
    said = raw.get("a", raw.get("thing", raw.get("from")))
    other = raw.get("to", raw.get("b"))
    if isinstance(said, (list, tuple)) and len(said) == 2 and all(isinstance(v, str) for v in said):
        said, other = said[0], other if other is not None else said[1]
    a = name_of(said) if isinstance(said, str) else ""
    b = name_of(other) if isinstance(other, str) else ""
    if not a and b:
        a, b, other = b, "", None
    if not a:
        return None
    op = str(raw.get("op", "")).strip().lower()
    kind = _kind(raw.get("kind", raw.get("type"))) or _kind(op) or ("rope" if raw.get("length") is not None else "weld")
    limit = checker.limit
    ident = name_of(raw.get("id")) or checker.world.next_id("joint_")
    if checker.called(ident) in checker.world.things:
        ident = f"{ident}_{kind}"[:40]      # `remove` of the joint must not take the thing with it

    out = {"id": ident, "kind": kind, "a": a, "at": vec(raw.get("at", raw.get("pivot", raw.get("anchor"))), 3, -limit, limit)}
    if b and b not in ("world", "ground", "none", "sky"):
        out["to"] = b
    else:
        out["to"] = vec(other, 3, -limit, limit)
    if kind in ("hinge", "slider"):
        out["axis"] = _axis(raw.get("axis"))
        bounds = vec(raw.get("limits", raw.get("limit")), 2, -360, 360)
        if bounds is None:
            most = num(raw.get("limits", raw.get("limit")), -360, 360)
            if most:
                bounds = [-abs(most), abs(most)] if kind == "hinge" else [0.0, most]
        if bounds:
            out["limits"] = sorted(bounds) if kind == "slider" else [min(*bounds, 0.0), max(*bounds, 0.0)]
        motor = raw.get("motor", raw.get("speed"))
        force = raw.get("force")
        if isinstance(motor, dict):
            motor, force = motor.get("speed"), motor.get("force", force)
        if flag(motor):
            motor = 90.0 if kind == "hinge" else 1.0
        most = 1440 if kind == "hinge" else 20
        out["motor"] = num(motor, -most, most) or None
        if out["motor"]:
            out["force"] = num(force, 1, 1e6)
            out["loop"] = True if flag(raw.get("loop")) else None
    if kind in ("rope", "spring"):
        out["length"] = num(raw.get("length"), 0.05, 200)
        out["color"] = color(raw.get("color"))
    if kind == "spring":
        out["stiffness"] = num(raw.get("stiffness"), 0.1, 20)
    strength = raw.get("strength", raw.get("break_force", raw.get("breaks")))
    out["strength"] = STRENGTHS.get(pick(strength, STRENGTHS)) or num(strength, 5, 1e6)
    return out


def axis_of(stmt: dict) -> list | None:
    """The way a hinge turns about or a slider runs, said or not, unless it is straight up: that is the same from anywhere."""
    if stmt.get("kind") not in ("hinge", "slider"):
        return None
    axis = stmt.get("axis") or ("x" if stmt["kind"] == "hinge" else "y")
    return axis if isinstance(axis, list) else {"x": [1.0, 0.0, 0.0], "z": [0.0, 0.0, 1.0]}.get(axis)


def ends(stmt: dict) -> tuple:
    """The things a joint holds: it goes when either of them is removed."""
    return (stmt.get("a"), stmt.get("to"))
