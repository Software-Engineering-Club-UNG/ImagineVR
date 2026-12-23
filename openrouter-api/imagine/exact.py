"""Exact changes to what already stands, for a headset that says it can play them (`edits-v1`).

A label, a sign or a light can be taken off again. A field left out of a `modify` says nothing about it, so one that is to
go is sent as null, whichever way the model wrote it: `"unset":["light"]`, `"light":false`, `"label":""`. An older headset is
never sent one, and would read past it.
"""

from __future__ import annotations

from .fix import pick

CAPABILITY = "edits-v1"

DECORATIONS = ("label", "sign", "light")        # what can be taken off a thing and leave the thing
_NOTHING = ("", "none", "false", "null")


def cleared(raw: dict, out: dict) -> list[str]:
    """The decorations a `modify` takes off. What it also gives a new value is changed, and not taken off."""
    if out.get("id") == "ride":
        return []
    said = raw.get("unset")
    said = {pick(v, DECORATIONS) for v in (said if isinstance(said, (list, tuple)) else [said])}

    def nothing(key: str) -> bool:
        value = raw[key]
        return value is None or value is False or isinstance(value, str) and value.strip().lower() in (*_NOTHING, *(("off",) if key == "light" else ()))

    return [key for key in DECORATIONS if (nothing(key) if key in raw else key in said) or key in said and out.get(key) is None]
