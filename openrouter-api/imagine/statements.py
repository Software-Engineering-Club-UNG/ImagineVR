"""What becomes of a statement a model has written.

A turn (turn.py) decides who is asked for what, and for how long. This decides what comes of each line they
write: whether it means anything here, whether whoever wrote it may, what it is once it is repaired, and only
then what it changes: the world the server remembers, what the turn knows of itself (`Turn`), and what else is
set going for it (`Effects`: a voice, a picture, a modeller). It waits for nothing and asks nobody: a line goes
in, and what the headset is sent for it comes out.

    admitted   what it means, whether the turn still has a use for it, whether whoever wrote it may
    repaired   or put off, until what it needs has been made, or dropped
    within     as much of it as is about nothing they have locked, and about the one part of the place they want changed, if they said there is one
    accepted   the first moment at which anything has changed
"""

from __future__ import annotations

import logging
import re
from dataclasses import dataclass, field
from typing import Protocol

from . import config, feedback, gen, policy, prefs, private, refine
from .area import Area
from .fix import name_of
from .language import Checker, canonical
from .locks import Locks
from .names import Writer
from .parts import Build
from .playable import Playable
from .quality import Quality
from .rest import Rest
from .router import asks_for_a_game
from .usable import goes_on
from .waiting import PLACES, Waiting
from .which import Bound

log = logging.getLogger("imagine.turn")

LAYS_OUT = frozenset(("terrain", "structure", "road", "clear"))
STANDS = frozenset(("spawn", "scatter", "road", "structure"))
# places where what is loose may well float or fall
_NO_GROUND = re.compile(r"\b(?:space|orbit|void|float\w*|weightless|zero.g\w*|no (?:ground|floor|gravity)|without (?:ground|a floor|gravity)|under ?water|in the (?:air|sky)|fall(?:s|ing)?)\b", re.I)
_GROUNDLESS_SKIES = frozenset(("deep_space", "underwater"))
A_PLACE = 6         # new things written at once where something stands already: an addition this large is a place of its own


class Effects(Protocol):
    """What a statement sets going beside itself. Asked for only once the statement stands."""

    def voice(self, text: str, voice: str | None) -> str | None:
        """The address at which this will be heard, or None when nothing is said aloud."""

    def picture(self, kind: str, prompt: str) -> str | None:
        """The address at which this will be seen, or None when none are made."""

    def model(self, rough: dict, brief: str, nth: int) -> bool:
        """Has an asset modelled in detail. False when there is not the time or the room for it."""

    def drop(self, *kind: str) -> None:
        """What the calls of this kind have still to write is not wanted any more."""


@dataclass
class Turn:
    """What a turn knows of itself: how it was asked for, which stays, and what has come of it so far."""
    kind: str                               # user, question, event or talk
    text: str
    caps: object                            # turn.Caps
    modular: bool = True                    # the prompts come in sections, so that there is something to tell each of several calls
    talk_to: str = ""
    worth: Quality = Quality()              # whether they want a sketch, or more detail on what stands
    depth: int = field(default_factory=lambda: config.DEPTH)        # how many calls it may set to work: see config.py
    crafts: int = field(default_factory=lambda: config.CRAFTS)      # and how many things it may have modelled in detail
    bound: Bound | None = None              # of several things they could have meant, the one that may go
    locks: Locks | None = None              # what they have locked, and is not to be changed
    area: Area | None = None                # the one part of the place that this is to change
    rest: Rest | None = None                # what is still missing, when it is to bring that and nothing else
    build: Build | None = None              # what can be gone on with if this is cut short
    lead: tuple = ()                        # the call the turn stands or falls by
    edits: dict = field(default_factory=dict)       # what had been said of each thing before this turn
    here: frozenset = frozenset()           # all that stood here before it, by the names feedback.py has for things
    had_rooms: bool = False
    stood: bool = False                     # there was a place here before

    unmet: str = ""                         # what they were told of the first thing asked for that could not be done
    cleared: bool = False                   # what the headset said of the user was said in a place that is gone
    added: int = 0                          # what the director has put here that was not here in any form
    said: list[str] = field(default_factory=list)
    changed: bool = False
    building: bool = False
    preferring: bool = False                # they said what they prefer: that is theirs, and what was said of it is not remembered here
    loading: bool = False                   # a saved place replaces this one: nothing else of this turn is built
    laid_out: bool = False                  # the director is building a new place: worth the extra calls
    placed: int = 0
    last_say: dict | None = None            # what is said when everything is built
    fallback_say: dict | None = None

    @classmethod
    def begun(cls, session, kind: str, text: str, caps, **rest) -> "Turn":
        world = session.world
        rooms = bool(world.structure)
        return cls(kind, text, caps, lead=("director" if kind == "user" else kind,), edits=dict(world.edits), here=frozenset(feedback.standing(world)), had_rooms=rooms,
                   stood=rooms or bool(world.things or any(key.startswith("road:") for key in world.extras)), **rest)

    @property
    def passes(self) -> tuple[str, ...]:
        """The calls that go on from what the director has laid out. A place that is only to have more detail has its game."""
        return ("detail",) if self.worth.finer else ("detail", "play")

    @property
    def limits(self) -> tuple["Locks | Area", ...]:
        """What each statement is held to before it stands."""
        return tuple(limit for limit in (self.locks, self.area) if limit)

    def enriching(self) -> bool:
        """
        Is this a new place, to be dressed and given a game? Where something stood already, laying out is not enough: a road
        made wider is an edit, and whoever asked for it wants nothing else. There it takes a clear, a large addition, or their asking for
        a game; or for more detail on all of it.
        """
        if not (self.caps.play and self.kind == "user" and self.depth >= 2 and self.modular and not self.loading):
            return False
        if self.worth.finer:
            return not self.worth.of
        return self.laid_out and (not self.stood or self.cleared or self.added >= A_PLACE or asks_for_a_game(self.text))


class Statements:
    """The lines of one turn, whoever writes them."""

    def __init__(self, turn: Turn, session, checker: Checker, playable: Playable, effects: Effects):
        self.turn = turn
        self.session = session
        self.checker = checker
        self.playable = playable
        self.effects = effects
        self.waiting = Waiting(turn.lead)           # statements that need an asset made first, and what was written about them
        self.writers: dict[str, Writer] = {}        # the calls that write at once, and what each has called its things
        self.style: dict | None = None              # what this turn has said the place is built in
        self.crafts: dict[str, dict] = {}           # name -> the rough version, for each asset being modelled in detail
        self.modelled = 0                           # how many modellers have been set to work, for the ones above and any since written again

    def play(self, raw: dict, strict: bool, source: tuple) -> list[dict]:
        """What the headset is sent for one line, and then for whatever was waiting for just that."""
        out = self._play(raw, strict, source)
        while ready := self.waiting.ready(self.checker.knows):
            for entry in ready:
                out += self._play(entry.raw, strict, entry.source, waited=True)
        return out

    def _play(self, raw: dict, strict: bool, source: tuple, waited: bool = False) -> list[dict]:
        admitted = self._admitted(raw, source)
        if admitted is None:
            return []
        op, raw = admitted
        if strict and not waited and self.waiting.holds(source, op, raw):
            self.waiting.add(source, op, raw)
            return []
        stmt, told = self._repaired(op, raw, strict, source)
        if stmt is None:
            return told
        within = [stmt]
        for limit in self.turn.limits:
            within = [each for part in within for each in limit.within(part, asked=source == self.turn.lead)]       # (what others think of adding, nobody misses)
        if within and not waited:      # what waited is older than all that is waiting behind it
            self.waiting.overtaken(source, op, raw, self.session.world.structure)
        for each in within:
            told = told + self._accepted(op, raw, each, source)
        return told

    # ---- decided, and nothing changed by it

    def _admitted(self, raw: dict, source: tuple) -> tuple[str, dict] | None:
        """What the line means and the line as it is meant, or None for one that is not to be."""
        op = canonical(raw.get("op"), self.turn.caps.play)
        who = source[0]
        if op is None or self.turn.loading and op not in policy.AFTER_A_LOAD:
            return None
        if not policy.may_write(who, op, self.session.world):
            log.info("%s is not the %s call's to write: %s", op, who, private.content(raw))
            return None
        if who == "craft":
            # it is this asset and no other, whatever the modeller called it, and it does what the director said it does
            raw = refine.over(self.crafts[source[1]], raw)
            if raw is None:
                return None
        elif op == "make" and self.turn.rest and self.turn.rest.makes_anew(self.checker.makes(raw)):
            return None     # that is there, and is only to be used
        elif op == "make" and self.turn.worth.finer and source == self.turn.lead and (stands := self.session.world.models.get(self.checker.makes(raw))):
            if not raw.get("parts") and not (raw.get("refine") and self._has_modellers(who)):
                return None     # nothing about it would be another
            raw = refine.finer(stands, raw)
        elif who == "talk" and op == "say":
            raw = {**raw, "op": "speak"}     # a character does not talk through the terminal
        if who == "talk" and op in ("speak", "say") and not raw.get("id"):
            raw = {**raw, "id": self.turn.talk_to}
        return op, raw

    def _repaired(self, op: str, raw: dict, strict: bool, source: tuple) -> tuple[dict | None, list[dict]]:
        """The statement as it can be played, or None when it cannot, or not yet; and what the user is told of that."""
        who, checker = source[0], self.checker
        writer = self.writers.get(who)
        checker.called = writer.called if writer else str
        checker.theirs = writer.is_anothers if writer else lambda asset: False
        stmt = checker.repair(raw, strict)
        if stmt is None:
            if checker.problem:
                problem, checker.problem = checker.problem, None
                if source != self.turn.lead:
                    return None, []       # only of what the user asked for do they need to know that it did not work
                self.turn.unmet = self.turn.unmet or problem
                return None, [{"op": "note", "text": problem}]
            asset = name_of(raw.get("asset")) if strict and op in PLACES else ""
            if asset and not checker.knows(asset):
                self.waiting.overtaken(source, op, raw, None)
                self.waiting.add(source, op, raw, asset)
            else:
                log.info("%s dropped, nothing in it could be used: %s", op, private.content(raw))
            return None, []
        if writer:
            stmt = writer.resolve(stmt, named=op == "give" or bool(name_of(raw.get("id"))))
        if not policy.may_play(who, stmt, self.session.world) or self.turn.worth.finer and not policy.only_adds(stmt, self.session.world, self.turn.here, self.turn.worth.takes):
            log.info("%s is not the %s call's to do: %s", op, who, private.content(stmt))
            return None, []
        if who == "play":
            stmt = goes_on(stmt, self.session.world)
            if stmt is None:
                log.info("%s would begin again or count twice what they may be at: %s", op, private.content(raw))
                return None, []
        if self.turn.bound:
            stmt = self.turn.bound.allowed(stmt, self.session.world)
            if stmt is None:
                log.info("%s would take away what they did not choose: %s", op, private.content(raw))
                return None, []
        if self.turn.rest:
            stmt = self.turn.rest.allowed(stmt, self.session.world)
            if stmt is None:
                log.info("%s is not of what is missing: %s", op, private.content(raw))
                return None, []
        return stmt, [{"op": "note", "text": checker.remark}] if checker.remark else []

    # ---- and from here on it stands

    def _accepted(self, op: str, raw: dict, stmt: dict, source: tuple) -> list[dict]:
        turn = self.turn
        if op == "prefs":
            return self._prefs(stmt)
        if op == "clear":
            turn.cleared = True
            self.session.wanted.cleared()
            self.waiting.cleared(bool(stmt.get("everything")))
        self.checker.commit(stmt)
        if turn.build and op not in ("say", "think"):
            turn.build.wrote.add(feedback.key_of(stmt) or op)
        if op == "style":
            self.style = raw
            if not turn.caps.style:
                return []       # it holds here for who builds next, though this headset would make nothing of it
        if op == "saves":
            return self._saves(stmt)
        if op == "say":
            return self._say(stmt, source[0])
        if op == "think":
            return [stmt]
        if op in ("speak", "narrate"):
            turn.said.append(stmt["text"])     # something said is not something built: no "building", and the turn may still be only an answer
            return [self.speak(stmt)]
        out = self._built(op, raw, stmt, source)
        if op == "clear" and self.style:
            out += self._play(self.style, False, source)        # said a line too early, it was of the place to come
        return out

    def _prefs(self, stmt: dict) -> list[dict]:
        """It is of no place, so nothing of it stands here: the headset has the list."""
        turn = self.turn
        if not turn.caps.prefs or not prefs.asks(turn.text):
            return []       # nobody asked: it is the model's own idea of them
        turn.preferring = True
        meant = prefs.meant(stmt, turn.text)
        if meant is None:
            turn.unmet = turn.unmet or prefs.NOTHING_KEPT
            return [{"op": "note", "text": prefs.NOTHING_KEPT}]
        turn.said.append("(preferences)")
        return [{"op": "prefs", **meant}]

    def _saves(self, stmt: dict) -> list[dict]:
        turn = self.turn
        if stmt["act"] == "load" and not turn.loading:
            # the place as it was is what stands if the load fails, so nothing written for it may still turn up
            turn.loading = True
            self.playable.watching = False
            self.waiting.cleared(everything=True)
            self.effects.drop("craft")
        turn.said.append("(%s %s)" % (stmt["act"], stmt.get("name") or "the world"))
        return [stmt]

    def _say(self, stmt: dict, who: str) -> list[dict]:
        turn = self.turn
        if who == "director" and turn.enriching():
            turn.fallback_say = stmt            # the play pass will know better what there is to do
            return []
        if who == "play":
            turn.last_say = stmt
            return []
        if turn.unmet and not turn.changed:
            turn.said.append(turn.unmet)      # "painted it red": it was not, and the note has said so
            return []
        if not turn.changed and any(limit.told() for limit in turn.limits):
            return []       # nor was this done; what was left as it is they are told at the end
        if turn.rest and not turn.changed:
            return []       # "here they are": nothing came of it, and that they are told at the end, too
        if held := self.playable.held(turn.fallback_say, stmt):
            turn.fallback_say = held
            return []
        turn.said.append(stmt["text"])
        return [self.speak(stmt)]

    def _built(self, op: str, raw: dict, stmt: dict, source: tuple) -> list[dict]:
        turn = self.turn
        if source == turn.lead:
            if op in LAYS_OUT:
                turn.laid_out = True
            if op in STANDS and stmt.get("id") not in turn.edits and not (op == "structure" and turn.had_rooms):
                turn.added += 1
        if op == "make":
            self._modelled(raw, stmt, source[0])
        self._pictured(op, stmt)
        out = []
        if not turn.building:
            turn.building = True
            out.append({"op": "status", "state": "building"})
        turn.changed = True
        turn.placed += 1
        return out + self._ground(op, stmt) + [stmt]

    def _ground(self, op: str, stmt: dict) -> list[dict]:
        """"A red ball" in the empty room: where nothing is under it, it would fall out of the world before they have seen it."""
        world = self.session.world
        if not (op in ("spawn", "scatter") and stmt.get("physics") and self.turn.kind == "user" and not self.turn.stood) or world.structure or "terrain" in world.globals:
            return []
        if world.globals.get("sky", {}).get("preset") in _GROUNDLESS_SKIES or _NO_GROUND.search(self.turn.text or ""):
            return []
        ground = self.checker.repair({"op": "terrain", "type": "flat", "material": "grass"}, False)
        if ground is None:
            return []
        self.checker.commit(ground)
        return [ground]

    def _has_modellers(self, who: str) -> bool:
        """Whether what this call makes can be made in detail by another."""
        turn = self.turn
        return turn.caps.play and turn.depth >= 1 and turn.kind == "user" and who not in policy.ONLY and turn.modular and self.modelled < turn.crafts

    def _modelled(self, raw: dict, stmt: dict, who: str) -> None:
        """An asset that is to be made in detail is sent as it is, and somebody is set to work on a better one."""
        turn = self.turn
        if who not in policy.ONLY and self.crafts.pop(stmt["name"], None):
            self.effects.drop("craft", stmt["name"])      # written again: the version being modelled is not the one that is meant
        if "refine" not in stmt:
            return
        brief = stmt.pop("refine")
        if self._has_modellers(who):
            rough = {**stmt, "fires": False} if raw.get("fires") is False else stmt      # refused, not forgotten
            if self.effects.model(rough, brief, turn.placed):
                self.crafts[stmt["name"]] = rough
                self.modelled += 1

    def _pictured(self, op: str, stmt: dict) -> None:
        if not self.turn.caps.gen or not stmt.get("image"):
            return
        wanted = "sky" if op == "sky" else "picture" if op in ("spawn", "scatter") else None
        if wanted == "picture" and not gen.takes_a_picture(
                self.checker.catalog, stmt["asset"], stmt["asset"] in self.checker.made_now or stmt["asset"] in self.session.world.made):
            return
        address = self.effects.picture(wanted, stmt["image"]) if wanted else None
        if address:
            stmt["image_url"] = address

    def speak(self, stmt: dict) -> dict:
        """A statement someone hears: given the address its voice will be at."""
        if stmt["op"] == "say" or self.turn.caps.play:
            voice = stmt.get("voice") or (self.session.world.things.get(stmt.get("id") or "", {}).get("voice") if stmt["op"] == "speak" else None)
            address = self.effects.voice(stmt["text"], voice or ("narrator" if stmt["op"] != "speak" else None))
            if address:
                stmt["audio"] = address
        return stmt
