"""
A headset that cannot have a WebSocket (#274, #278, #312): docs/hosted-play.md, "The spare". What is asked of the one is asked of the other, so the first
test runs some of the WebSocket's by the spare. All of them: IMAGINE_TEST_SPARE=1 python -m pytest tests/test_hosted_*.py
"""

import asyncio
import json
import logging

import pytest

import headset
import hosting
import test_hosted_pairing as pairing
import test_hosted_wire as wire
import test_hosted_wishes as wishes
from headset import SpareLine, Wearer, says
from hosting import in_the_world, plays, settles
from macworld import World


@pytest.fixture(autouse=True)
def by_the_spare(monkeypatch):
    monkeypatch.setattr(hosting, "SPARE", True)


@pytest.mark.parametrize("same", [
    pairing.test_the_wearer_types_the_code_and_plays, pairing.test_one_code_for_two_at_once, pairing.test_somebody_in_the_middle_gets_nowhere, pairing.test_a_proof_is_for_one_use,
    pairing.test_a_remembered_headset_comes_back_to_a_mac_that_was_started_again, pairing.test_rounds_do_not_go_on_for_ever, pairing.test_no_secret_is_in_a_log,
    wire.test_the_example_of_the_page_from_end_to_end, wire.test_where_the_wearer_is_goes_to_the_world_only_while_it_goes, wire.test_a_commit_that_is_missing_is_sent_again_or_everything_is,
    wire.test_a_headset_that_comes_by_another_connection_is_let_go_of_by_the_old_one, wire.test_a_headset_that_asks_and_does_not_read_is_let_go_of, wire.test_one_that_reads_nothing_is_cut_off,
    wire.test_a_ride_fire_goes_in_both_directions, wishes.test_a_wish_from_end_to_end], ids=lambda test: test.__name__[5:])
def test_the_same(tmp_path, request, same):
    same(tmp_path, *([request.getfixturevalue("caplog")] if "log" in same.__name__ else []))


async def _asks(mac, head: str, body: bytes = b"") -> bytes:
    """All that comes back until the other end closes."""
    reader, writer = await asyncio.open_connection("127.0.0.1", mac.hosting.headset_door.port, ssl=headset.trusting())
    try:
        writer.write(head.replace("\n", "\r\n").encode() + b"\r\n\r\n" + body)
        return await asyncio.wait_for(reader.read(), 5)
    finally:
        writer.transport.abort()


def test_what_is_sent_again_is_taken_once_and_nothing_is_passed_over(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac, World(1, 5))
        line = wearer.line
        said = b'{"k":"act","e":1,"n":%d,"g":1,"a":%d,"do":"press","i":1,"rev":5,"t":0}\n'
        n, part = wearer._n, line.part
        assert await line.asks(part + 2, said % (n + 1, 1)) == 409
        assert await line.asks(part + 1, said % (n + 1, 1) + b"\n" + said % (n + 2, 2)) == 204          # two in one, and an empty line is nothing
        line.hangs_up()                             # the answer is lost, and all of it comes again by another connection
        assert await line.asks(part + 1, said % (n + 1, 1) + said % (n + 2, 2)) == 204
        assert await line.asks(1, b"what is this?") == 204                                              # that was had long ago
        assert await line.asks(part + 2, said % (n + 3, 3)) == 204
        assert [(await app.hears("act"))["a"] for _ in range(3)] == [1, 2, 3] and mac.room.state == "active"
    plays(tmp_path, test)


def test_only_whoever_has_the_name_of_a_line_speaks_by_it(tmp_path):
    async def test(mac):
        wearer = await mac.paired()
        name = wearer.line.name
        assert b"connection: close" in wearer.line.head, "or the next line would come by a connection whose certificate nobody was asked about"
        assert len(bytes.fromhex(name)) == 32 and name != (await mac.knocks()).line.name
        for head in (f"X-Imagine-Line: {'0' * 64}", "X-Imagine-Line:", "X-Other: 1", f"X-Imagine-Line: {name[:-1]}", f"X-Imagine-Pass: {wearer.passes}"):
            answer = await _asks(mac, f"POST /v1/hosted/line/up HTTP/1.1\nHost: x\nX-Imagine-Part: 1\nContent-Length: 500000\n{head}")
            assert answer.startswith(b"HTTP/1.1 401") and b"connection: close" in answer, "and nothing of the body is waited for"
        for part in ("0", "-1", "1.0", "", "x", "9" * 40):
            assert (await _asks(mac, f"POST /v1/hosted/line/up HTTP/1.1\nHost: x\nX-Imagine-Line: {name}\nX-Imagine-Part: {part}\nContent-Length: 0")).startswith(b"HTTP/1.1 400")
        assert (await _asks(mac, "GET /v1/hosted/line HTTP/1.1\nHost: x")).startswith(b"HTTP/1.1 401")
        reader, writer = await asyncio.open_connection("127.0.0.1", mac.hosting.headset_door.port, ssl=headset.trusting())
        writer.write(f"POST /v1/hosted/line/up HTTP/1.1\r\nHost: x\r\nX-Imagine-Line: {name}\r\nX-Imagine-Part: 9\r\nContent-Length: 2\r\n\r\n{{".encode())
        await settles(lambda: len(mac.hosting.headset_door.lines) >= 3)
        await asyncio.sleep(0.05)
        wearer.line.transport.abort()
        await settles(lambda: mac.room.conn is None)
        writer.write(b"}")                          # it was let in, and is over before all of it is there
        assert (await asyncio.wait_for(reader.read(), 5)).startswith(b"HTTP/1.1 401")
        writer.close()
        assert await wearer.line.asks(1, b"") == 401                                                    # it is over, and so is its name
    plays(tmp_path, test, pairs=True)


def test_what_makes_no_sense_ends_it_with_a_word(tmp_path):
    async def test(mac):
        for line, code in ((b'{"b":5}', "not_understood"), (b'{"b":"%"}', "not_understood"), (b'{"b":' + b"[" * 100_000, "not_understood"), (b"\xff\xfe", "not_understood"),
                           (b"{}\n" * 300, "too_fast"), (b'{"k":"act","x":"' + b"x" * 70_000 + b'"}', "too_long"), (b"x" * 600_000, "too_long")):
            wearer = await mac.wearer()
            await wearer.line.asks(1, line)
            assert (await wearer.hears("bye"))["code"] == code, line[:20]
            await asyncio.wait_for(wearer.line.wait_closed(), 5)
            await settles(lambda: not mac.hosting._spares)
    plays(tmp_path, test)


def test_who_is_not_known_yet_may_not_say_much(tmp_path):
    async def test(mac):
        long = SpareLine(mac.hosting.headset_door.port)
        await long.opens(json.dumps({**headset.HELLO, "colour": "x" * 4096}))
        assert long.status == 413 and not mac.hosting._ends
        at_the_door = await mac.knocks()
        assert await at_the_door.line.asks(1, b"x" * 17_000) == 413 and (await says(at_the_door.line))["code"] == "too_long"

        reader, writer = await asyncio.open_connection("127.0.0.1", mac.hosting.headset_door.port, ssl=headset.trusting())
        writer.write(b"POST /v1/hosted/line HTTP/1.1\r\nHost: x\r\nContent-Length: 100\r\n\r\n{")              # and nothing more
        await settles(lambda: any(one.transport for one in mac.hosting.strangers.here.values()))
        mac.clock.by(5)
        mac.hosting.look()
        assert await asyncio.wait_for(reader.read(), 5) == b""
        writer.close()
        await settles(lambda: not mac.hosting.strangers.here)
    plays(tmp_path, test, pairs=True)


def test_a_request_of_somebody_unknown_has_as_little_time_as_any_and_theirs_who_play_has_not(tmp_path):
    """Unity opens a connection for each request that looks at a certificate, so this is what a game by the spare is made of."""
    async def test(mac):
        strangers = mac.hosting.strangers.here
        wearer = await mac.paired()
        wearer.line.hangs_up()                                  # by that it showed who it is
        others = [await mac.knocks() for _ in range(7)]
        await settles(lambda: len(strangers) == 7)
        for _ in range(12):
            await wearer.beat()
            await settles(lambda: len(strangers) == 7)          # known as soon as its head is read: the eighth place is free again
            wearer.line.hangs_up()
        assert not [each for each in others if each.line.close_code] and wearer.line.part == 13

        assert await others[0].line.asks(1, b"") == 204         # the first of those that wait for their wearer to type
        assert len(strangers) == 8
        mac.clock.by(5)
        mac.hosting.look()
        await settles(lambda: len(strangers) == 7)              # it goes, and the line that it was for stays
        assert not others[0].line.close_code and await others[0].line.asks(2, b"") in (204, None)
    plays(tmp_path, test, pairs=True)


def test_a_message_is_a_line_whatever_the_world_has_put_into_it(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac, World(1, 5))
        await app.line.send('{"k":"commit",\r\n "e":1,"n":%d,"g":1,"prev":5,"rev":6,"tick":0,"acts":[],"events":["two\\nlines"],\n"changes":[]}' % (app._n + 1))
        assert (await wearer.hears("commit"))["events"] == ["two\nlines"]
    plays(tmp_path, test)


def test_the_trace_is_of_the_same_connection_and_its_name_is_nowhere(tmp_path, caplog):
    caplog.set_level(logging.DEBUG)
    names = []

    async def test(mac):
        wearer: Wearer = await mac.wearer()
        names.append(wearer.line.name)
        await wearer.say("leave")
        assert (await wearer.hears("bye"))["code"] == "left"
        await settles(lambda: not mac.hosting._ends)
        mac.hosting.traces.close()
    plays(tmp_path, test)
    written = "".join(each.read_text(encoding="utf-8") for each in (tmp_path / "trace").iterdir())
    assert written.count('"link"') == 2 and names[0] not in written + caplog.text
