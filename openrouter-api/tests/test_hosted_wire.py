"""What the headset, the service and the Mac's world say to each other when the Mac hosts (#274). The tables are in shared/hosted-wire.json, for Unity as well."""

import asyncio
import hashlib
import json
import struct
from pathlib import Path

import pytest

from headset import Replica, Wearer, pose, says, trusting
from hosting import SECRET, in_the_world, plays, settles
from imagine import hosted, wire
from macworld import World, motion

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-wire.json").read_text(encoding="utf-8"))
BALLS = {"1006": {"asset": "ball", "at": [1.4, 1, -3]}, "1007": {"asset": "ball", "at": [1.5, 1, -3]}}
HAND = {"hand": "r", "at": [1.5, 1.1, -3, 0, 0, 0, 1], "in": 0, "jump": 0}
THROWN = {**HAND, "thrown": True, "v": [0.2, 3.1, 4.8], "spin": [0, 2, 0]}
by_why = {"ids": lambda case: case["why"][:50]}


# ---------------------------------------------------------------------------- the tables

@pytest.mark.parametrize("case", SAID["pose"], **by_why)
def test_a_pose(case):
    data, fields = bytes.fromhex(case["hex"]), case["fields"]
    assert pose(**fields) == data
    said = wire.pose(data)
    assert (said.bits, said.e, said.g, said.n, said.t) == tuple(fields[each] for each in ("bits", "e", "g", "n", "t")) and said.tracked


@pytest.mark.parametrize("case", SAID["motion"], **by_why)
def test_what_moves(case):
    data, fields = bytes.fromhex(case["hex"]), case["fields"]
    assert motion(*(fields[each] for each in ("e", "g", "n", "tick", "rev")), *((each["i"], each["at"], each["q"], each["v"], each["does"]) for each in fields["things"]), speed=fields["speed"]) == data
    said = wire.motion(data)
    assert said == (len(fields["things"]), *(fields[each] for each in ("e", "g", "n", "tick", "rev")))


@pytest.mark.parametrize("reads, case", [(getattr(wire, kind), case) for kind in ("pose", "motion") for case in SAID["bad"][kind]], ids=lambda it: it["why"][:50] if isinstance(it, dict) else it.__name__)
def test_what_is_no_pose_and_no_motion(reads, case):
    with pytest.raises(wire.Fault, match="not_understood"):
        reads(bytes.fromhex(case["hex"]))


def test_the_example_of_the_page_is_the_one_in_the_table():
    page = (Path(__file__).resolve().parents[2] / "docs" / "hosted-play.md").read_text(encoding="utf-8")
    assert SAID["motion"][0]["hex"] in "".join(page.split("\n02010100")[1].split("```")[0].split()).join(["02010100", ""])


@pytest.mark.parametrize("case", SAID["heard"], **by_why)
def test_what_is_read_of_what_comes(case):
    heard = wire.Heard(by_epoch=True)
    heard.anew(7)
    for said, want in case["messages"]:
        try:
            got = "read" if heard.reads(wire.read(json.dumps(said))) else "dropped"
        except wire.Fault as exc:
            got = exc.code
        assert got == want, said


@pytest.mark.parametrize("case", SAID["texts"], **by_why)
def test_what_is_a_message(case):
    text = case.get("text") or ('{"k":"x","x":"' + "x" * (case["fill"] - 16) + '"}' if "fill" in case else '{"k":"act","x":' + "[" * case["repeat"]["open"] + "]" * case["repeat"]["open"] + "}")
    assert "fill" not in case or len(text) == case["fill"]
    try:
        wire.read(text)
        got = None
    except wire.Fault as exc:
        got = exc.code
    assert got == case["code"]


def test_what_is_long_is_counted_in_bytes():
    with pytest.raises(wire.Fault, match="too_long"):
        wire.read('{"k":"' + "ü" * 40_000 + '"}')


@pytest.mark.parametrize("case", SAID["commits"], **by_why)
def test_what_a_headset_does_with_commits(case):
    """Its side, played by the stand-in for it: so the cases are right before Unity has them."""
    has = Replica(case["g"], case["rev"], json.loads(json.dumps(case["things"])))
    for step in case["steps"]:
        has.applied, has.says = [], []
        has.look(step["at"])
        if "comes" in step:
            has.comes(step["comes"], step["at"])
        assert (has.applied, has.says) == (step["applies"], step["says"])
        assert step.get("may_act", has.whole) == has.whole
    ends = case["ends"]
    assert has.rev == ends["rev"] and has.game.get("vars") == ends.get("vars")
    for i, thing in ends.get("things", {}).items():
        assert has.things[i].items() >= thing.items()


@pytest.mark.parametrize("case", SAID["actions"], **by_why)
def test_an_action_is_done_once(case):
    """The world's side, played by the stand-in for it."""
    world = World(case["world"]["g"], case["world"]["rev"], json.loads(json.dumps(case["world"]["things"])))
    steps = [*case["steps"]]
    if then := case.get("then"):
        last = steps[-1][0]["a"]
        steps += [[{**then["act"], "a": last + each}, {"a": last + each, "code": then["code"], "rev": None}] for each in range(1, then["of"] + 1)]
    for said, want in steps + case.get("last", []):
        outcome = world.act(said)
        assert {key: value for key, value in outcome.items() if key not in ("k", "g")} == want
    assert world.rev == case["ends"]["rev"]
    for i, held in case["ends"].get("held", {}).items():
        assert world.things[int(i)]["held"] == held


# ---------------------------------------------------------------------------- what waits, and what goes first

def test_what_goes_first():
    line = wire.Line(by_epoch=True)
    line.newest("motion", b"old")
    line.newest("motion", b"new")
    line.plain({"k": "admitted", "e": 7})
    line.say({"k": "room", "state": "active"}, 7)
    line.newest("beat", "a")
    line.newest("beat", "b")
    line.say({"k": "commit", "e": 8, "n": 99}, 7)
    line.say({"k": "commit"}, 8)
    out = [line.next() for _ in range(7)]
    assert out[0] == "b" and json.loads(out[1]) == {"k": "admitted", "e": 7} and out[5:] == [b"new", None]
    assert [json.loads(each) for each in out[2:5]] == [{"e": 7, "n": 1, "k": "room", "state": "active"}, {"e": 8, "n": 1, "k": "commit"}, {"e": 8, "n": 2, "k": "commit"}]


def test_after_the_last_word_nothing_is_said():
    line = wire.Line(by_epoch=True)
    line.say({"k": "room"}, 1)
    line.newest("beat", "a")
    line.last({"k": "bye", "code": "left"})
    line.last({"k": "bye", "code": "silent"})
    line.say({"k": "room"}, 1)
    assert [json.loads(line.next())["k"], json.loads(line.next()).get("code"), line.over] == ["room", "left", True]


def test_a_number_is_only_given_to_what_goes():
    line = wire.Line(by_epoch=True)
    for kind in ("commit", "room", "outcome", "commit", "no"):
        line.say({"k": kind}, 1)
    line.drop_ordered("commit", "outcome")
    assert [json.loads(line.next()) for _ in range(2)] == [{"e": 1, "n": 1, "k": "room"}, {"e": 1, "n": 2, "k": "no"}] and line.bytes == 0


def test_queue_pressure_counts_utf8_and_only_the_latest_sample(monkeypatch):
    clock = type("Clock", (), {"at": 1.0, "monotonic": lambda self: self.at})()
    monkeypatch.setattr(wire, "time", clock)
    line = wire.Line(by_epoch=True)
    text = '{"k":"commit","text":"深い海"}'
    line.pass_on("commit", text, 1)
    line.newest("motion", b"superseded")
    clock.at = 1.25
    line.newest("beat", '{"k":"beat"}')
    line.newest("motion", b"new")
    clock.at = 1.5
    assert line.bytes == len(text.encode())
    assert line.pressure() == {
        "ordered_bytes": len(text.encode()), "ordered_ms": 500,
        "presence_bytes": 12, "presence_ms": 250,
        "motion_bytes": 3, "motion_ms": 250,
    }
    assert line.next() == '{"k":"beat"}'
    line.drop_ordered("commit")
    assert line.pressure() == {
        "ordered_bytes": 0, "ordered_ms": 0, "presence_bytes": 0, "presence_ms": 0,
        "motion_bytes": 3, "motion_ms": 250,
    }


def test_the_last_commits_are_kept_and_no_more_than_fit(monkeypatch):
    kept = wire.History()
    for rev in range(11, 11 + 2000):
        kept.add(rev, "x")
    assert kept.after(2010, 2010) == [] and len(kept.after(1900, 2010)) == 110
    assert kept.after(985, 2010) is None and kept.after(2011, 2010) is None      # gone, and never been
    assert kept.after(1800, 2010) is None           # there, but a snapshot is sooner
    monkeypatch.setattr(wire.History, "MOST_BYTES", 100)
    for rev in range(2011, 2020):
        kept.add(rev, "x" * 30)
    assert len(kept.after(2016, 2019)) == 3 and kept.after(2015, 2019) is None


def test_history_byte_budgets_count_utf8(monkeypatch):
    kept = wire.History()
    monkeypatch.setattr(wire.History, "MOST_BYTES", 18)
    monkeypatch.setattr(wire.History, "AT_ONCE_BYTES", 12)
    for rev in range(1, 5):
        kept.add(rev, "海海")
    assert kept.after(1, 4) is None
    assert kept.after(2, 4) == ["海海", "海海"]
    monkeypatch.setattr(wire.History, "AT_ONCE_BYTES", 100)
    assert kept.after(0, 4) is None
    assert kept.after(1, 4) == ["海海", "海海", "海海"]


# ---------------------------------------------------------------------------- all of it, over both doors

def test_heartbeat_numbers_continue_on_the_same_carrier_after_reentry(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        first_epoch = wearer.e
        for _ in range(5):
            await wearer.beat()
        await wearer.beat(ready=False)
        assert (await wearer.hears("room"))["state"] == "suspended"
        await asyncio.gather(app.stands(), wearer.enters())
        assert wearer.e == first_epoch + 1
        number = wearer._beats + 1
        await wearer.beat()
        while (said := await wearer.hears("beat", seconds=0.5))["e"] != wearer.e:
            pass
        assert said["n"] == number and number > 7

    plays(tmp_path, test)


def test_the_example_of_the_page_from_end_to_end(tmp_path):
    """The ball that is held, not its twin; an outcome lost with the connection; the goal once."""
    async def test(mac):
        world = World(1, 40, BALLS)
        app, wearer = await in_the_world(mac, world)
        assert wearer.replica.rev == 40 and wearer.told[-2]["k"] == "snapshot"

        await wearer.act("grab", i=1007, **HAND)
        outcome = world.act(await app.hears("act"))
        await app.send_commits()
        await wearer.hears("commit")
        assert outcome["rev"] == wearer.replica.rev == 41 and wearer.replica.things["1007"]["held"] == "r"
        wearer.held = {"l": None, "r": 1007}
        wearer.line.transport.abort()               # and the outcome never comes
        assert (await app.hears("room"))["why"] == "closed" and app.state == "suspended"
        world.goal()                                # a step was under way when the lease ended
        await app.send_commits(41)
        assert (await app.hears("no"))["code"] == "not_now"

        mac.passes(30)
        back = await mac.wearer(before=wearer)
        assert back.state == "recovering" and back.admitted["participant"] == wearer.admitted["participant"] and back.e == 2
        app.told.clear()
        await asyncio.gather(app.stands(), back.enters())
        assert [each["k"] for each in back.told if each["k"] != "room"] == ["commit", "ready"] and back.replica.rev == 42        # no snapshot: only what it lacked
        await back.asks_after(1)
        await app.say(world.act(await app.hears("act")))
        assert (again := await back.hears("outcome"))["code"] == "done" and again["rev"] == 41 and again["again"] is True

        await back.act("release", i=1007, **THROWN)
        outcome = world.act(await app.hears("act"))
        world.goal()
        await app.send_commits()
        await app.say(outcome)
        await back.hears("outcome")
        assert back.replica.rev == 44 and back.replica.game == {"vars": {"score": 2}, "c": "game"}
        assert back.replica.things["1007"]["held"] is None and "1006" not in back.replica.things
        assert world.things[1006] == {"at": [1.4, 1, -3], "held": None, "asset": "ball"} and [each["n"] for each in back.told if each["e"] == 2] == list(range(1, len(back.told) + 1))
    plays(tmp_path, test)


def test_a_ride_fire_goes_in_both_directions(tmp_path):
    async def test(mac):
        case = SAID["ride_fire"]
        shot = case["act"]
        world = World(shot["g"], shot["rev"] - 1)
        app, wearer = await in_the_world(mac, world)
        world.commit([case["ride"]])
        await app.send_commits()
        assert (await wearer.hears("commit"))["changes"] == [case["ride"]]

        await wearer.act(shot["do"], i=shot["i"], t=shot["t"])
        goes = await app.hears("act")
        assert {key: goes[key] for key in shot if key != "n"} == {key: shot[key] for key in shot if key != "n"}
        assert "hand" not in goes
        world.commit([], acts=[shot["a"]])
        await app.send_commits(shot["rev"])
        await app.say(case["outcome"])
        got = await wearer.hears("outcome")
        assert {key: got[key] for key in case["outcome"]} == case["outcome"]
        assert wearer.replica.rev == got["rev"]

    plays(tmp_path, test)


def test_a_lease_only_while_somebody_plays(tmp_path):
    async def test(mac):
        app = await mac.app()
        assert (await app.hears("room"))["state"] == "waiting"

        async def asked():
            """Whether the renewal is answered before the next thing that is always answered."""
            n = await app.renew()
            await app.say({"k": "commit", "g": 1, "prev": 700, "rev": 701, "tick": 0, "changes": []})
            return (said := await app.hears("lease", "no"))["k"] == "lease" and said["n"] == n
        assert not await asked()
        wearer = await mac.wearer()
        await app.hears("room")
        assert not await asked()
        await asyncio.gather(app.stands(), wearer.enters())
        await app.hears("room")
        assert await asked()
        await wearer.say("leave")
        assert [(await app.hears("room"))["state"] for _ in range(2)] == ["ending", "waiting"] and (await wearer.hears("bye"))["code"] == "left"
        assert not await asked()
    plays(tmp_path, test)


def test_a_lease_that_waits_when_the_room_stops_is_not_sent(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        end = mac.hosting.world
        end.line.newest("lease", "{}")
        mac.room.leave(mac.room.conn)
        mac.hosting.flush()
        kinds = []
        while (said := end.line.next()) is not None:
            kinds.append(json.loads(said)["k"])
        assert kinds == ["room", "room"]
    plays(tmp_path, test)


def test_where_the_wearer_is_goes_to_the_world_only_while_it_goes(tmp_path):
    async def test(mac):
        app = await mac.app()
        wearer = await mac.wearer()
        app.told.clear()
        for _ in range(3):
            await wearer.pose()
        await settles(lambda: mac.room._tracked_at)
        await asyncio.gather(app.stands(), wearer.enters())
        await wearer.pose(rig=[1, 2, 3, 90])
        got = await app.hears("pose")
        assert struct.unpack_from("<4f", got, 28) == (1, 2, 3, 90)
        await app.move((1007, [1.5, 0.25, -3], [0, 0, 0, 1], [0, 0, 0], 0))
        assert struct.unpack_from("<I3f", await wearer.hears("motion"), 28) == (1007, 1.5, 0.25, -3)

        old = pose(e=wearer.e, g=1, n=1, bits=1)
        for wrong in (old, pose(e=wearer.e - 1, g=1, n=900, bits=1), pose(e=wearer.e, g=2, n=901, bits=1)):
            await wearer.line.send(wrong)
        wearer._poses = 910
        await wearer.pose(rig=[9, 9, 9, 0])
        assert struct.unpack_from("<f", await app.hears("pose"), 28) == (9,)      # of the three before nothing came
    plays(tmp_path, test)


def _fetch(port: int, path: str, passes: str | None, method: str = "GET") -> tuple[int, bytes]:
    import http.client
    line = http.client.HTTPSConnection("127.0.0.1", port, context=trusting(), timeout=5)
    line.request(method, path, headers={"X-Imagine-Pass": passes} if passes is not None else {})
    answer = line.getresponse()
    said = answer.status, answer.read()
    line.close()
    return said


def test_a_snapshot_is_for_whoever_has_the_seat_in_this_epoch(tmp_path):
    async def test(mac):
        port = mac.hosting.headset_door.port
        assert await asyncio.to_thread(_fetch, port, "/v1/hosted/snapshot/" + "0" * 16, "") == (401, b"")        # nobody has the seat, and no pass is none
        app, wearer = await in_the_world(mac, World(1, 5, BALLS))
        told = next(each for each in wearer.told if each["k"] == "snapshot")
        path = "/v1/hosted/snapshot/" + told["id"]
        status, data = await asyncio.to_thread(_fetch, port, path, wearer.passes)
        assert status == 200 and len(data) == told["bytes"] and hashlib.sha256(data).hexdigest() == told["sha256"] and data == app.world.snapshot()
        for passes in (None, "", "x", wearer.passes[:-1], SECRET):
            assert await asyncio.to_thread(_fetch, port, path, passes) == (401, b"")
            assert await asyncio.to_thread(_fetch, port, "/v1/turn", passes, "POST") == (401, b"")
        for there in ("/v1/turn", "/v1/health", "/control/status", "/control/world", "/v1/hosted/snapshot/" + "f" * 16, "/v1/audio/x"):
            assert (await asyncio.to_thread(_fetch, port, there, wearer.passes))[0] == 404
        back = await mac.wearer(before=wearer)          # a new epoch
        assert await asyncio.to_thread(_fetch, port, path, wearer.passes) == (401, b"")
        assert (await asyncio.to_thread(_fetch, port, path, back.passes))[0] == 200
        await back.say("leave")
        await back.hears("bye")
        assert await asyncio.to_thread(_fetch, port, path, back.passes) == (401, b"")
        assert mac.hosting.snapshot is None         # 4 MB that nobody will ask for
    plays(tmp_path, test)


def test_a_world_that_is_too_big_is_not_sent(tmp_path, monkeypatch):
    monkeypatch.setattr(hosted, "MOST_SNAPSHOT", 1000)

    async def test(mac):
        app, wearer = await mac.app(), await mac.wearer()
        await wearer.beat()
        await wearer.pose()
        await wearer.say("enter", g=0, rev=0, holding={})
        await app.hears("prepare")
        head = json.dumps({"op": "snapshot", "v": 1, "g": 1, "rev": 0, "tick": 0}).encode() + b"\n"
        assert await asyncio.to_thread(app.put, "0" * 16, b"no snapshot\n") == 422
        assert await asyncio.to_thread(app.put, "0" * 16, head, "x" * 40) == 401
        assert await asyncio.to_thread(app.put, "0" * 16, head + b"{}\n" * 400) == 413
        assert (await wearer.hears("no"))["code"] == "too_big" and wearer.state == "connected"
        await app.say({"k": "ready", "g": 1, "rev": 0, "tick": 0, "snapshot": "0" * 16})
        assert (await app.hears("no"))["code"] == "not_understood"
        await asyncio.gather(app.stands(), wearer.enters())
    plays(tmp_path, test)


def test_a_commit_that_is_missing_is_sent_again_or_everything_is(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        for _ in range(4):
            app.world.goal()
        await app.send_commits()
        await settles(lambda: mac.room.rev == 4)
        await wearer.say("want", g=1, **{"from": 3})
        got = [(await wearer.hears("commit"))["rev"] for _ in range(6)]
        assert got == [1, 2, 3, 4, 3, 4] and wearer.replica.rev == 4 and wearer.replica.game["vars"] == {"score": 4}
        await wearer.say("want", g=1, **{"from": 9})
        assert (await wearer.hears("resync"))["why"] == "lost"
        await wearer.hears("room")
        assert wearer.state == "recovering"
        await asyncio.gather(app.stands(), wearer.enters())
        await wearer.say("want", g=1, **{"from": 0})
        assert (await wearer.hears("resync"))["why"] == "lost"
    plays(tmp_path, test)


@pytest.mark.parametrize("commits, detail", [(259, ""), (64, "雪" * 6000)], ids=["message count", "UTF-8 payload bytes"])
def test_a_headset_that_falls_behind_begins_again_where_the_world_is(tmp_path, commits, detail):
    """What it was not told is not dropped in silence."""
    async def test(mac):
        app, wearer = await in_the_world(mac)
        line = mac.room.conn.line
        for rev in range(1, commits + 1):
            text = wire.body({"k": "commit", "g": 1, "prev": rev - 1, "rev": rev, "tick": rev, "changes": [{"c": "set", "i": 1, "detail": detail}]})
            assert mac.room.take(1, rev - 1, rev, rev, text) is None
            line.pass_on("commit", text, mac.room.epoch)
        mac.hosting.flush()
        assert [each.kind for each in line.waiting] == ["resync", "room"] and mac.room.state == "recovering"
        app.world.rev = commits
        app.has = commits
        await wearer.hears("resync")
        await wearer.hears("room")
        await asyncio.gather(app.stands(), wearer.enters())
        assert wearer.replica.rev == commits and wearer.told[-2]["k"] == "snapshot"
    plays(tmp_path, test)


@pytest.mark.parametrize("says_it, code", [
    (lambda w: w.line.send("x" * 65_537), "too_long"),
    (lambda w: w.line.send("{"), "not_understood"),
    (lambda w: w.line.send(b"\x01\x01"), "not_understood"),
    (lambda w: w.line.send(json.dumps({"k": "leave", "e": w.e, "n": 9})), "out_of_order"),
    (lambda w: w.say("act", a=0, do="grab"), "not_understood"),
    (lambda w: w.say("enter", g=0, rev=0, holding=[1]), "not_understood"),
], ids=["long", "no json", "no pose", "a gap", "no action", "no hands"])
def test_what_ends_a_connection(tmp_path, says_it, code):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        await says_it(wearer)
        assert (await wearer.hears("bye"))["code"] == code
        await asyncio.wait_for(wearer.line.wait_closed(), 5)
        await app.hears("room")
        assert app.state == "suspended" and mac.room.why == "closed"          # it may connect again
    plays(tmp_path, test)


@pytest.mark.parametrize("answered, many", [(False, 33), (True, 101)], ids=["32 unanswered", "100 a second"])
def test_too_much_ends_it_too(tmp_path, answered, many):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        await settles(lambda: mac.room.state == "active")
        mac.passes(1)
        for a in range(1, many + 1):
            if answered:
                mac.room.conn.unanswered.clear()
            await wearer.act("press", i=1)
            if answered and a < many:
                await app.hears("act")
        assert (await wearer.hears("bye"))["code"] == "too_fast"
        if not answered:
            assert [(await app.hears("act"))["a"] for _ in range(32)] == list(range(1, 33))
    plays(tmp_path, test)


def test_nothing_is_done_while_the_world_stands(tmp_path):
    async def test(mac):
        app, wearer = await mac.app(), await mac.wearer()
        app.told.clear()
        await wearer.act("grab", i=1007, **HAND)
        assert (said := await wearer.hears("outcome"))["code"] == "not_now" and said["a"] == 1
        await app.hears("room")
        await asyncio.gather(app.stands(), wearer.enters())
        await wearer.beat(ready=False)
        await wearer.hears("room")
        await wearer.act("grab", i=1007, **HAND)
        assert (await wearer.hears("outcome"))["code"] == "not_now" and wearer.state == "suspended"
        await wearer.say("leave")
        await wearer.hears("bye")
        await app.hears("room")
        assert not [each for each in app.told if each["k"] == "act"]
    plays(tmp_path, test)


def test_a_headset_that_comes_by_another_connection_is_let_go_of_by_the_old_one(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        back = await mac.wearer(before=wearer)
        assert (await wearer.hears("bye"))["code"] == "replaced"
        await asyncio.wait_for(wearer.line.wait_closed(), 5)
        await asyncio.gather(app.stands(), back.enters())
        assert mac.room.state == "active" and mac.room.conn.heard.e == back.e == wearer.e + 1
    plays(tmp_path, test)


def test_an_old_connection_that_is_not_quite_gone_can_do_nothing_in_the_new_epoch(tmp_path):
    """Its last word may wait for a second behind what it does not read. By then the headset plays on by another."""
    async def test(mac):
        app, wearer = await in_the_world(mac)
        said, old = asyncio.Queue(), hosted.End(mac.hosting.headset_door, ("127.0.0.1", 1), True)

        def comes(text):
            said.put_nowait({"type": "websocket.receive", "text": text})
        comes('{"k":"hello","device":"A"}')
        hears = asyncio.create_task(mac.hosting._hear_headset(old, said.get))
        await settles(lambda: mac.room.conn is old)
        back = await mac.wearer(before=wearer)
        await asyncio.gather(app.stands(), back.enters())
        await settles(lambda: mac.room.state == "active")
        comes(json.dumps({"k": "act", "e": old.heard.e, "n": 1, "g": 1, "a": 1, "do": "grab", "i": 1007, **HAND}))
        comes(json.dumps({"k": "leave", "e": old.heard.e, "n": 2}))
        await settles(said.empty)
        await back.act("press", i=1)
        assert (await app.hears("act"))["do"] == "press" and mac.room.state == "active"
        hears.cancel()
    plays(tmp_path, test)


def test_what_the_world_says_of_an_epoch_that_is_over_is_not_taken(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        back = await mac.wearer(before=wearer)
        await asyncio.gather(app.stands(), back.enters())
        await settles(lambda: mac.room.state == "active")
        app.world.goal()
        app.e = 1
        await app.say(app.world.commits[-1])
        await app.say({"k": "outcome", "g": 1, "a": 1, "code": "done", "rev": 1})
        await app.move((1007, [0, 0, 0], [0, 0, 0, 1], [0, 0, 0], 0))
        app.e = 2
        await app.say({"k": "outcome", "g": 1, "a": 2, "code": "no_such", "rev": None})
        assert (await back.hears("outcome", "commit", "motion"))["a"] == 2 and mac.room.rev == 0
        await app.send_commits()
        assert (await back.hears("commit"))["rev"] == 1
    plays(tmp_path, test)


def test_a_headset_that_asks_and_does_not_read_is_let_go_of(tmp_path):
    """What answers it is nothing that could be left out."""
    async def test(mac):
        app, wearer = await in_the_world(mac)
        await settles(lambda: mac.room.state == "active")
        for _ in range(257):
            mac.room.conn.line.say({"k": "no", "code": "out_of_order"}, 1)
        mac.hosting.flush()
        assert (await wearer.hears("bye"))["code"] == "too_fast"
    plays(tmp_path, test)


def test_one_world_at_a_time_and_only_the_apps(tmp_path):
    async def test(mac):
        app = await mac.app()
        other = await mac.app(authority="b" * 16)
        assert other.hello["code"] == "busy"
        with pytest.raises(Exception, match="403"):
            import macworld
            await macworld.App(World(), mac.hosting.world_door.port, "x" * 40).open()
        assert app.hello == {"k": "hello", "instance": "1" * 16, "g": 0, "rev": 0}
    plays(tmp_path, test)


def test_a_world_that_was_away_for_a_moment_goes_on_with_all_it_had(tmp_path):
    async def test(mac):
        world = World(1, 0, BALLS)
        app, wearer = await in_the_world(mac, world)
        app.line.transport.abort()
        assert (await wearer.hears("room"))["why"] == "world_lost"
        world.goal()
        world.goal()
        mac.passes(3)
        app = await mac.app(world)
        assert app.hello == {"k": "hello", "instance": "1" * 16, "g": 1, "rev": 0}
        assert (await wearer.hears("resync"))["why"] == "world_lost"
        await asyncio.gather(app.stands(), wearer.enters())
        assert wearer.replica.rev == 2 and wearer.e == 2 and not [each for each in wearer.told if each["k"] == "snapshot"][1:]
    plays(tmp_path, test)


def test_a_load_is_told_and_entered_like_any_world(tmp_path):
    async def test(mac):
        world = World(1, 3, BALLS)
        app, wearer = await in_the_world(mac, world)
        world.g, world.rev, world.commits = 2, 0, []
        await app.say({"k": "world", "g": 2, "why": "load"})
        assert (said := await wearer.hears("world"))["g"] == 2 and said["why"] == "load"
        await wearer.hears("room")
        await asyncio.gather(app.stands(), wearer.enters())
        assert (wearer.replica.g, wearer.replica.rev) == (2, 0) and wearer.state == "active"
    plays(tmp_path, test)


def test_a_world_that_is_replaced_just_as_somebody_comes_in_is_not_missed(tmp_path):
    """The app does not know of the new epoch yet when it says so."""
    async def test(mac):
        app = await mac.app()
        await app.hears("room")
        await mac.wearer()
        await app.say({"k": "world", "g": 2, "why": "load"})
        assert app.e == 0
        await settles(lambda: mac.room.g == 2)
    plays(tmp_path, test)


def test_one_that_reads_nothing_is_cut_off(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        end = mac.room.conn
        wearer.line.transport.pause_reading()
        for rev in range(1, 60):
            end.line.newest("motion", bytes(16_000))
            end.line.pass_on("room", '{"k":"room","x":"' + "x" * 60_000 + '"}', 1)
            await asyncio.sleep(0)
        mac.room.end("ended")
        mac.hosting.flush()
        mac.passes(1.5)
        await settles(lambda: end not in mac.hosting._ends)
        assert mac.room.state == "waiting"
    plays(tmp_path, test)
