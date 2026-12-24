"""`sculpt`: changing the ground after it is made, as a statement and as a rule's action.

The model may write the op or the act as what it does (`dig`, `flatten` ...) rather than `sculpt`
with a mode; either is understood.
"""

from __future__ import annotations

from .fix import ground, name_of, num

MODES = ("dig", "raise", "flatten", "smooth", "crater")
ALIASES = {"excavate": "dig", "hole": "dig", "pit": "dig", "trench": "dig", "lower": "dig", "mound": "raise", "build_up": "raise",
           "level": "flatten", "flat": "flatten", "smoothen": "smooth", "explosion": "crater", "terraform": "dig", "deform": "dig"}
# the ops and acts that mean `sculpt` (`level`, `flat`, `hole` and the like are too likely to mean something else)
NAMES = ("dig", "raise", "flatten", "smooth", "crater", "excavate", "terraform")


def shape(raw: dict, said: str = "") -> dict:
    """The mode, how wide and how deep, whatever words they were written in. `said`: what the statement or the action called itself."""
    mode = name_of(raw.get("mode") or raw.get("kind") or said)
    depth = raw.get("depth", raw.get("height", raw.get("amount")))
    if isinstance(depth, (int, float)) and not isinstance(depth, bool) and depth < 0 and mode not in MODES:
        mode = "dig"
    mode = mode if mode in MODES else ALIASES.get(mode, "dig")
    deep = num(depth, -8, 8)
    return {"mode": mode, "radius": num(raw.get("radius", raw.get("size")), 0.5, 30, 3.0),
            "depth": max(abs(deep), 0.1) if deep is not None else 1.0}


def statement(raw: dict, limit: float) -> dict:
    at = ground(raw.get("at"), -limit, limit)
    return {**shape(raw, str(raw.get("op") or "").strip().lower()), "at": at if at is not None else [0.0, 0.0, 5.0]}
