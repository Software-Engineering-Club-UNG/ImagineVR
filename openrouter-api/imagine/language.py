"""ImagineScript: the statements the model writes and the headset plays.

One rule runs through this file: repair, never refuse. A statement the model got slightly wrong
is clamped, trimmed or defaulted into something the headset can play. The only statements dropped
are ones with nothing usable left in them. (The previous version rejected a `blueprint` for any
fault in it, and the user watched the terminal say "rejected" while nothing appeared.)
"""

from __future__ import annotations

import difflib
import itertools
import math
from collections import deque

from . import air, exact, feedback, joints, names, targets, v3
from .catalog import Catalog
from .fix import color, flag, name_of, num, own_name, pick, points, read_json, shorten, shown, size3, text_of, vec  # noqa: F401  (re-exported)
from .waiting import spoken_of

STREAM_OPS = ("transcript", "status", "note", "think", "say", "error", "done")

SHAPES = ("cube", "sphere", "blob", "cylinder", "cone", "capsule", "pyramid", "wedge", "dome",
          "torus", "disc", "lathe", "slab", "tube")
KINDS = ("thing", "tool", "animal", "person", "vehicle", "flyer")
# and what they are called instead: a dragon of the kind "creature" was a thing, and stood there like one
KIND_ALIASES = {**dict.fromkeys("creature monster beast pet bird fish insect dragon dinosaur".split(), "animal"),
                **dict.fromkeys("human humanoid character npc people villager".split(), "person"),
                **dict.fromkeys("car truck boat ship bike motorcycle train".split(), "vehicle"),
                **dict.fromkeys("plane airplane aircraft helicopter spaceship spacecraft drone".split(), "flyer"),
                **dict.fromkeys("weapon gun".split(), "tool")}
AREAS = ("around", "front", "behind", "left", "right", "ring", "edges", "everywhere", "sky")
PLACES = ("front", "left", "right", "behind", "center", "above")
BEHAVIORS = ("wander", "chase", "flee", "still")
MOTIONS = ("none", "bob", "spin", "hover", "sway", "orbit", "drift")
FEATURES = ("river", "pond", "path", "terraces", "outcrops")
WHERES = ("shore", "high", "low", "steep", "flat")
ARRANGES = ("rows", "walls", "loose")
SIDES = ("north", "east", "south", "west")
KEEPS = ("sky", "terrain", "ambience", "weather")       # what a `clear` may leave
DOOR_STATES = ("open", "close", "toggle")
ANCHORS = ("top", "bottom")
EVENTS = ("hit", "near", "grab", "use", "every", "start")
ACTIONS = ("burst", "sound", "remove", "spawn", "tint", "scale", "say", "score", "explode", "launch", "respawn")
BURSTS = ("confetti", "sparks", "smoke", "sparkles", "dust", "splash", "fire")
SOUNDS = ("gunshot", "zap", "boom", "pop", "whoosh", "sparkle", "bell", "drum", "chime", "thud", "confetti", "none")

MAX_PARTS = 48
OPS = frozenset(("say", "think", "sky", "fog", "light", "terrain", "weather", "ambience", "physics", "player", "clear", "make",
                 "structure", "door", "spawn", "scatter", "give", "ride", "modify", "remove", "when"))
OP_ALIASES = {"blueprint": "make", "rule": "when", "sound": "ambience", "gravity": "physics", "delete": "remove", "change": "modify"}


def canonical(op, play: bool) -> str | None:
    """
    The statement a written `op` means to this headset, however the model spelt it, or None when it means none.
    Whoever decides anything by the kind of a statement asks here first: the checker, and each rule about who may write what.
    """
    op = str(op or "").strip().lower()
    op = OP_ALIASES.get(op, op)
    if play:
        op = v3.OP_ALIASES.get(op, op)
    # only what is a statement (`_part`, `_action` and the like are helpers, not things the model may call by name), and
    # nothing of the third version for a headset from before it, which would not know what to do with it
    return op if op in OPS or play and op in v3.OPS else None


def to_frame(header: str | None) -> list[float] | None:
    """`X-User-Pose` is `x,z,yaw` in world metres and degrees, or `home` for the middle of the world."""
    if not header or header.strip().lower() == "home":
        return None
    try:
        x, z, yaw = (float(p) for p in header.split(","))
    except ValueError:
        return None
    if not all(math.isfinite(v) for v in (x, z, yaw)):
        return None
    return [round(x, 2), round(z, 2), round(yaw, 1)]


def _to_world(frame: list[float] | None, p: list[float]) -> list[float]:
    if not frame:
        return p
    yaw = math.radians(frame[2])
    c, s = math.cos(yaw), math.sin(yaw)
    return [frame[0] + p[0] * c + p[2] * s, p[1], frame[1] - p[0] * s + p[2] * c]


def _to_user(frame: list[float] | None, p: list[float]) -> list[float]:
    if not frame:
        return p
    yaw = math.radians(frame[2])
    c, s = math.cos(yaw), math.sin(yaw)
    dx, dz = p[0] - frame[0], p[2] - frame[1]
    return [dx * c - dz * s, p[1], dx * s + dz * c]


def _heading(degrees: float) -> float:
    """A turn as the model would write it: over -180, up to 180."""
    turn = round(degrees, 1) % 360
    return round(turn - 360 if turn > 180 else turn, 1)


# the assets that are plain shapes: they lie square to the user, and everything else turns to face them
PLAIN = frozenset((*SHAPES, "plank"))
_QUARTERS = ("front", "right", "behind", "left")


def _stands(stmt: dict) -> list[float]:
    """Where a spawn that names a `place` is put (Spawn in ObjectSystem.cs), but for the room a very big thing is given."""
    d = stmt.get("distance", 4.0)
    x, y, z = {"left": (-d, 0.0, 0.0), "right": (d, 0.0, 0.0), "behind": (0.0, 0.0, -d), "center": (0.0, 0.0, 0.0),
               "above": (0.0, max(d, 3.0), 0.0)}.get(stmt.get("place"), (0.0, 0.0, d))
    return [x, y + stmt.get("height", 0.0), z]


def _faces(stmt: dict, at: list[float]) -> float:
    """The turn a spawn standing there has before its own `rot_y` is added."""
    return 0.0 if stmt.get("asset") in PLAIN else math.degrees(math.atan2(-float(at[0]), -float(at[2])))


def _is_point(value) -> bool:
    return isinstance(value, list) and len(value) == 3


def reframe(stmt: dict, frame: list[float] | None) -> dict:
    """The same statement as seen from where the user stands now: the model only ever sees user-relative positions.

    A place is moved and turned, a direction is only turned, and what a statement left unsaid (a road
    with no `at` runs through where they stood; a thing faces them) is said once they are elsewhere.
    Written back by the model from here, each would stand where it stands and point where it points.
    """
    old = stmt.get("frame")
    out = {k: v for k, v in stmt.items() if k != "frame"}
    if old == frame or out.get("room"):     # room-local: where the user stands is nothing to it
        return out
    op = out.get("op")
    turn = (old[2] if old else 0.0) - (frame[2] if frame else 0.0)

    def move(p):
        return [round(v, 2) + 0.0 for v in _to_user(frame, _to_world(old, p))]

    def swing(v):
        return [round(c, 3) + 0.0 for c in _to_world([0.0, 0.0, turn], v)]

    def head(d: dict, by: float = turn, key: str = "rot_y") -> dict:
        now = _heading(d.get(key, 0.0) + by)
        return {**d, key: now} if now or key in d else d

    def actions(listed):
        """Actions that name a place (`teleport to`, `spawn at`, `checkpoint at`) or a way to face, seen from here."""
        done = [{**a, **{k: move(a[k]) for k in ("to", "at") if _is_point(a.get(k))}} for a in listed]
        return [head(a, key="face") if "face" in a else a for a in done]

    if op == "spawn" and "on" in out:       # where it is on that, and how it is turned there, is nothing to the user's place
        if _is_point(out.get("at")):
            out["at"] = move(out["at"])
    elif op == "spawn":
        was = out["at"] if _is_point(out.get("at")) else _stands(out)
        out = {k: v for k, v in out.items() if k not in ("place", "distance", "height")}
        out["at"] = move(was)
        if "path" not in out:       # what travels faces along its path
            # those in a ring are turned to its middle, wherever that is seen from
            out = head(out, _faces(out, was) - _faces(out, out["at"]) + (0.0 if out.get("ring") else turn))
        if _is_point(out.get("step")):
            out["step"] = swing(out["step"])
    elif op == "road" and "points" not in out:
        out = head({**out, "at": move(out.get("at") or [0.0, 0.0, 0.0])})
    elif _is_point(out.get("at")):
        out["at"] = move(out["at"])
    pushes = op == "zone" and isinstance(out.get("effect"), dict) and "push" in out["effect"]
    # (a zone fixed to a thing is only told where the user stood when it pushes: see Checker._placed)
    if op == "structure" or op == "zone" and "size" in out and out.get("shape") != "sphere" and ("on" not in out or pushes):
        out = head(out)
    for key in ("along", "path", "points"):
        if key in out:
            out[key] = [move(p) for p in out[key]]
    if isinstance(out.get("regions"), list):
        out["regions"] = [head(r) if "size" in r else r for r in ({**r, "at": move(r["at"])} for r in out["regions"])]
    if isinstance(out.get("board"), dict) and "at" in out["board"]:
        out["board"] = head({**out["board"], "at": move(out["board"]["at"])})
    if pushes:
        out["effect"] = {**out["effect"], "push": swing(out["effect"]["push"])}
    if op == "weather" and "wind_dir" in out:
        out = head(out, key="wind_dir")
    if op == "joint":
        if isinstance(out.get("to"), list):
            out["to"] = move(out["to"])
        axis = joints.axis_of(out)
        if axis and turn % 360:
            out["axis"] = swing(axis)
    for key in ("do", "enter"):
        if isinstance(out.get(key), list):
            out[key] = actions(out[key])
    if op == "scatter" and "along" not in out:
        # the side of them it was put on (loose things go in front unless told) is by now another side
        side = out.get("area") or ("front" if out.get("physics") else None)
        if side in _QUARTERS and round(turn / 90) % 4:
            out["area"] = _QUARTERS[(_QUARTERS.index(side) + round(turn / 90)) % 4]
        centre = move([0.0, 0.0, 0.0])
        if abs(centre[0]) + abs(centre[2]) > 3:
            out["around"] = centre   # where its middle is now, since they have walked on
    return out


def same_person(was: dict | None, now: dict | None, edited: bool = False) -> bool:
    """Is whoever has this id still who they were? What was said to one character must never reach another.

    A character is their name and their persona. Spawned again with the same ones they have only been
    moved or dressed differently; with another they are someone else. A `modify` (`edited`) may also
    rename them or change their mind, but not both at once.
    """
    if was is None or now is None:
        return False
    named, told = ((was.get(key), now.get(key)) for key in ("name", "persona"))
    if edited:
        return not (told[0] and told[1] != told[0]) or bool(named[0]) and named[0] == named[1]
    if any(a and b and a != b for a, b in (named, told)):
        return False
    return any(a and a == b for a, b in (named, told)) or (not any(named + told) and was.get("asset") == now.get("asset"))


# ---------------------------------------------------------------------------- the world as the server knows it

_EDITS = itertools.count(1)      # one count for all worlds, so that it never starts again under one that is cleared

# what a `modify` says of itself, of a scatter alone, or of a ride alone
_NOT_OF_A_THING = frozenset(("op", "id", "t", "count", "grip", "accel", "drive", "move", "turn", "frame"))


def _placed_by(merged: dict, stmt: dict, key: str) -> dict:
    """What only one field of a merged statement needs: where the user stood when that field was said, not since."""
    if key in stmt and "frame" not in stmt:
        merged.pop("frame", None)
    return merged


class WorldState:
    """What has been built, kept as the statements that built it. This is all the model is shown."""

    def __init__(self, catalog: Catalog | None = None):
        self.catalog = catalog                  # the library the headset has, to know what a `modify` names (targets.py)
        self.globals: dict[str, dict] = {}      # sky, terrain, weather, ambience, physics, player, ride
        self.things: dict[str, dict] = {}       # id -> spawn | scatter | give
        self.made: dict[str, dict] = {}         # name -> a one-line summary of a `make`
        self.models: dict[str, dict] = {}       # and the `make` itself, for when it is to be made finer
        self.rules: dict[str, dict] = {}        # id -> when
        self.structure: dict | None = None
        self.extras: dict[str, dict] = {}       # "road:main", "zone:cup", "var:score", "stage:gate", "fx:fire_1" -> the statement
        self.sounds: dict[str, int] = {}        # name -> layers, of each `sfx` defined
        self.story: dict | None = None
        self.edits: dict[str, int] = {}         # name -> when a statement last said something of it: larger is later (see _forget)
        # with each character: (what the user said, what they answered). It lasts as long as they do.
        self.talk: dict[str, deque[tuple[str, str]]] = {}
        # what the headset may have beyond the statements above, for whoever asks if a game can still be played (playable.py)
        self.brought: dict[str, dict] = {}      # id -> what a rule or a stage may have put there, even one replaced since
        self.went: set[str] = set()             # stages the game was sent to
        # what the headset made of it (feedback.py), under the names `entries` has for things
        self.source: dict[str, tuple | None] = {}   # -> the line of the turn that it stands by
        self.came: dict[str, feedback.Came] = {}    # -> what became of that, if not simply what it says
        self.undone: list[tuple] = []               # changes of the turn before this one that came to nothing
        self.unsent: tuple | None = None            # what `source` says of a statement until it is sent, if that is known at all
        self.sure = 0                               # the request with which the headset last said all of it: of what was sent before that it is known
        self._auto = 0

    @property
    def size(self) -> str:
        """How big the ground is: normal, wide or vast."""
        return self.globals.get("terrain", {}).get("size") or "normal"

    def zones(self) -> set[str]:
        return {key[5:] for key in self.extras if key.startswith("zone:")}

    def parts(self) -> list[str]:
        """The ids of the rooms and the doors of the interior."""
        found = [part for kind in ("rooms", "doors") for part in (self.structure or {}).get(kind) or []]
        return [part["id"] for part in found if isinstance(part, dict) and isinstance(part.get("id"), str)]      # (a saved place may hold anything)

    def cast(self) -> dict[str, dict]:
        """Everyone who can be spoken to: things given a persona or a name."""
        return {key: thing for key, thing in self.things.items() if thing.get("persona") or thing.get("name")}

    def next_id(self, base: str) -> str:
        while True:
            self._auto += 1
            candidate = shorten(f"{base}{self._auto}")      # (a longer one is read as another name when it is spoken of)
            if candidate not in self.things and candidate not in self.rules and not any(k.endswith(":" + candidate) for k in self.extras):
                return candidate

    def targets(self, name: str) -> list[str]:
        """The ids of every thing a `modify` of this name changes."""
        return targets.targets(name, self.things, self.catalog, self.made)

    def uses(self, asset: str) -> bool:
        """Whether anything here is one of these, or would bring one."""
        used: set[str] = set()
        for stmt in (*self.globals.values(), *self.things.values(), *self.extras.values(), *self.rules.values()):
            names.renamed(stmt, str, str, str, lambda name: used.add(name) or name)
        return asset in used

    def apply(self, stmt: dict) -> None:
        op, name = stmt["op"], stmt.get("id") or stmt.get("name")
        name = name if isinstance(name, str) else ""
        changed = self.targets(name) if op == "modify" and name != "ride" else []       # "ride" is always what they ride, never a thing that has the name
        if op == "arrange":
            changed = stmt["ids"]
        before = {who: self.things.get(who) for who in self.talk}
        self._apply(stmt, changed)
        # removed, cleared away or replaced by someone else: whoever has the id next has not met the user
        for who, was in before.items():
            if not same_person(was, self.things.get(who), op == "modify"):
                self.talk.pop(who, None)
        when = next(_EDITS)
        self.edits.update((each, when) for each in (name, *changed) if each)
        key = feedback.key_of(stmt)
        if key:
            self.source[key] = self.unsent
            self.came.pop(key, None)        # that was of the statement before this one
        if name:
            self.undone = [change for change in self.undone if change[1] != name]       # and so was that
        # what puts nothing there has taken something away, or was said of nothing here, when no thing has the name it gives
        if op in ("clear", "structure") or name and not key and name not in self.things:
            self._forget()
            if op == "clear":
                self.undone = [change for change in self.undone if change[1] in self.edits]

    def _forget(self) -> None:
        """
        What is kept beside the statements goes with what it is about: no later prompt is worked out by it, and nothing that
        has the name next is taken for what had it before. Only a name the game here still speaks of keeps the moment it was
        last spoken of itself: by that playable.py knows what was taken away on purpose.
        """
        here = feedback.standing(self)
        self.source = {key: by for key, by in self.source.items() if key in here}
        self.came = {key: came for key, came in self.came.items() if key in here}
        names = {key.split(":", 1)[1] for key in here if ":" in key}
        gone = self.edits.keys() - names - set(self.parts())
        for name in gone and gone.difference(*map(spoken_of, (*self.rules.values(), *self.extras.values()))):
            del self.edits[name]

    def _apply(self, stmt: dict, changed: list[str]) -> None:
        """`changed`: the ids of the things a `modify` is about."""
        op = stmt["op"]
        if op in ("when", "stage"):
            self.brought.update(v3.brought(stmt))
        if op == "clear":
            keep = set(stmt.get("keep", []))
            if stmt.get("everything"):
                unsent, sure = self.unsent, self.sure
                self.__init__(self.catalog)
                self.unsent, self.sure = unsent, sure
                return
            self.globals = {k: v for k, v in self.globals.items() if k in keep or k == "player"}
            self.things = {k: v for k, v in self.things.items() if v["op"] == "give"}
            self.rules = {}
            self.structure = None
            self.extras = {}
            self.story = None
            self.brought = {k: v for k, v in self.brought.items() if v["op"] == "give"}
            self.went = set()
        elif op in ("sky", "terrain"):
            old = self.globals.get(op, {})
            # another sky, or another kind of ground, is all new. The kind it is already is still that ground: the headset
            # changes what is said about it and keeps the rest (`Apply` in TerrainSystem.cs)
            anew = stmt.get("preset") if op == "sky" else stmt.get("type") and stmt["type"] != old.get("type")
            merged = stmt if anew else {**old, **stmt}
            if op == "terrain" and "size" not in merged and old.get("size"):
                merged = {**merged, "size": old["size"]}     # a new kind of ground keeps the size it had
            self.globals[op] = _placed_by({k: v for k, v in merged.items() if k not in ("t", "image_url")}, stmt, "regions")
        elif op == "weather":
            air.remember(self.globals, stmt)
        elif op in ("ambience", "physics", "fog", "light", "style"):
            self.globals[op] = stmt
        elif op == "player":
            # where they were put is not a standing fact about them; the rest is
            self.globals[op] = {**self.globals.get(op, {}), **{k: v for k, v in stmt.items() if k not in ("at", "face", "frame")}}
        elif op == "ride":
            if stmt.get("asset") == "none":
                self.globals.pop("ride", None)
            else:
                self.globals["ride"] = stmt
        elif op in ("road", "zone", "fx", "joint"):
            self.extras[f"{op}:{stmt['id']}"] = stmt
        elif op == "var":
            self.extras[f"var:{stmt['name']}"] = stmt
        elif op == "stage":
            if "id" in stmt:
                self.extras[f"stage:{stmt['id']}"] = stmt
            if "go" in stmt or stmt.get("first"):
                self.went.add(stmt.get("go") or stmt["id"])
        elif op == "hud":
            old = self.globals.get("hud", {})
            if "objective" in stmt:     # another objective, and what the one before it was about is not marked for it
                old = {k: v for k, v in old.items() if k != "at"}
            kept = _placed_by({k: v for k, v in {**old, **stmt}.items() if k not in ("banner", "seconds")}, stmt, "board")
            if stmt.get("hide"):
                self.globals.pop("hud", None)
            elif len(kept) > 1:
                self.globals["hud"] = kept
        elif op == "music":
            if stmt.get("stop"):
                self.globals.pop("music", None)
            else:
                self.globals["music"] = stmt
        elif op == "sfx":
            self.sounds[stmt["name"]] = len(stmt["layers"])
        elif op == "story":
            self.story = {**(self.story or {}), **{k: v for k, v in stmt.items() if k != "op"}}
        elif op == "make":
            self.made[stmt["name"]] = {"kind": stmt.get("kind", "thing"), "parts": len(stmt["parts"]), "fires": "fires" in stmt}
            self.models[stmt["name"]] = stmt
        elif op == "structure":
            self.things = {k: v for k, v in self.things.items() if not v.get("room")}
            self.structure = stmt
        elif op == "door" and self.structure:
            for door in self.structure["doors"]:
                if door["id"] == stmt["id"]:
                    if stmt["state"] in ("lock", "unlock"):
                        door["locked"] = stmt["state"] == "lock"
                        door["state"] = "closed" if stmt["state"] == "lock" else door["state"]
                    else:
                        door["state"] = ("closed" if door["state"] == "open" else "open") if stmt["state"] == "toggle" else ("closed" if stmt["state"] == "close" else "open")
        elif op in ("spawn", "scatter", "give"):
            self.things[stmt["id"]] = stmt
            under = self.things.get(stmt.get("on"))
            if under and stmt.get("physics"):       # what is loose lies on a body: the headset gives it one if it had none
                self.things[stmt["on"]] = {**under, "solid": True}
        elif op == "modify":
            if stmt["id"] == "ride" and "ride" in self.globals:
                self.globals["ride"] = {**self.globals["ride"], **{k: v for k, v in stmt.items() if k not in ("op", "id", "t") and v is not None}}
            for key in changed:
                if "move" in stmt or "turn" in stmt:
                    self.things[key] = exact.shifted(self, key, stmt.get("move"), stmt.get("turn"), stmt.get("frame"))
                if "move" in stmt or "turn" in stmt or "scale" in stmt:
                    exact.unsettled(self, key)
                thing = self.things[key]
                new = {k: v for k, v in stmt.items() if k not in _NOT_OF_A_THING}
                if "count" in stmt and thing["op"] == "scatter":
                    if stmt["count"] == 0:
                        self.things.pop(key)
                        continue
                    new["count"] = stmt["count"]
                if "scale" in stmt:
                    new["scale"] = targets.resized(thing, stmt["scale"])
                self.things[key] = {k: v for k, v in {**thing, **new}.items() if v is not None}     # (null: it was taken off, see exact.py)
        elif op == "remove":
            if self.structure and self.structure["id"] == stmt["id"]:
                self.structure = None
                self.things = {k: v for k, v in self.things.items() if not v.get("room")}
            self.things.pop(stmt["id"], None)
            self.rules.pop(stmt["id"], None)
            for key in [k for k, v in self.extras.items() if k.startswith("joint:") and stmt["id"] in joints.ends(v)]:
                self.extras.pop(key)
            for key in [k for k in self.extras if k.split(":", 1)[1] == stmt["id"]]:
                self.extras.pop(key)
            self.went.discard(stmt["id"])
            if stmt["id"] in self.brought and not any(stmt["id"] in v3.brought(s) for s in (*self.rules.values(), *self.extras.values())):
                self.brought.pop(stmt["id"])        # taken away, and nothing here would bring it again
        elif op == "when":
            self.rules[stmt["id"]] = stmt

    def entries(self, frame: list[float] | None = None) -> list[tuple[str, dict, str]]:
        """
        Everything here, in the order it is shown: a key ("thing:car", "when:rule_1"), the statement as seen from where the
        user stands, and its line. The key is empty for what every call has to know, whatever it is about.
        """
        import json

        def marked(name: str) -> str:
            return feedback.mark(name, self.came[name]) if name in self.came else ""

        def entry(key: str, stmt: dict, name: str = "") -> tuple[str, dict, str]:
            name = name or key
            seen = reframe(feedback.moved(stmt, self.came.get(name), _to_user), frame)
            return key, seen, json.dumps(seen, separators=(",", ":")) + marked(name)

        out = [entry("", s, name) for name, s in self.globals.items()]
        if self.story:
            out.append(("", self.story, "(the story: " + "; ".join(f"{k}: {v}" for k, v in self.story.items()) + ")"))
        if self.structure:
            out.append(entry("", self.structure, "structure"))
        out += [entry(key, s) for key, s in self.extras.items() if key.startswith("road:")]
        for name, info in self.made.items():
            out.append((f"made:{name}", {"op": "make", **info},
                        f'(you made "{name}": {info["kind"]}, {info["parts"]} parts{", fires" if info["fires"] else ""})' + marked(f"made:{name}")))
        for name in self.sounds:
            out.append((f"sound:{name}", {"op": "sfx"}, f'(you defined the sound "{name}")' + marked(f"sound:{name}")))
        out += [entry(f"thing:{key}", s) for key, s in self.things.items()]
        out += [entry(key, s) for key, s in self.extras.items() if not key.startswith("road:")]
        out += [entry(f"when:{key}", s) for key, s in self.rules.items()]
        return out + [("", {"op": "note"}, line) for line in feedback.notes(self)]

    @staticmethod
    def page(lines: list[str], user_state: str = "", play_state: str = "") -> str:
        lines = lines or ["(empty: the dark room)"]
        if user_state:
            lines = [*lines, "USER RIGHT NOW: " + user_state]
        if play_state:
            lines = [*lines, "PLAY RIGHT NOW: " + play_state]
        return "\n".join(lines)

    def render(self, frame: list[float] | None = None, user_state: str = "", play_state: str = "") -> str:
        """All of it. What a call is shown when that is too much is focus.py's to say."""
        return self.page([line for _, _, line in self.entries(frame)], user_state, play_state)


# ---------------------------------------------------------------------------- statements

def parse_line(line: str) -> dict | None:
    """One line of model output as a statement, or None. Tolerates code fences and trailing commas."""
    text = line.strip().rstrip(",")
    if text.startswith("```") or not text.startswith("{"):
        return None
    stmt = read_json(text)
    return stmt if isinstance(stmt, dict) and isinstance(stmt.get("op"), str) else None


class Checker(v3.V3):
    """Turns what the model wrote into what the headset plays. One per turn."""

    def __init__(self, catalog: Catalog, world: WorldState, frame: list[float] | None = None, structures: bool = False,
                 wide: bool | None = None, play: bool = False, gen: bool = False, only: tuple[str, ...] | None = None, shelf: bool = False,
                 exactly: bool = False, goal: bool = False):
        self.catalog = catalog
        self.world = world
        world.catalog = catalog
        self.frame = frame
        self.structures = structures
        self.wide = structures if wide is None else wide   # the client builds the second version of interiors
        self.play = play                                   # the client plays the third version of the language (v3.py)
        self.gen = gen and play                            # ...and can fetch what is generated for it by URL
        self.shelf = shelf and play                        # its saves can be renamed, and deleted ones fetched back
        self.exactly = exactly and play                    # it can change what stands by exact amounts (exact.py)
        self.goal = goal and play                          # it marks what an objective is about (`goal-v1`)
        self.only = only                                   # when set, the only statements this turn may write
        self.problem: str | None = None
        self.remark: str | None = None    # what the user should know of a statement that is played, but not quite as it was asked for
        self.missing: list[str] = []      # asset names used that neither the catalog nor a `make` provides
        self.made_now: set[str] = set()
        self.called = lambda name: name   # what the world calls a thing that whoever is writing calls this (names.py)
        self.theirs = lambda asset: False  # whether an asset is another's, who writes at the same time
        self.making = ""                  # the asset that is being read just now

    @property
    def limit(self) -> float:
        """How far from the middle a position may be written: past the edge of the ground, for what hangs in the sky."""
        return max(200.0, v3.reach_of(self.world.size) + 100.0) if self.play else 200.0

    @property
    def reach(self) -> float:
        """How far out things may be scattered over the ground."""
        return v3.reach_of(self.world.size) if self.play else 115.0

    # ---- assets

    def _made(self, asset: str) -> bool:
        # (one the headset failed to make is remembered and not had: named again, it is made again)
        return asset in self.made_now or asset in self.world.made and not (f"made:{asset}" in self.world.came and self.world.came[f"made:{asset}"].missing)

    def knows(self, asset: str) -> bool:
        return self._made(asset) or self.catalog.has("asset", asset)

    def makes(self, raw: dict) -> str:
        """What the asset a `make` defines is called. The library gives up none of its names (`Library.Register`), so one that is taken gets one of its own."""
        name = name_of(raw.get("name") or raw.get("id") or raw.get("asset"), "thing")
        return own_name(name) if self.catalog.has("asset", name) else name

    def meant(self, name: str, scale=None) -> str:
        """
        Of a name in the library, the asset that was made under it: from the moment it is made, and in later turns for as long
        as something here is one. A plain shape pulled out to a floor or a wall is still that shape, whatever was named after it.
        """
        own = own_name(name)
        if not self._made(own) or not self.catalog.has("asset", name) or own == self.making or self.theirs(own):
            return name
        if name in PLAIN and isinstance(scale, list) and len(set(map(str, scale))) > 1:
            return name
        return own if own in self.made_now or self.world.uses(own) else name

    def asset(self, value, strict: bool, scale=None) -> str | None:
        """The asset a statement names. With `strict`, an unknown one returns None and is remembered as missing."""
        name = self.meant(name_of(value), scale)
        if not name:
            return None
        if self.knows(name):
            return name
        exact = self.catalog.alias("asset", name)
        if exact:
            return exact
        if strict:
            if name not in self.missing:
                self.missing.append(name)
            return None
        return self.catalog.nearest("asset", name) or name   # the headset shows an unknown name as a labelled block

    # ---- one statement

    def check(self, raw: dict, strict: bool = True) -> dict | None:
        """The repaired statement, taken as played, or None when it cannot be played (or must wait for a missing asset)."""
        stmt = self.repair(raw, strict)
        if stmt is not None:
            self.commit(stmt)
        return stmt

    def commit(self, stmt: dict) -> None:
        """A repaired statement is on its way to the headset: the world remembers it."""
        if stmt["op"] == "clear" and stmt.get("everything"):
            self.made_now.clear()     # the headset forgets what was made, and so must whoever is asked if it is there
        self.world.apply(stmt)
        if stmt["op"] == "clear":
            # Either kind of clear brings the user back to the middle of the world, facing along it (`Vehicle.Home`,
            # from `World.Clear` and `ResetToDark`): what this turn writes from here on is written from there.
            self.frame = None

    def repair(self, raw: dict, strict: bool = True) -> dict | None:
        """The repaired statement, with the world left as it was: what is not going to be played is not to be remembered."""
        self.remark = None
        op = canonical(raw.get("op"), self.play)
        if op is None:
            return None
        if self.only is not None and op not in self.only:
            return None
        handler = getattr(self, "_" + op, None)
        if handler is None:
            return None
        stmt = handler(raw, strict) if op in ("spawn", "scatter", "give", "ride") else handler(raw)
        if stmt is None:
            return None
        stmt = {"op": op, **{k: v for k, v in stmt.items() if v is not None}, **(dict.fromkeys(exact.cleared(raw, stmt)) if op == "modify" and self.exactly else {})}
        if op == "modify" and not stmt.keys() - {"op", "id"}:
            # nothing in it is something an edit can set: played, it would change nothing and still use up the user's one undo
            self.problem = self.remark or f'Nothing changed on "{stmt["id"]}": that is not something I can change about it.'
            return None
        t = num(raw.get("t"), 0.2, 120 if op == "sky" else 6)
        if t is not None and op in ("sky", "terrain", "clear", "spawn", "scatter", "remove", "modify"):
            stmt["t"] = t
        if self.frame and op in ("spawn", "scatter", "give", "ride", "structure") and not stmt.get("room"):
            stmt["frame"] = self.frame
        elif self.frame and self.play and self._placed(op, stmt):
            stmt["frame"] = self.frame
        if self.frame and "wind_dir" in stmt:       # written as the user faces; the headset has no frame for a wind
            stmt["wind_dir"] = _heading(stmt["wind_dir"] + self.frame[2])
        return stmt

    @staticmethod
    def _placed(op: str, stmt: dict) -> bool:
        """Does this statement of the third version say where something is? Then it needs to say where the user stood."""
        if op in ("road", "zone", "fx"):
            return "on" not in stmt or "push" in stmt.get("effect", {})     # what is fixed to a thing may still push a way
        if op == "modify":
            return "move" in stmt
        if op == "joint":     # an axis is written as the user faces too, even with no point given
            return True
        if op in ("when", "stage"):
            return any("face" in a or isinstance(a.get("to"), list) or isinstance(a.get("at"), list) for a in stmt.get("do", []) + stmt.get("enter", []))
        return op == "sculpt" or (op == "terrain" and "regions" in stmt) or (op == "player" and "at" in stmt) or (op == "hud" and "board" in stmt)

    # ---- talk

    def _say(self, raw):
        text = shown(" ".join(str(raw.get("text", "")).split()))[:320].rstrip()
        return {"text": text} if text else None

    _think = _say

    # ---- the place

    def _sky(self, raw):
        out = {}
        if raw.get("preset"):
            out["preset"] = self.catalog.resolve("sky", raw["preset"])[0]
        for key in ("top", "horizon", "bottom", "sun_color", "cloud_color", "fog_color"):
            out[key] = color(raw.get(key))
        for key, lo, hi in (("sun_elevation", -90, 90), ("sun_azimuth", 0, 360), ("sun_size", 0, 1), ("stars", 0, 1), ("clouds", 0, 1),
                            ("moon", 0, 1), ("aurora", 0, 1), ("nebula", 0, 1), ("fog", 0, 1)):
            out[key] = num(raw.get(key), lo, hi)
        if self.play:
            self._sky_v3(raw, out)
        return out if any(v is not None for v in out.values()) else {"preset": "morning"}

    def _fog(self, raw):
        return {"density": num(raw.get("density"), 0, 1, 0.3), "color": color(raw.get("color"))}

    def _light(self, raw):
        out = {"intensity": num(raw.get("intensity"), 0, 3), "color": color(raw.get("color")), "ambient": color(raw.get("ambient"))}
        return out if any(v is not None for v in out.values()) else None

    def _terrain(self, raw):
        out = {}
        if raw.get("type"):
            out["type"] = self.catalog.resolve("terrain", raw["type"])[0] or "rolling"
        if raw.get("material"):
            out["material"] = self.catalog.resolve("material", raw["material"])[0]
        if raw.get("patches"):
            out["patches"] = self.catalog.resolve("material", raw["patches"])[0]
        if isinstance(raw.get("features"), list):
            out["features"] = [f for f in (pick(v, FEATURES) for v in raw["features"]) if f]
        for key in ("height", "roughness", "grid"):
            out[key] = num(raw.get(key), 0, 1)
        for key in ("tint", "grid_color", "water_color"):
            out[key] = color(raw.get(key))
        out["seed"] = num(raw.get("seed"), 0, 99999)
        if self.play:
            self._terrain_v3(raw, out)
        return out if any(v is not None for v in out.values()) else {"type": "rolling"}

    def _weather(self, raw):
        kind = self.catalog.resolve("weather", raw.get("type") or "none")[0] or "none"
        out = {"type": kind, "intensity": num(raw.get("intensity"), 0, 1), "color": color(raw.get("color"))}
        if self.play:
            air.weather(raw, out, self.catalog)
        return out

    def _ambience(self, raw):
        loop = self.catalog.resolve("ambience", raw.get("loop") or raw.get("type") or "")[0]
        return {"loop": loop, "volume": num(raw.get("volume"), 0, 1)} if loop else None

    def _physics(self, raw):
        return {"gravity": num(raw.get("gravity"), -0.5, 2, 1)}

    def _player(self, raw):
        if self.play:
            return self._player_v3(raw)
        return {"scale": num(raw.get("scale"), 0.05, 20, 1)}

    def _clear(self, raw):
        if flag(raw.get("everything")):
            return {"everything": True}
        keep = raw.get("keep") if isinstance(raw.get("keep"), list) else []
        keep = [k for k in (pick(v, KEEPS) for v in keep) if k]
        return {"keep": keep or None}

    # ---- making things

    def _part(self, raw) -> dict | None:
        if not isinstance(raw, dict):
            return None
        shape = pick(raw.get("shape"), SHAPES) or {"box": "cube", "block": "cube", "plank": "cube", "ball": "sphere", "ring": "torus",
                                                   "tyre": "torus", "plate": "disc", "pipe": "tube", "ramp": "wedge"}.get(str(raw.get("shape", "")).lower(), "cube")
        part = {"shape": shape, "id": name_of(raw.get("id")) or None, "parent": name_of(raw.get("parent")) or None}
        part["position"] = vec(raw.get("position", raw.get("at")), 3, -60, 60)
        part["rotation"] = vec(raw.get("rotation", raw.get("rot")), 3, -360, 360)
        scale = size3(raw.get("scale", raw.get("size")), 0.002, 80)
        part["scale"] = [scale] * 3 if isinstance(scale, float) else scale
        part["color"] = color(raw.get("color", raw.get("tint")))
        part["color_top"] = color(raw.get("color_top"))
        part["emission"] = num(raw.get("emission", raw.get("glow")), 0, 3)
        part["bevel"] = num(raw.get("bevel"), 0, 1)
        taper = raw.get("taper")
        part["taper"] = vec(taper, 2, 0, 3) or num(taper, 0, 3)
        part["rough"] = num(raw.get("rough"), 0, 0.6)
        part["seed"] = num(raw.get("seed"), 0, 9999)
        part["sides"] = num(raw.get("sides"), 3, 24)
        part["radius"] = num(raw.get("radius"), 0.002, 5)
        part["thickness"] = num(raw.get("thickness"), 0.002, 20)
        part["mirror"] = "x" if raw.get("mirror") in ("x", True, "X") else None
        part["anchor"] = pick(raw.get("anchor"), ANCHORS)
        repeat = num(raw.get("repeat"), 2, 16)
        step = vec(raw.get("step"), 3, -40, 40)
        if repeat and step:
            part["repeat"], part["step"] = int(repeat), step
        if self.play:
            self._part_v3(raw, part)
            shape = part["shape"]
        # a shape that needs a drawing and did not get a usable one becomes the nearest plain shape, not nothing
        if shape == "lathe":
            part["profile"] = points(raw.get("profile"), 2, 16, 0, 60)
            if part["profile"] is None:
                part["shape"] = "cylinder"
        elif shape == "slab":
            outline = points(raw.get("outline"), 2, 24, -60, 60)
            part["outline"] = outline if outline and len(outline) >= 3 else None
            if part["outline"] is None:
                part["shape"] = "cube"
        elif shape == "tube":
            part["points"] = points(raw.get("points"), 3, 16, -60, 60)
            if part["points"] is None:
                part["shape"] = "capsule"
        return {k: v for k, v in part.items() if v is not None}

    def _make(self, raw):
        self.making = name = self.makes(raw)
        most = v3.MAX_PARTS if self.play else MAX_PARTS
        parts = [p for p in (self._part(r) for r in (raw.get("parts") if isinstance(raw.get("parts"), list) else [])[:most]) if p]
        if not parts:
            parts = [{"shape": "cube", "scale": [0.5, 0.5, 0.5], "color": "#C8C8D0"}]
        out = {"name": name, "kind": KIND_ALIASES.get(name_of(raw.get("kind")), pick(raw.get("kind"), KINDS, "thing")), "parts": parts}
        fires = raw.get("fires")
        if fires is not None and fires is not False:
            fires = fires if isinstance(fires, dict) else {}
            if not (self.play and out["kind"] in ("vehicle", "flyer", "animal", "person")):
                out["kind"] = "tool"     # in the third version a tank, a jet or a dragon may shoot and still be what it is
            out["fires"] = {k: v for k, v in {
                "sound": pick(fires.get("sound"), SOUNDS, "zap"),
                "every": num(fires.get("every", fires.get("cooldown")), 0.05, 5, 0.25),
                "auto": flag(fires.get("auto")) or None,
                "speed": num(fires.get("speed"), 2, 80),
                "size": num(fires.get("size"), 0.2, 6),
                "pellets": num(fires.get("pellets"), 1, 12),
                "spread": num(fires.get("spread"), 0, 30),
                "color": color(fires.get("color")),
                "muzzle": vec(fires.get("muzzle"), 3, -5, 5),
                "shoots": self._shoots(fires.get("shoots") or fires.get("projectile")),
            }.items() if v is not None}
        if out["kind"] == "tool":
            out["grip"] = vec(raw.get("grip"), 3, -5, 5)
        if self.play:
            self._make_v3(raw, out)
        self.making = ""
        self.made_now.add(name)
        if name in self.missing:
            self.missing.remove(name)
        return out

    def _shoots(self, value) -> str | None:
        """What a gun throws in place of a ball of light: a kind of burst, or any asset there is."""
        name = name_of(value)
        if not name or name in BURSTS:
            return name or None
        found = self.asset(name, strict=False)
        return found if found and self.knows(found) else None

    # ---- putting things in the world

    def _structure(self, raw):
        if not self.structures:
            self.problem = "This app needs an update before it can build explorable interiors."
            return None
        from .structures import normalize
        # The headset builds nothing past 8 m from the edge of its world, and lets nobody walk there (`World.Radius`, which is 5
        # more than `reach`). Two metres inside that there is still ground to step out onto from an outer door.
        told: list[str] = []
        plan = normalize(raw, self.frame, self.wide, self.reach - 5, told)
        self.remark = " ".join(told) or None
        return plan

    def _door(self, raw):
        # Nothing is refused: a door named a little wrongly is the nearest one there is, and with no
        # doors at all there is nothing to do and nothing to complain of.
        if not self.structures or not self.world.structure or not self.world.structure["doors"]:
            return None
        ids = [d["id"] for d in self.world.structure["doors"]]
        identity = name_of(raw.get("id") or raw.get("door"))
        if identity not in ids:
            close = difflib.get_close_matches(identity, ids, n=1, cutoff=0.0)
            wanted = name_of(raw.get("room"))
            identity = next((d["id"] for d in self.world.structure["doors"] if wanted and d["room"] == wanted), close[0] if close else ids[0])
        return {"id": identity, "state": pick(raw.get("state"), v3.DOOR_STATES if self.play else DOOR_STATES, "toggle")}

    def _room(self, raw, identity: str = "") -> dict | None:
        """The room of the interior a statement puts its thing in, or None when it names none (or there is no interior)."""
        if not raw.get("room") or not self.structures:
            return None
        from .structures import room_of
        return room_of(self.world.structure, name_of(raw.get("room")), identity)

    def _common(self, raw, out):
        out["tint"] = color(raw.get("tint", raw.get("color")))
        out["behavior"] = pick(raw.get("behavior"), BEHAVIORS)
        out["motion"] = pick(raw.get("motion"), MOTIONS)
        out["solid"] = True if flag(raw.get("solid")) else None
        out["physics"] = True if flag(raw.get("physics")) else None
        if self.play:
            self._common_v3(raw, out)

    def _spawn(self, raw, strict):
        asset = self.asset(raw.get("asset") or "cube", strict, raw.get("scale"))
        if asset is None:
            return None
        out = {"id": name_of(raw.get("id")) or self.world.next_id(asset + "_"), "asset": asset}
        out["at"] = vec(raw.get("at"), 3, -self.limit, self.limit)
        target = self._room(raw, out["id"])
        if target is not None:
            # measured from the middle of the room's floor, and kept inside its walls
            p = out["at"] or [0, 0, 0]
            edge = 0.3 if self.wide else 1
            out["room"] = target["id"]
            out["at"] = [num(p[0], -max(target["size"][0] / 2 - edge, 0), max(target["size"][0] / 2 - edge, 0)),
                         num(p[1], 0, target["size"][1] - 0.5),
                         num(p[2], -max(target["size"][2] / 2 - edge, 0), max(target["size"][2] / 2 - edge, 0))]
        if out["at"] is None:
            out["place"] = pick(raw.get("place"), PLACES, "front")
            out["distance"] = num(raw.get("distance"), 0, self.reach - 5)
            out["height"] = num(raw.get("height"), -5, 80)
        out["scale"] = size3(raw.get("scale"), 0.02, 60)
        out["rot_y"] = num(raw.get("rot_y"), -360, 360)
        out["rot"] = vec(raw.get("rot"), 3, -360, 360)
        self._common(raw, out)
        repeat = num(raw.get("repeat"), 2, 40)
        if repeat:
            out["repeat"] = int(repeat)
            out["step"] = vec(raw.get("step"), 3, -40, 40)
            out["ring"] = num(raw.get("ring"), 0.5, 100)
            if out["step"] is None and out["ring"] is None:
                out.pop("repeat")
        out["path"] = points(raw.get("path"), 3, 24, -self.limit, self.limit)
        if out["path"]:
            out["speed"] = num(raw.get("speed"), 0.1, 40)
            out["loop"] = False if raw.get("loop") is False else None
        return out if not self.exactly or exact.onto(self, raw, out) else None

    def _scatter(self, raw, strict):
        asset = self.asset(raw.get("asset") or "cube", strict)
        if asset is None:
            return None
        out = {"id": name_of(raw.get("id")) or self.world.next_id(asset + "_"), "asset": asset}
        out["count"] = int(num(raw.get("count"), 1, 300, 12))
        out["area"] = pick(raw.get("area"), AREAS)
        for key, lo, hi in (("radius", 0, self.reach), ("height", 0, 80), ("scale", 0.02, 30)):
            pair = vec(raw.get(key), 2, lo, hi)
            if pair:
                out[key] = sorted(pair)
            elif key == "scale" and num(raw.get(key), lo, hi):
                out[key] = [num(raw.get(key), lo, hi)] * 2
        out["clusters"] = num(raw.get("clusters"), 1, 24)
        out["spread"] = num(raw.get("spread"), 0, 40)
        out["along"] = points(raw.get("along"), 3, 24, -self.limit, self.limit)
        out["where"] = pick(raw.get("where"), WHERES)
        out["seed"] = num(raw.get("seed"), 0, 99999)
        if self.wide:
            from .structures import room_of
            # In a room: named, or (the model forgets) one that the scatter's own id speaks of.
            target = self._room(raw, out["id"])
            if target is None and self.world.structure and out["area"] not in ("edges", "sky") and not out["along"]:
                target = room_of(self.world.structure, "", out["id"])
            arrange = pick(raw.get("arrange"), ARRANGES)
            if target is not None:
                out["room"] = target["id"]
                out["arrange"] = arrange
                out["face"] = pick(raw.get("face"), SIDES)
                out["at"] = vec(raw.get("at"), 3, -30, 30)
                for key in ("area", "radius", "along", "clusters", "where"):
                    out.pop(key, None)
            elif arrange == "rows":
                out["arrange"] = arrange
            out["gap"] = num(raw.get("gap"), 0, 40)
        self._common(raw, out)
        return out

    def _give(self, raw, strict):
        asset = self.asset(raw.get("asset") or "cube", strict)
        if asset is None:
            return None
        said = name_of(raw.get("asset"))        # what it is spoken of as from here on, also when what was made is called otherwise
        return {"id": name_of(raw.get("id")) or (said if own_name(said) == asset else asset), "asset": asset, "tint": color(raw.get("tint", raw.get("color")))}

    def _ride(self, raw, strict):
        if str(raw.get("asset", "")).strip().lower() in ("none", "", "off"):
            return {"asset": "none"}
        asset = self.asset(raw.get("asset"), strict)
        if asset is None:
            return None
        out = {"asset": asset, "tint": color(raw.get("tint", raw.get("color"))), "speed": num(raw.get("speed"), 0.2, 3),
               "path": points(raw.get("path"), 3, 24, -self.limit, self.limit), "loop": False if raw.get("loop") is False else None}
        if self.play:
            self._ride_v3(raw, out)
        return out

    def _modify(self, raw):
        target = name_of(raw.get("id"))
        if not target:
            return None
        out = {"id": target, "tint": color(raw.get("tint", raw.get("color"))), "scale": num(raw.get("scale"), 0.02, 60),
               "motion": pick(raw.get("motion"), MOTIONS), "behavior": pick(raw.get("behavior"), BEHAVIORS)}
        if raw.get("count") is not None:
            out["count"] = int(num(raw.get("count"), 0, 300, 12))
        if self.play:
            self._modify_v3(raw, out)
        if self.exactly:
            exact.move(self, raw, out)
        return out

    def _arrange(self, raw):
        return exact.row(self, raw) if self.exactly else None

    def _remove(self, raw):
        target = name_of(raw.get("id"))
        return {"id": target} if target else None

    # ---- rules

    def _action(self, raw, act: str | None = None) -> dict | None:
        """`act`: what it does, when whoever asks has read that already."""
        if isinstance(raw, str):
            raw = {"act": raw}
        if not isinstance(raw, dict):
            return None
        act = act or pick(raw.get("act") or raw.get("action"), ACTIONS)
        if act is None:
            return None
        out = {"act": act, "delay": num(raw.get("delay"), 0, 30)}
        if act == "burst":
            out["kind"] = pick(raw.get("kind") or raw.get("preset"), BURSTS, "confetti")
            out["color"] = color(raw.get("color"))
        elif act == "sound":
            out["name"] = pick(raw.get("name") or raw.get("sound"), SOUNDS, "pop")
        elif act == "spawn":
            out["asset"] = self.asset(raw.get("asset") or "cube", False)
            out["count"] = int(num(raw.get("count"), 1, 8, 1))
            out["scale"] = num(raw.get("scale"), 0.05, 20)
            out["behavior"] = pick(raw.get("behavior"), BEHAVIORS)
            out["physics"] = True if flag(raw.get("physics")) else None
            out["tint"] = color(raw.get("tint", raw.get("color")))
        elif act == "tint":
            out["color"] = color(raw.get("color")) or "#FF4040"
        elif act == "scale":
            out["by"] = num(raw.get("by", raw.get("scale")), 0.1, 10, 1.5)
        elif act == "say":
            out["text"] = shown(" ".join(str(raw.get("text", "")).split()))[:120].rstrip() or None
        elif act == "score":
            out["add"] = num(raw.get("add", raw.get("value")), -100, 100, 1)
        elif act in ("explode", "launch"):
            out["force"] = num(raw.get("force"), 0, 40)
            out["color"] = color(raw.get("color"))
        return {k: v for k, v in out.items() if v is not None}

    def _when(self, raw):
        if self.play:
            return self._when_v3(raw)
        event = pick(raw.get("event") or raw.get("on"), EVENTS) or {"shot": "hit", "struck": "hit", "touch": "near", "reach": "near",
                                                                 "timer": "every", "trigger": "use", "fire": "use"}.get(str(raw.get("event", "")).lower())
        actions = raw.get("do") or raw.get("actions") or []
        actions = [a for a in (self._action(r) for r in (actions if isinstance(actions, list) else [actions])[:8]) if a]
        if event is None or not actions:
            return None
        target = name_of(raw.get("target") or raw.get("who") or raw.get("asset"), "any")
        return {"id": name_of(raw.get("id")) or self.world.next_id("rule_"), "event": event, "target": target,
                "seconds": num(raw.get("seconds", raw.get("every")), 0.2, 600) if event == "every" else None,
                "radius": num(raw.get("radius"), 0.3, 60) if event == "near" else None,
                "once": True if flag(raw.get("once")) else None, "do": actions}
