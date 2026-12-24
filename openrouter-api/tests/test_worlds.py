"""The same edits, on both sides: seeded sequences of what a model writes go through the production Checker and WorldState,
and what they send, with the facts the server then holds after every step, is kept beside the Unity tests (WorldsSent.txt).
WorldTwinTests.cs plays the statements and compares the facts with what stands there (#269).

Unity cannot run the server, so the file is held here to what the server says today. To write it again:
    python tests/test_worlds.py

The file, for each seed: "# seed N", then for every step its statement and "? {facts}": every thing by id with its asset,
how many there are, its size, and, where the statement says it outright, where it stands and which way it faces.
"""

import json
import random
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))      # run by hand, the package is not on it

from imagine import exact
from imagine.catalog import Catalog
from imagine.language import Checker, WorldState, _to_user, _to_world

ROOT = Path(__file__).resolve().parents[2]
CATALOG = Catalog.load(ROOT / "shared" / "catalog.json")
KEPT = ROOT / "client" / "Assets" / "ImagineVR" / "Tests" / "WorldsSent.txt"
SEEDS = (1, 2, 3, 4, 5, 6, 7, 8)
STEPS = 30
# plain still things, none of which lives, travels or is held by itself
STILL = ("crate", "barrel", "bench", "lantern", "rock", "pine_tree")
TINTS = ("#FF4040", "#40FF40", "#4060FF", "#FFD040")
GROUPS = ("hut",)


# ---------------------------------------------------------------------------- what a model might write, from a seed

class Writer:
    """Writes the next edit of a place, knowing what the server has there. What it writes is all from the seed."""

    def __init__(self, seed: int):
        self.rng = random.Random(seed)
        self.seed = seed
        self.world = WorldState(CATALOG)
        self.frame: list[float] | None = None
        self.cells: dict[str, list[tuple[int, int]]] = {}      # id -> the ground it was given, so nothing is put on another
        self.n = 0

    def checker(self) -> Checker:
        return Checker(CATALOG, self.world, self.frame, structures=True, wide=True, play=True, exactly=True)

    def ground(self, key: str, long: int = 1) -> list[float]:
        """A place of its own, `long` cells in a row toward +x, as [x, z] in the world: well away from the middle."""
        taken = {cell for who, cells in self.cells.items() if who != key and who in self.world.things for cell in cells}
        while True:
            x, z = self.rng.randrange(-4, 4), self.rng.choice((-4, -3, -2, 2, 3, 4))
            cells = [(x + i, z) for i in range(long)]
            if x + long <= 5 and not taken.intersection(cells):
                self.cells[key] = cells
                return [x * 9.0 + 4.5, z * 9.0]

    def at(self, key: str, long: int = 1) -> list[float]:
        x, z = self.ground(key, long)
        p = _to_user(self.frame, [x, 0.0, z])
        return [round(p[0], 3), 0, round(p[2], 3)]

    def name(self, stem: str) -> str:
        self.n += 1
        return f"{stem}{self.n}"

    def some(self, *ops: str) -> str | None:
        found = sorted(key for key, s in self.world.things.items() if not ops or s["op"] in ops)
        return self.rng.choice(found) if found else None

    def spawn(self, key: str | None = None, piece: bool = False) -> dict:
        key = key or self.name("thing")
        raw = {"op": "spawn", "id": key, "asset": self.rng.choice(STILL), "at": self.at(key)}
        if self.rng.random() < 0.5:
            raw["scale"] = self.rng.choice((0.5, 1.5, 2, [1, 2, 1], [1.5, 0.5, 2]))
        if self.rng.random() < 0.5:
            raw["rot_y"] = self.rng.choice((-135, -90, 0, 30, 90, 180))
        if self.rng.random() < 0.3:
            raw["tint"] = self.rng.choice(TINTS)
        return raw

    def next(self) -> dict:
        rng = self.rng
        kind = rng.choices(("spawn", "replace", "piece", "row", "scatter", "resize", "again", "tint", "count", "move", "remove", "give", "clear", "turned"),
                           (12, 7, 18, 5, 8, 12, 10, 5, 7, 8, 10, 3, 2, 6))[0]
        if kind == "turned":        # the user has walked on and turned before they say the next thing
            self.frame = [rng.choice((-6.0, 0.0, 3.5)), rng.choice((-6.0, 0.0, 7.0)), float(rng.choice((-135, -90, 30, 90, 180)))]
            return self.spawn()
        if kind == "replace" and (key := self.some()):
            if self.world.things[key]["op"] == "scatter" or rng.random() < 0.25:
                return {"op": "scatter", "id": key, "asset": rng.choice(STILL), "count": rng.randrange(2, 8), "radius": [12, 30]}
            return self.spawn(key)
        if kind == "piece":
            # several things called alike but for a number: what they are called without it speaks of all of them
            return self.spawn(f"{rng.choice(GROUPS)}_{rng.randrange(1, 4)}")
        if kind == "row":
            key, repeat = self.name("row"), rng.randrange(2, 4)
            at = self.at(key, repeat)
            step = _to_user([0.0, 0.0, self.frame[2]] if self.frame else None, [9.0, 0.0, 0.0])
            return {"op": "spawn", "id": key, "asset": rng.choice(STILL), "at": at, "repeat": repeat, "step": [round(v, 3) for v in step]}
        if kind == "scatter":
            raw = {"op": "scatter", "id": self.name("many"), "asset": rng.choice(STILL), "count": rng.randrange(2, 9), "radius": [12, 30]}
            if rng.random() < 0.4:
                raw["scale"] = rng.choice((1.5, [0.5, 1.0]))
            return raw
        if kind in ("resize", "again") and (key := self.some("spawn", "scatter")):
            huts = [g for g in GROUPS if any(k.startswith(g + "_") for k in self.world.things)]
            if kind == "again" and huts:
                key = rng.choice(huts)      # all of one group at once
            return {"op": "modify", "id": key, "scale": rng.choice((0.5, 0.8, 1.25, 2, 3))}
        if kind == "tint" and (key := self.some("spawn", "scatter")):
            return {"op": "modify", "id": key, "tint": rng.choice(TINTS)}
        if kind == "count" and (key := self.some("scatter")):
            return {"op": "modify", "id": key, "count": rng.choice((0, 1, 3, 6, 10))}
        if kind == "move" and (key := self.some("spawn")) and not self.world.things[key].get("repeat"):
            return {"op": "modify", "id": key, "move": [rng.choice((-1.5, 0, 1.5)), 0, rng.choice((-1.5, 1.5))], "turn": rng.choice((0, 45, -90))}
        if kind == "remove" and (key := self.some()):
            pieces = sorted(k for k in self.world.things if k.split("_")[0] in GROUPS)
            if pieces and rng.random() < 0.3:
                key = rng.choice(pieces)        # one piece of several
            return {"op": "remove", "id": key}
        if kind == "give":
            return {"op": "give", "id": self.name("tool"), "asset": "scanner"}
        if kind == "clear" and self.world.things:
            return {"op": "clear", "keep": ["sky"]} if rng.random() < 0.6 else {"op": "clear", "everything": True}
        return self.spawn()


# ---------------------------------------------------------------------------- what the server then holds

def facts(world: WorldState) -> dict:
    out = {}
    for key, s in sorted(world.things.items()):
        one = {"asset": s["asset"], "count": s.get("count", 12) if s["op"] == "scatter" else s.get("repeat", 1)}
        scale = s.get("scale")
        if s["op"] == "scatter":
            one["within"] = scale or [0.8, 1.25]      # each is some size in between, and which is the headset's own
        elif s["op"] == "spawn":
            one["scale"] = scale if isinstance(scale, list) else [scale or 1] * 3
        if s["op"] == "spawn" and "at" in s and not s.get("repeat") and not s.get("room"):
            p = _to_world(s.get("frame"), s["at"])
            one["at"] = [round(p[0], 3), round(p[2], 3)]
            one["yaw"] = round(exact.heading(world, s) % 360, 3)      # turned by what was said, and to face who asked
        if s.get("tint"):
            one["tint"] = s["tint"]
        out[key] = one
    return out


def play(seed: int) -> list[tuple[dict, dict]]:
    """The steps of a seed: each statement as the server sends it, and what it holds once it has."""
    writer, steps = Writer(seed), []
    for _ in range(STEPS * 3):
        if len(steps) == STEPS:
            break
        stmt = writer.checker().check(writer.next())
        if stmt is not None:
            if stmt["op"] == "clear":
                writer.frame = None      # the headset brings the user back to the middle
            steps.append((stmt, facts(writer.world)))
    return steps


def compact(value) -> str:
    return json.dumps(value, separators=(",", ":"))


def written() -> str:
    lines = []
    for seed in SEEDS:
        lines.append(f"# seed {seed}")
        for stmt, held in play(seed):
            lines += [compact(stmt), "? " + compact(held)]
    return "\n".join(lines) + "\n"


def test_the_kept_worlds_are_what_the_server_says_today():
    assert KEPT.read_text(encoding="utf-8") == written(), "python tests/test_worlds.py writes it again"


def test_the_same_seed_writes_the_same_and_every_step_is_there():
    for seed in SEEDS:
        steps = play(seed)
        assert len(steps) == STEPS and steps == play(seed)


def test_the_seeds_try_what_they_are_for():
    """A generator that stopped writing one of these would leave that unchecked without saying so."""
    seen = set()
    for seed in SEEDS:
        held, resized = {}, {}
        for stmt, now in play(seed):
            key = stmt.get("id", "")
            if stmt["op"] in ("spawn", "scatter") and key in held:
                seen.add("replaced under the same id")
            if stmt.get("frame"):
                seen.add("a turned frame")
            if stmt["op"] == "modify" and "scale" in stmt:
                resized[key] = resized.get(key, 0) + 1
                if resized[key] > 1:
                    seen.add("resized again")
                if key not in held and len([k for k in held if k.startswith(key + "_")]) > 1:
                    seen.add("a group resized")
            if stmt["op"] == "remove" and key.split("_")[0] in GROUPS and any(k.startswith(key.split("_")[0] + "_") for k in now):
                seen.add("some of a group removed")
            if stmt["op"] == "clear":
                seen.add("cleared wholly" if stmt.get("everything") else "cleared and kept")
            if stmt["op"] == "modify" and stmt.get("count") == 0:
                seen.add("counted down to none")
            if stmt["op"] == "modify" and "move" in stmt:
                seen.add("moved by so much")
            held = now
    assert seen == {"replaced under the same id", "a turned frame", "resized again", "a group resized", "some of a group removed",
                    "cleared and kept", "cleared wholly", "counted down to none", "moved by so much"}


if __name__ == "__main__":
    KEPT.write_text(written(), encoding="utf-8", newline="\n")
    print("wrote", KEPT.relative_to(ROOT), KEPT.stat().st_size, "bytes")
