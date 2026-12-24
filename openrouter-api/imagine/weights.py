"""The weights of the speech recogniser on this machine: whether they are there and whole, and fetching them when somebody says so.

They are always the same files, and it is written here how long each is and what it adds up to, so neither a cache that was spoiled nor
whoever answers for the publisher can put others in their place. The app's own copy is in its own folder. One that another program has
fetched is used where it is and only read: nothing of anybody else's is changed, moved or deleted here.

A copy is put together beside the one in use, and takes its place when it is whole and not before. What was fetched stays when the
line breaks, and the next time goes on from there; it goes when somebody calls it off, or when the disk is full.
"""

from __future__ import annotations

import asyncio
import contextlib
import errno
import hashlib
import logging
import os
import shutil
from pathlib import Path

import httpx

from . import private

log = logging.getLogger("imagine.weights")

REPOSITORY, REVISION = "Systran/faster-whisper-base.en", "3d3d5dee26484f91867d81cb899cfcf72b96be6c"      # MIT licence
SOURCE = f"https://huggingface.co/{REPOSITORY}/resolve/{REVISION}/"
# each file of it, how many bytes it has and its SHA-256
FILES = {
    "config.json": (2227, "f3bc3821e9fc76a27bae538e11ae5b677dcdd352b4600429ce7951d398569aeb"),
    "tokenizer.json": (2_128_466, "929c5252409436dce1b38a75d1abbcb5e132d170d8e324e4e04ed915fa2d22df"),
    "vocabulary.txt": (422_309, "ff77588746d3a2595d32ab5b69ffd7b95ce2441ac57533cb66fc3eb575a115cf"),
    "model.bin": (145_216_508, "2a166925539a16005f14ff328359f9b9adb9dc4fb631bb3b227526862e93e2ef"),
}
SPARE = 50_000_000          # what has to be left on the disk beside them
PAUSES = (1.0, 3.0, 9.0)    # before it is tried again by itself when the line breaks: it costs nobody anything


class NotFetched(Exception):
    """`code`: `no_space`, `cannot_write`, `no_network`, `source_down`, or `damaged_download`."""

    def __init__(self, code: str):
        super().__init__(code)
        self.code = code


# ---------------------------------------------------------------------------- what is there

def own(data: Path) -> Path:
    """Where the app's own are."""
    return data / "speech" / f"base.en-{REVISION[:12]}"


def shared() -> Path:
    """Where the tools of Hugging Face keep them, if anything on this machine has used them."""
    home = Path(os.environ.get("HF_HOME") or Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "huggingface")
    return Path(os.environ.get("HF_HUB_CACHE") or home / "hub") / ("models--" + REPOSITORY.replace("/", "--")) / "snapshots" / REVISION


def _sum(path: Path) -> str:
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def look(folder: Path) -> str:
    """`missing`, `damaged` (or only half there) or `whole`. All of it is read, which takes a part of a second."""
    if not folder.is_dir():
        return "missing"
    try:
        good = all((folder / name).stat().st_size == size for name, (size, _) in FILES.items()) and all(_sum(folder / name) == known for name, (_, known) in FILES.items())
    except OSError:
        good = False
    return "whole" if good else "damaged"


def find(data: Path) -> tuple[Path | None, str]:
    """A whole copy, the app's own before anybody else's, and where it was found; or None and `missing` or `damaged`."""
    seen = []
    for where, folder in (("app", own(data)), ("shared", shared())):
        seen.append(look(folder))
        if seen[-1] == "whole":
            return folder, where
    return None, "damaged" if "damaged" in seen else "missing"


# ---------------------------------------------------------------------------- fetching them

def size() -> int:
    return sum(size for size, _ in FILES.values())


def _staging(data: Path) -> Path:
    return data / "speech" / "coming"


def kept(data: Path) -> int:
    """How many bytes are there of a copy that is not finished."""
    total = 0
    for name, (size, _) in FILES.items():
        try:
            total += min((_staging(data) / name).stat().st_size, size)
        except OSError:
            continue
    return total


def free(data: Path) -> int:
    return shutil.disk_usage(data).free


def lacking(data: Path) -> int:
    """How many bytes the disk is short of what is still to come."""
    return max(size() - kept(data) + SPARE - free(data), 0)


def drop(data: Path) -> None:
    """Whatever there is of a copy that is not finished."""
    shutil.rmtree(_staging(data), ignore_errors=True)


async def fetch(data: Path) -> Path:
    """A whole copy beside the one in use, for `install` to put in its place; or NotFetched. How far it is, `kept` says."""
    folder = _staging(data)
    try:
        folder.mkdir(parents=True, exist_ok=True)
        async with httpx.AsyncClient(timeout=httpx.Timeout(30.0, connect=10.0), follow_redirects=True) as client:
            for name in FILES:
                await _file(client, folder / name)
        if await asyncio.to_thread(look, folder) != "whole":
            drop(data)
            raise NotFetched("damaged_download")
        return folder
    except OSError as exc:
        if exc.errno not in (errno.ENOSPC, errno.EDQUOT):
            raise NotFetched("cannot_write") from exc
        drop(data)      # the room is wanted for something else
        raise NotFetched("no_space") from exc


async def _file(client: httpx.AsyncClient, path: Path) -> None:
    size, _ = FILES[path.name]
    for pause in (*PAUSES, None):
        try:
            return await _rest(client, path, size)
        except httpx.HTTPError as exc:
            log.warning("%s broke off at %d of %d: %s", path.name, path.stat().st_size if path.exists() else 0, size, private.failure(exc))
            code = "no_network" if isinstance(exc, (httpx.ConnectError, httpx.ConnectTimeout)) else "source_down"
        if pause is None:
            raise NotFetched(code)
        await asyncio.sleep(pause)


async def _rest(client: httpx.AsyncClient, path: Path, size: int) -> None:
    """What is still missing of one file."""
    have = path.stat().st_size if path.exists() else 0
    if have > size:
        path.unlink()
        have = 0
    if have == size:
        return
    async with client.stream("GET", SOURCE + path.name, headers={"Accept-Encoding": "identity", **({"Range": f"bytes={have}-"} if have else {})}) as response:
        response.raise_for_status()
        goes_on = response.status_code == 206 and response.headers.get("content-range", "").startswith(f"bytes {have}-")
        have = have if goes_on else 0       # it sends the whole file, whatever it was asked for
        with path.open("ab" if goes_on else "wb") as file:
            async for chunk in response.aiter_bytes():      # as it comes: blocks of a size would be lost with the line when they are not full
                have += len(chunk)
                if have > size:
                    raise httpx.RemoteProtocolError("it sends more than there is")
                file.write(chunk)
                file.flush()
    if have < size:
        raise httpx.RemoteProtocolError("it sent less than there is")


def install(data: Path) -> Path:
    """What was fetched is the app's own copy from now on."""
    place = own(data)
    old = place.with_name(place.name + ".old")
    moved_old = False
    try:
        shutil.rmtree(old, ignore_errors=True)
        if place.exists():
            place.replace(old)
            moved_old = True
        _staging(data).replace(place)
    except OSError as exc:
        if moved_old and not place.exists() and old.exists():
            with contextlib.suppress(OSError):
                old.replace(place)
        raise NotFetched("no_space" if exc.errno in (errno.ENOSPC, errno.EDQUOT) else "cannot_write") from exc
    shutil.rmtree(old, ignore_errors=True)
    return place
