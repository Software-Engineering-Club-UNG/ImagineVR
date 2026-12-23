"""How much one request is worth: a quick sketch, more detail on what stands already, or what this server does by itself.

A sketch is one call: the ground, the big pieces and all of the game, and nothing for show. Nobody models, dresses or paints.
More detail is added to what stands: the modellers and the detail pass go to work on it, and nothing of it is taken away, put
down again or begun anew (policy.py), so what they moved stays where it is and the score goes on.

It is read from their words with no model call, or said with the request (`X-Quality: sketch`). It is of this request and no
other, and it never asks for more than the operator allows: `IMAGINE_DEPTH` is what a request gets by itself and the most any
can get. What is not plainly one of the two is neither: "a sketch of a horse on the wall" is a picture.
"""

from __future__ import annotations

import re
from typing import NamedTuple

from . import brief, config

SKETCH, FINER = "sketch", "finer"


class Quality(NamedTuple):
    kind: str = ""          # SKETCH, FINER or, for what the server does by itself, ""
    of: str = ""            # what is to have more detail, in their words, when it is one thing and not all that stands
    takes: bool = False     # they ask in the same breath for something to be taken away

    @property
    def sketch(self) -> bool:
        return self.kind == SKETCH

    @property
    def finer(self) -> bool:
        return self.kind == FINER

    @property
    def depth(self) -> int:
        """What IMAGINE_DEPTH is for this request."""
        return 0 if self.sketch else config.DEPTH


_POLITE = r"(?:(?:please|ok|okay|hey|now|so|um|well|just|then|and|first|quickly|can\s+you|could\s+you|would\s+you|let['’]?s|i\s+want\s+you\s+to)\s+)*"
_START = rf"(?:^|[.!?;,]|\b(?:and|then)\b)\s*{_POLITE}"
_ROUGH = r"(?:quick|rough|fast|simple|basic|bare|crude|blocky)"
_DRAFT = r"(?:sketch|draft|layout|mock-?\s?up|block-?\s?out)"
_SKETCH = tuple(re.compile(how, re.I) for how in (
    rf"\ban?\s+(?:very\s+|really\s+)?{_ROUGH}(?:(?:\s+and\s+|\s*,\s*|\s+){_ROUGH})?\s+(?:little\s+|first\s+)?{_DRAFT}\b(?!\s+of\s+(?:(?:cold|fresh|icy|the|an?)\s+)*(?:wind|air|beer|ale|letter|story|speech|script|book|poem))",
    rf"{_START}(?:sketch\s+(?:me|us|out|up)|(?:block|rough)\s+(?:me\s+)?out|mock\s+up)\s+(?:an?|some)\s",
    r"\bjust\s+(?:the|an?)\s+(?:layout|bare\s+bones|rough\s+shapes?|basic\s+shapes?|block-?\s?out)\b",
    r"\b(?:no|without(?:\s+any)?|don['’]?t\s+(?:add|bother\s+with)(?:\s+any|\s+the)?)\s+(?:fine\s+|extra\s+)?details?\s+(?:yet|for\s+now|at\s+first)\b"))
# a sketch somebody drew, one that is there already, and one they say it is not to be
_DRAWN = re.compile(r"\b(?:draw\w*|pencil|charcoal|chalk|ink|easel|poster|framed?|picture|portrait|notebook|sketchbook|artist|comedy|hang|hanging|pinned|tattoo)\b"
                    r"|\bon\s+(?:(?:an?|the|his|her|my|your|its|their|every|each|that|this)\s+)?(?:\w+\s+)?(?:wall|paper|canvas|board|blackboard|whiteboard|page|napkin|table|desk)s?\b", re.I)
_NOT_ONE = re.compile(r"\b(?:made|built|gave|was|were|is|are|it['’]?s|that['’]?s|than|from|like|after|beyond|instead\s+of)(?:\s+(?:me|us|just|only|still))*\s*$", re.I)
_NEGATED = re.compile(r"(?:\b(?:not|never|no|without|stop|dont|cannot)\b|n['’]t\b)[^.!?;,]*$", re.I)

_THE = r"(?:the|my|our|your|this|that|these|those)"
_WHAT = rf"(?:it|this|that|them|these|those|everything|{_THE}\s+[^\W_][\w'’-]*(?:\s+[^\W_][\w'’-]*){{0,4}}?)"
_SOME = r"(?:(?:some|more|an?\s+(?:bit|little|lot)|lots|of|much|the|fine|finer|extra|further)\s+)*"
# after "detail" the sentence is over, or goes on to say where: "details about the murder" are something else
_OVER = r"(?=\s*(?:$|[.!?;,]|(?:please|now|and|then|everywhere|here|there|again|too)\b))"
_FINER = tuple(re.compile(how, re.I) for how in (
    rf"{_START}(?:add|put(?:\s+in)?|fill\s+in)\s+(?:in\s+)?{_SOME}details?(?:\s+in\b)?(?:\s+(?:to|on|onto|in)\s+(?P<what>{_WHAT}))?{_OVER}",
    rf"{_START}give\s+(?P<what>{_WHAT})\s+{_SOME}details?{_OVER}",
    rf"{_START}(?P<what>{_WHAT})\s+(?:needs?|could\s+use)\s+{_SOME}details?{_OVER}",
    rf"{_START}(?:i\s+(?:want|need)\s+)?(?:some\s+|an?\s+(?:bit|little|lot)\s+)?more\s+detail{_OVER}",       # (more "details" are to be told)
    rf"{_START}make\s+(?P<what>{_WHAT})\s+(?:an?\s+(?:bit|little|lot)\s+|much\s+|even\s+|far\s+)?(?:more|fully|properly)\s+detailed{_OVER}",
    rf"{_START}flesh\s+(?:(?P<what>{_WHAT})\s+out|out\s+(?P<other>{_WHAT})){_OVER}",
    rf"{_START}detail\s+(?P<what>{_WHAT}){_OVER}",
    rf"{_START}(?:finish|complete|refine)\s+(?P<what>{_THE}\s+(?:{_ROUGH}\s+)?{_DRAFT}){_OVER}",
    rf"{_START}turn\s+(?P<what>{_THE}\s+(?:{_ROUGH}\s+)?{_DRAFT})\s+into\s+(?:the|an?)\s+(?:real|full|finished|proper|detailed|final)\b"))
# told, and not built
_WORDS = frozenset("story plot quest rules rule conversation dialogue persona backstory instructions explanation sign note clue map name question answer".split())
_LATER = re.compile(r"\b(?:when|whenever|if|until|unless|before|after|once|while|every\s+time)\b", re.I)


def _found(patterns, text: str) -> re.Match | None:
    return next(filter(None, (how.search(text) for how in patterns)), None)


def read(text: str, world, header: str = "") -> Quality:
    """What a request asks for. More detail is only for what is there; and what they say goes before what is said with it."""
    text = brief.unquoted(text)
    standing = bool(world.things or world.structure or world.extras)
    match = _found(_FINER, text) if standing and not _LATER.search(text) else None
    if match:
        said = match.groupdict()
        what = said.get("what") or said.get("other") or ""
        about = brief.noun_of(what) if what else ""
        if about not in _WORDS:
            one = brief.ids(world, brief.Fact("one", what, about)) if what else []
            return Quality(FINER, what if one else "", brief.takes_away(text))
    match = _found(_SKETCH, text)
    if match:       # (a match may begin with the comma that ends what is before it: "no, sketch out a park")
        meant = not (_DRAWN.search(text) or _NOT_ONE.search(text[:match.start()]) or _NEGATED.search(text[:match.start() + 1]))
    else:
        meant = header.strip().lower() == SKETCH
    return Quality(SKETCH if meant else "")
