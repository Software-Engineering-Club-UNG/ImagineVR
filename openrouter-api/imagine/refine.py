"""A modeller's version of an asset, laid over the one the director wrote.

The modeller is asked how a thing looks. What it does (how it is driven, where they sit, what it fires,
how much it can take) is the director's, who wrote the rest of the place to suit; so of the
modeller's line only the shape is taken, with what depends on nothing but the shape.
"""

from __future__ import annotations

import json

DOES = ("drive", "seat", "health", "fires", "strike", "climb")
_RIDDEN = ("vehicle", "flyer", "animal", "person")      # what keeps its kind when it is given guns


def does(rough: dict) -> str:
    """What the modeller is told is settled, so that the cockpit is built round the seat and the barrel to the muzzle."""
    said = {key: rough[key] for key in DOES if rough.get(key)}
    return json.dumps(said, separators=(",", ":")) if said else ""


def over(rough: dict, raw: dict) -> dict | None:
    """The line to check in place of the modeller's, or None when it modelled nothing. `rough` is a checked `make`."""
    parts = [part for part in raw["parts"] if isinstance(part, dict)] if isinstance(raw.get("parts"), list) else []
    if not parts:
        return None
    out = {"op": "make", "name": rough["name"], "kind": rough["kind"], "parts": parts, **{key: rough[key] for key in DOES if key in rough}}
    # these say where on this shape, or fill in what nobody had said
    out["grip"] = raw.get("grip", rough.get("grip"))
    out.setdefault("drive", raw.get("drive"))
    out.setdefault("seat", raw.get("seat"))
    if out["seat"] is None and not _any(parts, "role", "seat"):
        out["seat"] = _marked_seat(rough)
    if "climb" not in out and _any(rough["parts"], "climb", True) and not _any(parts, "climb", True):
        out["climb"] = True      # the rungs were the way up, and are not told apart any more
    fires = raw.get("fires")
    if isinstance(out.get("fires"), dict):
        muzzle = fires.get("muzzle") if isinstance(fires, dict) else None
        out["fires"] = {**out["fires"], **({"muzzle": muzzle} if muzzle else {})}
    elif rough["kind"] not in _RIDDEN:
        out["fires"] = False     # a statue of a gunner is still a statue. A tank modelled with a gun has one: that is its shape
    return out


def finer(stands: dict, raw: dict) -> dict:
    """The line to check for a thing that is there and is written again only to have more detail: `stands` is its `make`. With no parts it is as it was, for a modeller to go on from."""
    out = over(stands, raw) or dict(stands)
    if raw.get("refine"):
        out["refine"] = raw["refine"]
    return out


def _any(parts: list, key: str, value) -> bool:
    return any(part.get(key) == value for part in parts)


def _marked_seat(rough: dict) -> list[float] | None:
    """The eyes of someone in the rough version's `seat` part, as the headset works them out (AssetDef.Mesh)."""
    at = next((part.get("position") or [0, 0, 0] for part in rough["parts"] if part.get("role") == "seat" and not part.get("parent")), None)
    return [at[0], round(at[1] + 0.75, 4), at[2]] if at else None
