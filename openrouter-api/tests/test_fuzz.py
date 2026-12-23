"""Nothing the model writes can break the server: valid statements, mutated at random from a fixed seed.

For every line: the checker never raises, what it lets through is JSON a strict parser accepts, the
world it remembers can still be written out for the next turn, and none of it is slow.
"""

import json
import random
import time
from pathlib import Path

from imagine import saves
from imagine.catalog import Catalog
from imagine.focus import Look, view
from imagine.language import OPS, Checker, WorldState, parse_line
from imagine.router import modules_for
from imagine.v3 import ACTIONS, EVENTS, OPS as NEW_OPS

SHARED = Path(__file__).resolve().parents[2] / "shared"
CATALOG = Catalog.load(SHARED / "catalog.json")

# every kind of statement, the newer ones especially, whether or not an example uses it
EXTRA = [
    {"op": "joint", "id": "j1", "kind": "rope", "a": "ball", "to": "post", "at": [0, 2, 3], "length": 2},
    {"op": "joint", "kind": "hinge", "a": "door", "to": [1, 0, 2], "axis": "y", "limits": [-90, 90], "motor": 30, "force": 200},
    {"op": "joint", "kind": "slider", "a": "lift", "to": "j1", "axis": [0, 1, 0], "limits": 3, "motor": 1, "loop": True},
    {"op": "sculpt", "mode": "dig", "at": [0, 0, 5], "radius": 3, "depth": 2},
    {"op": "weather", "type": "storm", "wind": 0.8, "wind_dir": 90, "gusts": 0.5, "lightning": 0.9, "strike": "ball"},
    {"op": "sky", "preset": "noon", "cycle": 60, "hour": 6, "sun_elevation": 30},
    {"op": "zone", "id": "z", "at": [0, 0, 4], "size": [2, 2, 2], "effect": {"gravity": 0, "push": [0, 5, 0], "kill": True}},
    {"op": "zone", "id": "zz", "on": "ball", "radius": 2, "effect": "water"},
    {"op": "when", "id": "r1", "event": "every", "seconds": 0.2, "do": [{"act": "spawn", "asset": "cube", "count": 12, "near": "r1"}]},
    {"op": "when", "event": "becomes", "test": "count(cube) < 100", "do": [{"act": "add", "var": "n", "by": "n + 1"}, {"act": "stage", "go": "next"}]},
    {"op": "stage", "id": "s", "goal": "go", "enter": [{"act": "stage", "go": "s"}], "next": "s", "timeout": 1},
    {"op": "var", "name": "n", "value": 0, "rate": 1, "min": 0, "max": 9, "show": "Score"},
    {"op": "timer", "name": "t", "seconds": 30},
    {"op": "saves", "act": "save", "name": "home"},
    {"op": "structure", "id": "house", "rooms": [{"id": "a", "size": [6, 8]}, {"id": "b", "size": [5, 3, 5]}], "windows": True, "enter": True},
    {"op": "door", "id": "house_door_1_b", "state": "open"},
    {"op": "road", "id": "r", "shape": "grid", "blocks": [3, 3], "traffic": {"count": 4}, "walkers": 3, "buildings": True},
    {"op": "make", "name": "gadget", "kind": "vehicle", "parts": [{"shape": "cube", "role": "turret", "id": "t"}, {"shape": "cylinder", "role": "gun", "parent": "t", "repeat": 3, "step": [0, 0, 1]}], "fires": {}},
    {"op": "make", "name": "vase", "parts": [{"shape": "lathe", "profile": [[0, 0], [1, 1]]}, {"shape": "tube", "points": [[0, 0, 0], [1, 1, 1]]}, {"shape": "slab", "outline": [[0, 0], [1, 0], [1, 1]]}]},
    {"op": "sfx", "name": "ding", "layers": [{"wave": "sine", "freq": 400}]},
    {"op": "music", "mood": "calm", "chords": ["Am", "F"]},
    {"op": "hud", "objective": "x", "board": {"show": ["n"]}},
    {"op": "fx", "kind": "fire", "on": "ball"},
    {"op": "terrain", "type": "rolling", "size": "vast", "regions": [{"at": [0, 0], "radius": 5}]},
    {"op": "player", "scale": 2, "jump": True, "at": [0, 0, 0]},
    {"op": "ride", "asset": "cube", "path": [[0, 0, 0], [5, 0, 5]]},
    {"op": "modify", "id": "ball", "count": 0, "light": "#FFF"},
    {"op": "remove", "id": "ball"},
    {"op": "clear", "keep": ["sky"]},
    {"op": "spawn", "id": "ball", "asset": "sphere", "at": [0, 1, 3], "physics": True, "path": [[0, 0, 0], [1, 0, 1]]},
    {"op": "spawn", "asset": "cube", "room": "a", "repeat": 4, "step": [1, 0, 0]},
]


def corpus() -> list[dict]:
    found = list(EXTRA)
    for path in sorted(SHARED.rglob("*.ndjson")):
        for line in path.read_text(encoding="utf-8").splitlines():
            stmt = parse_line(line)
            if stmt is not None:
                found.append(stmt)
    return found


HUGE = 10 ** 400
NASTY = [None, True, False, 0, -1, 1, 1e308, -1e308, HUGE, -HUGE, float("nan"), float("inf"), float("-inf"), 1e-320, "", " ",
         "NaN", "inf", "1e999", "-7", "12", "ball", "any", "player", "self", "none", "\ud800", "a\udfffb", "\x00", "💥" * 50,
         "İ", "x" * 5000, "count(" * 60, "(" * 400, "1" + "+1" * 100, "not " * 100, "'", "a/0", "9" * 400, "rand(1,0)",
         "sqrt(-1)", [], {}, [None], [[]], [1], [1, 2], [1, 2, 3], [1, 2, 3, 4], ["a", "a"], [HUGE] * 3, [float("nan")] * 3,
         [[HUGE, 0, 0]] * 3, {"x": 1}, {"act": "spawn"}, [{"act": "spawn", "asset": "cube"}] * 30, ["\ud800"], {"\ud800": "\ud800"}]
KEYS = ["op", "id", "a", "to", "at", "on", "kind", "type", "name", "asset", "count", "scale", "size", "radius", "length", "do",
        "enter", "event", "test", "if", "parts", "room", "rooms", "regions", "effect", "strike", "wind", "path", "points", "size",
        "seconds", "depth", "mode", "act", "state", "board", "show", "traffic", "walkers", "buildings", "layers", "fires",
        "chords", "instruments", "says", "light", "parent", "role", "turret", "anim", "repeat", "step", "limits", "motor", "t",
        "ids", "move", "turn", "offset", "unset"]
WORDS = sorted({*OPS, *NEW_OPS, *EVENTS, *ACTIONS, *KEYS, "blueprint", "tool", "vehicle", "rope", "weld", "grid", "rows"})


def junk(rng: random.Random, depth: int = 0):
    roll = rng.random()
    if depth < 3 and roll < 0.1:
        return {rng.choice(KEYS): junk(rng, depth + 1) for _ in range(rng.randrange(4))}
    if depth < 3 and roll < 0.2:
        return [junk(rng, depth + 1) for _ in range(rng.choice((0, 1, 2, 3, 3, 8)))]
    if roll < 0.3:
        return rng.choice(WORDS)
    return rng.choice(NASTY)


def mutate(rng: random.Random, value, depth: int = 0):
    if isinstance(value, dict):
        out = dict(value)
        for _ in range(rng.choice((1, 1, 2, 3))):
            kind = rng.random()
            if kind < 0.4 and out:
                key = rng.choice(list(out))
                out[key] = mutate(rng, out[key], depth + 1)
            elif kind < 0.55 and out:
                del out[rng.choice(list(out))]
            elif kind < 0.9:
                out[rng.choice(KEYS)] = junk(rng)
            elif out:
                key = rng.choice(list(out))
                out[key] = out.get("id", out[key])      # duplicate and self-referring names
        return out
    if isinstance(value, list) and value and depth < 6 and rng.random() < 0.7:
        out = list(value)
        i = rng.randrange(len(out))
        if rng.random() < 0.15:
            return out * rng.choice((2, 40))
        out[i] = mutate(rng, out[i], depth + 1)
        return out
    return junk(rng)


def strict(text: str):
    def refuse(token):
        raise ValueError("not strict JSON: " + token)

    return json.loads(text, parse_constant=refuse)


def play(checker: Checker, line: str, how_strict: bool) -> None:
    raw = parse_line(line)
    if raw is None:
        return
    stmt = checker.check(raw, how_strict)
    if stmt is not None:
        wire = json.dumps(stmt, separators=(",", ":"), ensure_ascii=False, allow_nan=False)
        wire.encode("utf-8")
        strict(wire)


def remembered(world: WorldState, frame) -> None:
    text = world.render(frame)
    text.encode("utf-8")
    assert "NaN" not in text.split() and ":Infinity" not in text
    modules_for("make it windy", world)


def glimpsed(world: WorldState, frame) -> None:
    """As a prompt has it when it does not fit."""
    world.catalog = CATALOG
    room = len(world.render(frame)) * 2 // 3
    seen = view(world, room, frame, look=Look(0, "make the car windy", "a town"))
    seen.text.encode("utf-8")
    assert seen.over == max(len(seen.text) - room, 0)


def test_mutated_statements_never_break_the_checker():
    rng = random.Random(1909)
    seeds = corpus()
    started = time.perf_counter()
    for round_ in range(120):
        frame = rng.choice((None, [3.0, -4.0, 90.0]))
        checker = Checker(CATALOG, WorldState(), frame, structures=True, play=True, gen=rng.random() < 0.5, exactly=True)
        for step in range(60):
            base = rng.choice(seeds)
            raw = mutate(rng, base) if rng.random() < 0.85 else base
            line = json.dumps(raw)
            before = time.perf_counter()
            try:
                play(checker, line, rng.random() < 0.5)
                if step % 20 == 19:
                    remembered(checker.world, rng.choice((None, [1.0, 2.0, -30.0])))
            except Exception as error:
                raise AssertionError(f"round {round_} step {step}: {type(error).__name__}: {error}\n{line[:1500]}") from error
            assert time.perf_counter() - before < 0.5, f"slow: {line[:500]}"
        if round_ % 10 == 0:
            glimpsed(checker.world, [1.0, 2.0, -30.0])
    assert time.perf_counter() - started < 30


# text a JSON writer would not make, but a model can
RAW_LINES = [
    '{"op":"spawn","asset":"cube","at":[' + "1" * 5000 + ',0,0]}',
    '{"op":"say","text":' + "[" * 100000 + "]" * 100000 + "}",
    '{"op":"make","parts":' + '[{"parts":' * 20000 + "1" + "}]" * 20000 + "}",
    '{"op":"say","text":"\\ud800"}',
    '{"op":"var","name":"v","value":NaN,"max":-Infinity}',
    '{"op":"when","event":"becomes","test":1e999,"do":[{"act":"add","var":"v","by":' + "9" * 400 + "}]}",
    '{"op":"spawn","op":"spawn","asset":"cube","id":"a","id":"a"}',
]


def test_lines_no_json_writer_would_make():
    checker = Checker(CATALOG, WorldState(), None, structures=True, play=True)
    for line in RAW_LINES:
        play(checker, line, True)
    remembered(checker.world, None)


def test_a_paragraph_given_as_a_name_is_not_slow():
    checker = Checker(CATALOG, WorldState(), None, structures=True, play=True)
    before = time.perf_counter()
    for op, key in (("sky", "preset"), ("terrain", "material"), ("weather", "type"), ("ambience", "loop")):
        play(checker, json.dumps({"op": op, key: ["spawn a cube"] * 3000}), True)
    assert time.perf_counter() - before < 0.3


def test_a_mutated_saved_place_is_restored_without_failing():
    rng = random.Random(7)
    seeds = corpus()

    class Session:
        world = WorldState()
        talk: dict = {}
        history: list = []

    for _ in range(60):
        body = "\n".join([json.dumps(mutate(rng, rng.choice(seeds))) for _ in range(20)] + [rng.choice(RAW_LINES)])
        saves.restore(Session, body.encode("utf-8", errors="replace"))
        remembered(Session.world, [1.0, 1.0, 45.0])
        glimpsed(Session.world, [1.0, 1.0, 45.0])


# The headset's half of this test (client/Assets/ImagineVR/Tests/FuzzTests.cs) is fed what a headset would
# really be sent for mutated lines. Run this file with python to write that list again.

FIXTURE = SHARED.parent / "client" / "Assets" / "ImagineVR" / "Tests" / "FuzzRepaired.txt"


def repaired(count: int = 1800, seed: int = 4) -> list[str]:
    rng, seeds, out, checker = random.Random(seed), corpus(), [], None
    while len(out) < count:
        if checker is None or rng.random() < 0.005:
            checker = Checker(CATALOG, WorldState(), rng.choice((None, [3.0, -4.0, 90.0])), structures=True, play=True)
        raw = parse_line(json.dumps(mutate(rng, rng.choice(seeds)) if rng.random() < 0.7 else rng.choice(seeds)))
        stmt = checker.check(raw, False) if raw else None
        if stmt is not None:
            wire = json.dumps(stmt, separators=(",", ":"), ensure_ascii=False, allow_nan=False)
            if len(wire) < 700:
                out.append(wire)
    return out


if __name__ == "__main__":
    FIXTURE.write_text("\n".join(repaired()) + "\n", encoding="utf-8")
