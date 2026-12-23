"""Could a condition ever hold?

`frame > 10` cannot when the headset keeps `frame` between 1 and 10; `score >= 5 and score < 3` cannot at all.
This answers for any expression of expr.py, given how far each thing it asks about can go. The answer is only ever
"no" when it is certain: whatever is too hard to follow is taken to be possible.
"""

from __future__ import annotations

import math
from itertools import islice
from typing import Callable, Iterable, Iterator, NamedTuple

from . import expr

INF = math.inf
NEAR = 1e-6             # two numbers the headset takes for the same (Expr.Binary)
MOST_CASES = 256        # ways an expression may come true that are looked into: past that it is taken to be possible


class Span(NamedTuple):
    """Every number something could be."""
    lo: float = -INF
    hi: float = INF
    above: bool = False     # more than `lo`, and not `lo` itself
    below: bool = False

    @property
    def empty(self) -> bool:
        return self.lo > self.hi or self.lo == self.hi and (self.above or self.below)

    def meet(self, other: "Span") -> "Span":
        lo, above = max((self.lo, self.above), (other.lo, other.above))
        hi, inside = min((self.hi, not self.below), (other.hi, not other.below))
        return Span(lo, hi, above, not inside)

    def join(self, other: "Span") -> "Span":
        return Span(min(self.lo, other.lo), max(self.hi, other.hi))


ANY = Span()
YES_OR_NO = Span(0.0, 1.0)


def only(value: float) -> Span:
    return Span(value, value)


# What something could be: a number in a span, one of these pieces of text (the names of stages), or None: no telling.
Value = Span | frozenset | None
Look = Callable[[tuple], Value]         # what a counter, or a question about the world, could be now


def value(tree, look: Look) -> Value:
    """What an expression could come to."""
    kind = tree[0]
    if kind == "num":
        return only(tree[1])
    if kind == "text":
        return frozenset((tree[1],))
    if _asks(tree):
        return look(tree)
    if kind not in ("call", "neg", "+", "-", "*", "/", "%"):
        return YES_OR_NO
    parts = [found if isinstance(found, Span) else ANY for found in (value(a, look) for a in (tree[2] if kind == "call" else tree[1:]))]
    if kind == "call":
        return _function(tree[1], parts)
    a, b = parts[0], parts[-1]
    if kind == "neg":
        return Span(-a.hi, -a.lo)
    if kind == "+":
        return Span(a.lo + b.lo, a.hi + b.hi)
    if kind == "-":
        return Span(a.lo - b.hi, a.hi - b.lo)
    if kind == "*":
        return _corners(a, b, lambda x, y: x * y if x and y else 0.0)
    if kind == "%":
        most = max(abs(b.lo), abs(b.hi))
        return Span(0.0 if a.lo >= 0 else -most, most)
    if b.lo <= 0 <= b.hi:       # by nothing: the headset makes that nothing too, and beside it there is no limit
        return ANY
    return _corners(a, b, lambda x, y: x / y if abs(x) < INF or abs(y) < INF else 0.0).join(only(0.0))


def _corners(a: Span, b: Span, do) -> Span:
    ends = [do(x, y) for x in (a.lo, a.hi) for y in (b.lo, b.hi)]
    return Span(min(ends), max(ends))


def _whole(rounded, n: float) -> float:
    return float(rounded(n)) if abs(n) < INF else n


def _function(name: str, args: list[Span]) -> Span:
    if name == "rand":
        a, b = args if len(args) == 2 else (only(0.0), args[0] if args else only(1.0))
        return a.join(b)
    a = args[0]
    if name in ("min", "max"):
        pick = min if name == "min" else max
        return Span(pick(s.lo for s in args), pick(s.hi for s in args))
    if name == "clamp":
        return Span(min(max(a.lo, args[1].lo), args[2].lo), min(max(a.hi, args[1].hi), args[2].hi))
    if name == "abs":
        ends = abs(a.lo), abs(a.hi)
        return Span(0.0 if a.lo <= 0 <= a.hi else min(ends), max(ends))
    if name == "sqrt":
        return Span(math.sqrt(max(a.lo, 0.0)), math.sqrt(max(a.hi, 0.0)))
    if name in ("floor", "ceil", "round"):
        how = {"floor": math.floor, "ceil": math.ceil, "round": lambda n: math.floor(n + 0.5)}[name]
        return Span(_whole(how, a.lo), _whole(how, a.hi))
    return ANY


# ---------------------------------------------------------------------------- could they all hold at one moment?

_NOT = {"<": ">=", ">=": "<", ">": "<=", "<=": ">", "==": "!=", "!=": "=="}
_TURNED = {"<": ">", ">": "<", "<=": ">=", ">=": "<=", "==": "==", "!=": "!="}


def _asks(tree) -> bool:
    """A counter or a question about the world: the same answer however often it is asked at one moment (unlike `rand`)."""
    return tree[0] == "var" or tree[0] == "call" and tree[1] in expr.WORLD


def possible(wanted: Iterable[tuple[tuple, bool]], look: Look) -> bool:
    """Is there a moment at which each of these is as wanted, true or false?"""
    cases = _cases(list(wanted), [])
    return any(_holds(case, look) for case in islice(cases, MOST_CASES)) or next(cases, None) is not None


def _cases(left: list[tuple[tuple, bool]], so_far: list[tuple]) -> Iterator[list[tuple]]:
    """Every way of getting what is wanted, each as comparisons that must hold together."""
    if not left:
        yield so_far
        return
    (tree, want), *rest = left
    kind = tree[0]
    if kind == "not":
        yield from _cases([(tree[1], not want), *rest], so_far)
    elif kind in ("and", "or"):
        if (kind == "and") == want:
            yield from _cases([(tree[1], want), (tree[2], want), *rest], so_far)
        else:
            for side in tree[1:]:
                yield from _cases([(side, want), *rest], so_far)
    elif kind in _NOT:
        yield from _cases(rest, [*so_far, (kind if want else _NOT[kind], tree[1], tree[2])])
    else:       # a number alone is true when it is not 0
        yield from _cases(rest, [*so_far, ("!=" if want else "==", tree, ("num", 0.0))])


def _holds(case: list[tuple], look: Look) -> bool:
    known: dict[str, Value] = {}        # what each comparison leaves of what it asks about

    def seen(tree) -> Value:
        key = expr.write(tree)
        return known[key] if key in known else look(tree)

    for _ in range(3):
        before = dict(known)
        for op, a, b in case:
            x, y = value(a, seen), value(b, seen)
            if x is None or y is None:
                continue
            if not _can(op, x, y):
                return False
            for tree, left in ((a, _narrowed(op, x, y)), (b, _narrowed(_TURNED[op], y, x))):
                if _asks(tree):
                    if not left or isinstance(left, Span) and left.empty:
                        return False
                    known[expr.write(tree)] = left
        if known == before:
            break
    return True


def _numeral(text: str) -> bool:
    try:
        return math.isfinite(float(text or 0))
    except ValueError:
        return False


def _can(op: str, x: Value, y: Value) -> bool:
    if isinstance(x, Span) and isinstance(y, Span):
        if op == "!=":
            return not (x.lo == x.hi and y.lo == y.hi and abs(x.lo - y.lo) < NEAR)
        if op == "==":
            return _can("<=", x, y) and _can("<=", y, x)
        if op in (">", ">="):
            return _can(_TURNED[op], y, x)
        if op == "<":
            return x.lo < y.hi
        return x.lo < y.hi or x.lo - y.hi < NEAR and not (x.lo == y.hi and (x.above or y.below))
    if op == "==":
        if isinstance(x, frozenset) and isinstance(y, frozenset):
            return bool(x & y)
        return any(map(_numeral, x if isinstance(x, frozenset) else y))     # text beside a number: only as it is spelt
    if op == "!=":
        return len(x) != 1 or x != y if isinstance(x, frozenset) else True
    return True


def _narrowed(op: str, x: Value, y: Value) -> Value:
    """What is left of `x` once `x op y` is known to hold."""
    if isinstance(x, frozenset):
        if isinstance(y, frozenset):
            return x & y if op == "==" else x - y if op == "!=" and len(y) == 1 else x
        return x
    if not isinstance(y, Span):
        return x
    if op == "==":
        # as far apart as the headset still calls the same
        met = x.meet(y)
        return met if not met.empty or x.above or x.below or y.above or y.below else x
    if op == "!=":
        if y.lo != y.hi:
            return x
        return Span(x.lo, x.hi, x.above or x.lo == y.lo, x.below or x.hi == y.lo)
    if op in ("<", "<="):
        return x.meet(Span(hi=y.hi, below=op == "<" or y.below))
    return x.meet(Span(lo=y.lo, above=op == ">" or y.above))
