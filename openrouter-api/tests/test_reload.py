"""The catalog, the prompts and the worked examples are read again when their files change, all of them together or not at all (#233)."""

import asyncio
import json
import logging
import os
import shutil
import threading
from types import SimpleNamespace

import httpx
import pytest

from imagine import config, main
from imagine.playbook import Playbook
from imagine.prompts import Prompts


def write(path, text, at):
    """Writes a file and says when it was written: what changed is not told from which is newest."""
    path.write_bytes(text if isinstance(text, bytes) else text.encode("utf-8"))
    os.utime(path, (at, at))


@pytest.fixture
def files(monkeypatch, tmp_path):
    """A set of its own, in a folder that can be broken at will, read once as a server starting reads it."""
    catalog, prompt, sections, book = tmp_path / "catalog.json", tmp_path / "prompt.md", tmp_path / "prompts", tmp_path / "playbook"
    shutil.copy(config.CATALOG_PATH, catalog)
    shutil.copy(config.PROMPT_PATH, prompt)
    shutil.copytree(config.PROMPTS_DIR, sections)
    book.mkdir()

    def example(name, at=2000):
        write(book / f"{name}.ndjson", json.dumps({"playbook": name, "ask": name, "tags": [name]}) + '\n{"op":"say","text":"Done."}\n', at)

    def version(name, at=3000):
        data = json.loads(config.CATALOG_PATH.read_text(encoding="utf-8"))
        write(catalog, json.dumps({**data, "catalog_version": name}), at)

    example("older", 1000)
    example("newer")
    for name, value in (("CATALOG_PATH", catalog), ("PROMPT_PATH", prompt), ("PROMPTS_DIR", sections), ("APP_TOKEN", "")):
        monkeypatch.setattr(config, name, value)
    monkeypatch.setattr(config, "playbook_path", lambda: book)
    monkeypatch.setattr(main.state, "seen", None, raising=False)
    monkeypatch.setattr(main.state, "files", None, raising=False)
    main.load_files(force=True)
    return SimpleNamespace(catalog=catalog, prompt=prompt, sections=sections, book=book, example=example, version=version)


def titles(found):
    return [e.title for e in found.playbook.examples]


def complaints(caplog):
    return [r.getMessage() for r in caplog.records if r.name == "imagine" and r.levelno >= logging.ERROR]


def test_nothing_is_read_again_while_nothing_has_changed(files):
    assert main.load_files() is main.load_files()


def test_an_example_taken_away_is_gone_though_it_was_not_the_newest(files):
    assert titles(main.load_files()) == ["newer", "older"]
    (files.book / "older.ndjson").unlink()
    assert titles(main.load_files()) == ["newer"]


@pytest.mark.parametrize("replaced", ["section", "catalog"])
def test_a_file_replaced_by_one_written_longer_ago_is_read(files, replaced):
    before = main.load_files()
    if replaced == "section":
        write(files.sections / "npc.md", "You are somebody else.", 500)
        assert main.load_files().prompts.npc() == "You are somebody else.\n"
    else:
        files.version("older-build", at=500)
        assert main.load_files().catalog.version == "older-build"
    assert main.load_files() is not before


def not_text(files):
    write(files.sections / "ride.md", b"\xff\xfe\x00 half a file", 4000)


def empty_section(files):
    write(files.sections / "core.md", "", 4000)


def no_core(files):
    (files.sections / "core.md").unlink()


def half_an_example(files):
    write(files.book / "newer.ndjson", b'{"playbook":"\xff', 4000)


def half_a_catalog(files):
    write(files.catalog, '{"catalog_version": "half", "assets": [', 4000)


def nothing_in_the_catalog(files):
    write(files.catalog, "{}", 4000)


def no_catalog(files):
    files.catalog.unlink()


BROKEN = [(not_text, "ride.md"), (empty_section, "core.md"), (no_core, "core.md"), (half_an_example, "newer.ndjson"),
          (half_a_catalog, "catalog.json"), (nothing_in_the_catalog, "catalog.json"), (no_catalog, "catalog.json")]


@pytest.mark.parametrize("breaks, named", BROKEN, ids=[b.__name__ for b, _ in BROKEN])
def test_a_set_that_cannot_be_read_whole_leaves_the_last_one_and_is_said_once(files, caplog, breaks, named):
    before = main.load_files()
    # other things changed with it, and none of them is taken on its own
    files.version("half-deployed")
    files.example("third")
    breaks(files)
    for _ in range(3):
        assert main.load_files() is before
    assert len(complaints(caplog)) == 1 and named in complaints(caplog)[0]
    assert before.catalog.version != "half-deployed" and titles(before) == ["newer", "older"]

    write(files.book / "older.ndjson", b"\xff", 5000)      # broken some other way: that is news
    assert main.load_files() is before and main.load_files() is before
    assert len(complaints(caplog)) == 2


def test_putting_the_file_right_is_seen(files):
    good = (files.sections / "ride.md").read_bytes()
    not_text(files)
    before = main.load_files()
    write(files.sections / "ride.md", good, 4000)     # even to the second it was broken in
    assert main.load_files() is not before


def test_a_file_that_may_not_be_read_is_waited_out(files, caplog):
    if os.geteuid() == 0:
        pytest.skip("nothing is kept from root")
    before = main.load_files()
    files.version("next")
    (files.sections / "ride.md").chmod(0)
    assert main.load_files() is before and main.load_files() is before
    assert len(complaints(caplog)) == 1 and "ride.md" in complaints(caplog)[0]
    (files.sections / "ride.md").chmod(0o644)      # which changes neither its size nor when it was written
    assert main.load_files().catalog.version == "next"


@pytest.mark.parametrize("force", [True, False])
def test_with_no_set_to_go_on_with_a_broken_one_is_an_error_every_time(files, monkeypatch, force):
    monkeypatch.setattr(main.state, "seen", None)
    not_text(files)
    for _ in range(2):
        with pytest.raises(ValueError, match="ride.md"):
            main.load_files(force=force)


def test_a_set_that_changes_while_it_is_read_is_not_used(files, monkeypatch, caplog):
    before, load = main.load_files(), Playbook.load
    files.version("first")

    def deployed_meanwhile(folder):
        found = load(folder)
        files.version("second")
        return found

    monkeypatch.setattr(Playbook, "load", deployed_meanwhile)
    assert main.load_files() is before and not complaints(caplog)
    monkeypatch.setattr(Playbook, "load", load)
    assert main.load_files().catalog.version == "second"


class Door:
    """A lock that says when a second has come to it."""

    def __init__(self):
        self.lock, self.arrived, self.both = threading.Lock(), [], threading.Event()

    def __enter__(self):
        self.arrived.append(None)
        if len(self.arrived) == 2:
            self.both.set()
        self.lock.acquire()

    def __exit__(self, *args):
        self.lock.release()


def test_two_who_find_it_changed_at_once_have_it_read_once_and_nothing_else_waits(files, monkeypatch):
    door, reads, load = Door(), [], Prompts.load
    monkeypatch.setattr(main, "_reading", door)
    release = threading.Event()

    def slow(*args):
        reads.append(None)
        assert release.wait(5)
        return load(*args)

    monkeypatch.setattr(Prompts, "load", slow)
    files.version("next")

    async def go():
        both = asyncio.gather(main.current_files(), main.current_files())
        assert await asyncio.to_thread(door.both.wait, 5), "and the loop went on while it was being read"
        release.set()
        return await both

    first, second = asyncio.run(go())
    assert first is second and first.catalog.version == "next" and len(reads) == 1


def test_a_turn_keeps_the_whole_set_it_began_with(files, monkeypatch):
    seen = {}

    async def go():
        held, release = asyncio.Event(), asyncio.Event()

        async def turn(session, catalog, prompts, *, text, playbook, **_):
            if text == "first":
                held.set()
                await release.wait()
            seen[text] = (catalog.version, prompts.npc(), [e.title for e in playbook.examples])
            yield {"op": "done"}

        monkeypatch.setattr(main, "run_turn", turn)
        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=main.app), base_url="http://test") as client:
            def ask(text):
                return client.post("/v1/turn", headers={"X-Session-Id": text}, json={"text": text})

            first = asyncio.create_task(ask("first"))
            await held.wait()
            files.version("next")
            write(files.sections / "npc.md", "You are somebody else.", 500)
            (files.book / "older.ndjson").unlink()
            await ask("second")
            release.set()
            await first

    old = main.load_files()
    asyncio.run(go())
    assert seen["first"] == (old.catalog.version, old.prompts.npc(), ["newer", "older"])
    assert seen["second"] == ("next", "You are somebody else.\n", ["newer"])
