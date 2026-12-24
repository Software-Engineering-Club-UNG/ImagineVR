"""
What the log may say of what people said and of what was written for them: nothing, unless whoever runs the server asks
for it with IMAGINE_LOG_CONTENT=on. What kind of thing it was, how long, and where it went wrong are always said.
"""

from __future__ import annotations

import re
import traceback
from pathlib import Path

from . import config

_STATUS = re.compile(r"\bHTTP \d{3}\b")
_A_KEY = re.compile(r"\bsk-[\w-]{8,}")
_LINK = re.compile(r"\b(?:https?://|file://|IVR1:)\S+", re.IGNORECASE)
_PATH = re.compile(r"(?<!\w)(?:(?:~/|[A-Za-z]:\\)\S+|/(?:Users|home|private|tmp|Volumes|var|Library|Applications|opt|System|mnt|srv|root|usr)/\S*)")
_SECRET = re.compile(r"\b(?:Bearer[ \t]+[\w+=/.-]+|sk-[\w-]+|gh[pousr]_[\w-]+|AKIA[A-Z0-9]+|[A-Za-z0-9_-]{32,}|[0-9a-f]{16}|\d{6})(?![\w-])", re.IGNORECASE | re.ASCII)


def without_keys(text: str) -> str:
    """A key that has been taken away since is not known here any more, but it looks like one."""
    for key in (config.OPENROUTER_API_KEY, config.ELEVENLABS_API_KEY, config.APP_TOKEN):
        if key:
            text = text.replace(key, "[key]")
    return _A_KEY.sub("[key]", text)


def redacted(text: str) -> str:
    """Managed logs and opted-in research omit credentials, invitations and local paths."""
    return _SECRET.sub("[redacted]", _PATH.sub("[path]", _LINK.sub("[link]", without_keys(text))))


def content(what) -> str:
    """Anything a person or a model wrote, or that quotes them."""
    text = str(what)
    return without_keys(text)[:200] if config.LOG_CONTENT else f"({len(text)} letters)"


def failure(exc: BaseException | None, *, include_content: bool = True) -> str:
    """What went wrong, and in which line of code. Its message is content: a provider may send back what it was asked."""
    if exc is None:
        return "no error"
    if include_content and config.LOG_CONTENT:
        return without_keys("".join(traceback.format_exception(exc))).strip()
    chain: list[str] = []
    while exc is not None and len(chain) < 4:
        status, frames = _STATUS.search(str(exc)), traceback.extract_tb(exc.__traceback__)
        chain.append(type(exc).__name__ + (f" ({status[0]})" if status else "") + (f" at {Path(frames[-1].filename).name}:{frames[-1].lineno}" if frames else ""))
        exc = exc.__cause__ or (None if exc.__suppress_context__ else exc.__context__)
    return ", from ".join(chain)
