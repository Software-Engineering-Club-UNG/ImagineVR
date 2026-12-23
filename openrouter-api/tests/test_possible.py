"""Whether a condition could ever hold (possible.py). It may say "yes" of one that cannot; it may never say "no" of one that can."""

import random

import pytest

from imagine import expr
from imagine.possible import ANY, Span, only, possible, value

SPANS = {"frame": Span(1, 10), "score": Span(0, float("inf")), "lives": Span(0, 3), "debt": Span(float("-inf"), 0), "none": only(0.0),
         "half": only(0.5), "stage": frozenset(("one", "two"))}


def look(tree):
    if tree[0] == "call":
        return Span(0.0)
    return SPANS.get(tree[1], None if tree[1] == "said" else ANY)


@pytest.mark.parametrize("test,answer", [
    ("frame > 10", False), ("frame >= 10", True), ("frame == 10", True), ("10 < frame", False), ("frame < 1", False), ("frame == 11", False),
    ("frame + 1 > 10", True), ("frame * 2 > 20", False), ("frame / 2 > 5", False), ("frame - 11 >= 0", False), ("-frame > 0", False),
    ("score >= 5 and score < 3", False), ("score >= 5 and lives < 3", True), ("score > 3 and score < 4", True), ("score > 3 and score <= 3", False),
    ("score == 2 and score != 2", False), ("lives <= 0 or frame > 10", True), ("not (lives <= 3)", False), ("lives and lives == 0", False),
    ("lives > 0 and (lives == 0 or frame > 10)", False), ("debt > 0", False), ("debt * debt > 5", True), ("none", False), ("half", True), ("half > 0.5", False),
    ("other > 1000", True), ("said == 'yes'", True), ("stage == 'one'", True), ("stage == 'three'", False), ("stage != 'one'", True),
    ("stage == 'one' and stage == 'two'", False), ("stage != 'one' and stage != 'two'", False), ("stage == one", False), ("stage == 1", False),
    ("min(frame, 5) > 5", False), ("max(frame, 20) > 10", True), ("clamp(score, 0, 9) > 9", False), ("abs(debt) >= 100", True), ("sqrt(frame) > 4", False),
    ("floor(frame / 3) == 4", False), ("round(half) == 1", True), ("score % 3 > 3", False), ("score % 3 == 2", True), ("score / lives > 100", True),
    ("rand(1, 6) > 6", False), ("rand(1, 6) > 5 and rand(1, 6) < 2", True), ("count(pins) < 0", False), ("count(pins) > 3 and count(pins) < 2", False),
    ("count(pins) > 3 and count(balls) < 2", True), ("dist(a, b) < 2 and dist(a, b) > 1", True),
])
def test_only_what_can_never_be_is_impossible(test, answer):
    assert possible([(expr.parse(test), True)], look) == answer


def test_what_is_too_much_to_follow_is_possible():
    many = " and ".join(["(frame > 10 or score < 0)"] * 9)
    assert len(many) < expr.MAX_LENGTH * 2
    tree = expr.parse("frame > 10 or score < 0")
    assert not possible([(tree, True)] * 3, look) and possible([(tree, True)] * 12, look)


# ---------------------------------------------------------------------------- against the language itself

NAMES = {"a": Span(1, 4), "b": Span(0, 3), "c": Span(-2, 2), "d": only(2.0)}
CHOICES = {"a": (1, 1.5, 2, 3, 4), "b": (0, 0.25, 1, 2, 3), "c": (-2, -1, 0, 1, 2), "d": (2,)}


def written(rng: random.Random, depth: int) -> str:
    """An expression at random, no deeper than that."""
    if depth <= 0:
        return rng.choice([*NAMES, *"01234", "0.5"])
    kind = rng.randrange(9)
    a, b = written(rng, depth - 1 - rng.randrange(2)), written(rng, depth - 1 - rng.randrange(2))
    if kind < 3:
        return f"({a} {rng.choice(['<', '<=', '>', '>=', '==', '!='])} {b})"
    if kind < 5:
        return f"({a} {rng.choice(['and', 'or'])} {b})"
    if kind == 5:
        return f"(not {a})"
    if kind == 6:
        return rng.choice([f"min({a}, {b})", f"max({a}, {b})", f"abs({a})", f"floor({a})", f"ceil({a})", f"round({a})", f"sqrt({a})", f"clamp({a}, {b}, 3)", f"(-{a})", f"rand({a}, {b})"])
    return f"({a} {rng.choice('+-*/%')} {b})"


def test_nothing_that_can_be_true_is_called_impossible():
    rng = random.Random(5)
    impossible = 0
    for _ in range(6000):
        text = written(rng, 4)
        tree = expr.parse(text)
        if tree is None:
            continue
        inside = value(tree, lambda asked: NAMES[asked[1]])
        came_true = came_false = False
        for _ in range(60):
            now = {name: float(rng.choice(some)) for name, some in CHOICES.items()}
            got = expr.evaluate(tree, now, rng=rng)
            assert not isinstance(inside, Span) or inside.lo - 1e-6 <= got <= inside.hi + 1e-6, (text, now, got, inside)
            came_true, came_false = came_true or got != 0, came_false or got == 0
        for want, seen in ((True, came_true), (False, came_false)):
            could = possible([(tree, want)], lambda asked: NAMES[asked[1]])
            assert could or not seen, (text, want)
            impossible += not could
    assert impossible > 300, "and it does say no"
