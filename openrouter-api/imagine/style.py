"""The style of a place: the colours and finishes that all who build in it keep to (`style`, for a headset with `style-v1`).

    {"op":"style","look":"riveted brass","palette":{"main":"#B08D57","second":"#1F6F78"},"finishes":["metal"],"except":["the emergency lever is red"]}

The director writes it in the answer it is writing anyway, before anything is modelled. From then on it belongs to the place:
every writer of this build and of the ones after it is told of it, it is saved and brought back with the place, and a `clear`
ends it. It is a statement like the others and does nothing to what stands: nothing is repainted when it changes, and nothing a
writer gave another colour is put right, as only the writer knows which lever was to be red.
"""

from __future__ import annotations

import json

from .fix import color, pick, text_of

CAPABILITY = "style-v1"
ROLES = ("main", "second", "accent", "glow")
_ALIASES = {"primary": "main", "base": "main", "secondary": "second", "trim": "accent", "highlight": "accent", "light": "glow", "lights": "glow"}
MOST_EXCEPT = 8

HOW = ("main on the big surfaces, second against it, accent on small parts, glow for what shines. What they gave a colour of its own, what "
       "`except` names and what is told by its colour (signals, warnings, teams) keeps that colour")


def _palette(value) -> dict[str, str]:
    pairs = list(zip(ROLES, value)) if isinstance(value, list) else [(_ALIASES.get(str(k).strip().lower(), k), v) for k, v in value.items()] if isinstance(value, dict) else []
    return {role: shade for role, shade in ((pick(role, ROLES), color(shade)) for role, shade in pairs) if role and shade}


def _except(value) -> list[str]:
    said = [f"{thing}: {shade}" for thing, shade in value.items()] if isinstance(value, dict) else value if isinstance(value, list) else [value]
    return [line for line in (text_of(each, 60) for each in said) if line]


def check(raw: dict, was: dict | None = None) -> dict | None:
    """The whole style as it is from now on: what is said, over the one there `was`. What had a colour of its own still has it."""
    from .v3 import FINISHES

    palette, finishes = _palette(raw.get("palette", raw.get("colors"))), raw.get("finishes", raw.get("materials"))
    finishes = [f for f in (pick(f, FINISHES) for f in (finishes if isinstance(finishes, list) else [finishes])) if f]
    look, apart = text_of(raw.get("look"), 80), _except(raw.get("except"))
    if not (palette or finishes or look or apart):
        return None
    was = was or {}
    if not look and not palette:
        look = was.get("look")      # with other colours, what it was called is no longer so
    return {"look": look, "palette": {**was.get("palette", {}), **palette} or None, "finishes": list(dict.fromkeys(finishes))[:4] or was.get("finishes"),
            "except": list(dict.fromkeys([*was.get("except", []), *apart]))[-MOST_EXCEPT:] or None}


def of(world) -> dict:
    """The style of this place, or nothing. (A saved place may hold anything, so it is looked at again.)"""
    said = world.globals.get("style")
    return {key: value for key, value in (check(said) or {}).items() if value} if said else {}


def told(world) -> str:
    """For a modeller, who is not shown the world."""
    style = of(world)
    return f"THE STYLE OF THIS PLACE: {json.dumps(style, separators=(',', ':'), ensure_ascii=False)}. In it: {HOW}.\n" if style else ""
