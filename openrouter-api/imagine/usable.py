"""What they want to do comes first, and works while the scenery is still being written.

Who asks to play the drums has nothing to do as long as there is a stage and an audience and no drum. So where a request says what
they want to do, and only there, whoever writes the place is told to begin with that. The least it takes is looked for in what has
been written so far (`Usable.found`): what they do it with, what it is done to, and the rule, the zone and the counters that make it
work. Until that is whole nothing of the dressing is handed over, as far as somebody who may yet write it is still at work.

Once it is whole the headset is told what it hangs on (`ready`). It alone knows whether all of that stands, and it alone tells the
user: a lever that found no room is no lever to pull. Of a landscape nothing of this is said, and nobody is told to make a game of it.

And who has begun is not begun again: a later writer's counter of the same name, or second rule that counts the same thing, is left out.
"""

from __future__ import annotations

import logging
import re

from . import brief, delivered, private
from .delivered import Need
from .playable import Game, Now
from .router import asks_for_a_game

log = logging.getLogger("imagine.usable")

CAPABILITY = "ready-v1"
MOST = 16               # what one of these may hang on, as the headset is told it

# what is played, and what is worked, though they do not say so
_INSTRUMENTS = brief._roots("drum drumkit drums gong bell piano guitar xylophone marimba cymbal tambourine keyboard organ harp violin trumpet flute synthesiser synthesizer")
_WORKED = _INSTRUMENTS | brief._roots("lever switch crank valve keypad doorbell trapdoor drawbridge catapult trebuchet slingshot telescope cannon turret jukebox")
_SETS = brief._roots("kit set")
# struck, and so with something
_STRUCK = brief._roots("drum drumkit gong xylophone marimba cymbal")
_PLAYS = re.compile(rf"\b(?:play|playing|ring|ringing|pull|pulling|work|working|fire|firing)\s+(?:(?:on|with)\s+)?(?:the|some|my)\s+(?P<what>{brief._PHRASE})|\b(?:play|playing)\s+(?P<bare>{brief._PHRASE})", re.I)
_GAMES = re.compile(r"\b(?:escape\s+room|(?:shooting|firing|rifle|driving)\s+(?:range|gallery)|target\s+(?:practice|practise|range|shooting)|(?:mini)?golf|bowling(?!\s+(?:green|pin|ball|shoe))|archery|darts|basketball|dodge\s*ball"
                    r"|whack\s+a|pinball|penalty\s+shoot\s*out|knock\s*down|obstacle\s+course|laser\s+tag|air\s+hockey|table\s+tennis|ping\s*pong|shooter|minigames?|shoot\s+(?:the|at|some|down)|throw\s+\w+\s+at)\b", re.I)
_BY_THEM = frozenset(("hit", "press", "grab", "use", "strike", "collide", "enter", "drop", "tip", "near", "die", "lap", "rest", "exit"))        # what they bring about
_WITH = frozenset(("hit", "strike", "collide", "die", "tip"))        # and for these they need something in their hands
_LOOSE = frozenset(("grab", "use", "collide", "drop", "tip", "rest"))     # what is fixed where it stands is never any of these
_COUNTS = frozenset(("add", "set", "score", "win", "lose", "stage", "door", "reset", "respawn", "remove", "spawn", "give", "enable", "launch", "explode", "damage"))
_CAN = {"ride": "ride", "talk": "talk to", "hold": "pick up", "use": "use"}

FIRST = """

FIRST WHAT THEY WANT TO DO: {what}. Right after the ground and the sky, before any scenery, write all that it takes: what they do it
with, in reach of them and loose (a `give`, or `"physics":true`), what it is done to, and the rule, the zone and the counters that make it work. They begin while you write the rest."""
GOES_ON = """

What they want to do ({what}) may work already, and they may be at it. Then add to it, and write no rule or counter again that does what one above does.
If something is still wanting for it to work, write that before anything else."""


class Usable:
    """What they want to do in the place that is being built, and whether it can be done yet."""

    def __init__(self, text: str, facts: "brief.Brief", wanted: list[Need], turn, world, catalog, play_state: str = ""):
        self.turn, self.world, self.catalog = turn, world, catalog
        self.now = Now(world, play_state)
        self.stood = set(world.source)
        self.game, self.need = self._read(brief.unquoted(facts.wanted(text)), wanted) if turn.kind == "user" and not facts.small else (False, None)
        self.told = False           # it can be done, and the headset has been told what it hangs on

    @staticmethod
    def _read(text: str, wanted: list[Need]) -> tuple[bool, Need | None]:
        """Whether it is a game they want, and what they said they want to do something with. Neither, of a place to be in."""
        wanted = [need for need in wanted if need.kind in delivered.FIXED and need.least > need.before]
        need = next((need for need in wanted if need.does), None) or next((need for need in wanted if _worked(need.noun, need.words)), None)
        if need is None:
            for match in _PLAYS.finditer(text):
                what = match["what"] or match["bare"]
                if _worked(brief.noun_of(what), brief._roots(what)):
                    need = Need("one", what, brief.noun_of(what), "use")
                    break
        return need is None and bool(_GAMES.search(text) or asks_for_a_game(text)), need

    @property
    def asked(self) -> bool:
        return self.game or self.need is not None

    @property
    def waits(self) -> bool:
        """Whether that is still to come, in a place that is new: what is added to one that stands is all there is to that request."""
        return self.asked and not self.told and (not self.turn.stood or self.turn.cleared or self.turn.enriching())

    def tell(self, who: str) -> str:
        if not self.asked or who not in ("director", "play"):
            return ""
        what = "the game they ask for" if self.game else f"{_CAN[self.need.does or 'use']} the {self.need.what}"
        return (FIRST if who == "director" else GOES_ON).format(what=what)

    # ---- whether it can be done yet

    def ready(self) -> dict | None:
        """What the headset is told, the first time that all it takes has been written."""
        if not self.waits:
            return None
        try:
            hangs_on = self.found()
        except Exception as exc:  # noqa: BLE001 - a saved place may hold statements no checker would have let through: then nobody is told anything
            log.error("could not tell whether it can be done yet: %s", private.failure(exc))
            hangs_on = []
        if not hangs_on or not set(hangs_on) - self.stood:
            return None
        self.told = True
        log.info("what they want to do can be done: %s", private.content(", ".join(hangs_on)))
        can = "start playing" if self.game else f"{_CAN[self.need.does or 'use']} the {self.need.what}"
        return {"op": "ready", "needs": hangs_on[:MOST], "text": f"You can {can} already, while the rest is being built."}

    def found(self) -> list[str]:
        """All that it takes, by the names feedback.py has for it; nothing as long as some of it is wanting."""
        world, need = self.world, self.need
        if self.game:
            return next(filter(None, map(self._rule, self._rules())), [])
        if need.does == "ride" and "ride" in world.globals:
            return ["ride", *self._made(world.globals["ride"].get("asset"))]
        its = [key for key, thing in world.things.items() if self._is_it(key, thing)]
        if need.does in ("ride", "talk", "hold"):
            key = next((key for key in its if delivered.allows(world, key, need.does, self.catalog)), None)
            return self._thing(key) if key else []
        for rule in self._rules():
            if set(world.targets(str(rule.get("target")))) & set(its) and (found := self._rule(rule)):
                return found
        # an instrument of the library's sounds by itself, where it is not fixed
        key = next((key for key in its if self._loose(key) and delivered.kind(world, world.things[key].get("asset"), self.catalog) == "music"), None)
        if key is None:
            return []
        struck = brief._roots(str(world.things[key]["asset"])) & _STRUCK
        means = self._means(its) if struck else []
        return [*self._thing(key), *means] if means or not struck else []

    def _is_it(self, key: str, thing: dict) -> bool:
        if delivered.is_one(self.world, key, thing, self.need, self.catalog):
            return True
        called = brief._roots(f"{key} {thing.get('asset') or ''} {thing.get('name') or ''}")
        return bool(self.need.words & called & _WORKED) or bool(self.need.words & _INSTRUMENTS) and delivered.kind(self.world, thing.get("asset"), self.catalog) == "music" and thing.get("asset") != "drumstick"

    def _rules(self) -> list[dict]:
        """Those of this turn that go off when they do something, could ever do so, and make a difference."""
        world = self.world
        if not world.rules:
            return []
        game = Game(world, self.now)
        return [rule for key, rule in world.rules.items() if rule["event"] in _BY_THEM and game.fresh("rule:" + key) and "rule:" + key in game.alive
                and (not self.game or any(action["act"] in _COUNTS for action in rule["do"]))]

    def _rule(self, rule: dict) -> list[str]:
        world = self.world
        target, struck = str(rule.get("target") or "any"), rule["event"] in _WITH
        things = [] if target in ("any", "player") else world.targets(target)
        if target not in ("any", "player") and not things and not any(target == thing.get("asset") for thing in world.things.values()):
            return []       # it is still to be brought by something else
        if things and rule["event"] in _LOOSE and not any(map(self._loose, things)):
            return []
        means = self._means(things) if struck else []
        if struck and not means:
            return []
        needs = ["when:" + str(rule.get("id"))]
        for key in things[:6]:
            needs += self._thing(key)
        needs += means
        if rule.get("zone"):
            needs.append("zone:" + rule["zone"])
        if rule.get("stage"):
            needs.append("stage:" + rule["stage"])
        needs += ["var:" + action["var"] for action in rule["do"] if action.get("var") and "var:" + action["var"] in world.extras]
        return list(dict.fromkeys(needs))

    def _means(self, done_to: list[str]) -> list[str]:
        """Something to do it with, of what is there: the first thing that is given to them, or that lies loose."""
        world = self.world
        for key in world.things:
            if key not in done_to and self._loose(key):
                return self._thing(key)
        return ["ride", *self._made(world.globals["ride"].get("asset"))] if "ride" in world.globals else []

    def _loose(self, key: str) -> bool:
        """Whether they can take it up. What can be held, and was only put somewhere, may be fixed there: the headset does not say."""
        thing = self.world.things[key]
        entry = self.catalog.get("asset", str(thing.get("asset"))) or {}
        return thing["op"] == "give" or bool(thing.get("physics")) and (thing.get("asset") in self.world.made or bool(entry.get("prop") or entry.get("primitive")))

    def _thing(self, key: str) -> list[str]:
        return ["thing:" + key, *self._made(self.world.things[key].get("asset"))]

    def _made(self, asset) -> list[str]:
        return ["made:" + asset] if asset in self.world.made else []


def _worked(noun: str, words: frozenset) -> bool:
    """A drum, or a drum kit, and not a drum circle."""
    return noun in _WORKED or noun in _SETS and bool(words & _INSTRUMENTS)


def goes_on(stmt: dict, world) -> dict | None:
    """What a later writer may still say of a game that may be under way: no counter is set back, and nothing is counted twice."""
    if stmt["op"] == "var":
        return None if "var:" + stmt["name"] in world.extras else stmt
    if stmt["op"] != "when":
        return stmt
    same = ("event", "target", "zone", "with", "stage")
    counted = {_counter(action) for key, rule in world.rules.items() if key != stmt.get("id") and all(rule.get(part) == stmt.get(part) for part in same) for action in rule["do"]} - {None}
    left = [action for action in stmt["do"] if _counter(action) not in counted]
    return {**stmt, "do": left} if left else None


def _counter(action: dict) -> str | None:
    return "score" if action["act"] == "score" else action.get("var") if action["act"] == "add" else None


def kept(stmt: dict) -> dict:
    """A counter or a rule that is only put right: how far it had got, and whether it has gone off, stays so. (A clock is started anew.)"""
    return {**stmt, "keep": True} if stmt["op"] == "when" or stmt["op"] == "var" and not stmt.get("rate") else stmt
