"""Who may write what.

Several calls write into one turn, and a story calls one back when nobody has said anything. Each
may change only what is its own to change. That is decided here, once, on what a statement *means*
(`language.canonical`: `delete` is `remove`, `timer` is `var`) and before it touches the world the
server remembers or reaches the headset, so what is turned away leaves no trace of itself.

`may_write` is asked of the kind of a statement before it is even repaired; `may_play` of the
repaired statement, for what a permitted kind can still be used to do; and `only_adds`, when they want more detail on what
stands, for whether it leaves that as it is.
"""

from __future__ import annotations

from . import feedback

# what a second call may not do to a place the director has just built
_NOT_IN_A_PASS = frozenset(("clear", "sky", "terrain", "structure", "remove", "think", "weather", "ambience", "physics", "door", "saves", "arrange", "style", "prefs"))
FORBIDDEN = {
    # it adds things. The game is the play pass's to write, and what the user is, rides and is told is not dressing
    "detail": _NOT_IN_A_PASS | {"say", "hud", "stage", "var", "zone", "when", "story", "player", "ride"},
    "play": _NOT_IN_A_PASS,
    # nobody asked for this turn, so it goes on from the place as it stands; only the user's own words empty it,
    # keep it, bring another back or delete one, or say what they prefer. What they tell a character is between the two of them
    "event": frozenset(("clear", "saves", "style", "prefs")),
    "talk": frozenset(("saves", "prefs")),
    # somebody else's program, writing for the user: what they keep and what they prefer is theirs to say
    "agent": frozenset(("saves", "prefs")),
}
# a modeller models, whatever else it has to say, and so does the director when asked for what it forgot to make
ONLY = {"craft": frozenset(("make",)), "missing": frozenset(("make",)),
        # whoever is asked to put a game right writes rules, and what they wait for (playable.py)
        "repair": frozenset(("when", "var", "zone", "stage", "spawn")),
        # and whoever is asked a question answers it: a door is not opened for somebody who wants to know how
        "question": frozenset(("say",))}
# once a saved place has been asked for, what is said is still said; anything built would be built on what is about to go
AFTER_A_LOAD = frozenset(("say", "think", "speak", "narrate", "saves", "prefs"))


def may_write(who: str, op: str, world) -> bool:
    if op in FORBIDDEN.get(who, ()) or op not in ONLY.get(who, (op,)):
        return False
    # a second interior takes the place of the first and everything in it
    return not (who == "event" and op == "structure" and world.structure)


def may_play(who: str, stmt: dict, world) -> bool:
    if who == "repair":
        # it stands nothing in the place of what is there, and does nothing there and then: the game may be under way
        return stmt["op"] != "spawn" or stmt["id"] not in world.things if stmt["op"] != "when" else stmt["event"] != "start"
    if who not in ("detail", "play"):
        return True
    if stmt["op"] == "modify" and stmt.get("count") == 0:
        return False      # none of them left is `remove` by another name
    # one ride at a time: the one the director put them in stays under them
    return stmt["op"] != "ride" or stmt["asset"] != "none" and "ride" not in world.globals


def only_adds(stmt: dict, world, here: frozenset, takes: bool = False) -> bool:
    """
    Whether what stood when the turn began (`here`) is still there afterwards, where it is and as far on as it was: nothing is put
    down again (the user may have carried it off), taken away unless they asked for that too (`takes`), or counted, sent or healed
    from the beginning.
    """
    op = stmt["op"]
    if op in ("clear", "structure") or op == "ride" and "ride" in world.globals:
        return False
    if op == "remove" or op == "modify" and stmt.get("count") == 0:
        return takes or f"thing:{stmt['id']}" in feedback.standing(world) - here
    if op == "modify":
        return "health" not in stmt
    if op == "player":
        return not stmt.keys() & {"health", "at"}
    if op == "stage" and ("go" in stmt or stmt.get("first")):
        return False
    if op == "terrain":     # another kind of ground, or a larger one, is another place
        now = world.globals.get("terrain", {})
        return all(stmt.get(key, now.get(key)) == now.get(key) for key in ("type", "size"))
    key = feedback.key_of(stmt) or ""
    return ":" not in key or op == "make" or key not in here
