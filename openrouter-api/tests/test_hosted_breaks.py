"""
The line breaks, at each moment of a turn: every row of the table in docs/hosted-play.md, "When the world stands", by the count of what a provider was
asked and by what the wearer is shown. Then all else that could make a turn begin twice, or go on for nobody.
"""

import asyncio

import pytest

from building import BALL, SAID, built
from headset import Upload
from hosting import settles
from imagine import config, provider, tts
from test_hosted_wishes import recording

A, B, C = "a" * 16, "b" * 16, "c" * 16
DONE = {"op": "done"}
BOX = {"op": "spawn", "id": "box", "asset": "crate", "at": [1, 0, 1]}
AFTER = 61                      # the seat is kept for a minute


async def over(it, request: str) -> list:
    """What was shown of it, when it is."""
    await settles(lambda: request not in it.player.asked.told and it.player.asked._to_send[:1] != [request], "it did not end")
    return it.shown(request)


async def gone(it, request: str) -> list:
    """The seat is free, everything is broken off, and the headset comes back as somebody new."""
    asked = it.paid
    it.mac.passes(AFTER)
    assert it.wishes._all == {} and it.wishes.participant is None
    await settles(lambda: all(call.gone or call.answered.is_set() for call in it.provider.calls), "a provider still writes for nobody")
    await it.player.back()
    await asyncio.sleep(0.05)
    assert it.paid == asked, "and nobody asks again"
    assert request not in it.player.asked.told
    return it.shown(request)


# ---- the table, row by row

@pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])
def test_before_all_the_words_are_there(tmp_path, monkeypatch, later):
    async def test(it):
        words = recording()
        path = f"/v1/hosted/wish/{it.player.wearer.admitted['participant']}/{A}"
        async with Upload(it.mac.hosting.headset_door.port, "POST", path, it.player.wearer.passes, len(words), "audio/wav") as line:
            await line.sends(words[:-1])
            await settles(lambda: it.wishes._coming)
            await it.lost()
        await settles(lambda: not it.wishes._coming)
        assert it.wishes._all == {} and it.paid == it.recogniser.asked == 0
        if later:
            it.player.asked._to_send.append(A)              # it knows that the last of it never left
            assert await gone(it, A) == ["not_sent"]
            return
        await it.player.back()
        await it.player.says(A, words)
        await (await it.provider.call(1)).ends(BALL, SAID, DONE)
        assert (await over(it, A))[-1] == "done" and it.paid == it.recogniser.asked == 1
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])
def test_when_the_service_has_them_and_the_headset_does_not_know(tmp_path, monkeypatch, later):
    async def test(it):
        words = recording()
        leased = it.site.builds.leased
        leased(False)                                       # so that it has not asked for it when the line breaks
        it.site.builds.leased = lambda on: None
        path = f"/v1/hosted/wish/{it.player.wearer.admitted['participant']}/{A}"
        it.player.said[A], it.player.asked._to_send, it.player.asked._when = words, [A], "sent"
        it.player.asked._sent.add(A)
        async with Upload(it.mac.hosting.headset_door.port, "POST", path, it.player.wearer.passes, len(words), "audio/wav") as line:
            await line.sends(words)
            await settles(lambda: A in it.wishes._all)      # and the answer is lost with the line
        it.player.asked.answered()
        await it.lost()
        assert it.wishes._all[A].state == "heard" and it.paid == it.recogniser.asked == 0
        if later:
            assert await gone(it, A) == ["unknown"]
            return
        it.site.builds.leased = leased
        await it.player.back()
        await (await it.provider.call(1)).ends(BALL, SAID, DONE)
        assert (await over(it, A))[-1] == "done" and list(it.wishes._all) == [A] and it.paid == it.recogniser.asked == 1
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])
def test_when_no_provider_was_asked(tmp_path, monkeypatch, later):
    async def test(it):
        it.recogniser.go.clear()
        await it.player.says(A, recording())
        await settles(lambda: it.recogniser.asked)
        await it.lost()
        it.recogniser.go.set()
        await settles(lambda: it.wishes._all[A].i == 1, "it is made out all the same")
        await asyncio.sleep(0.05)
        assert it.paid == 0
        if later:
            assert await gone(it, A) == ["heard", "transcribing", "unknown"] and it.paid == 0
            return
        await it.player.back()
        await (await it.provider.call(1)).ends(BALL, SAID, DONE)
        assert (await over(it, A))[-1] == "done" and it.paid == it.recogniser.asked == 1
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])
def test_when_a_provider_was_asked_and_nothing_has_landed(tmp_path, monkeypatch, later):
    async def test(it):
        await it.player.says(A, "a ball and a box")
        call = await it.provider.call(1)
        await it.lost()
        await call.writes(BALL)
        await settles(lambda: any(stmt["op"] == "spawn" for _, stmt in it.site.lines), "what has been asked goes on")
        assert it.site.app.world.rev == 0 and it.wishes._all[A].landed == 0
        if later:
            assert (await gone(it, A))[-1] == "unknown" and call.gone and it.site.app.world.rev == 0
            return
        await it.player.back()
        await call.ends(BOX, SAID, DONE)
        assert (await over(it, A))[-3:] == ["building", SAID["text"], "done"]
        assert it.paid == 1 and [each["changes"][0]["statement"]["id"] for each in it.player.wearer.told if each["k"] == "commit"] == ["ball", "box"]
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])
def test_when_a_part_has_landed(tmp_path, monkeypatch, later):
    async def test(it):
        await it.player.says(A, "a ball and a box")
        call = await it.provider.call(1)
        await call.writes(BALL)
        await settles(lambda: it.shown(A)[-1:] == ["building"])
        await it.lost()
        await call.writes(BOX)
        await asyncio.sleep(0.05)
        assert it.site.app.world.rev == 1
        if later:
            assert (await gone(it, A))[-1] == "unknown" and call.gone and (it.site.app.world.g, it.site.app.world.rev) == (2, 0), "whoever comes next finds nothing of it, and nothing more lands"
            return
        await it.player.back()
        await call.ends(SAID, DONE)
        assert (await over(it, A))[-2:] == [SAID["text"], "done"] and it.shown(A).count("building") <= 2
        assert it.paid == 1 and it.site.app.world.rev == it.player.wearer.replica.rev == 2 and it.wishes._all[A].landed == 2
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])
def test_when_all_is_written_and_not_all_played(tmp_path, monkeypatch, later):
    async def test(it):
        it.site.plays = False
        await it.player.says(A, "a ball and a box")
        await (await it.provider.call(1)).ends(BALL, BOX, SAID, DONE)
        await settles(lambda: it.wishes._all[A].written)
        await it.lost()
        await it.site.goes_on()
        assert it.site.app.world.rev == 0, "it plays nothing without a lease"
        if later:
            assert (await gone(it, A))[-1] == "unknown" and it.site.app.world.rev == 0
            return
        await it.player.back()
        assert (await over(it, A))[-2:] == [SAID["text"], "done"] and it.paid == 1 and it.site.app.world.rev == 2
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("later", [False, True], ids=["within the minute", "later"])
def test_when_all_has_landed_and_the_headset_does_not_know(tmp_path, monkeypatch, later):
    async def test(it):
        await it.player.says(A, "a ball")
        call = await it.provider.call(1)
        await call.writes(BALL)
        await settles(lambda: it.shown(A)[-1:] == ["building"])
        it.player._reading.cancel()                         # nothing that comes from now on is seen
        await call.ends(SAID, DONE)
        await settles(lambda: it.wishes._all[A].over)
        await it.lost()
        if later:
            assert (await gone(it, A))[-1] == "unknown"
            return
        await it.player.back()
        assert (await over(it, A))[-2:] == [SAID["text"], "done"] and it.paid == 1
    built(tmp_path, monkeypatch, test)


# ---- what else could make it begin twice, or go on for nobody

def test_the_same_words_twice_at_once_are_one_turn(tmp_path, monkeypatch):
    """The system of a headset may send a request twice by itself, and the first may be slower."""
    async def test(it):
        port, words = it.mac.hosting.headset_door.port, recording(3)
        await asyncio.gather(*(it.player.wearer.wishes(port, A, words) for _ in range(3)))
        call = await it.provider.call(1)
        await it.player.wearer.wishes(port, A, words)
        await call.ends(BALL, SAID, DONE)
        await settles(lambda: it.wishes._all[A].over)
        assert (await it.player.wearer.wishes(port, A, words))[1]["state"] == "done"
        await asyncio.sleep(0.05)
        assert it.paid == it.recogniser.asked == 1 and [status for _, status, _ in it.site.answers] == [200]
    built(tmp_path, monkeypatch, test)


def test_wishes_go_one_after_the_other(tmp_path, monkeypatch):
    async def test(it):
        for request, words in ((A, "a ball"), (B, "a box"), (C, "a boat")):
            await it.player.says(request, words)
        first = await it.provider.call(1)
        await it.lost()
        await it.player.back()
        assert it.paid == 1 and "a ball" in first.content
        await first.ends(BALL, SAID, DONE)
        second = await it.provider.call(2)
        assert "a box" in second.content
        await it.player.wearer.say("stop", request=C)
        await second.ends(BOX, DONE)
        assert (await over(it, B))[-1] == "done" and (await over(it, C))[-2:] == ["stopped", "cost nothing"]
        assert it.paid == 2
    built(tmp_path, monkeypatch, test)


def test_stopped_before_a_provider_was_asked(tmp_path, monkeypatch):
    async def test(it):
        it.recogniser.go.clear()
        await it.player.says(A, recording())
        await settles(lambda: it.recogniser.asked)
        await it.player.wearer.say("stop")
        assert (await over(it, A))[-2:] == ["stopped", "cost nothing"]
        it.recogniser.go.set()
        await asyncio.sleep(0.05)
        assert it.paid == 0
        await it.player.says(B, "a box")
        await (await it.provider.call(1)).ends(BOX, DONE)
        assert (await over(it, B))[-1] == "done", "and the next one goes as ever"
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("away", [False, True], ids=["in the world", "while it stands"])
def test_stopped_when_a_part_has_landed(tmp_path, monkeypatch, away):
    async def test(it):
        await it.player.says(A, "a ball and a box")
        call = await it.provider.call(1)
        await call.writes(BALL)
        await settles(lambda: it.shown(A)[-1:] == ["building"])
        if away:
            await it.player.wearer.beat(ready=False)
            await settles(lambda: it.mac.room.state == "suspended")
        await it.player.wearer.say("stop", request=A)
        assert (await over(it, A))[-2:] == ["stopped", "may have cost something"]
        await settles(lambda: call.gone, "it is broken off at the provider's too")
        await settles(lambda: it.site.restored == 1, "the builder is told what stands")
        assert it.paid == 1 and it.site.app.world.rev == 1 and it.wishes._all[A].landed == 1
    built(tmp_path, monkeypatch, test)


def test_stopped_while_it_waits_to_ask_again(tmp_path, monkeypatch):
    monkeypatch.setattr(provider, "JITTER", 0.0)

    async def test(it):
        await it.player.says(A, "a ball")
        call = await it.provider.call(1)
        await it.player.wearer.beat(ready=False)
        await settles(lambda: it.mac.room.state == "suspended")
        await call.says(503, Retry_After="0")
        await settles(lambda: it.wishes._all[A].asked == 0)
        await it.player.wearer.say("stop", request=A)
        assert (await over(it, A))[-2:] == ["stopped", "cost nothing"]
        await it.player.enters()
        await asyncio.sleep(0.05)
        assert it.paid == 1
    built(tmp_path, monkeypatch, test)


def test_another_world_ends_what_is_in_hand(tmp_path, monkeypatch):
    async def test(it):
        await it.player.says(A, "a ball")
        call = await it.provider.call(1)
        await it.player.says(B, "a box")
        it.site.app.world.g, it.site.app.world.rev, it.site._sent = 2, 0, 0
        await it.site.app.say({"k": "world", "g": 2, "why": "load"})
        await settles(lambda: call.gone)
        assert {it.wishes._all[each].code for each in (A, B)} == {"old_world"}
        await asyncio.sleep(0.05)
        assert it.paid == 1
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("times", [1, 2])
def test_the_builder_has_forgotten_the_place(tmp_path, monkeypatch, times):
    """It is told of it and asked once more. Nothing was asked of a provider before."""
    async def test(it):
        it.site.stands_there = True                         # and the builder has never heard of it
        if times == 2:
            async def nothing(*_about, **_how):
                return it.site.builds.told()
            does = it.site._does
            it.site._does = lambda what: nothing() if "restore" in what else does(what)
        await it.player.says(A, "a ball")
        if times == 1:
            await (await it.provider.call(1)).ends(BALL, SAID, DONE)
            assert (await over(it, A))[-1] == "done" and it.site.restored == 1
        else:
            assert (await over(it, A))[-2:] == ["failed", "cost nothing"] and it.wishes._all[A].code == "lost_place"
        await settles(lambda: [status for _, status, _ in it.site.answers] == [409, 200 if times == 1 else 409])
        assert it.paid == (1 if times == 1 else 0)
    built(tmp_path, monkeypatch, test)


def test_the_world_loses_its_connection(tmp_path, monkeypatch):
    """It keeps what it has in hand, is told again what there is, and asks for none of it twice."""
    async def test(it):
        await it.player.says(A, "a ball and a box")
        call = await it.provider.call(1)
        await it.player.says(B, "a boat")
        await call.writes(BALL)
        await settles(lambda: it.shown(A)[-1:] == ["building"])
        await it.site.away()
        await settles(lambda: it.mac.room.state == "suspended")
        await call.ends(BOX, SAID, DONE)
        await it.site.back()
        await it.player.enters()
        await (await it.provider.call(2)).ends(DONE)
        assert (await over(it, A))[-1] == "done" and (await over(it, B))[-1] == "done"
        assert it.paid == 2 and [status for _, status, _ in it.site.answers] == [200, 200]
    built(tmp_path, monkeypatch, test)


def test_the_world_loses_the_answer(tmp_path, monkeypatch):
    async def test(it):
        await it.player.says(A, "a ball and a box")
        call = await it.provider.call(1)
        await call.writes(BALL)
        await settles(lambda: it.shown(A)[-1:] == ["building"])
        it.site._streams[A].cancel()
        await asyncio.gather(it.site._streams[A], return_exceptions=True)
        await settles(lambda: call.gone, "nobody gets the rest, so nobody writes it")
        it.site.builds.closed(A)
        await it.site.works()
        assert (await over(it, A))[-2:] == ["failed", "may have cost something"] and it.paid == 1 and it.wishes._all[A].landed == 1
    built(tmp_path, monkeypatch, test)


def test_a_world_that_says_nothing_more_does_not_hold_the_rest_up(tmp_path, monkeypatch):
    async def test(it):
        it.site.plays = False
        await it.player.says(A, "a ball")
        await (await it.provider.call(1)).ends(BALL, SAID, DONE)
        await it.player.says(B, "a box")
        await settles(lambda: it.wishes._all[A].written)
        for _ in range(31):                                 # they are there all the while
            await it.player.wearer.beat()
            await it.player.wearer.pose()
            await it.site.app.renew()
            await asyncio.sleep(0.005)
            it.mac.passes(1)
        assert (await over(it, A))[-2:] == ["failed", "may have cost something"]
        it.site.plays = True
        await (await it.provider.call(2)).ends(BOX, DONE)
        assert (await over(it, B))[-1] == "done" and it.paid == 2 and it.site.app.world.rev == 1
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("how", ["stop", "leave"])
def test_a_world_that_does_not_listen(tmp_path, monkeypatch, how):
    """It is busy, or has hung. What is out is broken off without it."""
    async def test(it):
        await it.player.says(A, "a ball and a box")
        call = await it.provider.call(1)
        await call.writes(BALL)
        await settles(lambda: it.shown(A)[-1:] == ["building"])
        it.site._reading.cancel()
        await it.player.wearer.say(how)
        await settles(lambda: call.gone, "a provider writes for nobody")
        assert it.paid == 1
    built(tmp_path, monkeypatch, test)


def test_stopped_while_a_line_is_handed_over(tmp_path, monkeypatch):
    """What writes the lines waits for that then, and not for the provider."""
    async def test(it):
        really = it.mac.hosting.wrote

        async def wrote(request, stmt):
            if stmt["op"] == "spawn":
                it.wishes.stop(A)
            return await really(request, stmt)

        it.mac.hosting.wrote = wrote
        await it.player.says(A, "a ball and a box")
        call = await it.provider.call(1)
        await call.writes(BALL)
        assert (await over(it, A))[-2:] == ["stopped", "may have cost something"]
        await settles(lambda: call.gone, "it writes on, and is paid for it")
        await it.player.says(B, "a box")
        await (await it.provider.call(2)).ends(BOX, DONE)
        assert (await over(it, B))[-1] == "done"
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("how", ["stop", "leave"])
def test_a_voice_that_nobody_waits_for_any_more(tmp_path, monkeypatch, how):
    """It is made beside the turn, and would go on without it."""
    monkeypatch.setattr(config, "TTS_MODE", "openrouter")
    monkeypatch.setattr(tts, "_clips", {})
    monkeypatch.setattr(tts, "_said", {})

    async def test(it):
        await it.player.says(A, "how do I sail?")
        call = await it.provider.call(1)
        await it.lost()
        await call.writes({"op": "say", "text": "Pull the rope."})
        await settles(lambda: tts._clips)
        if how == "leave":
            await gone(it, A)
        else:
            it.wishes.stop(A)
            await it.player.back()
        await asyncio.sleep(0.05)
        assert it.paid == 1
    built(tmp_path, monkeypatch, test)


def test_a_story_that_calls_back(tmp_path, monkeypatch):
    async def test(it):
        it.site.builds.story(A, "the bridge fell")
        await it.site.works()
        call = await it.provider.call(1)
        assert "the bridge fell" in call.content
        await it.lost()
        it.site.builds.story(B, "and then the tower")
        await it.site.works()
        assert [turn.request for turn in it.site.builds.turns] == [A], "one is enough"
        await call.ends(BALL, DONE)
        await it.player.back()
        await settles(lambda: it.wishes._all[A].over)
        assert it.wishes._all[A].by == "world" and it.wishes._all[A].state == "done"
        it.site.builds.story(B, "and then the tower")
        await it.site.works()
        await settles(lambda: it.site.answers[-1] == (B, 429, None), "it is told as fast as it can be")
        assert it.paid == 1 and B not in it.wishes._all

        # Claude builds, and isn't waiting for anything: it is let go, and nobody is told of it
        monkeypatch.setattr(config, "BY_CLAUDE", True)
        it.site.builds.story(C, "and the wall")
        await it.site.works()
        await settles(lambda: it.site.answers[-1] == (C, 403, "unknown"))
        assert C not in it.wishes._all and not it.site.builds.turns
    built(tmp_path, monkeypatch, test)
