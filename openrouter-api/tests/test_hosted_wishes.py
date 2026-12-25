"""What the wearer says and what comes back, over the two doors (#282 #302). What becomes of a wish is in test_hosted_turns.py."""

import asyncio
import io
import json
import wave

import pytest

from headset import Upload, asks
from hosting import in_the_world, plays, settles
from imagine import hosted
from macworld import World

A, B, C = "a" * 16, "b" * 16, "c" * 16


def recording(seconds: float = 1.0, rate: int = 16000) -> bytes:
    out = io.BytesIO()
    with wave.open(out, "wb") as wav:
        wav.setnchannels(1)
        wav.setsampwidth(2)
        wav.setframerate(rate)
        wav.writeframes(bytes(round(seconds * rate) * 2))
    return out.getvalue()


def test_a_wish_from_end_to_end(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac, World(1, 5, {}))
        port, wishes = mac.hosting.headset_door.port, mac.hosting.wishes
        status, turn = await wearer.wishes(port, A, "I prefer a lighthouse", X_Talk_To="Rosa", X_Preferences="soft=stone")
        assert (status, turn["state"], turn["request"], turn["by"], turn["asked"]) == (200, "heard", A, "wearer", 0) and "k" not in turn
        said = await app.hears("wish")
        assert {key: value for key, value in said.items() if key not in ("e", "n")} == {"k": "wish", "request": A, "to": "rosa"}
        words = wishes.begins(A, lambda *_: None)
        assert (words.text, words.to, words.preferences) == ("I prefer a lighthouse", "rosa", "soft=stone")
        wishes.goes(A)
        wishes.wrote(A, {"op": "sky", "time": "dusk"})
        wishes.wrote(A, {"op": "say", "text": "There's your lighthouse."})
        wishes.wrote(A, {"op": "done", "outcome": "world_changed"})
        wishes.written(A)
        mac.hosting.flush()
        app.world.commit([{"c": "put", "by": [A, 1]}])
        await app.send_commits()
        await app.say({"k": "played", "request": A, "line": 3, "landed": 1, "usable": False, "over": "done", "g": 1, "rev": 6})
        while (last := await wearer.hears("commit", "turn", "told")) and last.get("state") != "done":
            pass
        heard = [(each["k"], each.get("rev") if each["k"] == "commit" else each.get("state") or each.get("i")) for each in wearer.told if each["k"] in ("commit", "turn", "told")]
        assert heard == [("turn", "asking"), ("commit", 6), ("turn", "building"), ("told", 1), ("turn", "done")], "and never the words before what they speak of"
        await wearer.say("ask", request=A, had=0)
        assert (await wearer.hears("told"))["s"]["text"] == "There's your lighthouse." and (await wearer.hears("turn"))["state"] == "done"
        await wearer.say("ask", request=B, had=0)
        assert (await wearer.hears("turn"))["state"] == "unknown"
        await wearer.wishes(port, C, "a boat")
        await wearer.say("stop")
        assert (await wearer.hears("turn"))["state"] == "stopped" and (await app.hears("stop"))["request"] == C
        assert not any("lighthouse" in json.dumps(each) for each in app.told)
        await wearer.say("leave")
        await wearer.hears("bye")
        assert wishes._all == {}
        mac.hosting.traces.close()
        traced = "".join(path.read_text() for path in (tmp_path / "trace").iterdir())
        ends = [json.loads(line) for line in traced.splitlines() if '"turn_over"' in line]
        assert [(each["request_id"], each["details"]["outcome"]) for each in ends] == [(A, "done"), (C, "stopped")] and ends[0]["revision"] == 6 and "lighthouse" not in traced and "stone" not in traced
    plays(tmp_path, test)


def test_the_same_one_twice_at_the_same_moment_is_one(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        port, data = mac.hosting.headset_door.port, recording(3)
        answers = await asyncio.gather(*(wearer.wishes(port, A, data) for _ in range(4)))
        assert [(status, turn["state"]) for status, turn in answers] == [(200, "heard")] * 4
        await wearer.wishes(port, B, "a boat")
        assert (await app.hears("wish"))["request"] == A and (await app.hears("wish"))["request"] == B
        assert not mac.hosting.wishes._coming
    plays(tmp_path, test)


def test_nobody_without_the_pass_has_a_body_read(tmp_path):
    async def test(mac):
        port = mac.hosting.headset_door.port
        _app, wearer = await in_the_world(mac)
        path = f"/v1/hosted/wish/{wearer.admitted['participant']}/{A}"
        for passes in (None, "", wearer.passes[:-1]):
            async with Upload(port, "POST", path, passes, 1_000_000) as line:           # and not a byte of that comes
                assert await line.answer(1) == (401, b"")
        assert not mac.hosting.wishes._all and not mac.hosting.wishes._coming
    plays(tmp_path, test)


def test_a_pass_that_is_over_when_the_words_are_there_lets_nothing_in(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        port, data = mac.hosting.headset_door.port, recording()
        async with Upload(port, "POST", f"/v1/hosted/wish/{wearer.admitted['participant']}/{A}", wearer.passes, len(data), "audio/wav") as line:
            await line.sends(data[:9000])
            await settles(lambda: mac.hosting.wishes._coming)
            back = await mac.wearer(before=wearer)
            await line.sends(data[9000:])
            assert await line.answer() == (401, b"")
        assert not mac.hosting.wishes._all
        assert (await back.wishes(port, A, data))[1]["code"] == "not_now"
        await asyncio.gather(app.stands(), back.enters())
        assert (await back.wishes(port, A, data))[1]["state"] == "heard"
    plays(tmp_path, test)


def test_words_that_do_not_come_whole_have_never_been(tmp_path, monkeypatch):
    monkeypatch.setattr(hosted, "ARRIVES", 0.3)

    async def test(mac):
        _app, wearer = await in_the_world(mac)
        port, wishes, data = mac.hosting.headset_door.port, mac.hosting.wishes, recording()
        path = f"/v1/hosted/wish/{wearer.admitted['participant']}/{A}"
        async with Upload(port, "POST", path, wearer.passes, len(data), "audio/wav") as line:
            await line.sends(data[:-1])
            await settles(lambda: wishes._coming)
        await settles(lambda: not wishes._coming, "its place was not given back")
        async with Upload(port, "POST", path, wearer.passes, len(data), "audio/wav") as line:
            await line.sends(data[:-1])
            assert (await line.answer())[0] == 408
        assert not wishes._coming and not wishes._all
        assert (await wearer.wishes(port, A, data))[1]["state"] == "heard"
    plays(tmp_path, test)


@pytest.mark.parametrize("said, kind, status, code", [
    (b"RIFF", "audio/wav", 400, "bad_sound"), (recording(1, 8000), "audio/wav", 400, "bad_sound"), (recording(0), "audio/wav", 400, "bad_sound"),
    (recording(31), "audio/wav", 413, "wish_too_long"), (bytes(1_100_001), "audio/wav", 413, "wish_too_long"), (json.dumps({"text": "x" * 4100}).encode(), "application/json", 413, "wish_too_long"),
    (b'{"text":"  "}', "application/json", 400, "nothing_said"), (b"[]", "application/json", 400, "nothing_said"), (b"{", "text/plain", 400, "nothing_said"), (b'{"text":7}', "application/json", 400, "nothing_said"),
], ids=lambda it: str(it)[:20])
def test_what_is_no_wish(tmp_path, said, kind, status, code):
    async def test(mac):
        _app, wearer = await in_the_world(mac)
        path = f"/v1/hosted/wish/{wearer.admitted['participant']}/{A}"
        answered, told = await asks(mac.hosting.headset_door.port, "POST", path, wearer.passes, said, kind)
        assert (answered, told["code"]) == (status, code) and told["message"]
        assert not mac.hosting.wishes._all and not mac.hosting.wishes._coming
    plays(tmp_path, test)


def test_what_is_refused_is_told_to_whoever_still_sends(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        port, data = mac.hosting.headset_door.port, recording(30)
        path = "/v1/hosted/wish/"
        assert (await asks(port, "POST", f"{path}{'0' * 16}/{A}", wearer.passes, data, "audio/wav"))[1]["code"] == "unknown"
        assert (await wearer.wishes(port, A, "a boat"))[0] == 200
        assert [(status, said["code"]) for status, said in [await wearer.wishes(port, A, data)]] == [(409, "reused")]
        for i in range(7):
            assert (await wearer.wishes(port, f"{i:016x}", "a boat"))[0] == 200
        assert (await wearer.wishes(port, B, data))[1]["code"] == "full"
        await wearer.beat(ready=False)
        await settles(lambda: mac.room.state == "suspended")
        assert (await wearer.wishes(port, B, data))[1]["code"] == "not_now"
        async with Upload(port, "POST", f"{path}{'0' * 16}/{B}", wearer.passes, len(data), "audio/wav") as line:
            await line.sends(data[:-1])
            with pytest.raises(TimeoutError):
                await line.answer(0.1)
            await line.sends(data[-1:])
            assert (await line.answer())[1]["code"] == "unknown"
        for bad in (f"{path}{A}", f"{path}x/{A}", f"{path}{wearer.admitted['participant']}/{A}0"):
            assert (await asks(port, "POST", bad, wearer.passes, b"{}"))[0] == 404
        assert len([each for each in app.told if each["k"] == "wish"]) <= 8
    plays(tmp_path, test)


@pytest.mark.parametrize("who, said", [
    ("wearer", {"k": "ask", "request": "x", "had": 0}), ("wearer", {"k": "ask", "request": A}), ("wearer", {"k": "stop", "request": 7}),
    ("app", {"k": "played", "request": A, "line": 1, "landed": 0, "usable": 1, "over": None, "g": 1, "rev": 0}), ("app", {"k": "played", "request": A, "line": 1, "landed": 0, "usable": True, "over": "sure", "g": 1, "rev": 0}),
    ("app", {"k": "played", "request": A, "line": -1, "landed": 0, "usable": True, "over": None, "g": 1, "rev": 0}), ("app", {"k": "world", "g": 2, "why": "load", "request": "x"}),
])
def test_what_makes_no_sense_ends_a_connection(tmp_path, who, said):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        if who == "app":
            await app.say(said)
            assert (await app.hears("bye"))["code"] == "not_understood"
        else:
            await wearer.say(said.pop("k"), **said)
            assert (await wearer.hears("bye"))["code"] == "not_understood"
    plays(tmp_path, test)


def test_another_world_that_came_of_a_wish(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        port, wishes = mac.hosting.headset_door.port, mac.hosting.wishes
        for request in (A, B):
            await wearer.wishes(port, request, "undo that")
        wishes.begins(A, lambda *_: None)
        wishes.goes(A)
        app.world.g, app.world.rev = 2, 0
        await app.say({"k": "world", "g": 2, "why": "history", "request": A})
        await wearer.hears("room")
        await asyncio.gather(app.stands(), wearer.enters())
        await app.say({"k": "played", "request": A, "line": 0, "landed": 0, "usable": False, "over": "done", "g": 2, "rev": 0})
        assert ((said := await wearer.hears("turn"))["request"], said["state"]) == (A, "done")
        app.world.g = 3
        await app.say({"k": "world", "g": 3, "why": "load"})
        await settles(lambda: wishes._all[B].over)
        assert wishes._all[B].code == "old_world"
    plays(tmp_path, test)


def test_a_headset_that_is_behind_asks_after_what_was_thrown_away(tmp_path, monkeypatch):
    monkeypatch.setattr(hosted, "MOST_WAITING", 20)

    async def test(mac):
        app, wearer = await in_the_world(mac)
        wishes = mac.hosting.wishes
        await wearer.wishes(mac.hosting.headset_door.port, A, "a harbour")
        wishes.begins(A, lambda *_: None)
        wishes.goes(A)
        for n in range(30):
            wishes.wrote(A, {"op": "note", "text": str(n)})
        wishes.played(A, 30, 0, False, None, None, 1, 0)        # all in one step, so nothing of it can have gone
        mac.hosting.flush()
        assert (await wearer.hears("resync"))["why"] == "behind"
        assert not [each for each in wearer.told if each["k"] == "told"]
        await wearer.hears("room")
        await asyncio.gather(app.stands(), wearer.enters())
        for had in (0, 16):
            await wearer.say("ask", request=A, had=had)
            assert (await wearer.hears("turn"))["told"] == 30
        assert [each["i"] for each in wearer.told if each["k"] == "told"] == list(range(1, 31))
    plays(tmp_path, test)


def test_the_world_is_told_again_when_it_was_away(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        await wearer.wishes(mac.hosting.headset_door.port, A, "a harbour", X_Talk_To="rosa")
        await app.hears("wish")
        app.line.transport.abort()
        await settles(lambda: mac.room.state == "suspended")
        again = await mac.app(app.world)
        said = await again.hears("wish")
        assert (said["request"], said["to"]) == (A, "rosa")
    plays(tmp_path, test)


def test_what_the_world_says_of_a_wish_is_taken_while_it_stands(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        await wearer.wishes(mac.hosting.headset_door.port, A, "how do I sail?")
        mac.hosting.wishes.begins(A, lambda *_: None)
        mac.hosting.wishes.goes(A)
        was = app.e
        back = await mac.wearer(before=wearer)
        await settles(lambda: mac.room.epoch != was)
        await app.say({"k": "played", "request": A, "line": 0, "landed": 0, "usable": False, "over": "done", "g": 1, "rev": 0})     # W knows of no other epoch yet
        await settles(lambda: mac.hosting.wishes._all[A].over)
        await asyncio.gather(app.stands(), back.enters())
        await back.say("ask", request=A, had=0)
        assert (await back.hears("turn"))["state"] == "done"
    plays(tmp_path, test)


def test_what_a_headset_can_play_is_known_as_long_as_it_has_the_seat(tmp_path):
    async def test(mac):
        wearer = await mac.paired()
        assert mac.hosting.caps == ("play-v1", "edits-v1", "structures-v2")
        await wearer.say("leave")
        await wearer.hears("bye")
        assert mac.hosting.caps == ()
    plays(tmp_path, test, pairs=True)
