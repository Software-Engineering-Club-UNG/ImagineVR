"""A change to the place that is told before it is made.

"Preview turning the village into a harbour" is worked out as any request is, all of it, but on a copy of the session: the world,
what was said, what they hold it to, what is still missing. Nothing of that is sent but what it would come to, in a few lines, and
nothing of it is kept but the statements themselves, one JSON line each, and what the session would know after them. "Apply it"
plays those very lines, without a model. Until then the place, the conversation and all else are as if nobody had asked.

A preview is of the place as it was. Whatever has changed there since, by whomever, ends it, and so do ten minutes; then they are
told why, and to ask for another. It is applied once: who says it twice is told that it is done.

Only words that say so are taken for this, at one end of the request or the other. What the headset does by itself (saved places,
preferences, undoing) and what the story does are not previewed.
"""

from __future__ import annotations

import copy
import re
import time
from collections import deque
from dataclasses import dataclass, field

from . import brief, exact, which
from .locks import family
from .playable import _copy

SECONDS = 600.0             # it can be applied for so long
MOST_LETTERS = 600_000      # and is no longer than this: a session holds on to it
MOST_NAMED = 8              # of a kind, in one line
NOT_HERE = frozenset(("saves", "prefs", "history"))         # the headset's own, and of no place

APPLIED = "That preview has been built already, so I did nothing more. Ask for it again if you want it once more."
CUT = "That preview was cut short partway while it was being built. Undo it, or go on from what is there, and ask for a new preview."
DROPPED = "That preview was dropped, and nothing was changed. Ask for a new one."
LATE = "That preview is more than ten minutes old, so I let it go. Nothing was changed. Ask for a new one."
NONE = "There is no preview waiting. One is gone when the place is undone, loaded or started over. Ask for a new one."
AS_IT_IS = 'I can only build that preview as it is. Say "apply it" and then what else you want, or ask for a new preview with that in it.'
NOT_THIS = "I can only preview changes to the place you are in. Saved places, preferences and undoing do what you say at once."
TOO_BIG = "That would be more than I can hold as a preview. Nothing was changed. Ask for a part of it, or for all of it without a preview."


@dataclass
class Proposal:
    """What waits for a yes."""
    lines: list[str]            # the statements, as they will be sent
    world: object               # the place they were written for
    asked: tuple                # and what the session is to know once they are played
    wanted: object
    said: tuple[str, str]
    made: float = field(default_factory=time.monotonic)
    past: bool = False          # they have spoken of something else since: "yes" is no longer said of this
    over: str = ""              # why it cannot be applied, once it cannot

    @property
    def late(self) -> bool:
        return time.monotonic() - self.made > SECONDS

    def passed(self) -> None:
        """They speak of something else."""
        self.past = True
        if self.late and not self.over:
            self.end(LATE)

    def end(self, why: str) -> str:
        self.over, self.lines, self.world, self.wanted = why, [], None, None
        return why


# ---------------------------------------------------------------------------- what they ask for

_PREVIEW = r"(?:an?\s+|the\s+)?(?:quick\s+)?preview"
# "turning the village into ..." and "if you turned it into ..." are "turn it into ...", which is what everybody else here reads
_FORMS = """make making made, build building built, turn turning turned, change changing changed, replace replacing replaced, remove removing removed, add adding added, clear clearing cleared,
    create creating created, transform transforming transformed, convert converting converted, rebuild rebuilding rebuilt, redo redoing redid, paint painting painted, cover covering covered,
    flood flooding flooded, move moving moved, swap swapping swapped, fill filling filled, delete deleting deleted, destroy destroying destroyed, demolish demolishing demolished, put putting,
    give giving gave, set setting, take taking took, tear tearing tore, surround surrounding surrounded, expand expanding expanded, plant planting planted, decorate decorating decorated,
    redecorate redecorating redecorated, open opening opened, close closing closed, light lighting lit, lower lowering lowered, raise raising raised"""
_BASE = {form: forms.split()[0] for forms in _FORMS.split(",") for form in forms.split()}
_VERB = "|".join(_BASE)
_OF = rf"(?:\s+(?:of|for))?(?:\s*[:,]\s*|\s+)(?=(?:an?|the|my|our|this|that|these|those|some|two|three|four|five|ten|\d+|{_VERB}|what|how|[a-z]{{2,}}ing\s+(?:an?|the|my|our|this|that|it|all|every|some|more))\b)"
_FIRST = re.compile(rf"^\s*{brief._POLITE}(?:(?:show|give)\s+me\s+{_PREVIEW}(?:\s+first)?|(?:let\s+me\s+(?:see|have)|i\s*(?:['’]?d\s+like|\s+want|\s+would\s+like)(?:\s+to\s+see)?)\s+{_PREVIEW}(?:\s+first)?|preview){_OF}", re.I)
_CHANGE = re.compile(rf"^\s*{brief._POLITE}(?:show|tell)\s+me\s+(?:first\s+)?what\s+(?:would|will)\s+(?:change|go|be\s+(?:lost|removed|changed))\s+(?:first\s+)?if\s+(?:you|we|i)\s+", re.I)
_LOOKS = re.compile(r"^(?:what|how)\s+(?:it|this|that|the\s+(?:place|world))\s+(?:would|will|might)\s+(?:look|be)\s+(?:like\s+)?(?P<if>if\s+(?:you|we|i)\s+)?", re.I)
_YOU = r"(?:do|build|make|change|apply|start)(?:\s+(?:it|that|this|anything))?"
_LAST = re.compile(rf"(?P<sep>\s*[,.;:!?]\s*(?:(?:but|and)\s+)?|\s+(?:but|and)\s+){brief._POLITE}(?P<ask>preview\s+(?:it|that|this)(?:\s+first)?|preview\s+first"
                   rf"|(?:show|give)\s+me\s+{_PREVIEW}(?:\s+of\s+(?:it|that|this))?(?:\s+first|\s+before\s+you\s+{_YOU})?|let\s+me\s+(?:see|have)\s+{_PREVIEW}(?:\s+of\s+(?:it|that|this))?(?:\s+first)?"
                   rf"|show\s+(?:it\s+to\s+me|me(?:\s+(?:what|how)\s+(?:it|that|this|would)\s*[\w\s]{{0,24}}?)?)\s+(?:first|before\s+you\s+{_YOU}))\s*(?:please|thanks|thank\s+you)?[\s.!?]*$", re.I)
_FIRM = re.compile(r"\b(?:it|that|this|first|before)\b", re.I)
# a film, a shop: what they want there is a thing that has a preview
_A_THING = re.compile(r"^(?:the|an?|my|our|some)\s+(?:\w+\s+)?(?:movie|film|trailer|episode|show|song|album|book|issue|screen|room|button|window|image|poster)\b", re.I)


def read(text: str) -> str:
    """What they want to see a preview of, or "" when it is no preview they ask for."""
    plain = brief.unquoted(text)
    for ask in (_FIRST, _CHANGE):
        if match := ask.match(plain):
            wish = _LOOKS.sub(lambda looks: "" if looks["if"] else "make it look ", text[match.end():].strip().rstrip("?").strip())
            wish = re.sub(r"^\w+", lambda word: _BASE.get(word[0].lower(), word[0]), wish)
            return "" if _A_THING.match(wish) and not re.search(r"\b(?:in|on|here|with|beside|next)\b", wish, re.I) or len(wish) < 3 else wish
    match = _LAST.search(plain)
    if match is None or not text[:match.start()].strip():
        return ""
    if brief.LATER.search(plain[:match.start()]) and not _FIRM.search(match["ask"]):
        return ""           # "when I ring the bell, show me a preview": a rule
    return text[:match.start()].strip()


_THEN = r"(?:\s+(?:now|then|please|thanks|thank\s+you))*"
_THIS = r"(?:it|that|this|them|(?:the|that|this|your|my)\s+(?:preview|proposal|changes?|plan))"
_SURELY = re.compile(rf"(?:(?:yes|yeah|yep|ok|okay|sure|great|perfect|good|nice|please)\W+)*(?:please\s+)?(?:(?:apply|confirm|accept|approve)(?:\s+{_THIS})?|(?:build|use|make|do|play|go\s+with|go\s+ahead\s+with)\s+(?:the|that|this|your|my)\s+(?:preview|proposal)){_THEN}\W*", re.I)
_YES = re.compile(rf"(?:(?:yes|yeah|yep|ok|okay|sure|great|perfect|good|nice|please)\W+)*(?:(?:yes|yeah|yep|sure|ok|okay|perfect|correct|exactly)|(?:please\s+)?(?:do|build|make)\s+(?:it|that|this)|go\s+(?:ahead|for\s+it)(?:\s+and\s+(?:do|build|make)\s+(?:it|that))?"
                  rf"|(?:that\s+)?looks?\s+(?:good|great|right|fine|perfect)(?:\s+to\s+me)?){_THEN}\W*", re.I)
_BUT = re.compile(r"(?:(?:yes|yeah|yep|ok|okay|sure)\W+(?:(?:apply|do|build)\s+(?:it|that)\W+)?|(?:apply|confirm)\s+(?:it|that|the\s+preview)\W+)(?:but|except|only|and|with|without)\b", re.I)
_DROP = re.compile(rf"(?:no\W+)?(?:please\s+)?(?:cancel|discard|drop|forget|scrap|reject|throw\s+away|never\s*mind|do\s*n['’]?t\s+(?:apply|build|use))\s+(?:about\s+)?(?:it|(?:the|that|this|my|your)\s+(?:preview|proposal)|that|this){_THEN}\W*", re.I)


def answers(text: str, proposal: Proposal | None, world, offered: float | None = None, fresh: bool = False) -> str | bool:
    """
    What they are told when these are words about the preview that waits, or waited; True when they are to have it. False when they are
    about something else. `offered`: when they were last asked something else, which a "yes" may be the answer to. `fresh`: nothing was
    said here before.
    """
    said = text.strip()
    surely, near = bool(_SURELY.fullmatch(said)), proposal is not None and not proposal.past and (offered or 0) < proposal.made
    if proposal is None:
        return NONE if surely and (fresh or re.search(r"\bpreview\b", said, re.I)) else False
    if surely and (near or re.search(r"\b(?:apply|preview|proposal)\b", said, re.I)) or near and _YES.fullmatch(said):       # ("accept" is said to many a character)
        return proposal.over or _ended(proposal, world) or True
    if _DROP.fullmatch(said) and (near or re.search(r"\b(?:preview|proposal)\b", said, re.I)) or near and which._NO.fullmatch(said):
        if proposal.over:
            return proposal.over if near and _DROP.fullmatch(said) else False
        proposal.end(DROPPED)
        return "All right, I dropped that preview. Nothing was changed."
    if near and not proposal.over and _BUT.match(said):
        return AS_IT_IS
    return False


def _ended(proposal: Proposal, world) -> str:
    if proposal.late:
        return proposal.end(LATE)
    if changed := _differs(proposal.world, world):
        what = "" if len(changed) > 3 or "" in changed else f" ({', '.join(changed)})"
        return proposal.end(f"The place has changed since that preview{what}, and it was made for the place as it was. Nothing of it was built. Ask for a new one.")
    return ""


# ---------------------------------------------------------------------------- the copy it is worked out on

_OF_THE_PLACE = ("globals", "things", "models", "rules", "extras", "sounds")


def _differs(was, now) -> list[str]:
    """What is not as it was between two worlds, by name; a name is "" for what has none that anyone would know."""
    found = [exact.plain(key) for key in {**was.things, **now.things} if was.things.get(key) != now.things.get(key)]
    found += [key for key in {**was.globals, **now.globals} if was.globals.get(key) != now.globals.get(key)]
    return found or ([] if all(getattr(was, name) == getattr(now, name) for name in (*_OF_THE_PLACE, "structure", "story")) else [""])


def world_of(world):
    """The same place, for something to be done to it that is not to be seen in this one."""
    out = _copy(world)
    out.structure = copy.deepcopy(world.structure)      # its doors are opened and shut where they are
    out.talk = {who: deque(said, said.maxlen) for who, said in world.talk.items()}
    return out


def session_of(session):
    """The same session, for a turn that is not to be known of in this one."""
    out = copy.copy(session)
    out.world, out.history = world_of(session.world), session.history.copy()
    out.wanted = copy.deepcopy(session.wanted)
    out.choice = out.proposal = None
    return out


# ---------------------------------------------------------------------------- what it would come to

def tell(was, now, statements: list[dict]) -> tuple[list[str], str]:
    """What these statements make of a place, in a few lines, what goes first; and then what is said aloud."""
    going, gone, cleared = world_of(was), {}, False
    for stmt in statements:
        before = dict(going.things)
        going.apply(stmt)
        cleared |= stmt["op"] == "clear"
        gone.update((key, thing) for key, thing in before.items() if key in was.things and key not in gone and (key not in going.things or stmt["op"] in ("spawn", "scatter") and stmt.get("id") == key))
    stays = [key for key in now.things if key in was.things and key not in gone]
    new = {key: thing for key, thing in now.things.items() if key not in stays}
    changed = {key: now.things[key] for key in stays
               if now.things[key] != was.things[key] or was.models.get(now.things[key].get("asset")) != now.models.get(now.things[key].get("asset"))}
    lines = []
    if cleared:
        lines.append("CLEARS THE PLACE: everything here goes" + (f", {_listed(gone)}" if gone else ""))
    elif gone:
        lines.append(f"TAKES AWAY {_listed(gone)}")
    if was.structure and (now.structure is None or now.structure["id"] != was.structure["id"] or now.structure.get("rooms") != was.structure.get("rooms")):
        lines.append(f"{'TAKES AWAY' if now.structure is None else 'BUILDS ANEW'} the interior, {exact.plain(str(was.structure['id']))}")
    elif now.structure and not was.structure:
        lines.append(f"adds an interior: {', '.join(exact.plain(str(room['id'])) for room in now.structure['rooms'][:MOST_NAMED])}")
    old, ground = was.globals.get("terrain"), now.globals.get("terrain")
    if ground != old:
        lines.append((f"REPLACES THE GROUND: {_ground(old)}, for {_ground(ground)}" if old and ground and old.get("type") != ground.get("type")
                      else f"TAKES AWAY THE GROUND: {_ground(old)}" if ground is None else f"CHANGES THE GROUND: {_ground(ground)}" if old else f"new ground: {_ground(ground)}"))
    if new:
        lines.append(f"adds {_listed(new)}")
    if changed:
        lines.append(f"changes {_listed(changed)}")
    sets = [_SETS.get(key, key) for key in {**was.globals, **now.globals} if key != "terrain" and was.globals.get(key) != now.globals.get(key)]
    roads = _apart(was.extras, now.extras, ("road:",))
    if sets or roads:
        lines.append("sets " + ", ".join(dict.fromkeys(sets + ["roads"] * bool(roads))))
    out, into = ({**world.rules, **{key: stmt for key, stmt in world.extras.items() if not key.startswith("road:")}} for world in (was, now))
    lost, more = sum(out[key] != into.get(key) for key in out), sum(into[key] != out.get(key) for key in into)
    if lost or more or was.story != now.story:
        lines.append("the game: " + (" and ".join(filter(None, (f"{lost} of its {len(out)} parts go or change" if lost else "", f"{more} new or changed" if more else ""))) or "another story"))
    if not lines:
        lines.append("nothing that stands here is changed")
    count = sum(map(_number, gone.values()))
    does = ("clear the place" + (f" and take away {_things(count)}" if count else "") if cleared else f"take away {_things(count)}" if count else "",
            "replace the ground" if old and ground and old.get("type") != ground.get("type") else "",
            f"add {_things(sum(map(_number, new.values())))}" if new else "", f"change {_things(sum(map(_number, changed.values())))}" if changed else "")
    does = [each for each in does if each] or ["change what the lines above say"]
    return lines, f"That would {', '.join(does[:-1]) + ' and ' + does[-1] if len(does) > 1 else does[0]}. Nothing is changed yet. Say \"apply it\", or \"cancel\"."


_SETS = {"ambience": "sound", "music": "music", "physics": "gravity", "player": "how you move", "ride": "what you ride", "hud": "the score board", "style": "the style"}


def _apart(was: dict, now: dict, starts: tuple) -> set[str]:
    return {key for key in {**was, **now} if key.startswith(starts) and was.get(key) != now.get(key)}


def _ground(stmt: dict) -> str:
    said = [str(stmt[key]).replace("_", " ") for key in ("size", "type", "material") if stmt.get(key)]
    return " ".join(word for word in dict.fromkeys(said) if word != "normal") or "as it is"


def _number(thing: dict) -> int:
    count = thing.get("count" if thing["op"] == "scatter" else "repeat", 1)
    return int(count) if isinstance(count, (int, float)) and count > 0 else 1


def _things(count: int) -> str:
    return "one thing" if count == 1 else f"{count} things"


def _listed(things: dict) -> str:
    """By name, with how many of each: clock tower, hut ×3, forest ×40. The pieces of one thing are one."""
    counts: dict[str, int] = {}
    seen: set[str] = set()
    for key, thing in things.items():
        whole = family(key)
        if whole != key and whole in seen:
            continue
        seen.add(whole)
        name = re.sub(r"\s*\d+$", "", exact.plain(re.sub(r"^[dp]_(?=.)", "", whole))) or whole
        counts[name] = counts.get(name, 0) + (1 if whole != key else _number(thing))
    said = [name + (f" ×{count}" if count > 1 else "") for name, count in list(counts.items())[:MOST_NAMED]]
    return ", ".join(said) + (f" and {len(counts) - MOST_NAMED} more" if len(counts) > MOST_NAMED else "")
