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


def without_keys(text: str) -> str:
    """A key that has been taken away since is not known here any more, but it looks like one."""
    for key in (config.OPENROUTER_API_KEY, config.ELEVENLABS_API_KEY, config.APP_TOKEN):
        if key:
            text = text.replace(key, "[key]")
    return _A_KEY.sub("[key]", text)


def content(what) -> str:
    """Anything a person or a model wrote, or that quotes them."""
    text = str(what)
    return without_keys(text)[:200] if config.LOG_CONTENT else f"({len(text)} letters)"


def failure(exc: BaseException | None) -> str:
    """What went wrong, and in which line of code. Its message is content: a provider may send back what it was asked."""
    if exc is None:
        return "no error"
    if config.LOG_CONTENT:
        return without_keys("".join(traceback.format_exception(exc))).strip()
    chain: list[str] = []
    while exc is not None and len(chain) < 4:
        status, frames = _STATUS.search(str(exc)), traceback.extract_tb(exc.__traceback__)
        chain.append(type(exc).__name__ + (f" ({status[0]})" if status else "") + (f" at {Path(frames[-1].filename).name}:{frames[-1].lineno}" if frames else ""))
        exc = exc.__cause__ or (None if exc.__suppress_context__ else exc.__context__)
    return ", from ".join(chain)
