"""Keeping a world and coming back to it.

The files are the headset's: the server only repairs the `saves` statement the model writes, and,
when the headset loads a place, takes the statements that built it back as its memory of the world.
"""

from __future__ import annotations

import logging

from . import feedback, private
from .delivered import Wanted
from .fix import pick, read_json, text_of

log = logging.getLogger("imagine.saves")

ACTS = ("save", "load", "list", "delete")
SHELF = ("rename", "deleted", "undelete", "purge")      # what only a headset that sends `saves-v2` can do
CAPABILITY = "saves-v2"
_ALIASES = {"open": "load", "restore": "load", "show": "list", "forget": "delete", "erase": "delete", "remove": "delete",
            "store": "save", "keep": "save", "call": "rename", "bin": "deleted", "trash": "deleted", "list_deleted": "deleted",
            "recover": "undelete", "bring_back": "undelete", "destroy": "purge", "empty": "purge"}
# what a load means when it is not a save by its name, and the name an older headset knows that by
_LAST = {"last": "last", "whole": "last whole"}
WHICH = (*_LAST, "named")
_WHICH = {"last_whole": "whole", "previous": "last", "session": "last", "name": "named", "save": "named", "saved": "named"}
ASKED = "the headset asked which world"     # how the headset says that it did (Saves.Shelf.cs)
MAX_BYTES = 600_000     # a little over what the headset will keep in one file
MAX_STATEMENTS = 800
# what may stand in a saved place: nothing said, nothing that happens only once
KEPT = frozenset(("sky", "light", "fog", "terrain", "weather", "ambience", "physics", "player", "make", "structure", "door",
                  "spawn", "scatter", "give", "ride", "modify", "remove", "when", "road", "zone", "var", "hud", "stage", "fx",
                  "sfx", "music", "story", "joint", "sculpt", "style"))


def check(raw: dict, shelf: bool = False) -> dict:
    """
    `{"op":"saves","act":"save|load|list|delete","name":"..."}`, and what is in SHELF for a headset that has one. With
    nothing said about what to do, it lists.

    `which` says whether a load is of where they were ("last", "whole") or of a save by name ("named"). It goes out with
    the name that has always stood for it, for a headset that looks at nothing else.
    """
    said = str(raw.get("act") or raw.get("do") or raw.get("action") or raw.get("op") or "").strip().lower().replace(" ", "_")
    act = pick(_ALIASES.get(said, said), ACTS + SHELF, "list")
    out = {"act": act, "name": text_of(raw.get("name") or raw.get("id"), 40)}
    if act in SHELF and not shelf:
        return {"act": "list"}
    if act == "load":
        which = str(raw.get("which") or "").strip().lower().replace(" ", "_")
        which = _WHICH.get(which, which)
        if which in _LAST:
            out |= {"name": _LAST[which], "which": which}
        elif which == "named" and out["name"]:
            out["which"] = which
    elif act in ("rename", "undelete"):
        out["to"] = text_of(raw.get("to") or raw.get("new_name") or raw.get("as"), 40)
    return out


def restore(session, body: bytes, catalog=None, before=None, report=None) -> int:
    """
    The session's world, made again from the statements the headset is replaying (one JSON object a
    line). A line that cannot be read, or that would upset the world's description, is left out.
    `before` is the session this one goes on from, when the user is still in the same place: a turn was
    stopped, and only what came of it is told again. What was said stays, with whoever is still there.
    It may be this very session. `report` is what the headset says of that turn, if it does: how far it had got.
    """
    from .language import WorldState, same_person

    world = WorldState(catalog)
    taken = 0
    for line in body[:MAX_BYTES].decode("utf-8", errors="replace").split("\n"):
        if taken >= MAX_STATEMENTS:
            break
        try:
            stmt = read_json(line)
            if not isinstance(stmt, dict) or stmt.get("op") not in KEPT:
                continue
            probe = WorldState()
            probe.apply(stmt)
            probe.render([0.125, 0.0, 33.0])    # a place no statement was made from, so that each is moved
            if not all(isinstance(name, str) for known in (probe.things, probe.made, probe.rules, probe.sounds) for name in known):
                raise ValueError("a name that is not text: nothing could ever speak of it, and looking for others would trip on it")
            world.apply(stmt)
        except Exception:  # noqa: BLE001 - a damaged line costs itself and nothing else
            log.info("saved line left out: %s", private.content(line))
            continue
        taken += 1
    world.source = dict.fromkeys(world.source, feedback.AS_TOLD)
    if before is not None and report is not None:
        feedback.take(before, report)       # so that what never came is told from what has gone again since
    # taken before anything of this session's is replaced, as `before` may be this session
    said, was = (list(before.history), before.world) if before is not None else ([], None)
    # how many of something there were to be may have been said in the very request that was stopped or undone
    asked = tuple(fact for fact in before.asked if fact.kind != "count") if before is not None else ()
    session.wanted = before.wanted.stopped(was, world, catalog) if before is not None else Wanted()
    session.world = world
    session.history.clear()     # what was last said was about the place that was left
    session.history.extend(said)
    session.asked = asked
    session.choice = before.choice if before is not None else None      # the answer to it is held against what is here now
    session.proposal = before.proposal if before is not None else None  # and so is a yes
    if was is not None:
        for who, talk in was.talk.items():
            if same_person(was.things.get(who), world.things.get(who)):
                session.spoken_with(who).extend(talk)
    return taken
