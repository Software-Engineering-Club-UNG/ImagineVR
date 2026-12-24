"""A turn is over in time, whatever it was waiting for; says truthfully what went wrong; and ends once.

Time is scripted (test_writers.Clock): a number among a model's lines is that many seconds of silence.
"""

import asyncio
import threading

import pytest

import test_writers
from imagine import config, llm, provider, stt, turn
from imagine.session import Session
from test_fanout import CATALOG, PLAYBOOK, PROMPTS, NEW, asked, ops
from test_writers import BOB, CAR, LAMP, PLACE, RED, SAY, Clock, matches_what_was_sent, only, run

HANGS = 1000
SKY = {"op": "sky", "preset": "dusk"}


@pytest.fixture(autouse=True)
def limits(monkeypatch):
    monkeypatch.setattr(config, "TURN_SECONDS", 70)
    monkeypatch.setattr(turn, "_stt_slots", asyncio.Semaphore(1))      # one belongs to the loop it was first waited for on


def timed(monkeypatch, replies, **kwargs):
    """`run`, and when it was over."""
    loops = []
    monkeypatch.setattr(test_writers, "Clock", lambda: loops.append(Clock()) or loops[-1])
    out, calls, session = run(monkeypatch, replies, **kwargs)
    assert ops(out).count("done") == 1 and out[-1]["op"] == "done" and len(only(out, "error")) == (out[-1]["outcome"] == "failed")
    return out, calls, session, loops[-1].now


def a_place_with_somebody(monkeypatch):
    session = Session("t")
    run(monkeypatch, {"director": [{"op": "spawn", "id": "tom", "asset": "pirate", "persona": "Gruff."}, SAY]}, session=session)
    return session


@pytest.mark.parametrize("who,how", [("director", {}), ("event", {"text": None, "event": "the bell rang"}), ("npc", {"talk_to": "tom"}),
                                     ("director", {"capabilities": "structures-v1"})], ids=["user", "event", "talk", "older headset"])
def test_a_model_that_says_nothing_is_one_failure_they_can_try_again(monkeypatch, who, how):
    session = a_place_with_somebody(monkeypatch)
    out, calls, _, over = timed(monkeypatch, {who: [HANGS, SAY]}, session=session, **how)
    assert asked(calls) == [who] and ops(out) == ["status", "error", "done"] and out[-1]["outcome"] == "failed"
    assert out[1]["retryable"] and "too long to answer" in out[1]["message"] and over == pytest.approx(70)


def test_what_was_built_before_the_model_went_silent_stays(monkeypatch):
    out, _, session, over = timed(monkeypatch, {"director": [SKY, CAR, BOB, RED, HANGS, SAY]})
    assert ops(out) == ["status", "status", "sky", "spawn", "spawn", "modify", "error", "done"] and out[-1]["outcome"] == "failed"
    assert "partway" in out[-2]["message"] and "too long" in out[-2]["message"] and "connection" not in out[-2]["message"]
    assert set(session.world.things) == {"car", "bob"} and matches_what_was_sent(out, session) and over == pytest.approx(70)


@pytest.mark.parametrize("before,failure,says", [
    ([], llm.LLMTimeout("quiet"), "took too long to answer"), ([SKY], llm.LLMTimeout("quiet"), "took too long and stopped partway"),
    ([], llm.LLMError("down"), "couldn't get an answer"), ([SKY], llm.LLMError("cut"), "lost my connection to the AI partway")])
def test_the_reason_given_is_the_one_there_was(monkeypatch, before, failure, says):
    out, calls, _, _ = timed(monkeypatch, {"director": [*before, 3, failure]})
    assert says in out[-2]["message"] and out[-1]["outcome"] == "failed" and len(calls) == 1


def test_asking_again_is_part_of_the_same_time(monkeypatch):
    out, calls, _, over = timed(monkeypatch, {"director": [[50, llm.LLMError("down", provider.PROVIDER_DOWN, taken=False)], [50, SAY]]})
    assert len(calls) == 2 and ops(out) == ["status", "error", "done"] and over == pytest.approx(70)


def test_extras_that_are_slow_are_left_out_and_the_place_stays(monkeypatch):
    rough = {"op": "make", "name": "kiosk", "parts": [{"shape": "cube"}], "refine": "a kiosk"}
    out, calls, session, over = timed(monkeypatch, {"director": [*PLACE[:-1], rough, PLACE[-1]], "craft": [HANGS, rough], "play": [HANGS, SAY],
                                                    "detail": [5, {**LAMP, "id": "d_lamp"}, HANGS, {**LAMP, "id": "d_late"}]})
    assert asked(calls) == ["craft", "detail", "director", "play"] and over == pytest.approx(70)
    assert ops(out)[-4:] == ["spawn", "note", "say", "done"] and out[-1]["outcome"] == "world_changed" and out[-2]["text"] == "A town."
    assert "d_lamp" in session.world.things and "d_late" not in session.world.things and matches_what_was_sent(out, session)


def test_what_is_not_made_in_time_is_stood_in_for(monkeypatch):
    out, calls, session, over = timed(monkeypatch, {"director": [60, BOB, LAMP, RED, SAY], "missing": [HANGS]})
    assert asked(calls) == ["director", "missing"] and over == pytest.approx(70)
    assert [s.get("id") for s in out if s["op"] in ("spawn", "modify")] == ["lamp", "bob", "bob"] and out[-2] == SAY and out[-1]["outcome"] == "world_changed"


def test_a_model_that_goes_on_and_on_is_stopped(monkeypatch):
    out, _, session, over = timed(monkeypatch, {"director": [x for i in range(HANGS) for x in (1, {**LAMP, "id": f"lamp_{i}"})]})
    assert out[-1]["outcome"] == "failed" and over == pytest.approx(70) and 68 <= len(only(out, "spawn")) <= 70 and matches_what_was_sent(out, session)


# ---------------------------------------------------------------------------- what comes before the model

def hears(monkeypatch, seconds, text="a town"):
    async def transcribe(audio, hint="", replying=False):
        await asyncio.sleep(seconds)
        return text
    monkeypatch.setattr(stt, "transcribe", transcribe)


def test_listening_is_part_of_the_time(monkeypatch):
    hears(monkeypatch, HANGS)
    out, calls, _, over = timed(monkeypatch, {"director": [SAY]}, text=None, audio=b"wav")
    assert ops(out) == ["transcript", "error", "done"] and out[0]["text"] == "" and "make out what you said" in out[1]["message"] and out[1]["retryable"]
    assert not calls and out[-1]["outcome"] == "failed" and over == pytest.approx(70)
    monkeypatch.setattr(turn, "_stt_slots", asyncio.Semaphore(1))
    hears(monkeypatch, 60)
    out, calls, _, over = timed(monkeypatch, {"director": [20, SAY]}, text=None, audio=b"wav")
    assert ops(out) == ["transcript", "status", "error", "done"] and "too long to answer" in out[2]["message"] and over == pytest.approx(70)
    out, _, _, over = timed(monkeypatch, {"director": [5, SAY]}, text=None, audio=b"wav")
    assert ops(out) == ["transcript", "status", "say", "done"] and out[-1]["outcome"] == "answered" and over == pytest.approx(65)


def test_a_recogniser_nobody_waits_for_any_more_still_has_its_slot(monkeypatch):
    """With a real thread, which nothing can stop."""
    let_go, running, most = threading.Event(), [], []

    def listen(audio, hint, replying):
        running.append(audio)
        most.append(len(running))
        if audio == b"slow":
            let_go.wait(10)
        running.remove(audio)
        return "a town"

    async def model(*_):
        yield '{"op": "say", "text": "ok"}'

    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "STT", "local")
    monkeypatch.setattr(stt, "_transcribe_local", listen)
    monkeypatch.setattr(stt, "wav_seconds", lambda _: 1.0)
    monkeypatch.setattr(llm, "stream_lines", model)

    async def say(audio, seconds):
        monkeypatch.setattr(config, "TURN_SECONDS", seconds)
        return [s async for s in turn.run_turn(Session(str(audio)), CATALOG, PROMPTS, audio=audio, capabilities=NEW, playbook=PLAYBOOK)]

    async def both():
        try:
            first = await say(b"slow", 0.1)
            second = await say(b"next", 0.1)
            assert most == [1], "the second waited for a slot, and never began"
        finally:
            let_go.set()
        return first, second, await say(b"last", 5)

    first, second, last = asyncio.run(both())
    assert [ops(first), ops(second)] == [["transcript", "error", "done"]] * 2
    assert ops(last) == ["transcript", "status", "say", "done"] and max(most) == 1


def several(monkeypatch, *turns, model, session):
    """Turns of one session, each (seconds after the first, text); what each was sent and when it was over."""
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(llm, "stream_lines", model)

    async def one(after, text):
        await asyncio.sleep(after)
        out = [s async for s in turn.run_turn(session, CATALOG, PROMPTS, text=text, capabilities=NEW, playbook=PLAYBOOK)]
        return out, asyncio.get_running_loop().time()

    async def everyone():
        return await asyncio.gather(*(one(*t) for t in turns))

    return asyncio.run(everyone(), loop_factory=Clock)


def test_waiting_for_the_turn_before_is_part_of_the_time(monkeypatch):
    async def model(system, content, name=None):
        await asyncio.sleep(HANGS if 'SAYS: "first"' in content else 25)
        yield '{"op": "say", "text": "ok"}'

    session = Session("t")
    first, second, third = several(monkeypatch, (0, "first"), (1, "a"), (50, "b"), model=model, session=session)
    assert first[0][-1]["outcome"] == "failed" and first[1] == pytest.approx(70)
    assert ops(second[0]) == ["status", "error", "done"] and second[1] == pytest.approx(71), "it had a second left of its own"
    assert ops(third[0]) == ["status", "say", "done"] and third[1] == pytest.approx(96) and not session.lock.locked()


def test_a_turn_that_never_gets_its_go_says_so(monkeypatch):
    async def held():
        session = Session("t")
        async with session.lock:
            return [s async for s in turn.run_turn(session, CATALOG, PROMPTS, text="hello", capabilities=NEW)], asyncio.get_running_loop().time()

    out, over = asyncio.run(held(), loop_factory=Clock)
    assert ops(out) == ["error", "done"] and "busy" in out[0]["message"] and out[0]["retryable"] and out[1]["outcome"] == "failed" and over == pytest.approx(70)


# ---------------------------------------------------------------------------- however it ends

@pytest.mark.parametrize("where", ["modules_for", "build_user_content", "parse_line"])
def test_a_fault_of_our_own_is_one_failure_too(monkeypatch, where):
    def broken(*_, **__):
        raise RuntimeError("a bug")
    monkeypatch.setattr(turn, where, broken)
    out, _, session, _ = timed(monkeypatch, {"director": [SKY, SAY]})
    assert ops(out) == ["status", "error", "done"] and out[-1]["outcome"] == "failed" and not session.lock.locked()


def test_a_call_that_will_not_hang_up_neither_holds_up_the_end_nor_gets_a_word_in(monkeypatch):
    wrote = []

    async def model(system, content, name=None):
        yield '{"op": "sky", "preset": "dusk"}'
        try:
            await asyncio.sleep(HANGS)
        except asyncio.CancelledError:
            await asyncio.sleep(20)
        wrote.append(asyncio.get_running_loop().time())
        yield '{"op": "sky", "preset": "noon"}'

    session = Session("t")
    (out, over), _ = several(monkeypatch, (0, "a"), (100, "b"), model=model, session=session)
    assert ops(out) == ["status", "status", "sky", "error", "done"] and over == pytest.approx(70 + turn.STOP_SECONDS)
    assert wrote[0] == pytest.approx(90) and session.world.globals["sky"]["preset"] == "dusk", "it did write, and nobody listened"


def test_a_headset_that_goes_away_leaves_nothing_running(monkeypatch):
    ended = []

    async def model(system, content, name=None):
        try:
            yield '{"op": "sky", "preset": "dusk"}'
            await asyncio.sleep(HANGS)
        finally:
            ended.append(True)

    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(llm, "stream_lines", model)

    async def leave():
        session = Session("t")
        statements = turn.run_turn(session, CATALOG, PROMPTS, text="dusk", capabilities=NEW)
        while (await anext(statements))["op"] != "sky":
            pass
        await statements.aclose()
        return session.lock.locked(), len(asyncio.all_tasks())

    assert asyncio.run(leave(), loop_factory=Clock) == (False, 1) and ended == [True]
