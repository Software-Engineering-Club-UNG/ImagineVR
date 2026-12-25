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

A follow-up ("make it night") is still one call. So is every turn of an older headset, and a place that was asked for as a
quick sketch. How much a request is worth (quality.py) is decided as its turn begins and is that turn's own.

All of it, from waiting for the turn before to the last retry, is done by one deadline (deadline.py) and out of one
allowance (budget.py), which is also the record of what the turn cost. What the director did not finish is a turn that
failed; what the others did not finish, or were not begun for, is left out. Either way what was built stays.
"""

from __future__ import annotations

import asyncio
import json
import logging
import time
from collections import Counter, deque
from contextlib import aclosing
from functools import partial
from typing import AsyncIterator, Callable, NamedTuple

from . import area, claude, config, exact, feedback, gen, history, leave, llm, locks, parts, prefs, preview, private, provider, quality, refine, rest, saves, settings, spending, structures, stt, style, tts, usable, v3, which
from .brief import Brief
from .budget import Ledger, Request
from .catalog import Catalog
from .deadline import Deadline
from .focus import Look
from .language import Checker, canonical, parse_line
from .names import Names, Writer, in_world
from .playable import TOKENS, Playable, ending
from .playbook import Playbook, intent, only_asks
from .prompts import Prompts
from .router import modules_for, styles
from .session import Session
from .statements import Statements, Turn
from .wishes import WORDS as WISH_WORDS

log = logging.getLogger("imagine.turn")

NO_MODEL = "There's no AI model connected yet, so I can't build anything."

MAKE_MISSING = """You used these assets, but they are not in the CATALOG and you have not made them, so nothing appeared:
{names}

Write one `make` line for each of them now, with the same name, and nothing else: no `think`, no `say`, no `spawn`.
Hold each to "Making things": real proportions, 12 to 30 parts, colour doing half the work."""

CRAFT = """MODEL THIS: "{name}" (kind: {kind})
WHAT IT IS: {brief}
{held}{does}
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


class Caps:
    """What the headset said it can play."""
    KNOWN = (structures.CAPABILITY, structures.WIDE, v3.CAPABILITY, saves.CAPABILITY, exact.CAPABILITY, style.CAPABILITY, prefs.CAPABILITY,
             usable.CAPABILITY, locks.CAPABILITY, v3.GENERATED, v3.GOAL)

    def __init__(self, header: str = ""):
        offered = {c.strip() for c in (header or "").split(",")}
        self.names = tuple(name for name in self.KNOWN if name in offered)
        self.wide = structures.WIDE in offered
        self.structures = self.wide or structures.CAPABILITY in offered
        self.play = v3.CAPABILITY in offered
        self.gen = self.play and v3.GENERATED in offered
        self.shelf = self.play and saves.CAPABILITY in offered
        self.exactly = self.play and exact.CAPABILITY in offered
        self.style = self.play and style.CAPABILITY in offered
        self.prefs = self.play and prefs.CAPABILITY in offered
        self.ready = self.play and usable.CAPABILITY in offered
        self.locks = self.play and locks.CAPABILITY in offered
        self.goal = self.play and v3.GOAL in offered

    def library(self, catalog: Catalog) -> Catalog:
        """What it has recipes for, and nothing it has not."""
        return catalog if self.play else catalog.before(3)

    def plays(self, op: str) -> bool:
        """Whether it does anything with a statement of this kind, by the name the language has for it (`language.canonical`)."""
        only = {"structure": self.structures, "door": self.structures, "arrange": self.exactly, "style": self.style, "prefs": self.prefs}
        return canonical(op, self.play) == op and only.get(op, True)

    def checker(self, catalog: Catalog, world, frame: list | None = None, only: tuple[str, ...] | None = None) -> Checker:
        """Whoever turns what is written for it into what it plays."""
        return Checker(catalog, world, frame, structures=self.structures, wide=self.wide, play=self.play, gen=self.gen, shelf=self.shelf, exactly=self.exactly, only=only, goal=self.goal)

    def interiors(self) -> str:
        if self.wide:
            return structures.PROMPT
        if self.structures:
            return structures.PROMPT_V1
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

    def size(self) -> int:
        """How many bytes it reads."""
        return len(self.system.encode("utf-8", "replace")) + len(self.content.encode("utf-8", "replace"))

    def takes(self) -> tuple[str, int, int]:
        """The model, the letters it reads and the most tokens it writes: what budget.py sets aside for it."""
        return self.model or config.MODEL, len(self.system) + len(self.content), (self.options or {}).get("max_tokens", llm.MAX_TOKENS)


class _Wait(dict):
    """Not a line: the provider has too much to do, and is asked again in so many `seconds`."""


async def _model_lines(ask: Ask, request: Request) -> AsyncIterator[dict]:
    """Statements from the model. It is asked once more if that may be done and may help (provider.py), and there is the time and the room for it."""
    model = ask.model or config.MODEL
    while True:
        wrote = False
        try:
            async with leave.to_ask(request.who) as asked:
                noted = provider.known          # what this key turns out to be good for
                with request:
                    if config.OFFLINE:      # the key was taken away while this was on its way
                        raise llm.LLMError("there is no key", provider.NO_KEY, taken=False)
                    llm.on_usage.set(request.told)
                    # closed by name, here and wherever a call's lines are passed on: whoever is dropped may be waiting to hand one
                    # over, and not for the model, which would then go on writing until somebody collected the garbage
                    async with aclosing(llm.stream_lines(ask.system, ask.content, model)) as lines:
                        async for line in lines:
                            request.heard(line)
                            asked.heard()
                            stmt = parse_line(line)
                            if stmt is None:
                                log.info("model line dropped (not a statement): %s", private.content(line.strip()))
                                continue
                            wrote = True
                            yield stmt
            if request.first is not None:
                noted.worked(model)
            return
        except llm.LLMError as exc:
            log.warning("model failed (attempt %d, %s, %s): %s", request.attempt, "partway" if wrote else "before writing", exc.kind.name, private.failure(exc))
            noted.failed(model, exc.kind)
            wait = provider.again_in(exc) if request.attempt < ask.attempts else None
            again = None if wait is None else request.again(wait)
            if again is None:
                raise
            request = again
        yield _Wait(seconds=wait)
        await asyncio.sleep(wait)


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
        self.claude: claude.Job | None = None             # the job, when Claude builds this turn: then nobody else is asked

    def start(self, source: tuple, ask: Ask, write: Callable[[Ask, Request], AsyncIterator[dict]] = _model_lines) -> bool:
        """
        Sets a call to work. False when there is not the time or the room for it: every model call of a turn goes through
        here, and what it could take is set aside before it starts, so calls that run at once never count on the same allowance.
        The ledger says who was refused, and for want of what.
        """
        if ask.core and self.deadline.passed:
            return False
        if self.claude is not None:     # Claude writes the lead. Nothing beside it is begun, and nothing is set aside: nothing is spent
            if not ask.core:
                return False
            self._begin(source, claude.desk.write(self.claude), None)
            return True
        request = self.ledger.open(source[0], *ask.takes(), ask.core, size=ask.size())
        if request is None:
            return False
        self._begin(source, write(ask, request), ask.options).add_done_callback(lambda _: request.over("cut off"))      # called off before it had begun
        return True

    def _begin(self, source: tuple, lines: AsyncIterator[dict], options: dict | None) -> asyncio.Task:
        task = asyncio.create_task(self._pump(source, lines, options))
        self.tasks.append(task)
        self.writing[source] = task
        return task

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


def _craft(prompts: Prompts, model: str, rough: dict, brief: str, held: str = "") -> Ask:
    """One asset to be modelled in detail. `held` is what the whole build is held to, as far as it is about this."""
    does = refine.does(rough)
    content = CRAFT.format(name=rough["name"].removeprefix("own_"), kind=rough["kind"], brief=brief, held=held, does=DOES.format(does=does) if does else "",
                           blockout=json.dumps(rough["parts"], separators=(",", ":")))
    return Ask(prompts.craft(), content, model, {"max_tokens": config.CRAFT_TOKENS, "temperature": 0.6}, attempts=1)


async def _craft_lines(brief: str, depth: int, ask: Ask, request: Request) -> AsyncIterator[dict]:
    """With pictures on and depth 3, it is drawn first and modelled from the drawing."""
    if depth >= 3 and _paints(request.ledger):
        request.ledger.asked["pictures"] += 1
        sketch = await gen.concept(brief)
        if sketch:
            llm.options.set({**(llm.options.get() or {}), "images": [sketch]})
    async with aclosing(_model_lines(ask, request)) as lines:
        async for raw in lines:
            yield raw


async def _transcribe(audio: bytes, hint: str, deadline: Deadline, replying: bool = False, doubt: list[float] | None = None) -> str:
    """
    What was said. The recogniser runs in a thread, which cannot be stopped: it keeps its slot until it
    has really ended, whoever has given up waiting for it, or the next turn's would run beside it.
    """
    slots = _stt_slots
    await deadline.wait(slots.acquire())
    job = asyncio.create_task(stt.transcribe(audio, hint, replying, *(() if doubt is None else (doubt,))))
    _stt_jobs.add(job)      # the loop alone does not keep a task alive

    def over(done: asyncio.Task) -> None:
        _stt_jobs.discard(done)
        slots.release()
        if not done.cancelled():
            done.exception()      # looked at, whether or not anyone is still waiting

    job.add_done_callback(over)
    return await deadline.wait(asyncio.shield(job))


def _paints(ledger: Ledger) -> bool:
    """Whether this turn may have pictures made. What one costs is not known before it is there, so with a limit on spending there are none."""
    return gen.enabled() and not ledger.ceiling


def _speaks(ledger: Ledger) -> bool:
    """And voices: those of this machine cost nothing."""
    return tts.enabled() and not (ledger.ceiling and tts.paid())


def _voice(ledger: Ledger, base_url: str, text: str, voice: str | None) -> str | None:
    if not _speaks(ledger):
        return None
    ledger.asked["voices"] += 1
    return f"{base_url}/v1/audio/{tts.start(text, voice)}"


def _told(ledger: Ledger, base_url: str, text: str) -> dict:
    """What nobody had to be asked for."""
    address = _voice(ledger, base_url, text, "narrator")
    return {"op": "say", "text": text, **({"audio": address} if address else {})}


class _Going:
    """What the statements of a turn set going (statements.Effects), for the real thing."""

    def __init__(self, lines: _Lines, ledger: Ledger, prompts: Prompts, base_url: str, brief: Brief, depth: int, crafter: str = ""):
        self.lines, self.ledger, self.prompts, self.base_url, self.brief, self.depth, self.crafter = lines, ledger, prompts, base_url, brief, depth, crafter

    def voice(self, text: str, voice: str | None) -> str | None:
        return _voice(self.ledger, self.base_url, text, voice)

    def picture(self, kind: str, prompt: str) -> str | None:
        if not _paints(self.ledger):
            return None
        self.ledger.asked["pictures"] += 1
        return f"{self.base_url}/v1/gen/{gen.start(kind, prompt)}"

    def model(self, rough: dict, brief: str, nth: int) -> bool:
        return self.lines.start(("craft", rough["name"], nth), _craft(self.prompts, self.crafter, rough, brief, self.brief.of(rough["name"], brief)), partial(_craft_lines, brief, self.depth))

    def drop(self, *kind: str) -> None:
        self.lines.drop(*kind)


class _Later(_Going):
    """The same for a preview: nobody speaks and nothing is painted before they want it, so the address only says what is to be at it."""

    MARK = "later:"

    def voice(self, text: str, voice: str | None) -> str | None:
        return self.MARK + json.dumps(["voice", text, voice]) if _speaks(self.ledger) else None

    def picture(self, kind: str, prompt: str) -> str | None:
        return self.MARK + json.dumps(["picture", kind, prompt]) if _paints(self.ledger) else None

    @classmethod
    def now(cls, stmt: dict, going: _Going) -> dict:
        """The statement as it is sent, with that begun."""
        for key in ("audio", "image_url"):
            if str(stmt.get(key, "")).startswith(cls.MARK):
                what, *asked = json.loads(stmt[key][len(cls.MARK):])
                stmt = {**stmt, key: getattr(going, what)(*asked)}
        return {key: value for key, value in stmt.items() if value is not None or key not in ("audio", "image_url")}


def _names(session: Session, checker: Checker, catalog: Catalog, waiting) -> Names:
    """The names that are taken when others begin to write beside what stands."""
    given, spoken = in_world(session.world)
    return Names(given | waiting.ids(), spoken, session.world.made, lambda name: checker.knows(name) or catalog.resolve("asset", name)[0] is not None)


def _sorry(message: str, kind: provider.Kind | None = None) -> dict:
    """`kind`: what went wrong with the provider, for a headset or an app that has more to say of it than the message."""
    return {"op": "error", "message": message, "retryable": kind is None or kind.helps, **({"kind": kind.name} if kind else {})}


async def _run_turn(session: Session, catalog: Catalog, system_prompt, deadline: Deadline, ledger: Ledger, end: dict, *, chosen: settings.Settings, text: str | None = None,
                    audio: bytes | None = None, base_url: str = "", frame: list | None = None,
                    user_state: str = "", capabilities: str = "", play_state: str = "", talk_to: str = "",
                    event: str = "", playbook: Playbook | None = None, preferences: str = "", wanted: str = "", history_kept: str = "",
                    previewed: bool = False, check: str = "") -> AsyncIterator[dict]:
    """
    Everything a turn sends but its `done`: `end` is that, and says it failed until it is known not to have. `previewed`: it is not
    sent, and `session` is a copy. `chosen` is what was chosen as the turn began, and holds for all of it. `check`: of what was said,
    "always" shows it first, "unsure" does that when the recogniser is (#185). Then nothing is asked and nothing changes.
    """
    started = time.perf_counter()
    caps = Caps(capabilities)
    talking = not event and caps.play and bool(talk_to) and talk_to in session.world.things

    if audio is not None and stt.unready:
        yield {"op": "transcript", "text": ""}
        yield {**_sorry(stt.unready), "kind": "speech_not_ready"}
        return
    if audio is not None:
        try:
            doubt: list[float] | None = [] if check == "unsure" else None
            text = await _transcribe(audio, heard_here(session), deadline, talking, doubt)
        except Exception as exc:  # noqa: BLE001
            late = isinstance(exc, asyncio.TimeoutError)
            log.warning("turn %.8s ran out of time before it was known what was said", session.id) if late else log.error("transcription failed: %s", private.failure(exc))
            yield {"op": "transcript", "text": ""}
            yield {**_sorry("It took too long to make out what you said. Try again." if late else "I couldn't process the audio. Try again."), "kind": "not_made_out"}
            return
        yield {"op": "transcript", "text": text}
        if not text:
            yield {"op": "say", "text": "I didn't catch that. Hold the button and say it again.", "kind": "not_heard"}
            end["outcome"] = "not_understood"
            return
        ledger.mark("transcribed")
        if check == "always" or doubt and min(doubt) < stt.UNSURE:
            why = "check" if check == "always" else "unsure"
            yield {"op": "say", "text": WISH_WORDS[why], "kind": why}
            end["outcome"] = "answered"
            return

    text = (event or text or "").strip()[:600]
    preferring = caps.prefs and not event and not talking and prefs.asks(text)
    log.info("turn %.8s heard %s, with %s", session.id, "(what they prefer)" if preferring else private.content(text), "a player pose" if frame else "no player pose")
    if not event and not talking and (step := history.read(text, history.kept(history_kept))):
        yield step      # theirs to do, and nothing here changes until they say what place they are in
        end["outcome"] = "answered"
        return
    if not event and not talking and not previewed:
        heard = preview.answers(text, session.proposal, session.world, time.monotonic() if saves.ASKED in user_state else session.wanted.offered, not session.history)
        if heard is True:
            async for stmt in _applied(session, session.proposal, _Going(None, ledger, None, base_url, None, 0)):
                yield stmt
            end["outcome"] = "world_changed"
            return
        if wish := "" if heard else preview.read(text):
            heard = preview.NOT_THIS if prefs.asks(wish) or history.read(wish, history.Kept(1, 1)) else ""
        if heard:
            yield _told(ledger, base_url, heard)
            end["outcome"] = "answered"
            return
        if wish:
            async with aclosing(_previewed(session, catalog, system_prompt, deadline, ledger, end, wish, base_url, chosen=chosen, frame=frame, user_state=user_state, capabilities=capabilities,
                                           play_state=play_state, playbook=playbook, preferences=preferences, wanted=wanted)) as statements:
                async for stmt in statements:
                    yield stmt
            return
        if session.proposal:
            session.proposal.passed()
    by_claude = chosen.by == "claude"
    if by_claude and event and not claude.desk.listening:
        end["outcome"] = "ignored"      # as when there is no room for it
        return
    if not by_claude:
        yield {"op": "status", "state": "thinking"}

    locking = locks.read(text, Checker(catalog, session.world, frame)) if caps.locks and not event and not talking else None
    if locking:
        for stmt in locking.statements():
            session.world.apply(stmt)
            yield stmt
        if locking.say:
            session.history.append((text, locking.say))
            yield _told(ledger, base_url, locking.say)
            end["outcome"] = "world_changed" if locking.ids else "answered"
            return
    if config.OFFLINE and not by_claude:
        yield {"op": "say", "text": NO_MODEL, "kind": provider.NO_KEY.name}
        return

    catalog = caps.library(catalog)
    kind = "user"
    if event:
        kind = "event"
    elif not talking and not (preferring and prefs.named(text)) and only_asks(text, session.world):      # ("what are my preferences?" is the headset's to answer)
        kind = "question"
    elif talking:
        kind = "talk"
    interiors = caps.interiors()
    checker = caps.checker(catalog, session.world, frame, TALK_OPS if kind == "talk" else None)
    heard, bound, only, missing = text, None, None, None
    if saves.ASKED in user_state:
        session.choice = None
    elif kind == "user":          # a question, or a word to a character, is neither an answer nor anything that takes away
        if session.choice:
            session.wanted.offered = None       # what they were asked since is what a "yes" would answer
        else:
            missing = rest.hears(session.wanted, text, session.world, catalog)
            if isinstance(missing, rest.Again):
                text, missing = missing.text, None
        step = which.hear(session.choice, text, checker) if missing is None else which.Step()
        session.choice = step.choice
        text, bound = step.text or text, step.bound
        if not step.say and missing is None:
            only = area.read(text, session.world, user_state, catalog)
        reply = step.say or next((said for said in (missing, only) if isinstance(said, str)), "")
        if reply:
            session.history.append((heard, reply))
            yield _told(ledger, base_url, reply)
            end["outcome"] = "answered"
            return
    if chosen.fast and not wanted and intent(text, session.world) == "build":
        wanted = quality.SKETCH
    worth = quality.read(text, session.world, wanted) if kind == "user" and caps.play and not missing else quality.Quality()
    depth = min(worth.depth(chosen), 1) if missing else worth.depth(chosen)     # what is missing is modelled, and nobody dresses the place for it
    if by_claude:
        depth = 0       # nobody else models or dresses anything, so the one who writes is told how
    prompts = (system_prompt if isinstance(system_prompt, Prompts) else Prompts.plain(system_prompt)).at(depth)
    turn = Turn.begun(session, kind, text, caps, modular=prompts.modular, talk_to=talk_to, worth=worth, depth=depth, crafts=chosen.crafts, bound=bound, area=only, rest=missing,
                      locks=locks.Locks(session.world, locking.done if locking else "") if caps.locks else None)
    checker.gen = checker.gen and not worth.sketch and not by_claude
    lead = turn.lead
    brief = Brief(text if kind == "user" and not missing else "", session.world, session.asked, small=bool(missing) or intent(text, session.world) == "edit",
                  given=prefs.read(preferences) if caps.prefs else prefs.Prefs())
    build = missing.build if missing else None      # what this turn is to finish, and what can be gone on with if it does not
    if kind == "user" and not preferring and not missing:
        session.wanted = session.wanted.asked(text, brief.facts, brief.loose, session.world, catalog, brief.small)
        build = session.wanted.builds[-1]
    turn.build = build
    playable = Playable(checker, play_state, watching=caps.play and kind != "question", limits=turn.limits)
    first = usable.Usable(text, brief, session.wanted.asks(build) if build and not missing else [], turn, session.world, catalog, play_state)

    def told(who: str, instructions: str, also: str = "", examples: str = "") -> str:
        """What a call is told beside its instructions: the world, or what bears on this of one too big to show, then the request and what it holds them to."""
        if caps.play and turn.modular:
            also = brief.tell(who, turn) + also
        if bound:
            also = bound.tell() + also
        for limit in turn.limits:
            also = limit.tell(checker.frame) + also
        if missing:
            also = missing.tell() + also
        elif build and who in ("director", "missing"):
            also = parts.tell(build.parts) + also
        if caps.play and turn.modular and not missing:
            also = first.tell(who) + also
        state = ("", "") if turn.cleared else (user_state, play_state if caps.play else "")
        most = max(config.PROMPT_LETTERS - len(instructions) - len(also), 1) if config.PROMPT_LETTERS else 0
        about = f"{text} {talk_to}" if kind == "talk" else text
        look = Look(most, about, session.history[-1][0] if session.history else "",
                    [name for name, when in session.world.edits.items() if turn.edits.get(name) != when])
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
        director_model, director_options = chosen.npc_model, {"max_tokens": 700, "temperature": 0.9}
    elif kind == "event" and caps.play:
        system = prompts.event(interiors)
        content = told(lead[0], system)
        director_model = chosen.model
    else:
        modules = modules_for(missing.about if missing else text, session.world) if caps.play else []
        answering = caps.play and saves.ASKED in user_state     # "the ice castle": the one they saved, and not one to build
        if answering:
            modules = ["saves"]
        if "saves" in modules and caps.shelf:
            modules = modules + ["shelf"]
        if not caps.exactly:
            modules = [name for name in modules if name != "exact"]
        if worth.kind:
            modules = modules + (["geometry"] if worth.finer and not turn.depth else []) + [worth.kind]
        elif caps.play and turn.depth == 0:
            modules = modules + ["geometry", "alone"]     # nobody else will model what it names, so it is told how
        # (not among `modules`: whoever comes after is told what these are, and does not set them)
        own = ["style"] if kind == "user" and not answering and not missing and styles(text, brief.small) else []
        if preferring and kind == "user" and not answering:
            if prefs.named(text):
                modules = [name for name in modules if name not in ("saves", "shelf")]      # "forget that preference" is of no saved world
            if "saves" not in modules:
                own.append("prefs")         # and "remember this place" is of nothing else
        system = prompts.director(modules + own, interiors, play=caps.play, helped=caps.play and turn.depth >= 2 and not worth.finer)
        examples = "" if kind == "question" or answering or worth.finer or missing else playbook.render(brief.wanted(text), chosen.examples, session.world, turn.depth > 0) if caps.play and playbook is not None else ""
        content = told(lead[0], system, "\n\n" + QUESTION if kind == "question" else "", examples)
        director_model = chosen.model

    sought: set[str] = set()                # the missing assets the model has been asked to make
    ignored = False
    lines = _Lines(deadline, ledger)
    applied = brief.prefs.applied() if kind == "user" and not brief.small and not preferring else None       # shown with the first of what is built by them
    statements = Statements(turn, session, checker, playable, (_Later if previewed else _Going)(lines, ledger, prompts, base_url, brief, turn.depth, chosen.craft_model))
    waiting = statements.waiting

    def make_missing() -> list[dict]:
        """Asks, once, for whatever has been named that nobody has."""
        names = [name for name in waiting.needs() if name not in sought]
        if not names or by_claude:      # Claude is told what is not there, and mends it in the same job
            return []
        sought.update(names)
        log.info("turn %.8s: %d not in the library: %s", session.id, len(names), private.content(", ".join(names)))
        also = "\n\n" + MAKE_MISSING.format(names="\n".join("- " + n for n in names))
        fits = not config.PROMPT_LETTERS or len(system) + len(content) + len(also) <= config.PROMPT_LETTERS
        started = lines.start(("missing", *names), Ask(system, content + also if fits else told("missing", system, also, examples), chosen.model))
        what = "making it" if started else "and the spending limit leaves no room to make it, so something close stands in" if ledger.blocked \
            else "and no time left to make it, so something close stands in" if "missing" in ledger.late \
            else "and too much else to make at once, so something close stands in; ask again and I'll make it"
        return [{"op": "note", "text": "no " + ", ".join(n.replace("_", " ") for n in names) + " in the library, " + what}]

    try:
        if kind == "user":
            # what may yet be needed, and more than a finer model of something is: the modellers leave room for it
            letters = len(system) + len(content)
            ledger.kept["missing"] = (chosen.model, letters, llm.MAX_TOKENS)
            if caps.play and turn.depth >= 2 and prompts.modular:
                ledger.kept.update({name: (chosen.pass_model, letters, PASS_TOKENS) for name in turn.passes})
        if missing:
            statements.writers[lead[0]] = missing.writer(_names(session, checker, catalog, waiting))
        if by_claude:
            words = event or text
            lines.claude = claude.Job("event" if kind == "event" else "character" if kind == "talk" else "wish", words, talk_to if kind == "talk" else None,
                                      content.replace(f'"{words}"', "(in `player_said`)" if kind != "event" else "(in `what_happened`)"),
                                      lambda: session.world.render(user_state, play_state if caps.play else ""), ledger.request or None)
        begun = lines.start(lead, Ask(system, content, director_model, director_options, core=by_claude or not missing))
        if not begun and ledger.blocked:
            yield _sorry(ledger.blocked.say, ledger.blocked)
            return
        if not begun and missing:
            turn.said.append("There is no room left in this request for what is missing, so I changed nothing.")
            yield {"op": "say", "text": turn.said[0]}
            session.history.append((heard, turn.said[0]))
            end["outcome"] = "answered"
            return
        if missing:
            missing.begins()
        finished = False                    # the lead has written all it had to
        lost: Exception | None = None       # or what stopped it
        held: deque = deque()               # of the dressing, while what they want to do is still being written

        async def next_line():
            while True:
                if held and not (first.waits and ("play",) in lines.writing):
                    return held.popleft()
                item = await lines.next()
                if item is None:
                    return held.popleft() if held else None
                if item[0] != ("detail",) or not first.waits or ("play",) not in lines.writing:
                    return item
                held.append(item)

        def usable_now() -> list[dict]:
            """For the headset, once they can do what they want to do as far as is known here."""
            cue = first.ready()
            if cue:
                ledger.mark("usable")
            return [cue] if cue and caps.ready else []

        while (item := await next_line()) is not None:
            source, raw, failure = item
            if raw is None:
                if source == lead:
                    if failure is not None:
                        lost = failure
                        break
                    finished = True
                    if build:
                        build.written = True
                    for stmt in make_missing():       # before the extras: it is what they asked for
                        yield stmt
                    ledger.kept.pop("missing", None)
                    if not by_claude and turn.enriching() and turn.placed >= (1 if worth.finer else 3):
                        names = _names(session, checker, catalog, waiting)
                        statements.writers.update({name: Writer(names, name[0]) for name in turn.passes})
                        passes = {}
                        for name in turn.passes:
                            instructions = prompts.for_pass(name, modules, interiors)
                            # whoever writes the game is shown the same worked examples the director was
                            passes[name] = Ask(instructions, told(name, instructions, "\n\n" + PASS[name], examples if name == "play" else ""),
                                               chosen.pass_model, {"max_tokens": PASS_TOKENS}, attempts=1)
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
            if isinstance(raw, claude.Beat):
                yield {"op": "status", "by": "claude", **raw}
                continue
            if isinstance(raw, claude.Looked):
                raw.told.done() or raw.told.set_result({"lines": lines.claude.became, "cannot_be_played": [str(fault) for fault in playable.faults()],
                                                        "unknown_assets": waiting.needs()})
                lines.claude.became = []
                continue
            if isinstance(raw, _Wait):
                if source == lead and raw["seconds"] >= 3:
                    yield {"op": "note", "text": f"the AI is busy: asking again in {round(raw['seconds'])} seconds"}
                continue
            if source == lead and str(raw.get("op", "")).strip().lower() == "ignore":
                ignored = True     # not addressed to us: silence is the right answer
                continue
            # a character handing over "a key" means the nearest key there is: nothing waits to be made in a conversation
            played = statements.play(raw, strict=kind != "talk", source=source)
            if by_claude:
                lines.claude.saw(raw, played, set(waiting.needs()), checker.remark)
            for stmt in played:
                if applied:
                    yield applied
                    applied = None
                yield stmt
            for stmt in usable_now():
                yield stmt

        if lost is not None and not isinstance(lost, (llm.LLMError, claude.Failed)):
            raise lost
        late, skipped = ([who for who in refused if who != "missing"] for refused in (ledger.late, ledger.skipped))      # that has been said already
        if finished and (lines.writing or late):
            log.warning("turn %.8s ran out of time with %d calls still writing", session.id, len(lines.writing))
            yield {"op": "note", "text": "ran out of time, so some of the detail is left out"}
        elif finished and skipped and ledger.blocked:
            yield {"op": "note", "text": "the spending limit leaves no room for more, so some of the detail is left out"}
        elif finished and skipped:
            yield {"op": "note", "text": "that is as much as I can do in one go, so some of the detail is left out; ask for more and I'll carry on"}
        for entry in waiting.rest():
            # what nobody made is played anyway: the headset stands the nearest thing, or a labelled block, in for it
            for stmt in statements.play(entry.raw, strict=False, source=entry.source):
                yield stmt
        for stmt in usable_now():
            yield stmt
        if not finished:
            log.warning("turn %.8s: the %s call did not finish: %s", session.id, lead[0], private.failure(lost) if lost else "out of time")
            offer = ""
            if build and turn.changed and not build.small:
                offer, build.told, session.wanted.offered = build.offer(build.left(session.world)), True, time.monotonic()
            if isinstance(lost, claude.Failed):
                yield {"op": "error", "message": lost.message, "retryable": True, "kind": lost.kind}
                return
            yield _sorry(*provider.told(lost, turn.changed or bool(turn.said), offer))
            return
        # everything is written, so now it shows whether the game can be played
        put_right = usable.kept if caps.ready else dict
        for stmt in playable.mend():
            yield put_right(stmt)
        if kind != "talk" and not by_claude and (also := playable.ask()):
            instructions = prompts.for_pass("play", modules, interiors)
            if lines.start(("repair",), Ask(instructions, told("repair", instructions, "\n\n" + also), chosen.pass_model, {"max_tokens": TOKENS}, attempts=1)):
                yield {"op": "note", "text": "part of the game can't work the way it is written, putting it right"}
                written = []
                while (item := await lines.next()) is not None:
                    if item[1] is not None:
                        written.append(item[1])
                    elif item[2] is not None:
                        log.warning("the repair call failed: %s", private.failure(item[2]))
                for stmt in playable.mend(written):
                    yield put_right(stmt)
        for left in filter(None, (limit.told() for limit in turn.limits if kind != "event")):      # (what the story would have done, they did not ask for)
            turn.said.append(left)
            yield {"op": "note", "text": left}
        if missing:
            missing.finish(turn.changed)
        elif build:
            build.finish()
        closing = playable.told(turn.last_say or turn.fallback_say)
        if kind == "user" and (turn.changed or missing) and not turn.loading and (told_missing := session.wanted.told(session.world, catalog)):
            if closing is not None:
                closing = ending(closing, told_missing)
            else:
                turn.said.append(told_missing)
                yield {"op": "note", "text": told_missing}
        if closing is not None and kind == "talk":
            yield {"op": "note", "text": closing["text"]}      # the terminal does not talk over a character
        elif closing is not None:
            turn.said.append(closing["text"])
            yield statements.speak(closing)
    finally:
        await lines.stop()

    if kind == "question" and not turn.said:
        turn.said.append("I'm not sure about that one. Ask me another way, or tell me what to change.")
        yield statements.speak({"op": "say", "text": turn.said[0]})
    if kind == "user" and not turn.changed and not missing:
        session.wanted.nothing_came()
    if ignored and not turn.changed and not turn.said:
        end["outcome"] = "ignored"
        return
    if kind == "talk":
        if not turn.said:
            reply = checker.check({"op": "speak", "id": talk_to, "text": "Hm."})
            if reply:
                turn.said.append(reply["text"])
                yield statements.speak(reply)
        dialogue.append((text, " ".join(turn.said)[:300]))
    elif not turn.changed and not turn.said:
        if kind == "event":
            end["outcome"] = "ignored"
            return
        yield {"op": "say", "text": "I couldn't work out how to build that. Try saying it another way."}
        turn.said.append("")
    if turn.preferring:
        # what they prefer is on their headset, and neither their words nor the answer to them stay here: once it is off or gone it is in no prompt again
        session.asked = () if turn.cleared else brief.before
        session.history.append(("(they changed what they prefer)", ""))
    elif kind == "user" and not turn.loading:
        session.asked = brief.after(turn.cleared)
    if kind != "talk" and not turn.preferring:
        session.history.append((("(it happened) " if kind == "event" else "") + heard, " ".join(turn.said)[:300]))
    session.touch()
    log.info("turn done: kind=%s changed=%s statements=%d crafts=%d, %.2fs", kind, turn.changed, turn.placed, statements.modelled, time.perf_counter() - started)
    end["outcome"] = "world_changed" if turn.changed else "answered"


async def _previewed(session: Session, catalog: Catalog, system_prompt, deadline: Deadline, ledger: Ledger, end: dict, wish: str, base_url: str, **kwargs) -> AsyncIterator[dict]:
    """A turn worked out on a copy of the session, of which they are told what it would come to (preview.py). Whatever ends it before that has done nothing."""
    was, copied = preview.world_of(session.world), preview.session_of(session)
    lines, said, letters, outcome = [], [], 0, {"outcome": "failed"}
    yield {"op": "note", "text": "a preview: nothing is changed until you say so"}
    async with aclosing(_run_turn(copied, catalog, system_prompt, deadline, ledger, outcome, text=wish, previewed=True, **kwargs)) as statements:
        async for stmt in statements:
            op = stmt["op"]
            if op in ("think", "note", "error"):
                yield stmt
                continue
            if op == "say":
                said.append(stmt["text"])
            if op in preview.NOT_HERE and stmt.get("act") != "applied":
                yield _told(ledger, base_url, preview.NOT_THIS)
                end["outcome"] = "answered"
                return
            lines.append(json.dumps(stmt, separators=(",", ":")))       # as it is now: a door that is opened after this is opened in the statement that built it
            letters += len(lines[-1])
            if letters > preview.MOST_LETTERS:
                yield _told(ledger, base_url, preview.TOO_BIG)
                end["outcome"] = "answered"
                return
    if outcome["outcome"] != "world_changed":
        end["outcome"] = outcome["outcome"]
        for text in said:       # a question, or why not
            yield _told(ledger, base_url, text)
        if copied.choice:
            yield {"op": "note", "text": "say which in a new preview"}
        return
    told, closing = preview.tell(was, copied.world, [json.loads(line) for line in lines])
    for text in told:
        yield {"op": "note", "text": text}
    yield _told(ledger, base_url, closing)
    session.proposal = preview.Proposal(lines, was, copied.asked, copied.wanted, copied.history[-1] if copied.history else (wish, ""))
    end["outcome"] = "answered"


async def _applied(session: Session, proposal: preview.Proposal, going: _Going) -> AsyncIterator[dict]:
    """What they were shown, as it was written, once."""
    lines, wanted = proposal.lines, proposal.wanted
    proposal.end(preview.CUT)
    session.wanted = wanted
    wanted.offered = wanted.offered and time.monotonic()
    for line in lines:
        stmt = _Later.now(json.loads(line), going)
        session.world.apply(stmt)
        yield stmt
    session.asked = proposal.asked
    session.history.append(proposal.said)
    session.touch()
    proposal.end(preview.APPLIED)


_stt_slots = asyncio.Semaphore(1)
_stt_jobs: set[asyncio.Task] = set()


def reset_stt_slots():
    """Create the limiter on application startup for this event-loop lifetime."""
    global _stt_slots
    _stt_slots = asyncio.Semaphore(1)


async def run_turn(session: Session, catalog: Catalog, system_prompt, outcomes: str = "", request: tuple[str, int] = ("", 0), **kwargs) -> AsyncIterator[dict]:
    """A turn from first to last, and then one line in the log with what it asked of models and how long it took over what."""
    chosen = settings.now()
    # one that Claude builds has limits of its own (claude.py), and this is only behind them
    deadline = Deadline(claude.TAKE + claude.ALL + 30 if chosen.by == "claude" else config.TURN_SECONDS)
    ledger = Ledger(asyncio.get_running_loop().time, chosen.turn_tokens, chosen.turn_cost, chosen.prices, closing=deadline.closing, ceiling=chosen.ceiling)
    report, line = feedback.read(outcomes), 0
    ledger.request, ledger.attempt = request
    try:
        async with aclosing(_ended_turn(session, catalog, system_prompt, deadline, ledger, report, chosen=chosen, **kwargs)) as statements:
            async for stmt in statements:
                ledger.sent(stmt)
                line += 1           # each statement is a line of the reply, and the headset counts them too
                if report:
                    feedback.sent(session.world, stmt, (report.turn, line))
                yield stmt
    finally:
        log.info("turn of %.8s used %s", session.id, json.dumps({**ledger.summary(), "settings": chosen.revision}, separators=(",", ":")))
        money = ledger.money().told()
        if ledger.requests:
            spending.purse.last = {**money, "by": dict(Counter(request.who for request in ledger.requests)), **ledger.asked}
        if (who := leave.of.get()) is not None:     # the one who hosts writes it down beside the wish
            beside = ledger.asked["pictures"] + (ledger.asked["voices"] if tts.paid() else 0)
            who.spent({**{name: money[name] for name in ("requests", "confirmed", "calculated", "estimated", "unpriced")}, "beside": beside})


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
        session.wanted.begins(session.world, catalog)
        session.world.unsent = feedback.UNSENT if report else None
        async with aclosing(_run_turn(session, catalog, system_prompt, deadline, ledger, end, **kwargs)) as statements:
            async for stmt in statements:
                yield stmt
    except leave.NotWanted:         # whoever said so reads no further
        pass
    except Exception as exc:  # noqa: BLE001 - never leave the stream without `done`
        log.error("turn failed: %s", private.failure(exc))
        end["outcome"] = "failed"
        yield _sorry("Something went wrong on my side. Try again.")
    finally:
        session.lock.release()
    yield end
