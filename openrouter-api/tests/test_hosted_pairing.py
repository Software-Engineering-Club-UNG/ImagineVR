"""Who may have the seat of a Mac that hosts, and what somebody can do who may not (#278). The tables are in shared/hosted-pairing.json, for Unity as well."""

import asyncio
import contextlib
import json
import logging
import socket
import stat
import time
from pathlib import Path

import pytest
import uvicorn
from uvicorn.server import ServerState

import headset
import hosting
from headset import Entering, Knocks, NotThisMac, Wearer, carrier, of_qr, says
from hosting import Moved, in_the_world, plays, settles
from imagine import gate, hosted, pairing
from imagine.devices import Devices, digest
from imagine.gate import Strangers
from imagine.room import Refused, Room
from imagine.wire import Fault
from macworld import World
from test_hosted_wire import _fetch

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-pairing.json").read_text(encoding="utf-8"))
ROUNDS = SAID["rounds"]
U, V = bytes.fromhex(ROUNDS["u"]), bytes.fromhex(ROUNDS["v"])
by_why = {"ids": lambda case: case["why"][:50]}


def pairs(tmp_path, test):
    """`test(mac)` with a door that asks who you are, and the panel open."""
    async def opened(mac):
        mac.pairing.open()
        await test(mac)
    plays(tmp_path, opened, pairs=True)


# ---------------------------------------------------------------------------- the tables

@pytest.mark.parametrize("case", SAID["f1"], **by_why)
@pytest.mark.parametrize("f1", [pairing.f1, headset.f1], ids=["the Mac", "the headset"])
def test_f1(f1, case):
    assert f1(*(bytes.fromhex(case[each]) for each in "uvx"), int(case["z"], 16)).hex() == case["is"]


def test_u_is_of_both_hellos_as_they_were_sent():
    assert pairing.binding(*ROUNDS["hello"]) == headset.u_of(*ROUNDS["hello"]) == U


def _the_mac_hears(tmp_path, monkeypatch, messages):
    """What the Mac says to those of the 80 that are the headset's, with the nonces of the table; and at which it stops, and with which code."""
    clock = Moved()
    room = Room(clock)
    room.open()
    it = pairing.Pairing(room, clock, Devices(tmp_path), V, pairing.About("", "", 3, ""))
    it.open()
    it.invitation = it.invitation._replace(code=ROUNDS["code"])
    nonces = map(bytes.fromhex, ROUNDS["nb"])
    monkeypatch.setattr(pairing.secrets, "token_bytes", lambda _many: next(nonces))
    end, heard, said = hosted.End(None, (), True), [], []

    async def hears(_seconds):
        said.extend(iter(end.line.next, None))
        heard.append(len(heard) * 2)
        return messages[heard[-1]]
    try:
        asyncio.run(it._by_code(end, False, U, hears))
        stopped = None
    except (Refused, Fault) as exc:
        stopped = heard[-1], exc.code
    return said + list(iter(end.line.next, None)), stopped


def _the_headset_hears(messages):
    wearer = Entering(U, V, ROUNDS["code"], map(bytes.fromhex, ROUNDS["na"]))
    said = [wearer.goes_on(None)]
    for at in range(1, 80, 2):
        try:
            said.append(wearer.goes_on(json.loads(messages[at])))
        except NotThisMac:
            return said, (at, None)
    assert wearer.done and said.pop() is None
    return said, None


def test_all_twenty_rounds_byte_for_byte(tmp_path, monkeypatch):
    """The Mac's side, and the stand-in for the headset's, each by itself against the table."""
    messages = ROUNDS["messages"]
    assert _the_mac_hears(tmp_path, monkeypatch, messages) == (messages[1::2], None)
    assert _the_headset_hears(messages) == ([json.loads(each) for each in messages[::2]], None)


@pytest.mark.parametrize("case", SAID["wrong"], **by_why)
def test_where_it_stops(tmp_path, monkeypatch, case):
    messages = [case["replace"].get(str(at), said) for at, said in enumerate(ROUNDS["messages"])]
    said, stopped = _the_mac_hears(tmp_path, monkeypatch, messages) if case["against"] == "mac" else _the_headset_hears(messages)
    assert stopped == (case["ends_at"], case.get("code"))
    mine = ROUNDS["messages"][1 if case["against"] == "mac" else 0:case["ends_at"]:2]
    assert [json.loads(each) if isinstance(each, str) else each for each in said] == [json.loads(each) for each in mine]      # and not a word more


def test_the_two_ends_have_to_be_two():
    with pytest.raises(Refused, match="wrong_code"):
        pairing.Rounds(V, V, "042137")


@pytest.mark.parametrize("case", SAID["qr"], **by_why)
def test_what_a_qr_code_may_say(case):
    want = (case["address"], case["port"], bytes.fromhex(case["host"]), case["proof"]) if case["address"] else None
    assert of_qr(case["text"]) == want
    if want and len(case["text"]) == 106:
        rows = pairing.pattern(case["text"])
        assert len(rows) == 37 and {len(row) for row in rows} == {37} and set("".join(rows)) == {"0", "1"}
        assert all(row[:7] == want for row, want in zip(rows, ["1111111", "1000001", "1011101", "1011101", "1011101", "1000001", "1111111"], strict=False))


@pytest.mark.parametrize("case", SAID["versions"], **by_why)
def test_who_can_play_together(tmp_path, case):
    async def test(mac):
        mac.pairing.about = pairing.About(**SAID["mac"], alias="ImagineVR K7Q2")
        at_the_door = Knocks(await mac.line())
        hello = case["hello"]
        answer = await at_the_door.hello(**hello)
        assert answer.items() >= case["answer"].items()
        if answer["k"] == "bye":            # and that before the wearer has typed anything
            await asyncio.wait_for(at_the_door.line.wait_closed(), 5)
            assert not mac.pairing.asking
        else:
            assert answer["alias"] == "ImagineVR K7Q2" and list(mac.pairing.asking.values()) == ["M4T9"]
    pairs(tmp_path, test)


# ---------------------------------------------------------------------------- by a code

def test_the_wearer_types_the_code_and_plays(tmp_path):
    async def test(mac):
        wrong = f"{(int(mac.pairing.invitation.code) + 1) % 1_000_000:06}"
        assert (await (await mac.knocks()).by_code(wrong))["code"] == "wrong_code"
        at_the_door = await mac.knocks()
        admitted = await at_the_door.by_code(mac.pairing.invitation.code)
        assert admitted["k"] == "admitted" and len(admitted["device"]) == 16 and len(admitted["secret"]) == 43
        assert mac.room.state == "connected" and mac.pairing.invitation is None and mac.hosting.label == "M4T9"
        wearer = Wearer(at_the_door.line, admitted)
        app = await mac.app(World(1, 5))
        await asyncio.gather(app.stands(), wearer.enters())
        assert wearer.state == "active" and wearer.told[0]["n"] == 1
    pairs(tmp_path, test)


def test_a_code_is_used_up_as_soon_as_a_bit_may_have_been_given_away(tmp_path):
    async def test(mac):
        code, proof = mac.pairing.invitation[:2]
        first = await mac.knocks()
        assert (await first.by_code(code, rounds=1))["k"] == "pass"
        assert mac.pairing.invitation.code != code and mac.pairing.invitation.proof == proof
        first.line.transport.abort()
        await settles(lambda: mac.pairing._failures == 1)
        assert (await (await mac.knocks()).by_code(code))["code"] == "wrong_code"
    pairs(tmp_path, test)


def test_one_code_for_two_at_once(tmp_path):
    async def test(mac):
        code = mac.pairing.invitation.code
        first, second = await mac.knocks(), await mac.knocks()
        assert (await first.by_code(code, rounds=7))["i"] == 7
        assert (await second.by_code(code))["code"] == "busy"
        assert mac.pairing._failures == 0
        assert (await first.goes_on())["k"] == "admitted"
    pairs(tmp_path, test)


def test_a_code_that_was_replaced_while_it_was_typed_may_be_gone_through_with(tmp_path):
    """Five minutes are over, or somebody has pressed "New code"; and what is on the screen then is not used up by it."""
    async def test(mac):
        code = mac.pairing.invitation.code
        at_the_door = await mac.knocks()
        assert (await at_the_door.by_code(code, rounds=2))["i"] == 2
        mac.pairing.open()
        shown = mac.pairing.invitation
        mac.clock.by(3)
        assert (await at_the_door.goes_on(3))["i"] == 3 and mac.pairing.invitation == shown
        assert (await at_the_door.goes_on())["k"] == "admitted"
    pairs(tmp_path, test)


def test_a_new_code_that_nobody_has_tried_is_not_used_up_by_an_old_one(tmp_path):
    async def test(mac):
        at_the_door = await mac.knocks()
        await at_the_door.line.send('{"k":"pair","way":"code"}')
        await settles(lambda: mac.pairing._in_rounds)
        mac.pairing.open()
        shown = mac.pairing.invitation
        await at_the_door.line.send(json.dumps({"k": "pass", "i": 1, "c": "00" * 16}))
        await says(at_the_door.line)
        assert mac.pairing.invitation == shown
    pairs(tmp_path, test)


async def _fails(mac):
    return await (await mac.knocks()).by_code(f"{(int(mac.pairing.invitation.code) ^ 1):06}")


def test_after_three_codes_that_were_wrong_there_is_a_wait_that_grows(tmp_path):
    async def test(mac):
        for _ in range(2):
            assert (await _fails(mac))["code"] == "wrong_code"
        for seconds in (10, 20, 40, 80, 160, 300, 300):
            assert (await _fails(mac))["code"] == "wrong_code"
            shown = mac.pairing.invitation.code
            for later in (0, seconds - 1):                  # and to have asked meanwhile counts for nothing
                mac.clock.by(later)
                mac.hosting.look()
                said = await (await mac.knocks()).by_code(mac.pairing.invitation.code)
                assert said["code"] == "wait" and 0 < said["wait_ms"] <= (seconds - later) * 1000
            assert seconds > 80 or mac.pairing.invitation.code == shown         # later its five minutes are over
            mac.clock.by(1)
            mac.hosting.look()
        assert (await (await mac.knocks()).by_code(mac.pairing.invitation.code))["k"] == "admitted"
    pairs(tmp_path, test)


def test_a_new_code_is_no_way_round_the_wait_and_another_panel_is(tmp_path):
    async def test(mac):
        for _ in range(3):
            await _fails(mac)
        mac.pairing.open()
        assert (await _fails(mac))["code"] == "wait"
        mac.pairing.close()
        mac.pairing.open()
        assert (await _fails(mac))["code"] == "wrong_code"
    pairs(tmp_path, test)


def test_nobody_can_keep_out_whoever_scans_the_code_or_is_known(tmp_path):
    async def test(mac):
        wearer = await mac.paired()
        await wearer.say("remember")
        await wearer.hears("remembered")
        await wearer.say("leave")
        await wearer.hears("bye")
        mac.pairing.open()
        for _ in range(3):
            await _fails(mac)
        assert (await _fails(mac))["code"] == "wait"
        known = {each: wearer.admitted[each] for each in ("device", "secret")}
        back = await mac.knocks()
        assert (await back.asks("device", **known))["k"] == "admitted"
        await back.line.close()
        mac.room.end("ended")
        mac.hosting.flush()
        mac.pairing.open()
        for _ in range(3):
            await _fails(mac)
        assert (await (await mac.knocks()).asks("qr", proof=mac.pairing.invitation.proof))["k"] == "admitted"
    pairs(tmp_path, test)


def test_a_headset_says_that_somebody_may_know_the_code(tmp_path):
    async def test(mac):
        code, proof = mac.pairing.invitation[:2]
        under_way = await mac.knocks()
        assert (await under_way.by_code(code, rounds=3))["i"] == 3
        shown = mac.pairing.invitation.code
        assert (await (await mac.knocks()).asks("code", spent=True))["code"] == "wrong_code"
        assert mac.pairing.invitation.code != shown and mac.pairing.invitation.proof == proof and mac.pairing._failures == 1
        assert mac.pairing._in_rounds is not None
        assert (await under_way.goes_on())["k"] == "admitted"           # with the code that they began with
        mac.room.end("ended")
        mac.hosting.flush()
        assert (await (await mac.knocks()).asks("code", spent=True))["code"] == "not_pairing"
        mac.pairing.open()
        for _ in range(3):
            await (await mac.knocks()).asks("code", spent=True)
        shown = mac.pairing.invitation
        assert (await (await mac.knocks()).asks("code", spent=True))["code"] == "wait" and mac.pairing.invitation == shown
    pairs(tmp_path, test)


def test_somebody_in_the_middle_gets_nowhere(tmp_path):
    """They show the headset a certificate of their own, and pass everything on. The code is the right one."""
    async def test(mac):
        at_the_door = await mac.knocks()
        code = mac.pairing.invitation.code
        assert (await at_the_door.by_code(code, v=b"\x01" * 32))["code"] == "wrong_code"
        assert at_the_door.rounds.i == 1 and at_the_door.rounds.cb is not None       # stopped at the first, with the Mac's nonce not told
    pairs(tmp_path, test)


def test_somebody_who_changes_what_is_offered_gets_nowhere_either(tmp_path):
    async def test(mac):
        at_the_door = await mac.knocks()
        at_the_door.ours = at_the_door.ours.replace("structures-v2", "structures-v1")
        assert (await at_the_door.by_code(mac.pairing.invitation.code))["code"] == "wrong_code"
    pairs(tmp_path, test)


# ---------------------------------------------------------------------------- by the QR code

def test_a_proof_is_for_one_use(tmp_path):
    async def test(mac):
        text = mac.pairing.text("192.168.1.20", 53792)
        address, port, host, proof = of_qr(text)
        assert (address, port, host, proof) == ("192.168.1.20", 53792, mac.who.pin, mac.pairing.invitation.proof)
        wrong = ("B" if proof[0] == "A" else "A") + proof[1:]
        assert (await (await mac.knocks()).asks("qr", proof=wrong))["code"] == "wrong_proof"
        assert mac.pairing.invitation.proof == proof and mac.pairing._failures == 0
        first, second = await mac.knocks(), await mac.knocks()
        both = await asyncio.gather(first.asks("qr", proof=proof), second.asks("qr", proof=proof))
        assert sorted(each["k"] for each in both) == ["admitted", "bye"] and [each.get("code") for each in both if each["k"] == "bye"] == ["occupied"]
        mac.room.end("ended")
        mac.hosting.flush()
        assert (await (await mac.knocks()).asks("qr", proof=proof))["code"] == "not_pairing"
        mac.pairing.open()
        assert (await (await mac.knocks()).asks("qr", proof=proof))["code"] == "expired"
    pairs(tmp_path, test)


def test_a_code_and_a_proof_hold_for_five_minutes(tmp_path):
    async def test(mac):
        code, proof, _until = mac.pairing.invitation
        mac.clock.by(299.9)
        mac.hosting.look()
        assert mac.pairing.invitation[:2] == (code, proof) and mac.pairing.left_ms() == 100
        mac.clock.by(0.1)
        at_the_door = await mac.knocks()                # nobody has looked at the clock since
        assert (await at_the_door.asks("qr", proof=proof))["code"] == "expired"
        assert mac.pairing.invitation.code != code and mac.pairing.left_ms() == 300_000
        mac.clock.by(1500)
        mac.hosting.look()
        assert mac.pairing.invitation is None and mac.room.state == "waiting"        # and the panel for thirty
    pairs(tmp_path, test)


# ---------------------------------------------------------------------------- known again

def test_a_headset_that_came_by_a_code_is_known_until_the_room_ends(tmp_path):
    async def test(mac):
        wearer = await mac.paired()
        known = {each: wearer.admitted[each] for each in ("device", "secret")}
        await in_the_world(mac, wearer=wearer)
        wearer.line.transport.abort()
        await settles(lambda: mac.room.state == "suspended")
        assert (await (await mac.knocks()).asks("device", **{**known, "secret": "x" * 43}))["code"] == "unknown_device"
        assert (await (await mac.knocks()).asks("device", **{**known, "device": "0" * 16}))["code"] == "unknown_device"
        back = await mac.knocks()
        admitted = await back.asks("device", **known)
        assert admitted["state"] == "recovering" and "secret" not in admitted and admitted["participant"] == wearer.admitted["participant"]
        back.line.transport.abort()
        await settles(lambda: mac.room.state == "suspended")
        mac.clock.by(60)
        assert (await (await mac.knocks()).asks("device", **known))["code"] == "too_late"
        mac.pairing.open()
        assert (await (await mac.knocks()).asks("device", **{**known, "device": "0" * 16}))["code"] == "unknown_device"
        assert mac.pairing.devices.all() == [] and not (tmp_path / "hosted" / "devices.json").exists()
    pairs(tmp_path, test)


def test_a_remembered_headset_comes_back_to_a_mac_that_was_started_again(tmp_path):
    known = {}

    async def first(mac):
        wearer = await mac.paired()
        await wearer.say("remember")
        await wearer.hears("remembered")
        known.update({each: wearer.admitted[each] for each in ("device", "secret")})

    async def second(mac):
        assert (await (await mac.knocks()).asks("device", **known))["k"] == "admitted"
        other = await mac.knocks()
        assert (await other.asks("qr", proof="A" * 26))["code"] == "occupied"
        assert [each["label"] for each in mac.pairing.devices.all()] == ["M4T9"]
    pairs(tmp_path, first)
    path = tmp_path / "hosted" / "devices.json"
    assert stat.S_IMODE(path.stat().st_mode) == 0o600
    assert known["secret"] not in path.read_text() and digest(known["secret"]) in path.read_text()      # it does not let in whoever reads it
    pairs(tmp_path, second)
    (tmp_path / "hosted" / "host.pem").unlink()

    async def another_mac(mac):
        assert mac.pairing.devices.all() == [] and json.loads(path.read_text())["devices"] == []
        assert (await (await mac.knocks()).asks("device", **known))["code"] == "unknown_device"
    pairs(tmp_path, another_mac)


@pytest.mark.parametrize("who", ["the Mac", "the headset", "the Mac, one that is not remembered"])
def test_a_headset_that_is_forgotten_in_the_middle_of_a_game_is_out(tmp_path, who):
    async def test(mac):
        app, wearer = await in_the_world(mac, wearer=await mac.paired())
        if "not" not in who:
            await wearer.say("remember")
            await wearer.hears("remembered")
        known, epoch = {each: wearer.admitted[each] for each in ("device", "secret")}, mac.room.epoch
        port, passes = mac.hosting.headset_door.port, wearer.passes
        assert (await asyncio.to_thread(_fetch, port, "/v1/hosted/snapshot/x", passes))[0] == 404
        if who != "the headset":
            assert mac.hosting.forget(known["device"])
        else:
            await wearer.say("forget")
        assert (await wearer.hears("bye"))["code"] == "forgotten"
        assert mac.room.state == "waiting" and mac.pairing.devices.all() == Devices(tmp_path).all() == []
        await app.hears("room")
        assert await asyncio.to_thread(_fetch, port, "/v1/hosted/snapshot/x", passes) == (401, b"")
        for _ in range(2):
            assert (await (await mac.knocks()).asks("device", **known))["code"] == "unknown_device"
        assert not mac.hosting.forget(known["device"]) and mac.room.epoch == epoch
    pairs(tmp_path, test)


def test_what_cannot_be_written_down_is_not_said_to_be(tmp_path, monkeypatch):
    async def test(mac):
        wearer = await mac.paired()

        def full(*_):
            raise OSError(28, "No space left on device")
        monkeypatch.setattr("imagine.devices.write", full)
        await wearer.say("remember")
        assert (await wearer.hears("no", "remembered"))["code"] == "not_saved"
        monkeypatch.undo()
        await wearer.say("remember")
        await wearer.hears("remembered")
        assert Devices(tmp_path).all()[0]["device"] == wearer.admitted["device"]
        monkeypatch.setattr("imagine.devices.write", full)
        with pytest.raises(OSError):
            mac.hosting.forget(wearer.admitted["device"])
        assert (await wearer.hears("bye"))["code"] == "forgotten" and mac.pairing.devices.all() == []
    pairs(tmp_path, test)


def test_sixteen_are_remembered_and_the_one_not_seen_for_longest_goes(tmp_path):
    day = ["2026-12-01"]
    known = Devices(tmp_path, today=lambda: day[0])
    for each in range(16):
        known.remember(f"{each:016x}", "M4T9", digest(str(each)))
    day[0] = "2026-12-24"
    known.seen(f"{0:016x}")
    known.remember("f" * 16, "K7Q2", digest("new"))
    known = Devices(tmp_path)
    assert len(known.all()) == 16 and known.all()[0] == {"device": "f" * 16, "label": "K7Q2", "paired": "2026-12-24", "seen": "2026-12-24"}
    assert known.label(f"{0:016x}", "0") == "M4T9" and known.label(f"{1:016x}", "1") is None and known.label(f"{2:016x}", "1") is None


@pytest.mark.parametrize("said", [b"", b"{", b"[]", b'{"devices":[{}]}', b'{"devices":3}', b'{"devices":[{"device":"0000000000000000","label":"<b>x","paired":"2026-12-24","seen":"2026-12-24","secret":"' + b"0" * 64 + b'"}]}', b"\xff\xfe"])
def test_a_list_that_is_damaged_lets_nobody_in(tmp_path, said):
    path = tmp_path / "hosted" / "devices.json"
    path.parent.mkdir()
    path.write_bytes(said)
    known = Devices(tmp_path)
    assert known.all() == [] and known.label("0" * 16, "") is None
    known.remember("1" * 16, "M4T9", digest("x"))
    assert Devices(tmp_path).label("1" * 16, "x") == "M4T9"


# ---------------------------------------------------------------------------- whoever has not been let in

@pytest.mark.parametrize("says_it, code", [
    (lambda line: line.send("x" * 4097), "too_long"),
    (lambda line: line.send(b"\x01\x01"), "not_understood"),
    (lambda line: line.send('{"k":"pair","way":"force"}'), "not_understood"),
    (lambda line: line.send('{"k":"pair","way":"qr"}'), "not_understood"),
    (lambda line: line.send('{"k":"pair","way":"device","device":"x"}'), "not_understood"),
    (lambda line: line.send('{"k":"enter","e":1,"n":1,"g":0,"rev":0,"holding":{}}'), "not_understood"),
    (lambda line: line.send('{"k":"act","e":1,"n":1,"g":1,"a":1,"do":"grab","i":1007}'), "not_understood"),
    (lambda line: line.send('{"k":"beat","e":0,"n":1,"ready":true,"t":1}'), "not_understood"),
], ids=["long", "binary", "no way", "no proof", "no secret", "enter", "act", "beat"])
def test_nothing_but_pairing_is_understood_before_admission(tmp_path, says_it, code):
    async def test(mac):
        app = await mac.app(World(1, 5))
        await app.hears("room")
        before = (mac.room.state, mac.room.epoch, mac.room.rev)
        at_the_door = await mac.knocks()
        await says_it(at_the_door.line)
        assert (await says(at_the_door.line))["code"] == code
        await asyncio.wait_for(at_the_door.line.wait_closed(), 5)
        await app.renew()
        await app.say({"k": "commit", "g": 1, "prev": 0, "rev": 1, "tick": 0, "changes": []})
        await app.hears("no")
        assert (mac.room.state, mac.room.epoch, mac.room.rev) == before and {each["k"] for each in app.told} <= {"room", "no"}
    pairs(tmp_path, test)


@pytest.mark.skipif(hosting.SPARE, reason="the spare has a test of its own for it")
def test_a_hello_that_is_too_long_is_not_looked_at(tmp_path):
    async def test(mac):
        assert (await Knocks(await mac.line()).hello(colour="x" * 4096))["code"] == "too_long"
    pairs(tmp_path, test)


def test_somebody_who_goes_on_talking_is_cut_short(tmp_path, monkeypatch):
    monkeypatch.setattr(pairing, "MOST_MESSAGES", 10)

    async def test(mac):
        at_the_door = await mac.knocks()
        assert (await at_the_door.by_code(mac.pairing.invitation.code))["code"] == "too_many"
        assert at_the_door.rounds.i == 5 and mac.pairing._failures == 1       # hello, pair, and two for each round
    pairs(tmp_path, test)


@pytest.mark.skipif(hosting.SPARE, reason="the spare opens with a hello")
def test_whoever_says_nothing_has_little_time(tmp_path):
    async def test(mac):
        line = await mac.line()                     # no hello
        await settles(lambda: mac.hosting._ends)
        mac.clock.by(4.9)
        mac.hosting.look()
        waits = await mac.knocks()                  # says hello, and then waits for the wearer
        assert not line.close_code and len(mac.hosting.strangers.here) == 2
        mac.clock.by(0.1)
        mac.hosting.look()
        assert (await says(line))["code"] == "silent"
        mac.clock.by(179.8)
        mac.hosting.look()
        assert list(mac.pairing.asking.values()) == ["M4T9"]
        mac.clock.by(0.2)
        mac.hosting.look()
        assert (await says(waits.line))["code"] == "silent"
        await settles(lambda: not mac.hosting.strangers.here)
        assert not mac.pairing.asking and mac.pairing._failures == 0
    pairs(tmp_path, test)


def test_rounds_do_not_go_on_for_ever(tmp_path):
    async def test(mac):
        slow = await mac.knocks()
        await slow.by_code(mac.pairing.invitation.code, rounds=1)
        mac.clock.by(5)
        mac.hosting.look()
        assert (await says(slow.line))["code"] == "silent"
        await settles(lambda: mac.pairing._failures == 1 and mac.pairing._in_rounds is None)

        slower = await mac.knocks()
        await slower.line.send('{"k":"pair","way":"code"}')
        slower.rounds = Entering(headset.u_of(slower.ours, slower.theirs), slower.line.pin, mac.pairing.invitation.code)
        slower.next = slower.rounds.goes_on(None)
        for _ in range(7):                          # each in time, and all together not
            assert (await slower.step())["k"] == "pass"
            mac.clock.by(4.5)
            mac.hosting.look()
        assert (await says(slower.line))["code"] == "silent"
        await settles(lambda: mac.pairing._failures == 2)
    pairs(tmp_path, test)


def test_no_more_than_eight_wait_and_the_ninth_is_no_way_to_shut_out_the_wearer(tmp_path):
    async def test(mac):
        strangers = mac.hosting.strangers
        wearer = await mac.knocks()                 # the first of them, and in the middle of it
        assert (await wearer.by_code(mac.pairing.invitation.code, rounds=1))["i"] == 1
        others = [await mac.knocks() for _ in range(7)]
        assert len(strangers.here) == 8
        await mac.knocks()
        await asyncio.wait_for(others[0].line.wait_closed(), 5)
        assert len(strangers.here) == 8 and not others[1].line.close_code
        assert (await wearer.goes_on())["k"] == "admitted"
        await mac.knocks()
        await mac.knocks()
        await settles(lambda: others[1].line.close_code)
        assert mac.room.conn is not None and mac.room.state == "connected"          # who plays is not among them
    pairs(tmp_path, test)


def test_one_address_that_fills_the_door_makes_the_room_itself():
    class End:
        proves = False
    clock, sent = Moved(), []

    def comes(address, port):
        one = strangers.comes((address, port))
        one.transport = type("T", (), {"abort": lambda _self: sent.append((address, port))})()
        return one
    strangers = Strangers(clock)
    comes("10.0.0.2", 1)
    comes("10.0.0.3", 1)
    for port in range(20):
        comes("10.0.0.9", port)
    assert sent == [("10.0.0.9", port) for port in range(14)] and ("10.0.0.2", 1) in strangers.here
    strangers.opened(("10.0.0.9", 14), end := End())
    end.proves = True
    comes("10.0.0.4", 1)
    assert sent[-1] == ("10.0.0.9", 15) and end.by == clock.now() + 5
    clock.by(5)
    strangers.look()
    assert list(strangers.here) == [("10.0.0.9", 14)]


def test_one_that_was_sent_away_just_as_it_had_shaken_hands_leaves_nothing_behind():
    """The door is shut on it in the same moment in which its connection is made: then that is ended, and forgotten like any other."""
    async def goes():
        config = uvicorn.Config(lambda *_: None, interface="asgi3", lifespan="off", log_config=None)
        config.load()
        state = ServerState()
        speaks = gate.before(Strangers(Moved()))(config=config, server_state=state, app_state={})

        class Carrier(asyncio.Transport):
            ended = 0

            def get_extra_info(self, name, default=None):
                return {"peername": ("10.0.0.9", 5000), "sockname": ("10.0.0.1", 443)}.get(name, default)

            def abort(self):
                self.ended += 1

            def close(self):
                pass

        carrier = Carrier()
        speaks.connection_made(carrier)
        assert carrier.ended == 1
        speaks.connection_lost(None)
        assert not state.connections
    asyncio.run(goes())


def test_whoever_never_finishes_the_handshake_does_not_fill_the_door(tmp_path):
    """uvicorn never hears of those."""
    async def test(mac):
        def comes():
            return socket.create_connection(("127.0.0.1", mac.hosting.headset_door.port), timeout=5)
        silent = [comes() for _ in range(12)]           # they connect, and say nothing
        strangers = mac.hosting.strangers
        await settles(lambda: ("127.0.0.1", silent[-1].getsockname()[1]) in strangers.here)
        assert len(strangers.here) == 8
        await settles(lambda: _is_closed(silent[0]), seconds=1)        # and not when the handshake would be too old
        await mac.knocks()                              # and there is room for the wearer at any time
        assert len(strangers.here) == 8
        mac.clock.by(5)
        mac.hosting.look()
        await settles(lambda: all(_is_closed(each) for each in silent), seconds=1)
        plain = comes()
        plain.sendall(b"GET / HTTP/1.1\r\n\r\n")        # no TLS
        await settles(lambda: _is_closed(plain))
        await settles(lambda: len(strangers.here) == 1)
        for each in [*silent, plain]:
            each.close()
    pairs(tmp_path, test)


def _is_closed(line: socket.socket) -> bool:
    line.setblocking(False)
    try:
        while line.recv(4096):
            pass
        return True
    except BlockingIOError:
        return False
    except OSError:
        return True


def test_a_request_that_never_ends_or_has_no_pass_is_not_kept(tmp_path):
    async def test(mac):
        reader, writer = await asyncio.open_connection("127.0.0.1", mac.hosting.headset_door.port, ssl=headset.trusting())
        writer.write(b"GET /v1/hosted HTTP/1.1\r\nHost: x\r\n")
        await writer.drain()
        await settles(lambda: any(one.transport for one in mac.hosting.strangers.here.values()))
        mac.clock.by(5)
        mac.hosting.look()
        with contextlib.suppress(OSError):
            assert await asyncio.wait_for(reader.read(), 5) == b""
        assert not mac.hosting.strangers.here
        writer.close()
        reader, writer = await asyncio.open_connection("127.0.0.1", mac.hosting.headset_door.port, ssl=headset.trusting())
        writer.write(b"POST /v1/turn HTTP/1.1\r\nHost: x\r\nContent-Length: 1000000\r\n\r\n")
        assert (await asyncio.wait_for(reader.read(), 5)).startswith(b"HTTP/1.1 401")           # and closed, with nothing of the body read
        writer.close()
        reader, writer = await asyncio.open_connection("127.0.0.1", mac.hosting.headset_door.port, ssl=headset.trusting())
        writer.write(b"GET / HTTP/1.1\r\nX-Long: " + b"x" * 40_000)
        assert (await asyncio.wait_for(reader.read(), 5)).startswith(b"HTTP/1.1 400")
        writer.close()
    pairs(tmp_path, test)


def test_they_are_let_in_one_after_the_other(tmp_path, monkeypatch):
    """A handshake costs a millisecond of the thread that the game runs in."""
    monkeypatch.setattr(gate, "PACE", 0.05)

    async def test(mac):
        began = time.monotonic()
        lines = [socket.create_connection(("127.0.0.1", mac.hosting.headset_door.port), timeout=5) for _ in range(6)]
        await settles(lambda: len(mac.hosting.strangers.here) == 6)
        assert time.monotonic() - began >= 0.25
        for each in lines:
            each.close()
    pairs(tmp_path, test)


def test_nobody_can_say_that_they_are_somewhere_else(tmp_path):
    """uvicorn believes what a request from this very computer says of where it comes from, unless it is told not to."""
    async def test(mac):
        from websockets.asyncio.client import connect
        async with connect(f"wss://127.0.0.1:{mac.hosting.headset_door.port}/v1/hosted", ssl=headset.trusting(), additional_headers={"X-Forwarded-For": "10.0.0.9"}, proxy=None) as line:
            await settles(lambda: mac.hosting._ends)
            assert {each[0] for each in mac.hosting.strangers.here} == {next(iter(mac.hosting._ends)).client[0]} == {"127.0.0.1"}
            mac.clock.by(5)
            mac.hosting.look()
            assert (await says(line))["code"] == "silent"
    pairs(tmp_path, test)


def test_no_secret_is_in_a_log(tmp_path, caplog):
    caplog.set_level(logging.DEBUG)
    secrets = []

    async def test(mac):
        secrets.extend(mac.pairing.invitation[:2])
        await (await mac.knocks()).asks("qr", proof="A" * 26)
        await (await mac.knocks()).by_code(mac.pairing.invitation.code, rounds=3)
        secrets.append(mac.pairing.invitation.code)
        wearer = await mac.paired()
        await wearer.say("remember")
        await wearer.hears("remembered")
        secrets.extend(wearer.admitted[each] for each in ("device", "secret", "pass"))
    logging.getLogger("websockets").setLevel(logging.WARNING)       # that is the stand-in's
    pairs(tmp_path, test)
    assert len(secrets) == 6 and not [each for each in secrets if each in caplog.text]
