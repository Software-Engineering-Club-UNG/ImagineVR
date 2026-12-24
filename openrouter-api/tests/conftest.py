"""A test that reads a file the backend workflow does not watch fails, or a change to that file alone would go untested.

This sees what the tests' own process opens. What a script they run opens is listed in test_workflow_paths.py.
"""

import os
import subprocess
import sys

import httpx
import pytest

from imagine import gen, llm, offered, provider, settings, spending, stt, tts
from workflow_paths import ROOT, WORKFLOW, filters, watched

# only what is committed: a virtual environment or a cache may well lie inside the repository
TRACKED = set(subprocess.run(["git", "-C", str(ROOT), "ls-files"], capture_output=True, text=True).stdout.splitlines())
PATTERNS = filters()["push"]
PREFIX = str(ROOT) + os.sep


def _opened(event: str, args: tuple) -> None:
    if event != "open" or not isinstance(args[0], (str, bytes, os.PathLike)) or set(args[1] or "") & set("wax"):
        return
    path = os.path.abspath(os.fsdecode(args[0]))
    if path.startswith(PREFIX):
        name = path[len(PREFIX):].replace(os.sep, "/")
        if name in TRACKED and not watched(name, PATTERNS):
            raise AssertionError(f"a server test reads {name}, which {WORKFLOW} does not watch: add it to both `paths` lists")


sys.addaudithook(_opened)


@pytest.fixture(autouse=True)
def nothing_known():
    """What one test found out about its provider, chose or spent is nothing to the next."""
    provider.known.forget()
    settings.forget()
    offered.forget()
    spending.purse.empty()


@pytest.fixture
def nothing_paid(monkeypatch):
    """Whoever asks a model, or for a voice, a picture or a transcript, fails the test: also on a server that has the keys for all of them."""
    asked = []

    def refuse(what):
        def ask(*_args, **_kwargs):
            asked.append(what)
            raise AssertionError(f"this costs nothing, and it asked for {what}")
        return ask

    monkeypatch.setattr(httpx.AsyncClient, "send", refuse("something over the network"))
    for module, name in ((llm, "client"), (llm, "stream_lines"), (gen, "start"), (gen, "concept"), (tts, "start"), (stt, "transcribe")):
        monkeypatch.setattr(module, name, refuse(f"{module.__name__}.{name}"))
    yield
    assert asked == []      # nor may it be caught on the way
