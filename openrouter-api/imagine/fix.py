"""Small repairs shared by everything that reads what the model wrote.

Each takes a value of any type and returns something playable, or None when nothing usable is
left. None of them raises: a wrong value is never a reason to turn a statement away.
"""

from __future__ import annotations

import json
import math
import re
import zlib

_ID = re.compile(r"[^a-z0-9_]+")
_COLOR = re.compile(r"^#?([0-9a-fA-F]{6}|[0-9a-fA-F]{3})$")


def read_json(text: str):
    """One line of JSON as something that can be written out again, or None when it cannot be read.

    Python reads more than it can safely write back: NaN and Infinity become nothing, half of a
    surrogate pair becomes `?`, and a number or a nesting too big to hold costs the line.
    """
    try:
        value = json.loads(text, parse_constant=lambda _token: None)
        if "\\u" in text or not text.isascii():
            value = json.loads(json.dumps(value, ensure_ascii=False).encode("utf-8", "replace"))
    except (ValueError, RecursionError):
        return None
    return value


def shorten(name: str, most: int = 40) -> str:
    """A name no longer than names may be. Two that differ only past the end of that stay two: the end says which was which."""
    return name if len(name) <= most else f"{name[:most - 6].rstrip('_')}_{zlib.crc32(name.encode()) & 0xFFFFF:05x}"


COUNTER = 24        # letters in a counter's name
_SHOWN = re.compile(r"\{\s*([A-Za-z_]\w{%d,})\s*\}" % COUNTER)


def short_name(value, most: int) -> str:
    """A name with room for fewer letters. It ends in one, so that whoever reads it again reads the same."""
    return name_of(value)[:most].rstrip("_")


def name_of(value, fallback: str = "") -> str:
    text = _ID.sub("_", str(value or "").strip().lower()).strip("_")
    return shorten(text) or fallback


def own_name(name: str) -> str:
    """What a made thing is called that was named after one of the headset's library."""
    return shorten("own_" + name)


def finite(value) -> bool:
    """A number a float can hold: not NaN, not infinite, and not a whole number hundreds of digits long."""
    try:
        return math.isfinite(value)
    except OverflowError:
        return False


def num(value, lo: float, hi: float, default: float | None = None) -> float | None:
    if isinstance(value, bool):
        return default
    if isinstance(value, str):
        try:
            value = float(value)
        except ValueError:
            return default
    if not isinstance(value, (int, float)) or not finite(value):
        return default
    return round(min(max(float(value), lo), hi), 4)


def color(value) -> str | None:
    if isinstance(value, str) and _COLOR.match(value.strip()):
        hexed = value.strip().lstrip("#").upper()
        if len(hexed) == 3:
            hexed = "".join(c * 2 for c in hexed)
        return "#" + hexed
    return None


def vec(value, n: int, lo: float, hi: float) -> list[float] | None:
    if isinstance(value, (list, tuple)) and len(value) == n:
        out = [num(v, lo, hi) for v in value]
        if None not in out:
            return out
    return None


def size3(value, lo: float, hi: float) -> list[float] | float | None:
    """A size may be one number or three."""
    three = vec(value, 3, lo, hi)
    return three if three is not None else num(value, lo, hi)


def points(value, n: int, most: int, lo: float = -200, hi: float = 200) -> list[list[float]] | None:
    if not isinstance(value, (list, tuple)):
        return None
    out = [p for p in (vec(v, n, lo, hi) for v in value[:most]) if p is not None]
    return out if len(out) >= 2 else None


def pick(value, allowed, default=None):
    text = str(value or "").strip().lower().replace(" ", "_").replace("-", "_")
    return text if text in allowed else default


def flag(value) -> bool:
    return value is True or (isinstance(value, str) and value.strip().lower() in ("true", "yes", "on"))


def shown(text: str) -> str:
    """The text with every counter in it, as in "{strokes} so far", by the name that counter is kept under."""
    return _SHOWN.sub(lambda found: "{" + short_name(found[1], COUNTER) + "}", text) if "{" in text else text


def text_of(value, most: int) -> str | None:
    """One line of plain words, trimmed to length; None when there are none."""
    if not isinstance(value, (str, int, float)) or isinstance(value, bool):
        return None
    return shown(" ".join(str(value).split()))[:most].rstrip() or None


def ground(value, lo: float, hi: float) -> list[float] | None:
    """A place on the ground, written as [x, z] or [x, y, z]: always returned as [x, y, z]."""
    three = vec(value, 3, lo, hi)
    if three is not None:
        return three
    two = vec(value, 2, lo, hi)
    return [two[0], 0.0, two[1]] if two is not None else None
