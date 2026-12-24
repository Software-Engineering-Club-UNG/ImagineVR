"""
The workshop through the real service (docs/hosted-play.md, "The workshop"): it comes the way a wish does, asks nothing of anybody,
takes nobody's world, and leaves nothing that could be taken for their work.
"""

import asyncio
import dataclasses
import json
import socket

import pytest

import building
import macworld
from building import BALL, built
from headset import asks
from hosting import settles
from imagine import budget, gen, main, settings, tts, wishes, workshop

A, B, C = "a" * 16, "b" * 16, "c" * 16
WORKSHOP = {"workshop": True}
DONE = {"op": "done"}


@pytest.fixture
def nothing_else(monkeypatch) -> list:
    """Whatever is asked of a voice, a picture, a model or the network beyond this machine is written down, and does not happen."""
    asked: list = []
    really = socket.socket.connect

    def connect(sock, address):
        if sock.family != socket.AF_UNIX and address[0] not in ("127.0.0.1", "::1"):
            asked.append(address)
            raise OSError("no network in this test")
        return really(sock, address)

    def look_up(host, *about, **how):
        if host not in ("127.0.0.1", "::1", "localhost", None):
            asked.append(host)
            raise socket.gaierror("no network in this test")
        return found(host, *about, **how)

    found = socket.getaddrinfo
    monkeypatch.setattr(socket.socket, "connect", connect)
    monkeypatch.setattr(socket, "getaddrinfo", look_up)
    for module in (tts, gen):
        monkeypatch.setattr(module, "enabled", lambda: asked.append(module.__name__) or False)
    return asked


async def post(it, request: str, said: object = WORKSHOP) -> tuple[int, dict]:
    player = it.player
    data = said if isinstance(said, bytes) else json.dumps(said).encode()
    return await asks(it.mac.hosting.headset_door.port, "POST", f"/v1/hosted/wish/{player.wearer.admitted['participant']}/{request}", player.wearer.passes, data, "application/json")


async def plays(it, request: str = A) -> dict:
    """The workshop, to its end."""
    status, said = await post(it, request)
    assert status == 200, said
    await settles(lambda: it.wishes._all[request].over, "it did not end")
    return it.wishes._all[request].turn()


def lines(it, request: str = A) -> list[dict]:
    return [stmt for of, stmt in it.site.lines if of == request]


async def their_own(it, request: str, *said: dict) -> None:
    await it.player.says(request, "put a ball there")
    await (await it.provider.call(it.paid + 1)).ends(*said, DONE)
    await settles(lambda: it.wishes._all[request].over)


@pytest.mark.parametrize("key, limit, why_not", [("sk-or-test", 0.0, None), ("", 0.0, "no_key"), ("sk-or-test", 0.000001, "spending_limit")], ids=["with a key", "with no key", "at the spending limit"])
def test_nothing_is_asked_of_anybody(tmp_path, monkeypatch, nothing_else, key, limit, why_not):
    async def test(it):
        monkeypatch.setitem(budget.PRICES, settings.now().model, budget.Price(1, 5, 0.1, 1.25))       # a price that is not known has its own refusal
        really = settings.now
        monkeypatch.setattr(settings, "now", lambda: dataclasses.replace(really(), ceiling=limit))
        turn = await plays(it)
        assert (turn["state"], turn["asked"], turn["workshop"]) == ("done", 0, True), turn
        assert it.paid == 0 and it.recogniser.asked == 0 and it.wishes._all[A].calls == 0 and not it.wishes._out
        sent = lines(it)
        assert [stmt["op"] for stmt in sent] == [raw["op"] for raw in workshop.lines()] + ["done"]
        assert sent[0] == {"op": "clear", "everything": True} and sent[-1] == {"op": "done", "outcome": "world_changed"}
        assert not any("audio" in stmt or "frame" in stmt for stmt in sent), "around the middle, where clearing has put them"
        await settles(lambda: any(said["k"] == "told" and said["s"].get("text", "").startswith("Welcome to the workshop") for said in it.player.wearer.told))
        if why_not:             # and that it could not have been: a wish of words gets nowhere here
            await it.player.says(B, "a ball")
            await settles(lambda: B in it.wishes._all and it.wishes._all[B].over)
            assert (it.wishes._all[B].code, it.paid) == (why_not, 0)
    built(tmp_path, monkeypatch, test, key=key)
    assert nothing_else == []


def test_the_builder_remembers_it_as_a_world_like_any_other(tmp_path, monkeypatch):
    async def test(it):
        await plays(it)
        world = main.state.sessions.find(it.site.session).world
        assert {"ball", "stand", "lamp"} <= set(world.things) and "scored" in world.rules
    built(tmp_path, monkeypatch, test)


def test_the_world_and_the_headset_can_tell_it_from_their_own(tmp_path, monkeypatch):
    async def test(it):
        await plays(it)
        [heard] = [said for said in it.site.app.told if said["k"] == "wish"]
        assert heard["workshop"] is True
        turns = [said for said in it.player.wearer.told if said["k"] == "turn"]
        assert turns and all(said["workshop"] is True for said in turns)
        await it.lost()
        await it.player.back()
        assert [said for said in it.player.wearer.told if said["k"] == "room"][-1]["workshop"] is True
        await their_own(it, B, BALL)
        mine = [said for said in it.player.wearer.told if said["k"] == "turn" and said["request"] == B]
        assert mine and not any("workshop" in said for said in mine) and "workshop" not in it.site.app.told[-1]
        await it.lost()
        await it.player.back()
        assert "workshop" not in [said for said in it.player.wearer.told if said["k"] == "room"][-1]
    built(tmp_path, monkeypatch, test)


def test_the_same_at_the_same_moment_and_after_a_lost_answer_is_played_once(tmp_path, monkeypatch):
    async def test(it):
        first, second = await asyncio.gather(post(it, A), post(it, A))
        assert first[0] == second[0] == 200
        await settles(lambda: it.wishes._all[A].over)
        status, turn = await post(it, A)
        assert (status, turn["state"], turn["workshop"]) == (200, "done", True)
        assert len([said for said in it.site.app.told if said["k"] == "wish"]) == 1 and [stmt["op"] for stmt in lines(it)].count("done") == 1
        assert await post(it, A, {"text": "a ball"}) == (409, {"code": "reused", "message": wishes.WORDS["reused"]})
    built(tmp_path, monkeypatch, test)


def test_another_while_one_is_in_hand_is_turned_away(tmp_path, monkeypatch):
    async def test(it):
        it.site.plays = False
        assert (await post(it, A))[0] == 200
        status, said = await post(it, B)
        assert (status, said["code"]) == (409, "begun")
        await it.site.goes_on()
        await settles(lambda: it.wishes._all[A].over)
    built(tmp_path, monkeypatch, test)


def test_played_again_it_begins_with_a_clean_place_and_no_goals(tmp_path, monkeypatch):
    async def test(it):
        await plays(it, A)
        assert (await plays(it, B))["state"] == "done"
        again = lines(it, B)
        assert again[0] == {"op": "clear", "everything": True} and again == lines(it, A)
        assert {"op": "var", "name": "goals", "value": 0.0, "label": "Goals"} in again
    built(tmp_path, monkeypatch, test)


def test_stopped_half_way_what_stands_is_still_the_workshop(tmp_path, monkeypatch):
    async def test(it):
        it.site.plays = False
        await post(it, A)
        await settles(lambda: len(it.site.builds.turns and it.site.builds.turns[0].lines) > 8)
        for _ in range(6):
            it.site.builds.play()
        await it.site.works()
        await settles(lambda: it.wishes._all[A].landed > 0)
        await it.player.wearer.say("stop", request=A)
        await it.site.goes_on()
        await settles(lambda: it.wishes._all[A].over)
        assert it.wishes._all[A].state == "stopped" and it.mac.room.stands == "workshop" and it.paid == 0
        assert (await plays(it, B))["state"] == "done"
    built(tmp_path, monkeypatch, test)


def test_a_break_and_the_way_back(tmp_path, monkeypatch):
    async def test(it):
        it.site.plays = False
        await post(it, A)
        await settles(lambda: it.wishes._all[A].begun)
        await it.lost()
        await it.player.back()
        await it.site.goes_on()
        await settles(lambda: it.wishes._all[A].over)
        assert it.wishes._all[A].state == "done" and it.paid == 0 and [stmt["op"] for stmt in lines(it)].count("done") == 1
    built(tmp_path, monkeypatch, test)


async def refused(it, request: str = C) -> None:
    status, said = await post(it, request)
    assert (status, said["code"]) == (409, "not_empty"), said
    assert said["message"] == wishes.WORDS["not_empty"] and request not in it.wishes._all


def test_not_into_a_world_with_something_of_theirs(tmp_path, monkeypatch):
    async def test(it):
        await their_own(it, A, BALL)
        await refused(it)
    built(tmp_path, monkeypatch, test)


def test_a_question_that_built_nothing_leaves_it_open(tmp_path, monkeypatch):
    async def test(it):
        await their_own(it, A, {"op": "say", "text": "Hello."})
        assert (await plays(it, B))["state"] == "done"
    built(tmp_path, monkeypatch, test)


def test_not_while_something_of_theirs_is_on_its_way(tmp_path, monkeypatch):
    async def test(it):
        await it.player.says(A, "a ball")
        call = await it.provider.call(1)
        await refused(it)
        await call.ends(DONE)
    built(tmp_path, monkeypatch, test)


def test_a_wish_of_their_own_in_the_workshop_makes_it_theirs(tmp_path, monkeypatch):
    async def test(it):
        await plays(it, A)
        await their_own(it, B, BALL)
        await refused(it)
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("why, open_again", [("history", False), ("load", False), ("reset", True)])
def test_an_undo_and_a_load_make_it_theirs_and_an_emptied_one_is_nobodys(tmp_path, monkeypatch, why, open_again):
    async def test(it):
        await plays(it, A)
        it.site.app.world.g, it.site.app.world.rev = 2, 0
        await it.site.app.say({"k": "world", "g": 2, "why": why})
        await settles(lambda: it.mac.room.g == 2)
        await settles(lambda: it.player.wearer.state == "recovering")       # it has been told that the world stands, and can come back into it
        await it.player.enters()
        await settles(lambda: it.mac.room.state == "active")
        assert it.mac.room.stands == ("nothing" if open_again else "theirs")
        status, said = await post(it, B)
        assert (status, said.get("code")) == ((200, None) if open_again else (409, "not_empty")), said
    built(tmp_path, monkeypatch, test)


def test_a_world_that_was_not_seen_being_made_is_not_taken_for_empty(tmp_path, monkeypatch):
    async def test(it):
        await refused(it)
    built(tmp_path, monkeypatch, test, world=macworld.World(rev=3))


def test_what_was_brought_after_it_was_asked_for_is_not_cleared(tmp_path, monkeypatch):
    async def test(it):
        it.site.builds.leased(False)
        it.site.plays = False
        assert (await post(it, A))[0] == 200
        it.mac.room.stands = "theirs"
        it.site.builds.leased(True)
        await it.site.works()
        await settles(lambda: it.wishes._all[A].over)
        assert (it.wishes._all[A].state, it.wishes._all[A].code) == ("failed", "not_empty") and lines(it) == []
        await settles(lambda: (A, 403, "unknown") in it.site.answers)
    built(tmp_path, monkeypatch, test)


def test_a_headset_that_cannot_play_it_is_told(tmp_path, monkeypatch):
    async def test(it):
        it.mac.caps = ("structures-v2",)
        await it.lost()
        await it.player.back()
        status, said = await post(it, A)
        assert (status, said["code"]) == (409, "lacks") and A not in it.wishes._all
    built(tmp_path, monkeypatch, test)


def test_a_world_that_cannot_play_it_gets_words_and_no_script(tmp_path, monkeypatch):
    async def test(it):
        monkeypatch.setattr(building, "CAPS", "structures-v2")
        turn = await plays(it)
        assert (turn["state"], turn["code"]) == ("failed", "lacks") and it.paid == 0
        assert [stmt["op"] for stmt in lines(it)] == ["error", "done"]
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("said", [{"workshop": 1}, {"workshop": False}, {"workshop": True, "more": 1}, ["workshop"]])
def test_only_that_very_thing_asks_for_it(tmp_path, monkeypatch, said):
    async def test(it):
        status, answer = await post(it, A, said)
        assert (status, answer["code"]) == (400, "nothing_said")
    built(tmp_path, monkeypatch, test)


def test_the_words_workshop_are_words_like_any(tmp_path, monkeypatch):
    async def test(it):
        status, turn = await post(it, A, {"text": '{"workshop":true}'})
        assert status == 200 and "workshop" not in turn
        await (await it.provider.call(1)).ends(DONE)
    built(tmp_path, monkeypatch, test)


SAVES = "hosted-saves-v1"


def test_no_save_of_it_is_made_by_itself_and_none_at_the_end(tmp_path, monkeypatch):
    async def test(it):
        it.mac.hosting.keeping.can = True
        await plays(it)
        room = it.mac.room
        await settles(lambda: room.rev > 0)
        assert it.mac.hosting.keeping.unsaved is False and it.mac.hosting.keeping.status()["state"] == "none"
        await it.site.app.say({"k": "saving", "id": C, "e": room.e, "g": room.g, "rev": room.rev, "tick": room.tick, "snapshot": "1" * 16, "begun": False})
        await settles(lambda: any(said["k"] == "safe" and said["code"] == "not_now" for said in it.site.app.told))
        await it.player.close()
        await it.player.wearer.say("leave")
        bye = await it.player.wearer.hears("bye")
        assert bye["unsaved"] is False and not [said for said in it.site.app.told if said["k"] == "save"]
    built(tmp_path, monkeypatch, test)


def test_once_it_is_theirs_it_is_saved_as_any_world(tmp_path, monkeypatch):
    async def test(it):
        it.mac.hosting.keeping.can = True
        await plays(it)
        await their_own(it, B, BALL)
        assert it.mac.hosting.keeping.unsaved is True
    built(tmp_path, monkeypatch, test)
