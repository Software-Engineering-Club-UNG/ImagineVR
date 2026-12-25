"""Check my words first (#185): the cases of shared/hosted-check.json by the service's state machine, and the whole way with a turn."""

import asyncio
import json
import types
from pathlib import Path

import pytest

from building import built
from hosting import settles
from imagine import config, hosted, review, stt, wishes
from test_hosted_turns import Played, names, plays
from test_hosted_wishes import recording

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-check.json").read_text(encoding="utf-8"))
A, B = "a" * 16, "b" * 16


@pytest.mark.parametrize("case", **names(SAID["service"]))
def test_what_the_service_does(case):
    plays(case["steps"], Played().step)


def test_the_contract_and_the_service_say_the_same():
    assert SAID["can"] in hosted.CAN and SAID["keep_seconds"] == wishes.DRAFT_KEEPS
    assert {code: wishes.WORDS[code] for code in SAID["messages"]} == SAID["messages"] and set(wishes.DRAFTS) <= set(SAID["messages"])


async def says(it, request: str, words, **headers) -> dict:
    """With its headers, which the stand-in for the headset does not know of; then all that comes of it."""
    status, turn = await it.player.wearer.wishes(it.mac.hosting.headset_door.port, request, words, **headers)
    assert status == 200, turn
    await settles(lambda: it.wishes._all[request].over, "it did not end")
    return it.wishes._all[request]


@pytest.mark.parametrize("check, sure, code", [("always", -0.1, "check"), ("unsure", -0.8, "unsure")])
def test_words_that_are_shown_first_ask_nobody(tmp_path, monkeypatch, check, sure, code):
    async def test(it):
        it.recogniser.sure = sure
        wish = await says(it, A, recording(), x_check=check)
        assert (wish.state, wish.code, wish.asked, wish.landed, it.paid) == ("stopped", code, 0, 0, 0)
        assert [stmt for _, stmt, _ in wish.told] == [{"op": "transcript", "text": it.recogniser.text}]
        assert it.mac.hosting.room.rev == 0 or it.mac.hosting.room.rev == it.site._sent, "nothing in the world has changed"
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("headers, sure", [({"x_check": "unsure"}, -0.2), ({}, -3.0), ({"x_check": "perhaps"}, -3.0)])
def test_else_it_is_built_in_one_go(tmp_path, monkeypatch, headers, sure):
    """Sure enough; or a headset that did not ask for it, however unsure the recogniser is."""
    async def test(it):
        it.recogniser.sure = sure
        status, turn = await it.player.wearer.wishes(it.mac.hosting.headset_door.port, A, recording(), **headers)
        assert status == 200, turn
        await it.provider.call(1)
    built(tmp_path, monkeypatch, test)


def test_what_is_built_of_it_asks_once_with_those_words(tmp_path, monkeypatch):
    async def test(it):
        port = it.mac.hosting.headset_door.port
        await says(it, A, recording(), x_check="always")
        text = it.recogniser.text
        for _ in range(2):                              # pressed twice is once
            assert (await it.player.wearer.wishes(port, B, text, x_checked=A))[0] == 200
        call = await it.provider.call(1)
        await asyncio.sleep(0.2)
        assert it.paid == 1 and text in call.content and it.recogniser.asked == 1
        status, said = await it.player.wearer.wishes(port, "c" * 16, text, x_checked=A)
        assert (status, said["code"], said["message"]) == (409, "stale", SAID["messages"]["stale"])
    built(tmp_path, monkeypatch, test)


@pytest.mark.parametrize("check, kept", [("always", 0), ("unsure", 1)])
def test_what_is_only_shown_when_they_try_their_microphone_is_not_recorded(tmp_path, monkeypatch, check, kept):
    """Also with research on, until they have it built (#186)."""
    async def test(it):
        wearer, port = it.player.wearer, it.mac.hosting.headset_door.port
        await wearer.say("research", enabled=True)
        assert (await wearer.hears("research_state"))["enabled"] is True
        it.recogniser.sure = -0.8
        await says(it, A, recording(), x_check=check)
        assert (await wearer.wishes(port, B, "a red boat", x_checked=A))[0] == 200
        path = it.mac.hosting.research.folder / ("research-" + wearer.admitted["trace"] + ".ndjson")
        await settles(lambda: path.exists() and "a red boat" in path.read_text())
        records = [json.loads(line) for line in path.read_text().splitlines()]
        assert sum(each["event"] == "transcript" for each in records) == kept
    built(tmp_path, monkeypatch, test)


def test_the_headset_is_told_that_this_mac_can(tmp_path, monkeypatch):
    async def test(it):
        assert it.player.wearer.admitted["can"] == ["check-v1"]
    built(tmp_path, monkeypatch, test)


def test_words_that_were_only_shown_are_no_wish_in_a_review():
    def at(code, done=False):
        return {"turn_over": {"details": {"outcome": "done" if done else "stopped", "code": code}}, "first_placed": done, "first_shown": done, "usable": done}
    counted = review._wishes(types.SimpleNamespace(wishes={A: at("check"), B: at(None, True), "c" * 16: at("unsure")}, roles={"headset"}))
    assert counted["attempted"] == 1 and counted["outcomes"]["stopped"] == 0


def test_the_recogniser_says_how_sure_it_is():
    part = types.SimpleNamespace(text=" a red ball", no_speech_prob=0.1, avg_logprob=-0.7)
    dropped = types.SimpleNamespace(text=" um", no_speech_prob=0.9, avg_logprob=-2.0)
    model = types.SimpleNamespace(transcribe=lambda samples, **_: ([part, dropped], None))
    doubt: list[float] = []
    assert stt._hear(model, None, doubt=doubt) == "a red ball" and doubt == [-0.7] and -0.7 < stt.UNSURE < -0.3


def test_building_it_costs_no_second_one_of_the_wishes_of_a_minute(monkeypatch):
    monkeypatch.setattr(config, "TURNS_PER_MINUTE", 1)
    case = SAID["service"][0]["steps"]
    plays([*case[:8], {"at": 6, "do": "turn", "request": B, "want": {"answer": {"text": case[7]["text"]}}}], Played().step)
