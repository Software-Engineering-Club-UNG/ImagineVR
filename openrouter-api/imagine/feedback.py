"""What became, on the headset, of what the server sent it.

The server remembers a statement as it writes it. The headset may then stand something else in for an asset it has not got,
skip a thing there is no room for, or fail on it; and a reply that breaks off never gets there at all. So a headset that can
tell says with every turn (`X-Outcomes`, one line of JSON) what stands otherwise than it was written, and how far into which
reply it got:

    {"turn":7,"played":[6,41],"of":[{"k":"thing:boat","by":[6,12],"did":"failed","why":"NullReferenceException"}]}

`turn` is the number the headset gives this request, `played` the last line it played and of which request, `by` the line that
put a thing there. It goes with the request, and not in one of its own, because then it cannot come too late for the turn it
matters to, nothing has to wait for it, and a server that does not know it reads past it.

It is the whole of what is so now and not news to be added up, so hearing it twice changes nothing; and it counts only for a
thing that still stands by the very statement it speaks of, so hearing it late changes nothing newer. What it says is kept
beside the statements and never in them: a world with nothing wrong is told to the model exactly as it was written.
"""

from __future__ import annotations

import json
from typing import NamedTuple

from .fix import num, vec

MOST = 4000                     # letters of the header that are looked at; the headset sends 2,000 at most
UNSENT = (float("inf"), 0)      # remembered, and not handed over: later than whatever was played
AS_TOLD = (0, 0)                # by the headset's own account of the place (saves.restore), not by a line of ours
_KINDS = {"spawn": "thing", "scatter": "thing", "give": "thing", "make": "made", "sfx": "sound",
          **{op: op for op in ("road", "zone", "fx", "joint", "var", "stage", "when")}}
_SINGLE = frozenset(("sky", "terrain", "weather", "ambience", "physics", "fog", "light", "player", "ride", "hud", "music", "structure"))

ADVICE = ("(What is marked NOT THERE was asked for and does not stand: if it is wanted, write it again under the same id, changed if "
          "that is what went wrong. What is there as something else does stand: change it by its id, and do not build a second one. All "
          "that is not marked stands where it says; if they cannot see it, it is behind them, far off or hidden.)")


class Came(NamedTuple):
    """What became of the statement that something here stands by, where that is not simply what it says."""
    did: str                    # "failed", "skipped", "lost" (never got there), "gone" (it is not there now), "instead" or "placed"
    why: str = ""
    used: str = ""              # the asset that stands in for the one that was asked for
    at: tuple = ()              # where it stands, in the world's own metres (in a room, the room's), if that is not where it was put
    stand: int | None = None    # how many of a scatter there are, if fewer than it says
    rot: float | None = None    # its `rot_y` there, if it was moved by itself since

    @property
    def missing(self) -> bool:
        return self.did in ("failed", "skipped", "lost", "gone")


class Report(NamedTuple):
    turn: int
    played: tuple[int, int]
    of: list[dict]
    more: bool = False          # there was not the room to say it all


def key_of(stmt: dict) -> str | None:
    """What a statement puts there, by the names WorldState.entries() has for it; None for one that only changes or says something."""
    op = stmt["op"]
    if op in _SINGLE:
        return op
    name = stmt.get("id") or stmt.get("name")
    return f"{_KINDS[op]}:{name}" if op in _KINDS and name else None


def _line(value) -> tuple[int, int] | None:
    whole = isinstance(value, list) and len(value) == 2 and all(type(v) is int and 0 <= v < 1 << 31 for v in value)
    return (value[0], value[1]) if whole else None


def read(header: str | None) -> Report | None:
    """The header, or None from a headset that sends none (or none that can be made out), of whose doings nothing is known."""
    try:
        said = json.loads((header or "")[:MOST])
    except (ValueError, RecursionError):
        return None
    if not isinstance(said, dict) or type(said.get("turn")) is not int or not 0 < said["turn"] < 1 << 31:
        return None
    of = said.get("of")
    return Report(said["turn"], _line(said.get("played")) or (0, 0), [o for o in of if isinstance(o, dict)] if isinstance(of, list) else [], bool(said.get("more")))


def _text(value, most: int) -> str:
    return " ".join(value.split())[:most] if isinstance(value, str) else ""


def standing(world) -> set[str]:
    """All that is here, by the names WorldState.entries() has for it."""
    return {*world.globals, *world.extras, *(["structure"] if world.structure else []), *(f"thing:{k}" for k in world.things),
            *(f"made:{k}" for k in world.made), *(f"sound:{k}" for k in world.sounds), *(f"when:{k}" for k in world.rules)}


def take(session, report: Report | None) -> None:
    """Before a turn begins: what the headset says of the ones before it, as far as that is still about what is here."""
    world = session.world
    if report is None or report.turn <= session.heard:
        return      # an older headset; or one request come twice, or after a later one
    last, session.heard = session.heard, report.turn
    here = standing(world)
    world.source = {key: by for key, by in world.source.items() if key in here}
    world.came = {key: came for key, came in world.came.items() if key in here} if report.more else {}
    world.undone = []
    world.sure = world.sure if report.more else report.turn
    for key, by in world.source.items():
        if by is not None and by > report.played:
            world.source[key] = UNSENT      # and it stays so when later lines have been played
            world.came[key] = Came("lost")
    for said in report.of:
        key, by, did, why = _text(said.get("k"), 60), _line(said.get("by")), said.get("did"), _text(said.get("why"), 80)
        if by is None or did not in ("failed", "skipped", "instead", "placed"):
            continue
        kind, _, name = key.partition(":")
        if key in here:
            if world.source.get(key) != by:
                continue
            at = said.get("at")
            at = tuple(vec(at, 3, -1e4, 1e4) or ()) if kind == "thing" else ()
            stand = said.get("stand")
            world.came[key] = Came(did, why, _text(said.get("used"), 40), at, stand if type(stand) is int and stand >= 0 else None, num(said.get("rot"), -360, 360))
        elif kind not in _KINDS.values() and kind not in _SINGLE:
            # a change, and not a thing: of the last turn's it is said once, and nothing found by an id that is here means that it went
            thing = f"thing:{name}"
            if did == "skipped" and thing in here and world.source.get(thing) is not None and world.source[thing] <= by:
                world.came.setdefault(thing, Came("gone", why))
            elif by[0] == last and last:
                world.undone.append((kind, name, did, why))


def placed(world, name: str) -> None:
    """A thing has been put somewhere else: what was heard of where it stood before is no longer so."""
    key = f"thing:{name}"
    came = world.came.get(key)
    if came is not None and came.did == "placed" and came.stand is None:
        del world.came[key]
    elif came is not None:
        world.came[key] = came._replace(at=(), rot=None)


def sent(world, stmt: dict, by: tuple[int, int]) -> None:
    """A statement is handed over, as this line of this turn."""
    key = key_of(stmt)
    if key in world.source:
        world.source[key] = by


def mark(key: str, came: Came) -> str:
    """What is said of it, after its line."""
    if came.missing and key in _SINGLE and key != "structure":
        return f" (the headset did not do this as it is written: {came.why or 'it never got there'})"
    if came.did == "lost":
        return " (NOT THERE: it never reached the headset)"
    if came.did == "gone":
        return " (NOT THERE any more: the headset found nothing of that name to change)"
    if came.missing:
        return f" (NOT THERE: the headset {'failed on' if came.did == 'failed' else 'skipped'} it: {came.why or 'no reason given'})"
    said = []
    if came.did == "instead":
        what = "a plain block with its name on" if came.used in ("", "cube") else f'"{came.used}"'
        said.append(f"there, but as {what}: the headset has nothing of the name it was asked for")
    if came.stand is not None:
        said.append(f"{came.stand} of them stand: there was room for no more")
    return f" ({'; '.join(said)})" if said else ""


def moved(stmt: dict, came: Came | None, to_user) -> dict:
    """The statement with the thing where it stands, for the few whose place only the headset could work out, and those that it
    put beside the user when they stood where it was to be. In a room that is measured from the middle of the room, as `at` is."""
    if came is None or not came.at or stmt["op"] != "spawn":
        return stmt
    out = {k: v for k, v in stmt.items() if k not in ("place", "distance", "height")}
    at = list(came.at) if stmt.get("room") else to_user(stmt.get("frame"), list(came.at))
    out["at"] = [round(v, 2) + 0.0 for v in at]
    if came.rot is not None:
        out["rot_y"] = came.rot
    return out


def notes(world) -> list[str]:
    """What there is to say that belongs to no one line."""
    out = ["(your last " + op + (f' of "{name}"' if name else "") + (" failed on the headset: " if did == "failed" else " did nothing: ")
           + (why or "no reason given") + ")" for op, name, did, why in world.undone]
    return [*out, ADVICE] if any(came.did != "placed" for came in world.came.values()) else out
