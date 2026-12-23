"""One turn: speech or text in, a stream of ImagineScript statements out.

For a headset that plays the third version of the language, a request to build a place is
answered by several model calls at once, and their lines reach the headset in the order they are
written:

    the director      answers the user: the sky, the ground, where things stand, rough models
    crafts            one per rough model that asked to be `refine`d: the same thing in detail,
                      which replaces the rough one where it stands
    the detail pass   dresses the place once the director has laid it out
    the play pass     makes it something to do, and says what that is
    a repair          when what came of it cannot be played (playable.py): only the faults, and only once

A follow-up ("make it night") is still one call. So is every turn of an older headset.

All of it, from waiting for the turn before to the last retry, is done by one deadline (deadline.py) and out of one
allowance (budget.py), which is also the record of what the turn cost. What the director did not finish is a turn that
failed; what the others did not finish, or were not begun for, is left out. Either way what was built stays.
"""

from __future__ import annotations

import asyncio
import json
import logging
import time
from contextlib import aclosing
from functools import partial
from typing import AsyncIterator, Callable, NamedTuple

from . import config, feedback, gen, llm, policy, private, refine, saves, stt, tts, v3
from .budget import Ledger, Request
from .catalog import Catalog
from .deadline import Deadline
from .fix import name_of
from .focus import Look
from .language import Checker, canonical, parse_line
from .names import Names, Writer, in_world
from .playable import TOKENS, Playable
from .playbook import Playbook, only_asks
from .prompts import Prompts
from .router import asks_for_a_game, modules_for
from .session import Session
from .waiting import PLACES, Waiting

log = logging.getLogger("imagine.turn")

NO_MODEL = "There's no AI model connected to this server, so I can't build anything yet."

MAKE_MISSING = """You used these assets, but they are not in the CATALOG and you have not made them, so nothing appeared:
{names}

Write one `make` line for each of them now, with the same name, and nothing else: no `think`, no `say`, no `spawn`.
Hold each to "Making things": real proportions, 12 to 30 parts, colour doing half the work."""

CRAFT = """MODEL THIS: "{name}" (kind: {kind})
WHAT IT IS: {brief}
{does}
THE ROUGH VERSION IT REPLACES. Keep its overall size, where its feet or wheels stand, and which way it faces:
{blockout}

Write one `make` line named "{name}" and nothing else."""
DOES = "WHAT IT DOES (settled, and kept whatever you write; build the parts to suit it): {does}\n"

PASS = {
    "detail": "The place above has just been laid out for this request. Dress it: follow THE DETAIL PASS. Write only your additions.",
    "play": "The place above has just been laid out for this request. Give them something to do in it: follow THE PLAY PASS. Write only your additions, and end with the `say`.",
}
# what a character may do when spoken to
TALK_OPS = ("speak", "say", "give", "door", "modify", "hud", "stage", "var", "spawn", "remove", "narrate", "music", "when")
PASS_TOKENS = 4500      # the most a pass may write
STOP_SECONDS = 1.0      # how long calls that are no longer wanted are given to hang up
# Lines that all the calls of a turn may have written and nobody read yet: then they wait. They are read as fast as the headset
# takes them, so there are hardly ever two. This is two whole answers of the usual length: a headset that is slow for a moment
# holds up no model, and one that has stopped reading costs its turn some hundred KB at most, not all that eight models can write.
MOST_UNREAD = 64
# statements that lay out a new place: seeing one of these is what makes a turn worth the extra calls
QUESTION = ("THIS IS A QUESTION. Answer it in one `say`, from the world and the state of play you have been shown: what to do and which control does it. "
            "For a puzzle, give a hint and not the answer unless they ask for that. Do nothing for them: no other statement is played.")
_LAYS_OUT = frozenset(("terrain", "structure", "road", "clear"))
_STANDS = frozenset(("spawn", "scatter", "road", "structure"))
A_PLACE = 6         # new things written at once where something stands already: an addition this large is a place of its own


class Caps:
    """What the headset said it can play."""

    def __init__(self, header: str = ""):
        from .structures import CAPABILITY, WIDE
        offered = {c.strip() for c in (header or "").split(",")}
        self.wide = WIDE in offered
        self.structures = self.wide or CAPABILITY in offered
        self.play = v3.CAPABILITY in offered
        self.gen = self.play and v3.GENERATED in offered
        self.shelf = self.play and saves.CAPABILITY in offered

    def interiors(self) -> str:
        from .structures import PROMPT, PROMPT_V1
        if self.wide:
            return PROMPT
        if self.structures:
            return PROMPT_V1
        return ("\nThis client cannot build explorable interiors or interactive doors. Do not emit structure/door or room-local "
                "placement. Do not claim a decorative building is an explorable interior.")


def heard_here(session: Session) -> str:
    """The names of what is in the user's world, as a sentence for the speech recogniser to lean on."""
    names: list[str] = []
    for stmt in list(session.world.things.values()) + [session.world.globals.get("ride", {})]:
        for name in (str(stmt.get("asset") or "").replace("_", " "), str(stmt.get("name") or "")):
            if name and name not in names:
                names.append(name)
    return "Here now: " + ", ".join(names[:24]) + "." if names else ""


def build_user_content(session: Session, text: str, frame: list | None, user_state: str, play_state: str = "",
                       examples: str = "", heading: str = "USER SAYS", look: Look | None = None) -> str:
    parts = ["CURRENT WORLD:", "", ""]
    if session.history:
        parts.append("RECENT CONVERSATION:")
        for said, replied in session.history:
            parts.append(f"user: {said}")
            if replied:
                parts.append(f"you: {replied}")
        parts.append("")
    if examples:
        parts += [examples, ""]
    parts.append(f'{heading}: "{text}"')
    return _with_world(parts, 1, look, session.world, frame, user_state, play_state)


def _with_world(parts: list[str], place: int, look: Look | None, world, *state) -> str:
    """The parts with the world put in its place: all of it, or as much as `look` has room for beside the others."""
    parts[place] = look.at(world, *state, beside=len("\n".join(parts))) if look else world.render(*state)
    return "\n".join(parts)


def build_talk_content(session: Session, who: str, text: str, frame: list | None, user_state: str, play_state: str, look: Look | None = None) -> str:
    thing = session.world.things.get(who, {})
    name = thing.get("name") or str(thing.get("asset", who)).replace("_", " ")
    parts = [f'YOU ARE: {name} (id "{who}", a {str(thing.get("asset", "person")).replace("_", " ")})',
             "WHO YOU ARE: " + (thing.get("persona") or "Someone who lives here. Friendly, brief, and knows this place."),
             "", "THE WORLD AROUND YOU:", "", ""]
    spoken = session.spoken_with(who)
    if spoken:
        parts.append("WHAT HAS BEEN SAID BETWEEN YOU:")
        for said, replied in spoken:
            parts += [f"them: {said}", f"you: {replied}"]
        parts.append("")
    parts.append(f'THEY SAY TO YOU: "{text}"')
    return _with_world(parts, 4, look, session.world, frame, user_state, play_state)


class Ask(NamedTuple):
    """One call to a model: what it is sent, and all that decides what it may cost."""
    system: str
    content: str
    model: str | None = None        # None: the one everything is asked of
    options: dict | None = None     # how it differs from the ordinary call: see llm.options
    attempts: int = 2
    core: bool = False              # the turn stands or falls by it, so it is made whatever else there is no room for

    def takes(self) -> tuple[str, int, int]:
        """The model, the letters it reads and the most tokens it writes: what budget.py sets aside for it."""
        return self.model or config.MODEL, len(self.system) + len(self.content), (self.options or {}).get("max_tokens", llm.MAX_TOKENS)


async def _model_lines(ask: Ask, request: Request) -> AsyncIterator[dict]:
    """Statements from the model. Asked once more if it fails before writing anything, and there is the time and the room for that."""
    while True:
        wrote = False
        try:
            with request:
                llm.on_usage.set(request.told)
                # closed by name, here and wherever a call's lines are passed on: whoever is dropped may be waiting to hand one
                # over, and not for the model, which would then go on writing until somebody collected the garbage
                async with aclosing(llm.stream_lines(ask.system, ask.content) if ask.model is None else llm.stream_lines(ask.system, ask.content, ask.model)) as lines:
                    async for line in lines:
                        request.heard(line)
                        stmt = parse_line(line)
                        if stmt is None:
                            log.info("model line dropped (not a statement): %s", private.content(line.strip()))
                            continue
                        wrote = True
                        yield stmt
            return
        except llm.LLMError as exc:
            log.warning("model failed (attempt %d, %s): %s", request.attempt, "partway" if wrote else "before writing", private.failure(exc))
            again = None if wrote or request.attempt >= ask.attempts else request.again()
            if again is None:
                raise
            request = again


class _Lines:
    """
    Lines from several model calls, handed over in the order they arrive, until time is up.

    A call waits when there are too many still to be read (`MOST_UNREAD`), and whatever ends it ends that wait. Its own end needs
    no room: a call that could not say it was over until somebody read might be waiting for one who waits for it to be over.
    """

    def __init__(self, deadline: Deadline, ledger: Ledger):
        self.deadline = deadline
        self.ledger = ledger
        self.queue: asyncio.Queue = asyncio.Queue()       # of any length: it is `room` that keeps it short
        self.room = asyncio.Semaphore(MOST_UNREAD)        # one is taken for each line in the queue, and none for an end
        self.tasks: list[asyncio.Task] = []
        self.writing: dict[tuple, asyncio.Task] = {}      # the calls whose end has not been read yet

    def start(self, source: tuple, ask: Ask, write: Callable[[Ask, Request], AsyncIterator[dict]] = _model_lines) -> bool:
        """
        Sets a call to work. False when there is not the time or the room for it: every model call of a turn goes through
        here, and what it could take is set aside before it starts, so calls that run at once never count on the same allowance.
        The ledger says who was refused, and for want of what.
        """
        if ask.core and self.deadline.passed:
            return False
        request = self.ledger.open(source[0], *ask.takes(), ask.core)
        if request is None:
            return False
        task = asyncio.create_task(self._pump(source, write(ask, request), ask.options))
        task.add_done_callback(lambda _: request.over("cut off"))      # called off before it had begun
        self.tasks.append(task)
        self.writing[source] = task
        return True

    async def next(self) -> tuple[tuple, dict | None, Exception | None] | None:
        """
        The next line, or the end of a call (no line, and what went wrong if anything did). None when every call has
        ended or time is up; `writing` then holds the ones that were cut off. What arrived in time is still handed over.
        """
        while self.writing:
            try:
                item = self.queue.get_nowait() if self.deadline.passed else await self.deadline.wait(self.queue.get())
            except asyncio.TimeoutError:
                continue
            except asyncio.QueueEmpty:
                return None
            finally:
                if self.deadline.passed:
                    self._cancel()       # or one that never pauses would have us reading for ever
            if item[1] is not None:
                self.room.release()
            if item[0] in self.writing:      # else it was dropped
                if item[1] is None:
                    del self.writing[item[0]]
                return item
        return None

    async def _pump(self, source: tuple, lines: AsyncIterator[dict], options: dict | None) -> None:
        if options:
            llm.options.set(options)     # this task's own: calls running beside it keep theirs
        failure = None
        try:
            async with aclosing(lines):
                async for raw in lines:
                    # (one that would not hang up when it was told to goes no further than its next line)
                    if source not in self.writing or not await self._room():
                        return
                    self.queue.put_nowait((source, raw, None))
        except asyncio.CancelledError:
            raise
        except Exception as exc:  # noqa: BLE001 - handed to whoever is reading, who knows which calls matter
            failure = exc
        self.queue.put_nowait((source, None, failure))

    async def _room(self) -> bool:
        """Waits until there is room for a line. False when time is up first: whoever reads may be at the line before for longer than that."""
        try:
            await self.deadline.wait(self.room.acquire())
        except asyncio.TimeoutError:
            return False
        return True

    def drop(self, *kind: str) -> None:
        """What the calls whose source begins so have still to write is not wanted any more, nor what they wrote that is still to be read."""
        for source in [s for s in self.writing if s[:len(kind)] == kind]:
            self.writing.pop(source).cancel()

    def _cancel(self) -> None:
        for task in self.tasks:
            if not task.done():
                task.cancel()

    async def stop(self) -> None:
        self.writing.clear()
        self._cancel()
        if self.tasks:
            await asyncio.wait(self.tasks, timeout=STOP_SECONDS)      # one that will not hang up is left to it: nobody reads what it writes


def _craft(prompts: Prompts, rough: dict, brief: str) -> Ask:
    """One asset to be modelled in detail."""
    does = refine.does(rough)
    content = CRAFT.format(name=rough["name"], kind=rough["kind"], brief=brief, does=DOES.format(does=does) if does else "",
                           blockout=json.dumps(rough["parts"], separators=(",", ":")))
    return Ask(prompts.craft(), content, config.CRAFT_MODEL, {"max_tokens": 9000, "temperature": 0.6}, attempts=1)


async def _craft_lines(brief: str, ask: Ask, request: Request) -> AsyncIterator[dict]:
    """With pictures on and depth 3, it is drawn first and modelled from the drawing."""
    if config.DEPTH >= 3 and gen.enabled():
        request.ledger.asked["pictures"] += 1
        sketch = await gen.concept(brief)
        if sketch:
            llm.options.set({**(llm.options.get() or {}), "images": [sketch]})
    async with aclosing(_model_lines(ask, request)) as lines:
        async for raw in lines:
            yield raw


async def _transcribe(audio: bytes, hint: str, deadline: Deadline, replying: bool = False) -> str:
    """
    What was said. The recogniser runs in a thread, which cannot be stopped: it keeps its slot until it
    has really ended, whoever has given up waiting for it, or the next turn's would run beside it.
    """
    slots = _stt_slots
    await deadline.wait(slots.acquire())
    job = asyncio.create_task(stt.transcribe(audio, hint, replying))
    _stt_jobs.add(job)      # the loop alone does not keep a task alive

    def over(done: asyncio.Task) -> None:
        _stt_jobs.discard(done)
        slots.release()
        if not done.cancelled():
            done.exception()      # looked at, whether or not anyone is still waiting

    job.add_done_callback(over)
    return await deadline.wait(asyncio.shield(job))


def _sorry(message: str) -> dict:
    return {"op": "error", "message": message, "retryable": True}


def _why(failure: Exception | None, begun: bool) -> str:
    """What the user is told when the call the turn depends on did not finish. No failure means that time ran out."""
    if failure is None or isinstance(failure, llm.LLMTimeout):
        return "The AI took too long and stopped partway. What's built so far stays; try again." if begun else "The AI took too long to answer. Try again."
    return "I lost my connection to the AI partway through. What's built so far stays; try again." if begun else "I couldn't get an answer from the AI. Try again."


async def _run_turn(session: Session, catalog: Catalog, system_prompt, deadline: Deadline, ledger: Ledger, end: dict, *, text: str | None = None,
                    audio: bytes | None = None, base_url: str = "", frame: list | None = None,
                    user_state: str = "", capabilities: str = "", play_state: str = "", talk_to: str = "",
                    event: str = "", playbook: Playbook | None = None) -> AsyncIterator[dict]:
    """Everything a turn sends but its `done`: `end` is that, and says it failed until it is known not to have."""
    started = time.perf_counter()
    caps = Caps(capabilities)
    talking = not event and caps.play and bool(talk_to) and talk_to in session.world.things

    if audio is not None:
        try:
            text = await _transcribe(audio, heard_here(session), deadline, talking)
        except Exception as exc:  # noqa: BLE001
            late = isinstance(exc, asyncio.TimeoutError)
            log.warning("turn %.8s ran out of time before it was known what was said", session.id) if late else log.error("transcription failed: %s", private.failure(exc))
            yield {"op": "transcript", "text": ""}
            yield _sorry("It took too long to make out what you said. Try again." if late else "I couldn't process the audio. Try again.")
            return
        yield {"op": "transcript", "text": text}
        if not text:
            yield {"op": "say", "text": "I didn't catch that. Hold the button and say it again."}
            end["outcome"] = "not_understood"
            return
        ledger.mark("transcribed")

    text = (event or text or "").strip()[:600]
    log.info("turn %.8s heard %s, user at %s", session.id, private.content(text), frame or "the middle")
    yield {"op": "status", "state": "thinking"}

    if config.OFFLINE:
        yield {"op": "say", "text": NO_MODEL}
        return

    if not caps.play:
        catalog = catalog.before(3)     # what an older headset has recipes for, and nothing it has not
    prompts = system_prompt if isinstance(system_prompt, Prompts) else Prompts.plain(system_prompt)
    kind = "user"
    if event:
        kind = "event"
    elif not talking and only_asks(text, session.world):
        kind = "question"
    elif talking:
        kind = "talk"
    lead = ("director" if kind == "user" else kind,)      # the call the turn stands or falls by
    interiors = caps.interiors()
    checker = Checker(catalog, session.world, frame, structures=caps.structures, wide=caps.wide, play=caps.play, gen=caps.gen, shelf=caps.shelf,
                      only=TALK_OPS if kind == "talk" else None)
    playable = Playable(checker, play_state, watching=caps.play and kind != "question")

    unmet = ""                              # what they were told of the first thing asked for that could not be done
    cleared = False                         # what the headset said of the user was said in a place that is gone
    edits = dict(session.world.edits)       # what had been said of each thing before this turn
    had_rooms = bool(session.world.structure)
    stood = had_rooms or bool(session.world.things or any(key.startswith("road:") for key in session.world.extras))
    added = 0                               # what the director has put here that was not here in any form

    def told(who: str, instructions: str, also: str = "", examples: str = "") -> str:
        """What a call is told beside its instructions: the world, or what bears on this of one too big to show, then the request."""
        state = ("", "") if cleared else (user_state, play_state if caps.play else "")
        most = max(config.PROMPT_LETTERS - len(instructions) - len(also), 1) if config.PROMPT_LETTERS else 0
        about = f"{text} {talk_to}" if kind == "talk" else text
        look = Look(most, about, session.history[-1][0] if session.history else "",
                    [name for name, when in session.world.edits.items() if edits.get(name) != when])
        if kind == "talk":
            told_so = build_talk_content(session, talk_to, text, checker.frame, *state, look)
        else:
            told_so = build_user_content(session, text, checker.frame, *state, examples, "THIS JUST HAPPENED" if kind == "event" and caps.play else "USER SAYS", look)
        ledger.looked(who, look.view)
        return told_so + also

    director_options = None
    modules: list[str] = []
    examples = ""
    if kind == "talk":
        dialogue = session.spoken_with(talk_to)    # held on to: should they leave during this, whoever has their id next is not told of it
        system = prompts.npc()
        content = told(lead[0], system)
        director_model, director_options = config.NPC_MODEL, {"max_tokens": 700, "temperature": 0.9}
    elif kind == "event" and caps.play:
        system = prompts.event(interiors)
        content = told(lead[0], system)
        director_model = None
    else:
        modules = modules_for(text, session.world) if caps.play else []
        answering = caps.play and saves.ASKED in user_state     # "the ice castle": the one they saved, and not one to build
        if answering:
            modules = ["saves"]
        if "saves" in modules and caps.shelf:
            modules = modules + ["shelf"]
        if caps.play and config.DEPTH == 0:
            modules = modules + ["geometry", "alone"]     # nobody else will model what it names, so it is told how
        system = prompts.director(modules, interiors, play=caps.play, helped=caps.play and config.DEPTH >= 2)
        examples = "" if kind == "question" or answering else playbook.render(text, config.EXAMPLES, session.world) if caps.play and playbook is not None else ""
        content = told(lead[0], system, "\n\n" + QUESTION if kind == "question" else "", examples)
        director_model = None

    waiting = Waiting(lead)                 # statements that need an asset made first, and what was written about them
    sought: set[str] = set()                # the missing assets the model has been asked to make
    said: list[str] = []
    changed = False
    building = False
    ignored = False
    loading = False                         # a saved place replaces this one: nothing else of this turn is built
    laid_out = False                        # the director is building a new place: worth the extra calls
    placed = 0
    crafts: dict[str, dict] = {}            # name -> the rough version, for each asset being modelled in detail
    modelled = 0                            # how many modellers have been set to work, for the ones above and any since written again
    writers: dict[str, Writer] = {}         # the calls that write at once, and what each has called its things
    last_say: dict | None = None            # what is said when everything is built
    fallback_say: dict | None = None
    lines = _Lines(deadline, ledger)

    def enriching() -> bool:
        """
        Is this a new place, to be dressed and given a game? Where something stood already, laying out is not enough: a road
        made wider is an edit, and whoever asked for it wants nothing else. There it takes a clear, a large addition, or their asking for a game.
        """
        if stood and not cleared and added < A_PLACE and not asks_for_a_game(text):
            return False
        return caps.play and kind == "user" and config.DEPTH >= 2 and laid_out and prompts.modular and not loading

    def speak(stmt: dict) -> dict:
        """A statement someone hears: given the address its voice will be at."""
        if tts.enabled() and (stmt["op"] == "say" or caps.play):
            ledger.asked["voices"] += 1
            voice = stmt.get("voice") or (session.world.things.get(stmt.get("id") or "", {}).get("voice") if stmt["op"] == "speak" else None)
            stmt["audio"] = f"{base_url}/v1/audio/{tts.start(stmt['text'], voice or ('narrator' if stmt['op'] != 'speak' else None))}"
        return stmt

    def play(raw: dict, strict: bool, source: tuple) -> list[dict]:
        """What the headset is sent for one line, and then for whatever was waiting for just that."""
        out = play_one(raw, strict, source)
        while ready := waiting.ready(checker.knows):
            for entry in ready:
                out += play_one(entry.raw, strict, entry.source, waited=True)
        return out

    def play_one(raw: dict, strict: bool, source: tuple, waited: bool = False) -> list[dict]:
        """
        What the headset is sent for one line. A line passes, in this order: what it means, whether the turn still has
        a use for it, whether whoever wrote it may, its repair, whether that may be played; only then does the world change.
        """
        nonlocal changed, building, laid_out, cleared, placed, modelled, last_say, fallback_say, loading, unmet, added
        op = canonical(raw.get("op"), caps.play)
        who = source[0]
        if op is None or loading and op not in policy.AFTER_A_LOAD:
            return []
        if not policy.may_write(who, op, session.world):
            log.info("%s is not the %s call's to write: %s", op, who, private.content(raw))
            return []
        if who == "craft":
            # it is this asset and no other, whatever the modeller called it, and it does what the director said it does
            raw = refine.over(crafts[source[1]], raw)
            if raw is None:
                return []
        elif who == "talk" and op == "say":
            raw = {**raw, "op": "speak"}     # a character does not talk through the terminal
        if who == "talk" and op in ("speak", "say") and not raw.get("id"):
            raw = {**raw, "id": talk_to}

        if strict and not waited and waiting.holds(source, op, raw):
            waiting.add(source, op, raw)
            return []
        writer = writers.get(who)
        checker.called = writer.called if writer else str
        stmt = checker.repair(raw, strict)
        if stmt is None:
            if checker.problem:
                problem, checker.problem = checker.problem, None
                if source != lead:
                    return []       # only of what the user asked for do they need to know that it did not work
                unmet = unmet or problem
                return [{"op": "note", "text": problem}]
            asset = name_of(raw.get("asset")) if strict and op in PLACES else ""
            if asset and not checker.knows(asset):
                waiting.overtaken(source, op, raw, None)
                waiting.add(source, op, raw, asset)
            else:
                log.info("%s dropped, nothing in it could be used: %s", op, private.content(raw))
            return []
        if writer:
            stmt = writer.resolve(stmt, named=op == "give" or bool(name_of(raw.get("id"))))
        if not policy.may_play(who, stmt, session.world):
            log.info("%s is not the %s call's to do: %s", op, who, private.content(stmt))
            return []
        if not waited:      # what waited is older than all that is waiting behind it
            waiting.overtaken(source, op, raw, session.world.structure)
        if op == "clear":
            cleared = True
            waiting.cleared(bool(stmt.get("everything")))
        checker.commit(stmt)
        if op == "saves":
            if stmt["act"] == "load" and not loading:
                # the place as it was is what stands if the load fails, so nothing written for it may still turn up
                loading = True
                playable.watching = False
                waiting.cleared(everything=True)
                lines.drop("craft")
            said.append("(%s %s)" % (stmt["act"], stmt.get("name") or "the world"))
            return [stmt]

        if op == "say":
            if who == "director" and enriching():
                fallback_say = stmt            # the play pass will know better what there is to do
                return []
            if who == "play":
                last_say = stmt
                return []
            if unmet and not changed:
                said.append(unmet)      # "painted it red": it was not, and the note has said so
                return []
            if held := playable.held(fallback_say, stmt):
                fallback_say = held
                return []
            said.append(stmt["text"])
            return [speak(stmt)]
        if op == "think":
            return [stmt]
        if op in ("speak", "narrate"):
            said.append(stmt["text"])     # something said is not something built: no "building", and the turn may still be only an answer
            return [speak(stmt)]
        if op in _LAYS_OUT and source == lead:
            laid_out = True
        if op in _STANDS and source == lead and stmt.get("id") not in edits and not (op == "structure" and had_rooms):
            added += 1
        if op == "make" and who not in policy.ONLY and crafts.pop(stmt["name"], None):
            lines.drop("craft", stmt["name"])      # written again: the version being modelled is not the one that is meant
        if op == "make" and "refine" in stmt:
            brief = stmt.pop("refine")
            if caps.play and config.DEPTH >= 1 and kind == "user" and who not in policy.ONLY and prompts.modular \
                    and modelled < config.CRAFTS:
                rough = {**stmt, "fires": False} if raw.get("fires") is False else stmt      # refused, not forgotten
                if lines.start(("craft", stmt["name"], placed), _craft(prompts, rough, brief), partial(_craft_lines, brief)):
                    crafts[stmt["name"]] = rough
                    modelled += 1
        if caps.gen and gen.enabled():
            wanted = "sky" if op == "sky" else "picture" if op in ("spawn", "scatter") else None
            shows = wanted == "sky" or (wanted and gen.takes_a_picture(
                catalog, stmt["asset"], stmt["asset"] in checker.made_now or stmt["asset"] in session.world.made))
            if shows and stmt.get("image"):
                ledger.asked["pictures"] += 1
                stmt["image_url"] = f"{base_url}/v1/gen/{gen.start(wanted, stmt['image'])}"
        out = []
        if not building:
            building = True
            out.append({"op": "status", "state": "building"})
        changed = True
        placed += 1
        return out + [stmt]

    def make_missing() -> list[dict]:
        """Asks, once, for whatever has been named that nobody has."""
        names = [name for name in waiting.needs() if name not in sought]
        if not names:
            return []
        sought.update(names)
        log.info("turn %.8s: %d not in the library: %s", session.id, len(names), private.content(", ".join(names)))
        also = "\n\n" + MAKE_MISSING.format(names="\n".join("- " + n for n in names))
        fits = not config.PROMPT_LETTERS or len(system) + len(content) + len(also) <= config.PROMPT_LETTERS
        started = lines.start(("missing", *names), Ask(system, content + also if fits else told("missing", system, also, examples)))
        what = "making it" if started else "and no time left to make it, so something close stands in" if "missing" in ledger.late \
            else "and too much else to make at once, so something close stands in; ask again and I'll make it"
        return [{"op": "note", "text": "no " + ", ".join(n.replace("_", " ") for n in names) + " in the library, " + what}]

    try:
        if kind == "user":
            # what may yet be needed, and more than a finer model of something is: the modellers leave room for it
            letters = len(system) + len(content)
            ledger.kept["missing"] = (config.MODEL, letters, llm.MAX_TOKENS)
            if caps.play and config.DEPTH >= 2 and prompts.modular:
                ledger.kept.update({name: (config.PASS_MODEL, letters, PASS_TOKENS) for name in PASS})
        lines.start(lead, Ask(system, content, director_model, director_options, core=True))
        finished = False                    # the lead has written all it had to
        lost: Exception | None = None       # or what stopped it
        while (item := await lines.next()) is not None:
            source, raw, failure = item
            if raw is None:
                if source == lead:
                    if failure is not None:
                        lost = failure
                        break
                    finished = True
                    for stmt in make_missing():       # before the extras: it is what they asked for
                        yield stmt
                    ledger.kept.pop("missing", None)
                    if enriching() and placed >= 3:
                        given, spoken = in_world(session.world)
                        given |= waiting.ids()
                        names = Names(given, spoken, session.world.made, lambda name: checker.knows(name) or catalog.resolve("asset", name)[0] is not None)
                        writers.update({name: Writer(names, name[0]) for name in PASS})
                        passes = {}
                        for name in PASS:
                            instructions = prompts.for_pass(name, modules, interiors)
                            # whoever writes the game is shown the same worked examples the director was
                            passes[name] = Ask(instructions, told(name, instructions, "\n\n" + PASS[name], examples if name == "play" else ""),
                                               config.PASS_MODEL, {"max_tokens": PASS_TOKENS}, attempts=1)
                            ledger.kept[name] = passes[name].takes()
                        for name, ask in passes.items():
                            lines.start((name,), ask)
                    ledger.kept.clear()
                elif failure is not None:
                    log.warning("the %s call failed and its part is left out: %s", source[0], private.failure(failure))
                if not lines.writing:
                    for stmt in make_missing():       # and what the extras named themselves
                        yield stmt
                continue
            if source == lead and str(raw.get("op", "")).strip().lower() == "ignore":
                ignored = True     # not addressed to us: silence is the right answer
                continue
            # a character handing over "a key" means the nearest key there is: nothing waits to be made in a conversation
            for stmt in play(raw, strict=kind != "talk", source=source):
                yield stmt

        if lost is not None and not isinstance(lost, llm.LLMError):
            raise lost
        late, skipped = ([who for who in refused if who != "missing"] for refused in (ledger.late, ledger.skipped))      # that has been said already
        if finished and (lines.writing or late):
            log.warning("turn %.8s ran out of time with %d calls still writing", session.id, len(lines.writing))
            yield {"op": "note", "text": "ran out of time, so some of the detail is left out"}
        elif finished and skipped:
            yield {"op": "note", "text": "that is as much as I can do in one go, so some of the detail is left out; ask for more and I'll carry on"}
        for entry in waiting.rest():
            # what nobody made is played anyway: the headset stands the nearest thing, or a labelled block, in for it
            for stmt in play(entry.raw, strict=False, source=entry.source):
                yield stmt
        if not finished:
            log.warning("turn %.8s: the %s call did not finish: %s", session.id, lead[0], private.failure(lost) if lost else "out of time")
            yield _sorry(_why(lost, changed or bool(said)))
            return
        # everything is written, so now it shows whether the game can be played
        for stmt in playable.mend():
            yield stmt
        if kind != "talk" and (also := playable.ask()):
            instructions = prompts.for_pass("play", modules, interiors)
            if lines.start(("repair",), Ask(instructions, told("repair", instructions, "\n\n" + also), config.PASS_MODEL, {"max_tokens": TOKENS}, attempts=1)):
                yield {"op": "note", "text": "part of the game can't work the way it is written, putting it right"}
                written = []
                while (item := await lines.next()) is not None:
                    if item[1] is not None:
                        written.append(item[1])
                    elif item[2] is not None:
                        log.warning("the repair call failed: %s", private.failure(item[2]))
                for stmt in playable.mend(written):
                    yield stmt
        closing = playable.told(last_say or fallback_say)
        if closing is not None and kind == "talk":
            yield {"op": "note", "text": closing["text"]}      # the terminal does not talk over a character
        elif closing is not None:
            said.append(closing["text"])
            yield speak(closing)
    finally:
        await lines.stop()

    if kind == "question" and not said:
        said.append("I'm not sure about that one. Ask me another way, or tell me what to change.")
        yield speak({"op": "say", "text": said[0]})
    if ignored and not changed and not said:
        end["outcome"] = "ignored"
        return
    if kind == "talk":
        if not said:
            reply = checker.check({"op": "speak", "id": talk_to, "text": "Hm."})
            if reply:
                said.append(reply["text"])
                yield speak(reply)
        dialogue.append((text, " ".join(said)[:300]))
    elif not changed and not said:
        if kind == "event":
            end["outcome"] = "ignored"
            return
        yield {"op": "say", "text": "I couldn't work out how to build that. Try saying it another way."}
        said.append("")
    if kind != "talk":
        session.history.append((("(it happened) " if kind == "event" else "") + text, " ".join(said)[:300]))
    session.touch()
    log.info("turn done: kind=%s changed=%s statements=%d crafts=%d, %.2fs", kind, changed, placed, modelled, time.perf_counter() - started)
    end["outcome"] = "world_changed" if changed else "answered"


_stt_slots = asyncio.Semaphore(1)
_stt_jobs: set[asyncio.Task] = set()


def reset_stt_slots():
    """Create the limiter on application startup for this event-loop lifetime."""
    global _stt_slots
    _stt_slots = asyncio.Semaphore(1)


async def run_turn(session: Session, catalog: Catalog, system_prompt, outcomes: str = "", **kwargs) -> AsyncIterator[dict]:
    """A turn from first to last, and then one line in the log with what it asked of models and how long it took over what."""
    deadline = Deadline(config.TURN_SECONDS)
    ledger = Ledger(asyncio.get_running_loop().time, closing=lambda: deadline.closing)
    report, line = feedback.read(outcomes), 0
    try:
        async with aclosing(_ended_turn(session, catalog, system_prompt, deadline, ledger, report, **kwargs)) as statements:
            async for stmt in statements:
                ledger.sent(stmt)
                line += 1           # each statement is a line of the reply, and the headset counts them too
                if report:
                    feedback.sent(session.world, stmt, (report.turn, line))
                yield stmt
    finally:
        log.info("turn of %.8s used %s", session.id, json.dumps(ledger.summary(), separators=(",", ":")))


async def _ended_turn(session: Session, catalog: Catalog, system_prompt, deadline: Deadline, ledger: Ledger,
                      report: feedback.Report | None, **kwargs) -> AsyncIterator[dict]:
    """Whatever becomes of a turn, it is over in time and ends with one `done`, which says how it went."""
    end = {"op": "done", "outcome": "failed"}
    try:
        await deadline.wait(session.lock.acquire())
    except asyncio.TimeoutError:
        yield _sorry("I'm still busy with the last thing you asked for. Try again in a moment.")
        yield end
        return
    try:
        ledger.mark("waited")
        session.touch()
        feedback.take(session, report)
        session.world.unsent = feedback.UNSENT if report else None
        async with aclosing(_run_turn(session, catalog, system_prompt, deadline, ledger, end, **kwargs)) as statements:
            async for stmt in statements:
                yield stmt
    except Exception as exc:  # noqa: BLE001 - never leave the stream without `done`
        log.error("turn failed: %s", private.failure(exc))
        end["outcome"] = "failed"
        yield _sorry("Something went wrong on my side. Try again.")
    finally:
        session.lock.release()
    yield end
