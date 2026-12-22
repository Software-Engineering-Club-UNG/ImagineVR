"""Guns that aim: which parts of a `make` turn with a turret, whatever way the model wrote it.

What the headset is sent is plain: every part that turns carries `"turret": "<which one>"`, and those of
them with the role `gun` also tilt and are where the shots leave. What the model has to write is less:
`"role":"turret"` on the parts that turn and `"role":"gun"` on the barrels. The rest is worked out here
from where the parts stand: guns that reach a turret are its guns, what sits on it turns with it,
turrets apart from each other are different turrets.
"""

from __future__ import annotations

import math

ALIASES = {"cupola": "turret", "gun_turret": "turret", "turret_ring": "turret", "turntable": "turret", "turret_top": "turret",
           "barrel": "gun", "gun_barrel": "gun", "main_gun": "gun", "muzzle": "gun", "machine_gun": "gun"}
NEVER = ("wheel", "steer", "seat", "thruster")       # what no turret carries round with it
FIRES = {"sound": "boom", "every": 1.5, "speed": 60.0, "size": 1.8, "damage": 5.0}

Box = tuple[list[float], list[float]]       # the least and the greatest corner


def _turned(euler, v) -> list[float]:
    """Unity's Quaternion.Euler applied to a point: about Z, then X, then Y."""
    a, b, c = (math.radians(e) for e in euler)
    x, y, z = v
    x, y = x * math.cos(c) - y * math.sin(c), x * math.sin(c) + y * math.cos(c)
    y, z = y * math.cos(a) - z * math.sin(a), y * math.sin(a) + z * math.cos(a)
    return [x * math.cos(b) + z * math.sin(b), y, z * math.cos(b) - x * math.sin(b)]


def _own_box(part: dict) -> Box:
    """How far a part reaches either side of its position, before it is turned."""
    shape = part["shape"]
    drawn = shape in ("lathe", "slab", "tube")
    s = part.get("scale") or ([1.0] * 3 if drawn else [0.3] * 3)
    if shape == "lathe" and part.get("profile"):
        r, up = max(p[0] for p in part["profile"]), [p[1] for p in part["profile"]]
        lo, hi = [-r, min(up), -r], [r, max(up), r]
    elif shape == "slab" and part.get("outline"):
        half = part.get("thickness", 0.05) / 2
        lo = [-half, min(p[1] for p in part["outline"]), min(p[0] for p in part["outline"])]
        hi = [half, max(p[1] for p in part["outline"]), max(p[0] for p in part["outline"])]
    elif shape == "tube" and part.get("points"):
        r = part.get("radius", 0.05)
        lo, hi = [min(p[i] for p in part["points"]) - r for i in range(3)], [max(p[i] for p in part["points"]) + r for i in range(3)]
    else:
        low = 0.0 if shape in ("dome", "building") else -0.5
        lo, hi = [-0.5, low, -0.5], [0.5, low + 1.0, 0.5]
    return [lo[i] * s[i] for i in range(3)], [hi[i] * s[i] for i in range(3)]


def _chain(part: dict, by_id: dict) -> list[dict]:
    """The part and what it hangs from, innermost first."""
    chain = [part]
    while len(chain) < 8:
        up = by_id.get(chain[-1].get("parent"))
        if up is None or any(up is link for link in chain):
            break
        chain.append(up)
    return chain


def _box(part: dict, by_id: dict) -> Box:
    lo, hi = _own_box(part)
    corners = [[x, y, z] for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])]
    for link in _chain(part, by_id):
        at, turn = link.get("position") or [0, 0, 0], link.get("rotation") or [0, 0, 0]
        corners = [[p + o for p, o in zip(_turned(turn, c), at)] for c in corners]
        if link is part and part.get("repeat") and part.get("step"):
            corners += [[c[i] + part["step"][i] * (part["repeat"] - 1) for i in range(3)] for c in corners]
    return [min(c[i] for c in corners) for i in range(3)], [max(c[i] for c in corners) for i in range(3)]


def _join(a: Box, b: Box) -> Box:
    return [min(p) for p in zip(a[0], b[0])], [max(p) for p in zip(a[1], b[1])]


def _meet(a: Box, b: Box, axes, slack: float) -> bool:
    return all(a[0][i] <= b[1][i] + slack and b[0][i] <= a[1][i] + slack for i in axes)


def _middle(box: Box) -> list[float]:
    return [(a + b) / 2 for a, b in zip(*box)]


def _long(box: Box) -> bool:
    """Shaped like a barrel: much longer forwards than it is wide or tall."""
    w, h, d = (b - a for a, b in zip(*box))
    return d > 0.4 and d > 2.2 * max(w, h)


def settle(out: dict, asked_kind, no_fire: bool) -> None:
    """Works out the turrets of a checked `make`, in place. A make without any is left exactly as it is."""
    parts = out["parts"]
    armed = "fires" in out or any(p.get("role") == "gun" for p in parts)
    for part in parts:
        if armed and "role" not in part and "turret" in (part.get("id") or ""):      # (a castle has turrets too)
            part["role"] = "gun" if any(word in part["id"] for word in ("gun", "barrel", "cannon")) else "turret"
        if part.get("role") in NEVER:
            part.pop("turret", None)
    fixed = [p for p in parts if p.get("turret") == "none"]
    for part in fixed:
        del part["turret"]
    if not any(p.get("role") == "turret" or "turret" in p for p in parts):
        return
    if str(asked_kind or "").strip().lower() == "tool":      # a thing in the hand is aimed by the hand
        for part in parts:
            part.pop("turret", None)
            if part.get("role") == "turret":
                del part["role"]
        return

    by_id: dict = {}
    for part in parts:
        if part.get("id"):
            by_id.setdefault(part["id"], part)
    boxes = {id(p): _box(p, by_id) for p in parts}
    free = [p for p in parts if not any(p is f for f in fixed)]

    # one long part called a turret, and nothing for it to stand on: the model means the gun
    turning = [p for p in free if p.get("role") == "turret"]
    if len(turning) == 1 and _long(boxes[id(turning[0])]) and not any("turret" in p for p in parts):
        turning[0]["role"] = "gun"
        return

    # which turret each part belongs to: what it says, what it hangs from, else what it touches
    turrets: dict[str, Box] = {}

    def join(part: dict, name: str) -> None:
        part["turret"] = name
        if part.get("role") != "gun" or name not in turrets:
            turrets[name] = _join(turrets[name], boxes[id(part)]) if name in turrets else boxes[id(part)]

    for part in sorted((p for p in free if "turret" in p), key=lambda p: p.get("role") == "gun"):
        join(part, part["turret"])
    for part in turning:
        if "turret" not in part:
            above = next((link["turret"] for link in _chain(part, by_id)[1:] if "turret" in link), None)
            near = next((name for name, box in turrets.items() if _meet(boxes[id(part)], box, (0, 2), 0.05)), None)
            join(part, above or near or ("main" if not turrets else f"main_{len(turrets) + 1}"))
    for part in free:
        if "turret" not in part and part.get("role") not in NEVER:
            above = next((link["turret"] for link in _chain(part, by_id)[1:] if "turret" in link), None)
            if above:
                part["turret"] = above

    def reached(part: dict) -> str | None:
        box = boxes[id(part)]
        y = _middle(box)[1]
        return next((name for name, t in turrets.items() if _meet(box, t, (0, 2), 0.3) and t[0][1] - 0.15 <= y <= t[1][1] + 0.4), None)

    for part in free:
        if part.get("role") == "gun" and "turret" not in part:
            name = reached(part)
            if name:
                part["turret"] = name
    # nobody said which part is the gun: whatever sticks out of the turret like a barrel is
    if "fires" in out and not any(p.get("role") == "gun" for p in parts):
        for part in free:
            if part.get("role") in (None, "turret") and _long(boxes[id(part)]):
                name = part.get("turret") or reached(part)
                if name and boxes[id(part)][1][2] > turrets[name][0][2] + 0.7 * (turrets[name][1][2] - turrets[name][0][2]):
                    part["role"], part["turret"] = "gun", name

    # what sits on a turret, or on the end of its barrel, goes round with it though nothing says so
    guns = [p for p in parts if p.get("role") == "gun" and "turret" in p]
    for part in free:
        if "turret" in part or part.get("parent") or part.get("role") in NEVER + ("gun",):
            continue
        box = boxes[id(part)]
        middle = _middle(box)
        for gun in guns:
            g = boxes[id(gun)]
            girth = max(g[1][0] - g[0][0], g[1][1] - g[0][1])
            axis = _middle(g)
            if ("role" not in part and abs(middle[0] - axis[0]) < 0.6 * girth and abs(middle[1] - axis[1]) < 0.6 * girth
                    and max(box[1][0] - box[0][0], box[1][1] - box[0][1]) < 3 * girth and _meet(box, g, (2,), 0.05) and middle[2] > axis[2]):
                part["role"], part["turret"] = "gun", gun["turret"]
                break
        else:
            for name, t in turrets.items():
                inside = all(t[0][i] - 0.05 <= box[0][i] and box[1][i] <= t[1][i] + 0.05 for i in (0, 2))
                if inside and box[0][1] >= (t[0][1] + t[1][1]) / 2 and box[0][1] <= t[1][1] + 0.1:
                    part["turret"] = name
                    break

    if guns and "fires" not in out and not no_fire:
        out["fires"] = dict(FIRES)
    if out["kind"] in ("thing", "tool") and "fires" in out:     # an emplacement is sat in and aimed, not picked up
        out["kind"] = "vehicle"
        out.pop("grip", None)
