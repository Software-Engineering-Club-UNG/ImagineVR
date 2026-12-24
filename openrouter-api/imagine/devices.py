"""Which headsets this Mac knows again. What is kept of one does not let in whoever reads it: docs/hosted-play.md, "Remembering and forgetting"."""

from __future__ import annotations

import datetime
import hashlib
import hmac
import json
import logging
import re
from collections.abc import Callable
from pathlib import Path

from .identity import folder, write

log = logging.getLogger("imagine.hosted")

MOST = 16
LABEL = re.compile(r"[23456789ABCDEFGHJKMNPQRSTVWXYZ]{4}")      # nothing that could be taken for something else
_DAY = r"\d{4}-\d\d-\d\d"
_FORM = {"device": re.compile(r"[0-9a-f]{16}"), "label": LABEL, "paired": re.compile(_DAY), "seen": re.compile(_DAY), "secret": re.compile(r"[0-9a-f]{64}")}


def digest(secret: str) -> str:
    return hashlib.sha256(secret.encode("utf-8", "surrogatepass")).hexdigest()


def _today() -> str:
    return datetime.date.today().isoformat()


class Devices:
    """The one that was seen last is last. An OSError means that it could not be written down; it holds until the service ends all the same."""

    def __init__(self, data: Path, anew: bool = False, today: Callable[[], str] = _today):
        """`anew`: this Mac is another one to every headset, so there is none that knows it."""
        self._path, self._today = folder(data) / "devices.json", today
        self._known = [] if anew else self._read()
        if anew and self._path.exists():
            self._write()

    def _read(self) -> list[dict]:
        try:
            known = json.loads(self._path.read_bytes())["devices"]
            if all(set(one) == set(_FORM) and all(isinstance(one[name], str) and form.fullmatch(one[name]) for name, form in _FORM.items()) for one in known):
                return known[-MOST:]
        except FileNotFoundError:
            return []
        except (OSError, ValueError, KeyError, TypeError):
            pass
        log.warning("the list of remembered headsets cannot be read, and is begun anew")
        return []

    def _write(self) -> None:
        write(self._path, json.dumps({"v": 1, "devices": self._known}, indent=1).encode())

    def _find(self, device: str) -> dict | None:
        return next((one for one in self._known if one["device"] == device), None)

    def label(self, device: str, secret: str) -> str | None:
        """What it is called, if it is one of these."""
        one = self._find(device)
        return one["label"] if one is not None and hmac.compare_digest(one["secret"], digest(secret)) else None

    def seen(self, device: str) -> None:
        one = self._find(device)
        if one is not None and (one["seen"] != self._today() or self._known[-1] is not one):
            one["seen"] = self._today()
            self._known.remove(one)
            self._known.append(one)
            self._write()

    def remember(self, device: str, label: str, secret: str) -> None:
        """`secret`: its digest."""
        if self._find(device) is None:
            self._known = [*self._known, {"device": device, "label": label, "paired": self._today(), "seen": self._today(), "secret": secret}][-MOST:]
        self._write()           # also when it is there already: it may not have been possible the first time

    def forget(self, device: str) -> bool:
        one = self._find(device)
        if one is None:
            return False
        self._known.remove(one)
        self._write()
        return True

    def all(self) -> list[dict]:
        return [{name: one[name] for name in ("device", "label", "paired", "seen")} for one in reversed(self._known)]
