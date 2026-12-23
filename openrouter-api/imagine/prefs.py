"""What one player prefers of everything that is built for them, whatever the place: short explanations, no combat.

The list is theirs and stays on their headset (Preferences.cs). With each request it sends those that are switched on
(`X-Preferences`), every writer of that turn is told of them, and they are forgotten here with the turn. They are in no
session, no world, no save and no log, so a new conversation has them, another player's never does, and one that has been
switched off is in no prompt again.

One that rules something out ("no combat") holds whatever is asked, until they change it. Any other is a default: what they
ask for now comes before it.

The list is changed only by a `prefs` statement, and that only when their own words of this request ask for it. What is kept
is what they said: nothing is worked out from what they build or from what they talk about.
"""

from __future__ import annotations

import json
import re
from typing import NamedTuple

from .catalog import _stem, words
from .fix import pick, text_of

CAPABILITY = "prefs-v1"
ACTS = ("add", "remove", "change", "on", "off", "list", "clear")
_ALIASES = {"keep": "add", "remember": "add", "save": "add", "set": "add", "delete": "remove", "forget": "remove", "edit": "change",
            "replace": "change", "rename": "change", "enable": "on", "switch_on": "on", "disable": "off", "switch_off": "off",
            "show": "list", "reset": "clear", "forget_all": "clear", "remove_all": "clear"}
MOST, LETTERS = 12, 80      # as many as the headset keeps, and as long as one may be
HEADING = "WHAT THEY PREFER in everything built for them, kept on their own headset. Speak of it only where it says so:"
NOTHING_KEPT = "nothing was kept: say what you prefer outright, as in \"remember that I prefer quiet places\""

_RULES_OUT = re.compile(r"(?:no|not|never|without|avoid|nothing|none|don['’]?t|do not)\b", re.I)
_AGAINST = re.compile(r"\b(?:no|not|never|without|avoid|nothing|none|stop|hate|dislike|rather|\w+n['’]t|dont)\b", re.I)
_NAMED = re.compile(r"\bprefer(?:s|red|ences?)?\b", re.I)
_ASKED = re.compile(r"\bremember\b|\bby default\b|\b(?:every|any|all)(?: of)? (?:my |our |the )?(?:new )?(?:worlds?|places?|builds?|buildings?|creations?|time)\b"
                    r"|\bin (?:the )?future\b|\bi (?:always|never)\b"
                    r"|\b(?:always|never) (?:want|build|make|use|put|add|give|show|include|have|explain|tell|play|let|keep|start|say|talk|speak)\b", re.I)
_ONCE = re.compile(r"\b(?:this time|(?:just|only)? ?(?:this|for) once|for now|just now|for this one|this one time|today)\b", re.I)
# words that say nothing of what is preferred, and so may be the model's own
_SMALL = frozenset(map(_stem, """no not never without avoid nothing none any always a an the of in on to at with and or my i me it is are be by for from
    please prefer preference want like keep make made use have get do don t dont when that this them they""".split()))


def _own(text: str) -> frozenset[str]:
    return frozenset(map(_stem, words(text))) - _SMALL


def _same(a: str, b: str) -> bool:
    """"explain" and "explanations": told apart by no more than how they end."""
    return a == b or len(a) > 3 and a[:4] == b[:4]


class Prefs(NamedTuple):
    """Those that are switched on, for one request."""
    soft: tuple[str, ...] = ()
    firm: tuple[str, ...] = ()
    aside: tuple[str, ...] = ()     # defaults that this request, in so many words, does without

    def once(self, text: str, unwanted: str = "") -> "Prefs":
        """For a request that says it is an exception, or of which something is not wanted (`unwanted`), without the defaults it speaks of."""
        said = _own(text) if _ONCE.search(text) else _own(unwanted)
        everything = bool(_ONCE.search(text) and _NAMED.search(text))
        aside = tuple(each for each in self.soft if everything or any(_same(a, b) for a in _own(each) for b in said))
        return Prefs(tuple(each for each in self.soft if each not in aside), self.firm, aside)

    def tell(self) -> str:
        lines = []
        if self.firm:
            lines.append(f"- Ruled out by them, and so even if this request asks for it: {'; '.join(self.firm)}. Leave that out, and if they asked for it "
                         "the `say` tells them that their own preference rules it out, and that they can change it.")
        if self.soft:
            lines.append(f"- Unless this request says otherwise, in which case it comes first: {'; '.join(self.soft)}.")
        return "\n\n" + "\n".join([HEADING, *lines]) if lines else ""

    def of(self) -> str:
        """What a modeller is told. The defaults have reached it already, in what the director wrote of the thing."""
        return f"RULED OUT BY THEM: {'; '.join(self.firm)}.\n" if self.firm else ""

    def applied(self) -> dict | None:
        """What the headset shows of them beside what is built, or None when there are none."""
        found = {name: list(kept) for name, kept in zip(self._fields, self) if kept}
        return {"op": "prefs", "act": "applied", **found} if found else None


def read(header: str | None) -> Prefs:
    """The header, one line of JSON; none, or one that cannot be made out, is none."""
    try:
        said = json.loads(header or "{}")
    except (ValueError, RecursionError):
        return Prefs()
    if not isinstance(said, dict):
        return Prefs()

    def kept(kind: str) -> tuple[str, ...]:
        given = said.get(kind)
        found = (text_of(each, LETTERS) for each in given[:MOST] if isinstance(each, str)) if isinstance(given, list) else ()
        return tuple(dict.fromkeys(text for text in found if text))

    return Prefs(kept("soft"), kept("firm"))


def named(text: str) -> bool:
    """They speak of their preferences by that name."""
    return bool(_NAMED.search(text or ""))


def asks(text: str) -> bool:
    """Whether these may be the words of someone who says what they prefer from now on, or asks about it."""
    return named(text) or bool(_ASKED.search(text or ""))


def check(raw: dict) -> dict:
    """`{"op":"prefs","act":"add|remove|change|on|off|list|clear","text":"no combat","to":"..."}`. With nothing to do it to, it lists."""
    said = str(raw.get("act") or raw.get("do") or raw.get("action") or "").strip().lower().replace(" ", "_")
    act = pick(_ALIASES.get(said, said), ACTS, "list")
    text = text_of(raw.get("text") or raw.get("name") or raw.get("id") or raw.get("preference"), LETTERS)
    to = text_of(raw.get("to") or raw.get("new"), LETTERS)
    if act in ("list", "clear"):
        return {"act": act}
    if act in ("on", "off"):
        return {"act": act, **({"text": text} if text else {})}     # with none named, it is all of them
    if not text or act == "change" and not to:
        return {"act": "list"}
    out = {"act": act, "text": text} | ({"to": to} if act == "change" else {})
    return _judged(out)


def _judged(stmt: dict) -> dict:
    """With `firm` on what is to be kept, when that rules something out."""
    kept = stmt.get("to") or stmt["text"]
    stmt.pop("firm", None)
    return {**stmt, "firm": True} if stmt["act"] in ("add", "change") and _RULES_OUT.match(kept) else stmt


def _said(kept: str, text: str) -> str:
    """As much of it as this request says, part by part."""
    heard = _own(text)

    def spoken(part: str) -> bool:
        own = _own(part)
        return bool(own) and all(any(_same(word, other) for other in heard) for word in own) and not (_RULES_OUT.match(part) and not _AGAINST.search(text))

    return ", ".join(part for part in re.split(r"\s*[,;]\s*", kept) if spoken(part))


def meant(stmt: dict, text: str) -> dict | None:
    """The statement as far as their own words of this request bear it out, or None."""
    act = stmt["act"]
    if not asks(text) or act == "clear" and not named(text):
        return None
    key = {"add": "text", "change": "to"}.get(act)
    if key is None:
        return stmt
    kept = _said(stmt[key], text)
    return _judged({**stmt, key: kept}) if kept else None
