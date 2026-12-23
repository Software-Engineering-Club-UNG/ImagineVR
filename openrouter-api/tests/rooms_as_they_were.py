"""The room plans of commit 2db537e, before large wings were kept out of each other (#253) and long rows were made to fit the ground (#254).

Whatever came out right then has to come out the same now: test_structures.py compares the two.
"""

import math

from imagine.structures import SIDES, THEMES, _sides


def normalize(raw: dict, frame=None, wide: bool = True) -> dict:
    # Import here to avoid a language <-> structures module cycle.
    from imagine.language import color, name_of, num, pick, vec, flag

    identity = name_of(raw.get("id"), "interior")
    theme = pick(raw.get("theme"), THEMES if wide else THEMES[1:], "plain" if wide else "dungeon")
    layout = pick(raw.get("layout"), ("chain", "hub"), "chain")
    source = raw.get("rooms")
    source = source if isinstance(source, list) and source else [{"id": "entry"}, {"id": "hall"}, {"id": "chamber"}]
    low, high = (2, 30) if wide else (4, 16)
    low_h, high_h = (2.2, 12) if wide else (2.5, 6)
    height = num(raw.get("height"), low_h, high_h, 3)
    halls = not wide or raw.get("halls") is not False and str(raw.get("halls")).strip().lower() != "false"
    rooms, zones, doors = [], [], []
    doorless = set()
    used = set()
    for i, value in enumerate(source[:5 if layout == "hub" else 8]):
        value = value if isinstance(value, dict) else {}
        name = name_of(value.get("id"), f"room_{i + 1}")
        suffix = 0
        while name in used:
            suffix += 1
            name = f"room_{i + 1}_{suffix}"
        used.add(name)
        raw_size = value.get("size")
        tall = height
        if isinstance(raw_size, (list, tuple)) and len(raw_size) == 3:
            # normalized CURRENT WORLD uses width,height,depth
            tall = num(raw_size[1], low_h, high_h, height) if wide else height
            raw_size = [raw_size[0], raw_size[2]]
        elif wide:
            tall = num(value.get("height"), low_h, high_h, height)
        size = vec(raw_size, 2, low, high) or [6, 8]
        room = {"id": name, "center": [0, 0, 0], "size": [size[0], tall, size[1]], "openings": []}
        if wide and "door" in value and (value["door"] is False or str(value["door"]).strip().lower() in ("false", "none", "open")):
            doorless.add(name)
        rooms.append(room)

    vectors = {"north": (0, 1), "east": (1, 0), "south": (0, -1), "west": (-1, 0)}
    opposite = {"north": "south", "south": "north", "east": "west", "west": "east"}
    for i in range(1, len(rooms)):
        a, b = rooms[0 if layout == "hub" else i - 1], rooms[i]
        side = ("north", "east", "south", "west")[i - 1] if layout == "hub" else "north"
        dx, dz = vectors[side]
        axis = 0 if dx else 2
        gap = 4 if halls else 0.4   # a corridor, or only the thickness of the wall the two rooms share
        distance = (a["size"][axis] + b["size"][axis]) / 2 + gap
        b["center"] = [a["center"][0] + dx * distance, 0, a["center"][2] + dz * distance]
        door_id = f"{identity[:16]}_door_{i}_{b['id'][:12]}"
        a["openings"].append({"side": side})
        if b["id"] in doorless:
            b["door"] = False
            b["openings"].append({"side": opposite[side]})
        else:
            b["openings"].append({"side": opposite[side], "door": door_id})
            doors.append({"id": door_id, "room": b["id"], "side": opposite[side], "state": "closed"})
        centre = [a["center"][0] + dx * (a["size"][axis] / 2 + gap / 2), 0,
                  a["center"][2] + dz * (a["size"][axis] / 2 + gap / 2)]
        through = min(height, a["size"][1], b["size"][1])
        zones.append({"id": f"corridor_{i}", "center": centre, "size": [gap if dx else 2, through, 2 if dx else gap],
                      "openings": [{"side": side}, {"side": opposite[side]}]})
    # An exterior door at the end of a branch; never conflict with a connected opening. Something
    # high in the air has none unless it is asked for: the way out of a cockpit is not a drop.
    altitude = num(raw.get("altitude"), 0, 80, 0) if wide else 0
    wants_exit = raw.get("exit")
    has_exit = not wide or (flag(wants_exit) if altitude > 0 else wants_exit is not False and str(wants_exit).strip().lower() != "false")
    if has_exit:
        exterior_room = rooms[1] if layout == "hub" and len(rooms) > 1 else rooms[0]
        exterior_side = "north" if layout == "hub" and len(rooms) > 1 else "south"
        exit_id = identity[:35] + "_exit"
        exterior_room["openings"].append({"side": exterior_side, "door": exit_id})
        doors.append({"id": exit_id, "room": exterior_room["id"], "side": exterior_side, "state": "closed"})
    if wide:
        for room, value in zip(rooms, source):
            value = value if isinstance(value, dict) else {}
            free = [side for side in SIDES if all(o["side"] != side for o in room["openings"])]
            asked = value["windows"] if "windows" in value else raw.get("windows")
            sides = _sides(asked, free)
            if sides:
                room["windows"] = sides
    zones = rooms + zones
    at = vec(raw.get("at"), 3, -100, 100) or [0, 0, 0]
    at[1] = 0
    yaw = num(raw.get("rot_y"), -360, 360, 0)
    # Keep every corner within the walking world. Move the centre back if necessary.
    x0 = min(z["center"][0] - z["size"][0] / 2 for z in zones)
    x1 = max(z["center"][0] + z["size"][0] / 2 for z in zones)
    z0 = min(z["center"][2] - z["size"][2] / 2 for z in zones)
    z1 = max(z["center"][2] + z["size"][2] / 2 for z in zones)
    # Recenter long chains while keeping the entry's local coordinate explicit.
    offset = [(x0 + x1) / 2, (z0 + z1) / 2]
    for z in zones:
        z["center"][0] -= offset[0]
        z["center"][2] -= offset[1]
    radius = math.hypot((x1 - x0) / 2, (z1 - z0) / 2) + 1
    wx, wz = at[0], at[2]
    if frame:
        fc, fs = math.cos(math.radians(frame[2])), math.sin(math.radians(frame[2]))
        wx, wz = frame[0] + wx * fc + wz * fs, frame[1] - wx * fs + wz * fc
    distance = math.hypot(wx, wz)
    allowed = max(0, 110 - radius)
    if distance > allowed:
        wx, wz = wx * allowed / distance, wz * allowed / distance
        if frame:
            dx, dz = wx - frame[0], wz - frame[1]
            at = [dx * fc - dz * fs, 0, dx * fs + dz * fc]
        else:
            at = [wx, 0, wz]
    # A theme is a starting look. Any of these, given, replaces its part of it: the interior of
    # anything at all is a theme plus its own colours and light.
    look = {key: color(raw.get(key)) for key in ("wall", "floor", "light")}
    look["brightness"] = num(raw.get("brightness"), 0, 1)
    # `enter` may name the room to stand in; said plainly, it is the first.
    entry = name_of(raw.get("enter")) if isinstance(raw.get("enter"), str) else ""
    entry = entry if wide and entry in used else str(raw.get("entry") or "")
    entry = entry if entry in used else rooms[0]["id"]
    enter = flag(raw.get("enter")) or (wide and isinstance(raw.get("enter"), str) and name_of(raw.get("enter")) in used)
    extra = {}
    if wide:
        extra = {"halls": None if halls else False, "exit": None if has_exit else False, "altitude": altitude or None,
                 "ceiling": pick(raw.get("ceiling"), ("flat", "vault"))}
        if extra["ceiling"] == "flat":
            extra["ceiling"] = None
    return {"id": identity, "theme": theme, "layout": layout, "height": height,
            "seed": int(num(raw.get("seed"), 0, 99999, 0)), "at": at, "rot_y": yaw,
            "enter": bool(enter), "entry": entry, "rooms": rooms,
            "zones": zones, "doors": doors, **{k: v for k, v in {**look, **extra}.items() if v is not None}}
