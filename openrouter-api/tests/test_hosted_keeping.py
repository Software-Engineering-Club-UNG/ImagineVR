"""
Saves over real connections (#283 #284 #300): a headset with a disk of its own, a Mac, and whoever comes next. What becomes of one save, step by
step, is in test_hosted_saves.py. By the spare: IMAGINE_TEST_SPARE=1.
"""

import asyncio
import contextlib
import hashlib
import json
import threading
from pathlib import Path

import pytest

from headset import HELLO, Disk, Upload, Wearer, asks, says
from hosting import Mac, plays, settles
from imagine import hosted, keeping
from macworld import World

A, B, C, D = "a" * 16, "b" * 16, "c" * 16, "d" * 16
CASTLE = {1007: {"at": [1, 0, 2]}, 1008: {"at": [1, 1, 2]}}
HOUSE = World(1, 9, {2001: {"at": [5, 0, 5]}}).snapshot()
SAVES = (*HELLO["caps"], keeping.CAPABILITY)
PAGE = Path(__file__).resolve().parents[2] / "docs" / "hosted-play.md"


def what(data: bytes) -> list:
    """What is in a save, whatever its things are called."""
    return sorted(json.dumps({key: value for key, value in thing.items() if key not in ("i", "held")}, sort_keys=True) for line in data.splitlines()[1:] for thing in json.loads(line)["list"])


class Play:
    """One wearer with a disk, and the Mac's world."""

    def __init__(self, mac: Mac, disk: Disk, device: str = "A"):
        self.mac, self.disk, self.device = mac, disk, device
        self.app = None
        mac.caps = SAVES

    @property
    def port(self) -> int:
        return self.mac.hosting.headset_door.port

    @property
    def status(self) -> dict:
        return self.mac.hosting.keeping.status()

    async def sits(self) -> Wearer:
        """In the lobby; or back, and not yet in the world."""
        self.wearer = await self.mac.wearer(self.device, getattr(self, "wearer", None))
        self.disk.seated(self.wearer, self.port)
        return self.wearer

    async def enters(self) -> None:
        await asyncio.gather(self.app.stands(), self.wearer.enters())
        await settles(lambda: self.mac.room.state == "active")
        self.disk.back()
        await self.disk.does()

    async def begins(self, world: World | None = None):
        self.app = self.app or await self.mac.app(world or World(1, 5, CASTLE))
        await self.sits()
        await self.enters()
        return self

    async def lost(self) -> None:
        await self.disk.lost()
        await settles(lambda: self.mac.room.conn is None)

    async def returns(self) -> None:
        """Back in the world, as whoever they are by now."""
        await self.sits()
        await self.enters()

    async def moves(self, i: int, *at) -> None:
        """Something changes in the world."""
        world = self.app.world
        world.things[i]["at"] = list(at)
        world.commit([{"c": "set", "i": i, "at": list(at)}])
        await self.app.send_commits()
        self.app.has = world.rev
        await settles(lambda: (self.mac.room.g, self.mac.room.rev) == (world.g, world.rev))

    async def puts(self, id: str | None = None) -> tuple[str, bytes]:
        """The world is asked to be put down, and is."""
        said = await self.app.hears("save")
        assert id in (None, said["id"])
        return said["id"], await self.app.puts_down(said["id"])

    async def saves(self, name: str, id: str, over: bool = False) -> bytes:
        """From first to last."""
        await self.disk.saves(name, id, over)
        _, data = await self.puts(id)
        while (said := await self.disk.hears("safe"))["id"] != id:
            pass
        assert said["code"] is None
        return data


def saved(tmp_path, test, files: dict | None = None, **how) -> None:
    async def run(mac):
        await test(Play(mac, Disk(files)))
    plays(tmp_path, run, **how)


# ---------------------------------------------------------------------------- there and back

def test_a_castle_is_taken_home_and_brought_back(tmp_path):
    async def test(it):
        await it.begins()
        assert it.status["state"] == "none"
        await it.moves(1007, 4, 0, 4)
        assert it.status == {"state": "unsaved", "g": None, "rev": None, "ago_ms": None, "code": None}
        await it.disk.saves("castle", A)
        said = await it.app.hears("save")
        assert {key: said[key] for key in said if key not in ("e", "n")} == {"k": "save", "id": A, "g": 1}
        assert it.status["state"] == "pending" and it.disk.shelf.files == {}
        down = await it.app.puts_down(A)
        safe = await it.disk.hears("safe")
        assert {key: safe[key] for key in safe if key not in ("e", "n")} == {"k": "safe", "id": A, "code": None, "message": None, "g": 1, "rev": 6}
        assert it.disk.read("castle") == down and it.disk.shelf.shows == [["castle", "saved"]]
        assert set(it.disk.said[A]) == {"k", "e", "n", "id", "g", "rev", "tick", "snapshot", "begun", "bytes", "sha256"}
        assert (await it.app.hears("safe")).items() >= {"id": A, "code": None, "g": 1, "rev": 6}.items()
        assert it.status == {"state": "saved", "g": 1, "rev": 6, "ago_ms": 0, "code": None}
        assert (await asks(it.port, "GET", f"/v1/hosted/snapshot/{it.disk.said[A]['snapshot']}", it.wearer.passes))[0] == 404 and it.mac.hosting.keeping._all[A].snapshot is None       # it is let go of
        await it.wearer.say("leave")
        assert (await it.disk.hears("bye")).items() >= {"code": "left", "safe": {"g": 1, "rev": 6}, "last": {"g": 1, "rev": 6}, "unsaved": False}.items()

        while it.app.world.g == 1:
            await it.app.hears("room")                      # it empties its world by that
        await settles(lambda: it.mac.room.g == 2)
        del it.wearer
        await it.sits()                                     # another day, and before they are in any world
        await it.disk.brings("castle", B)
        load = await it.app.hears("load")
        assert {key: load[key] for key in load if key not in ("e", "n")} == {"k": "load", "id": B, "bytes": len(it.disk.packed("castle")), "sha256": hashlib.sha256(it.disk.packed("castle")).hexdigest(), "request": None}
        await it.app.loads(load)
        assert (await it.disk.hears("safe")).items() >= {"id": B, "code": None, "g": 3, "rev": 0}.items()
        assert it.status["state"] == "saved" and it.disk.shelf.point.items() >= {"file": "castle", "g": 3, "rev": 0}.items()
        await it.enters()
        assert it.wearer.replica.g == 3 and what(await it.saves("again", C)) == what(down) and it.disk.read("castle") == down
    saved(tmp_path, test)


def test_the_world_saves_by_itself(tmp_path):
    """And what is only begun is kept beside it."""
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        whole = await it.app.puts_down(C)
        await it.disk.hears("safe")
        assert it.disk.shelf.files.keys() == {"back"} and it.disk.read("back") == whole and it.disk.shelf.shows == [] and it.status.items() >= {"state": "saved", "rev": 6}.items()
        assert (await it.app.hears("safe")).items() >= {"id": C, "code": None}.items()
        await it.moves(1007, 5, 0, 5)
        half = await it.app.puts_down(D, begun=True)
        await it.disk.hears("safe")
        assert it.disk.read("back") == whole and it.disk.read("back (unfinished)") == half and it.disk.shelf.point.items() >= {"file": "back", "rev": 6}.items()
        assert it.status.items() >= {"state": "unsaved", "rev": 6}.items()
    saved(tmp_path, test)


def test_the_last_word_about_castle_a_comes_when_b_is_played(tmp_path):
    """#300's own case. Then both are started again."""
    async def test(it):
        disk = it.disk
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        disk.holds = True
        await disk.saves("A", A)
        _, castle = await it.puts(A)
        await disk.hears("saving")
        [word] = disk.held
        assert disk.read("A") == castle and it.status["state"] == "pending"                 # all of it was sent, and is on the disk; and nobody knows
        disk.holds = False
        await disk.brings("B", B)
        await it.app.loads(await it.app.hears("load"))
        await disk.hears("safe")
        disk.shelf.does.clear()
        await asyncio.gather(it.app.stands(), it.wearer.enters())
        await it.moves(2001, 6, 0, 6)
        house = await it.saves("B", C, over=True)
        await it.moves(2001, 7, 0, 7)
        it.mac.clock.by(0.2)
        before = it.status
        assert before == {"state": "unsaved", "g": 2, "rev": 1, "ago_ms": 200, "code": None}
        point = disk.shelf.point
        for _ in range(2):
            await it.wearer.say("saved", **word)
            assert (await disk.hears("safe")).items() >= {"id": A, "code": None, "g": 2, "rev": 1}.items()
            assert it.status == before and disk.shelf.point == point and point.items() >= {"file": "B", "g": 2, "rev": 1}.items()

        again = Disk()                                      # the headset's app is started again
        again.data, again.shelf.files, again.shelf.point = disk.data, disk.shelf.files, disk.shelf.point
        assert again.read("A") == castle and again.read("B") == house and what(house) != what(castle) and disk.written == [A, C]
        async with another(tmp_path) as mac:                # and so is the Mac
            its = Play(mac, again)
            await its.begins(World(1, 0, {}))
            await its.wearer.say("saved", **word)
            assert (await again.hears("safe")).items() >= {"id": A, "code": "unknown", "g": None, "rev": None}.items()
            assert its.status["state"] == "none" and again.shelf.point == point and again.read("A") == castle
    saved(tmp_path, test, {"B": HOUSE})


@contextlib.asynccontextmanager
async def another(tmp_path):
    """The service, started again on the same Mac."""
    mac = Mac(tmp_path)
    mac.hosting.instance = "2" * 16
    await mac.open()
    try:
        yield mac
    finally:
        await mac.close()


def test_the_mac_goes_down_between_the_write_and_the_word(tmp_path):
    async def test(it):
        disk = it.disk
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        disk.holds = True
        await disk.saves("castle", A)
        _, castle = await it.puts(A)
        await disk.hears("saving")
        await it.lost()                                     # that one is never heard of again
        disk.holds = False
        async with another(tmp_path) as mac:
            its = Play(mac, disk)
            await its.begins(World(1, 0, {}))
            assert disk.read("castle") == castle and disk.shelf.point.items() >= {"file": "castle", "g": 1, "rev": 6}.items() and disk.shelf.shows == [["castle", "saved"]]
            assert len(disk.held) == 1 and disk.told == []                              # nor is anything said of it to the new one
            assert its.status["state"] == "none"
    saved(tmp_path, test)


# ---------------------------------------------------------------------------- "When the line breaks", row by row

LATER = pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])


async def comes_back(it, later: bool) -> None:
    await it.lost()
    assert it.status["state"] in ("interrupted", "unsaved", "saved")
    if later:
        it.mac.passes(61)
        assert it.mac.room.participant is None
    await it.returns()


@LATER
def test_before_the_service_has_heard_of_it(tmp_path, later):
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        it.disk.shelf.saves("castle", A)
        it.disk.shelf.does.clear()                          # it never left
        await comes_back(it, later)
        if later:
            assert it.disk.shelf.shows == [["castle", "not_saved"]] and it.status["state"] == "none"
            return
        _, castle = await it.puts(A)
        await it.disk.hears("safe")
        assert it.disk.read("castle") == castle and it.status["state"] == "saved"
    saved(tmp_path, test, {"house": HOUSE})


@LATER
def test_before_the_world_has_put_it_down(tmp_path, later):
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        await it.disk.saves("castle", A)
        await it.app.hears("save")
        await it.lost()
        assert it.status["state"] == "interrupted"
        castle = await it.app.puts_down(A)
        await settles(lambda: it.mac.hosting.keeping._all[A].snapshot)
        if later:
            it.mac.passes(61)
        await it.returns()
        if later:
            assert it.disk.shelf.shows == [["castle", "not_saved"]] and it.disk.shelf.files == {} and it.mac.hosting.keeping._all == {}
            return
        await it.disk.hears("safe")
        assert it.disk.read("castle") == castle and it.disk.written == [A] and it.status["state"] == "saved"
    saved(tmp_path, test)


@LATER
def test_when_a_part_of_it_is_on_the_headset(tmp_path, later):
    async def test(it):
        disk = it.disk
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        first = await it.saves("castle", A)
        await it.moves(1007, 5, 0, 5)
        await disk.saves("castle", B, over=True)
        _, second = await it.puts(B)
        said = await it.wearer.hears("saving")
        disk.shelf.saving(said)
        disk.shelf.does.clear()
        async with Upload(it.port, "GET", f"/v1/hosted/snapshot/{said['snapshot']}", it.wearer.passes) as line:
            assert (await asyncio.wait_for(line.reader.readexactly(60), 5)).startswith(b"HTTP/1.1 200")
        await it.lost()
        assert it.status.items() >= {"state": "interrupted", "g": 1, "rev": 6}.items() and disk.read("castle") == first
        if later:
            it.mac.passes(61)
        await it.returns()
        if later:
            assert disk.shelf.shows[-1] == ["castle", "not_saved"] and disk.read("castle") == first and disk.written == [A]
            assert disk.shelf.point.items() >= {"file": "castle", "g": 1, "rev": 6}.items()
            return
        await disk.hears("safe")
        assert disk.read("castle") == second and disk.written == [A, B] and it.status.items() >= {"state": "saved", "rev": 7}.items()
    saved(tmp_path, test)


@LATER
@pytest.mark.parametrize("heard", [False, True], ids=["and the service does not know", "and the headset does not know that it knows"])
def test_when_it_is_on_the_disk(tmp_path, later, heard):
    async def test(it):
        disk = it.disk
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        disk.holds = True
        await disk.saves("castle", A)
        _, castle = await it.puts(A)
        await disk.hears("saving")
        disk.holds = False
        if heard:
            await it.wearer.say("saved", **disk.held[-1])
            await settles(lambda: it.status["state"] == "saved")
            it.mac.clock.by(0.2)
        await it.lost()
        assert it.status["state"] == ("saved" if heard else "interrupted")
        if later:
            it.mac.passes(61)
        await it.returns()
        if later:
            assert disk.told == [] and it.status["state"] == "none"
        else:
            await disk.hears("safe")
            assert it.status.items() >= {"state": "saved", "ago_ms": 200 if heard else 0}.items()
        assert disk.read("castle") == castle and disk.written == [A] and disk.shelf.shows == [["castle", "saved"]] and disk.shelf.point.items() >= {"file": "castle", "rev": 6}.items()
    saved(tmp_path, test)


@LATER
def test_while_a_world_is_brought(tmp_path, later):
    async def test(it):
        await it.begins()
        await it.disk.brings("house", A)
        load = await it.app.hears("load")
        await it.lost()
        await it.app.loads(load)
        await settles(lambda: it.mac.room.g == 2)
        if later:
            it.mac.passes(61)
        await it.returns()
        if later:
            assert it.disk.shelf.shows == [["house", "not_loaded"]] and it.status["state"] == "none"
        else:
            assert it.disk.shelf.shows == [["house", "loaded"]] and it.wearer.replica.g == 2 and it.disk.shelf.point.items() >= {"file": "house", "g": 2, "rev": 0}.items()
            assert "load" not in [said["k"] for said in it.app.told[it.app.told.index(load) + 1:]]
        assert it.disk.read("house") == HOUSE
    saved(tmp_path, test, {"house": HOUSE})


def test_the_world_was_away_for_a_moment(tmp_path):
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        await it.disk.saves("castle", A)
        await it.app.hears("save")
        await it.app.line.close()
        await settles(lambda: not it.mac.room.here)
        await it.app.open()
        assert (await it.app.hears("save"))["id"] == A
        castle = await it.app.puts_down(A)
        await it.wearer.hears("resync")
        await it.enters()
        await it.disk.hears("safe")
        assert it.disk.read("castle") == castle and it.disk.written == [A]
    saved(tmp_path, test)


# ---------------------------------------------------------------------------- what comes to nothing

def test_a_headset_without_space(tmp_path):
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        first = await it.saves("castle", A)
        await it.moves(1007, 5, 0, 5)
        it.disk.space = False
        await it.disk.saves("castle", B, over=True)
        await it.puts(B)
        assert (await it.disk.hears("safe")).items() >= {"id": B, "code": "no_space", "message": keeping.WORDS["no_space"], "g": 1, "rev": 6}.items()
        assert it.disk.read("castle") == first and it.status.items() >= {"state": "unsaved", "rev": 6, "code": "no_space"}.items()
        it.mac.hosting.traces.close()
        [path] = (tmp_path / "trace").glob("trace-*.ndjson")
        lines = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
        lines.sort(key=lambda line: (line.get("revision") or 0, line["details"].get("what") != "begun"))      # a beginning is written late, when its end is trouble, and the clock here stands
        assert [(line["category"], line["world_generation"], line["revision"], line["details"]["what"], line["details"].get("code")) for line in lines if line["event"] == "saved"] == \
            [("save", 1, 6, "begun", None), ("save", 1, 6, "durable", None), ("save", 1, 7, "begun", None), ("save", 1, 7, "failed", "no_space")]
    saved(tmp_path, test)


def test_what_the_world_says_it_put_down_and_did_not(tmp_path):
    async def test(it):
        await it.begins()
        await it.disk.saves("castle", A)
        await it.app.hears("save")
        await it.app.say({"k": "saving", "id": A, "g": 1, "rev": 5, "tick": 0, "snapshot": "9" * 16, "begun": False})
        assert (await it.disk.hears("safe")).items() >= {"id": A, "code": "broke", "message": keeping.WORDS["broke"]}.items()
        for name in "1234":                                 # nobody speaks of those
            assert await asyncio.to_thread(it.app.put, name * 16, it.app.world.snapshot()) == 204
        assert list(it.mac.hosting._put_down) == ["2" * 16, "3" * 16, "4" * 16]
        await it.disk.saves("castle", B)
        await it.app.hears("save")
        await it.app.say({"k": "cannot", "id": B, "code": "too_big"})
        assert (await it.disk.hears("safe")).items() >= {"id": B, "code": "too_big"}.items() and it.disk.written == []
    saved(tmp_path, test)


@pytest.mark.parametrize("said", [{"k": "save", "id": "castle", "g": 1}, {"k": "save", "g": 1}, {"k": "save", "id": A, "g": -1}, {"k": "saved", "id": A, "g": 1, "rev": 5, "sha256": "5", "code": None},
                                  {"k": "saved", "id": A, "g": 1, "rev": "5", "sha256": "5" * 64, "code": None}, {"k": "saved", "id": A, "g": 1, "rev": 5, "sha256": "5" * 64, "code": 7}], ids=str)
def test_what_is_no_message(tmp_path, said):
    async def test(it):
        await it.begins()
        await it.wearer.say(said.pop("k"), **said)
        assert (await it.wearer.hears("bye"))["code"] == "not_understood"
        assert it.mac.hosting.keeping._all == {}
    saved(tmp_path, test)


def head(data: bytes, **other) -> bytes:
    first, rest = data.split(b"\n", 1)
    return json.dumps(json.loads(first) | other).encode() + b"\n" + rest


GOOD = head(HOUSE, catalog=HELLO["catalog"], rev=0)
LINE = b'{"op":"state"}\n'


@pytest.mark.parametrize("data, how, status, code", [
    (GOOD, {"sha": "0" * 64}, 400, "not_whole"), (GOOD, {"sha": ""}, 400, "not_whole"), (GOOD[:-30], {}, 400, "not_whole"), (GOOD + LINE, {}, 400, "not_whole"), (head(GOOD, op="spawn"), {}, 400, "not_whole"),
    (b"", {}, 400, "not_whole"), (b"\xff\xfe", {}, 400, "not_whole"), (head(GOOD, lines=2) + b'["op"]\n', {}, 400, "not_whole"), (head(GOOD, lines=2) + b'{"op":' + b"[" * 2000 + b"\n", {}, 400, "not_whole"),
    (head(GOOD, catalog="1.1.0"), {}, 409, "wrong_catalog"), (head(GOOD, language=4), {}, 409, "wrong_catalog"),
    (head(GOOD, lines=20_001) + LINE * 20_000, {}, 413, "too_big"), (GOOD + b" " * 4_194_304, {}, 413, "too_big"),
    (GOOD, {"participant": "9" * 16}, 409, "unknown"), (GOOD, {"passes": "x" * 43}, 401, None), (GOOD, {"passes": None}, 401, None), (GOOD, {"path": "castle"}, 404, None),
], ids=["digest", "no digest", "cut off", "a line too many", "no snapshot", "nothing", "no text", "a line that is none", "too deep", "catalog", "language", "lines", "bytes", "participant", "old pass", "no pass", "a name"])
def test_a_world_that_is_not_taken(tmp_path, data, how, status, code):
    async def test(it):
        await it.begins()
        path = f"/v1/hosted/save/{how.get('participant', it.wearer.admitted['participant'])}/{how.get('path', A)}"
        given = how.get("sha", hashlib.sha256(data).hexdigest())
        answer = await asks(it.port, "POST", path, how.get("passes", it.wearer.passes), data, "application/x-ndjson", X_Imagine_Sha256=given)
        assert answer == (status, {"code": code, "message": keeping.WORDS[code]} if code else b"")
        assert it.mac.hosting.keeping._all == {} and it.mac.room.state == "active"
        assert (await asks(it.port, "POST", f"/v1/hosted/save/{it.wearer.admitted['participant']}/{A}", it.wearer.passes, GOOD, "application/x-ndjson", X_Imagine_Sha256=hashlib.sha256(GOOD).hexdigest()))[0] == 200
        assert (await it.app.hears("load"))["id"] == A and "load" not in [said["k"] for said in it.app.told[:-1]]
    saved(tmp_path, test)


def test_a_wish_can_have_brought_it(tmp_path):
    """The world says of which one it is the end."""
    async def test(it):
        await it.begins()
        for id, request in ((A, C), (B, "what I said")):
            path = f"/v1/hosted/save/{it.wearer.admitted['participant']}/{id}"
            assert (await asks(it.port, "POST", path, it.wearer.passes, GOOD, "application/x-ndjson", X_Imagine_Sha256=hashlib.sha256(GOOD).hexdigest(), X_Imagine_Request=request))[1]["over"] is False
            assert (await it.app.hears("load")).items() >= {"id": id, "request": C if id == A else None}.items()
            await it.app.say({"k": "cannot", "id": id, "code": "cannot_load"})
            await it.disk.hears("safe")
    saved(tmp_path, test)


def test_a_world_that_does_not_come_whole(tmp_path, monkeypatch):
    """It stops in the middle; and the headset is lost while the rest is awaited."""
    monkeypatch.setattr(hosted, "ARRIVES", 0.1)

    async def test(it):
        await it.begins()
        path = f"/v1/hosted/save/{it.wearer.admitted['participant']}/{A}"
        async with Upload(it.port, "POST", path, it.wearer.passes, len(GOOD), "application/x-ndjson", X_Imagine_Sha256=hashlib.sha256(GOOD).hexdigest()) as line:
            await line.sends(GOOD[:-1])
            assert (await line.answer())[0] == 408
        monkeypatch.setattr(hosted, "ARRIVES", 5)
        async with Upload(it.port, "POST", path, it.wearer.passes, len(GOOD), "application/x-ndjson", X_Imagine_Sha256=hashlib.sha256(GOOD).hexdigest()) as line:
            await line.sends(GOOD[:-1])
            await it.lost()
            await it.sits()                                 # and has another pass from now on
            await line.sends(GOOD[-1:])
            assert (await line.answer())[0] == 401
        assert it.mac.hosting.keeping._all == {}
    saved(tmp_path, test)


def test_a_big_world_holds_nobody_up(tmp_path, monkeypatch):
    """It is looked at beside the loop in which the leases are."""
    async def test(it):
        there, whole = [], keeping.whole

        def looks(*what):
            there.append(threading.current_thread())
            return whole(*what)
        monkeypatch.setattr(keeping, "whole", looks)
        await it.begins()
        await it.disk.brings("house", A)
        assert there and threading.current_thread() not in there
    saved(tmp_path, test, {"house": HOUSE})


def test_one_that_the_world_cannot_open(tmp_path):
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        await it.saves("castle", A)
        point = it.disk.shelf.point
        await it.disk.brings("house", B)
        assert (await it.app.hears("load"))["id"] == B
        assert await asyncio.to_thread(it.app.fetch, C) == (404, b"") and (await asyncio.to_thread(it.app.fetch, B))[1] == it.disk.packed("house")
        await it.app.say({"k": "cannot", "id": B, "code": "cannot_load"})
        assert (await it.disk.hears("safe")).items() >= {"id": B, "code": "cannot_load", "message": keeping.WORDS["cannot_load"], "g": 1, "rev": 6}.items()
        assert it.mac.room.state == "active" and it.mac.room.g == 1 and it.status["state"] == "saved" and it.disk.shelf.point == point
        assert await asyncio.to_thread(it.app.fetch, B) == (404, b"")
    saved(tmp_path, test, {"house": HOUSE})


# ---------------------------------------------------------------------------- the end

@pytest.mark.parametrize("why", ["left", "ended", "too_late"])
def test_the_seat_is_free_when_the_last_of_it_is_on_the_disk(tmp_path, why):
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        if why == "left":
            await it.wearer.say("leave")
        elif why == "ended":
            it.mac.room.end("ended")
            it.mac.hosting.flush()
        else:                                               # it lies there, and the line holds
            await it.wearer.beat(ready=False)
            await settles(lambda: it.mac.room.state == "suspended")
            for _ in range(61):
                it.mac.passes(1)
                await it.wearer.beat(ready=False)
                beats = it.wearer._beats
                await settles(lambda: it.mac.room._beat_n == beats or it.mac.room.state == "ending")
        await settles(lambda: it.mac.room.state == "ending")
        somebody = await it.mac.line()
        await somebody.send('{"k":"hello","device":"B"}')
        assert (await says(somebody))["code"] == "occupied"
        id, last = await it.puts()
        bye = await it.disk.hears("bye")
        assert bye.items() >= {"code": why, "safe": {"g": 1, "rev": 6}, "last": {"g": 1, "rev": 6}, "unsaved": False}.items()
        assert it.disk.told[-1].items() >= {"id": id, "code": None, "g": 1, "rev": 6}.items() and (await it.app.hears("safe"))["id"] == id        # the last word of that epoch, and not of the next
        assert it.disk.read("back") == last and it.disk.written == [id] and it.disk.shelf.point.items() >= {"file": "back", "rev": 6}.items()
        assert it.mac.room.state == "waiting" and it.mac.hosting.keeping._all == {} and it.mac.hosting._put_down == {} and it.mac.hosting.snapshot is None
    saved(tmp_path, test, {"house": HOUSE})


def test_the_mac_app_is_gone_for_good_and_comes_back_late(tmp_path):
    async def test(it):
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        await it.disk.saves("castle", A)
        _, castle = await it.puts(A)
        await it.moves(1007, 5, 0, 5)
        await it.app.line.close()
        await settles(lambda: not it.mac.room.here)
        for _ in range(6):                                  # five seconds, in which the headset is there
            it.mac.passes(1)
            await it.wearer.beat()
            beats = it.wearer._beats
            await settles(lambda: it.mac.room._beat_n == beats)
        assert it.mac.room.state == "ending"
        bye = await it.disk.hears("bye")
        assert bye.items() >= {"code": "world_gone", "safe": {"g": 1, "rev": 6}, "last": {"g": 1, "rev": 7}, "unsaved": True}.items() and it.disk.read("castle") == castle
        point = it.disk.shelf.point
        await it.app.open()                                 # with the world of before
        await it.returns()
        assert it.status["state"] == "none" and it.disk.shelf.point == point and len(it.disk.told) == 1 and it.wearer.admitted["participant"] != point["participant"]
    saved(tmp_path, test)


# ---------------------------------------------------------------------------- who else is there

def test_two_wearers_and_one_mac(tmp_path, caplog):
    """Each has their own disk. On the Mac's nothing is left of either, nor in what it says; and the one is told nothing of the other."""
    caplog.set_level("INFO")
    caplog.set_level("DEBUG", "imagine")                    # the others write down each frame then
    never = {"my secret castle", "her secret house", "a marker in the castle"}

    async def test(it):
        await it.begins(World(1, 5, {1007: {"at": [1, 0, 2], "text": "a marker in the castle"}}))
        await it.moves(1007, 4, 0, 4)
        castle = await it.saves("my secret castle", A)
        never.update((it.disk.said[A]["sha256"], it.disk.said[A]["snapshot"], A))
        assert await asyncio.to_thread(it.app.put, "7" * 16, it.app.world.snapshot()) == 204         # and never speaks of it
        await it.wearer.say("leave")
        await it.disk.hears("bye")
        assert it.mac.hosting._put_down == {} and it.mac.hosting.snapshot is None and it.mac.hosting.keeping._all == {}
        left = it.app.told
        await it.app.line.close()
        await settles(lambda: not it.mac.room.here)

        hers = Play(it.mac, Disk({"her secret house": HOUSE}), "B")
        await hers.begins(World(1, 0, {2001: {"at": [0, 0, 0]}}))
        assert hers.status == {"state": "none", "g": None, "rev": None, "ago_ms": None, "code": None}
        assert (await asks(hers.port, "GET", f"/v1/hosted/snapshot/{it.disk.said[A]['snapshot']}", hers.wearer.passes))[0] == 404
        assert (await asks(hers.port, "GET", f"/v1/hosted/snapshot/{it.disk.said[A]['snapshot']}", it.wearer.passes))[0] == 401
        await hers.wearer.say("saved", **it.disk.held[-1])
        assert (await hers.disk.hears("safe")).items() >= {"code": "unknown", "g": None, "rev": None}.items()
        await hers.moves(2001, 1, 0, 1)
        await hers.saves("her secret house", B, over=True)
        never.update((hers.disk.said[B]["sha256"], B))
        assert it.disk.shelf.files.keys() == {"my secret castle"} and it.disk.read("my secret castle") == castle and hers.disk.shelf.files.keys() == {"her secret house"}
        heard = json.dumps([left, hers.app.told, hers.wearer.told, it.wearer.told])
        assert "secret" not in heard and "library" not in heard
    saved(tmp_path, test)
    kept = [each for each in tmp_path.rglob("*") if each.is_file()]
    assert kept and not [(each, word) for each in kept for word in never if word.encode() in each.read_bytes()]
    assert not [word for word in never if word in caplog.text]


def test_a_headset_that_knows_nothing_of_saves(tmp_path):
    async def test(it):
        it.mac.caps = HELLO["caps"]
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        await it.app.puts_down(D)
        assert (await it.app.hears("safe")).items() >= {"id": D, "code": "lacks"}.items()
        assert it.status["state"] == "unsaved"
        await it.wearer.say("leave")
        assert (await it.wearer.hears("bye"))["code"] == "left" and it.mac.room.state == "waiting"
        assert not {"saving", "safe"} & {said["k"] for said in it.wearer.told} and "save" not in {said["k"] for said in it.app.told}
    saved(tmp_path, test)


def test_a_world_that_knows_nothing_of_saves(tmp_path):
    async def test(it):
        it.app = await it.mac.app(World(1, 5, CASTLE))
        await it.app.line.close()
        await settles(lambda: not it.mac.room.here)
        it.app.saves = False
        await it.app.open()
        await it.begins()
        await it.moves(1007, 4, 0, 4)
        await it.disk.saves("castle", A)
        assert (await it.disk.hears("safe"))["code"] == "lacks"
        await it.disk.brings("house", B)
        assert it.disk.shelf.shows == [["castle", "lacks"], ["house", "lacks"]]
        await it.wearer.say("leave")
        assert (await it.wearer.hears("bye")).items() >= {"code": "left", "safe": None, "unsaved": True}.items()
        await it.app.hears("room")
        assert not {"save", "load", "safe"} & {said["k"] for said in it.app.told}
    saved(tmp_path, test, {"house": HOUSE})


def test_a_headset_says_with_its_hello_that_it_can(tmp_path):
    async def test(mac):
        for caps, can in ((SAVES, True), (HELLO["caps"], False)):
            mac.pairing.open()
            at_the_door = await mac.knocks(caps=list(caps))
            wearer = Wearer(at_the_door.line, await at_the_door.asks("qr", proof=mac.pairing.invitation.proof))
            assert mac.hosting.keeping.can is can
            await wearer.say("leave")
            await wearer.hears("bye")
    plays(tmp_path, test, pairs=True)


def test_every_code_is_on_the_page():
    page = PAGE.read_text(encoding="utf-8")
    saves = page[page.index("\n## Saves\n"):page.index("\n## Pairing\n")]
    assert set(keeping.THEIRS) < set(keeping.WORDS) and not [code for code in keeping.WORDS if f"`{code}`" not in saves]
    assert f"`{keeping.CAPABILITY}`" in saves
