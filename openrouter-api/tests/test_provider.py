"""When the provider does not answer: who is asked again and when, what the player hears, and what health says of it (#296).

The provider is a script (test_budget.provider): the real client reads its statuses and its frames, and time is a script too.
"""

import asyncio
import email.utils
import json
import logging
import time

import httpx
import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import config, gen, main, provider, tts
from imagine.session import Session
from test_budget import CAR, DOWN, MADE, ROUGH, SAY, SQUID, Frame, Status, limits, play, told, used  # noqa: F401 - `limits` is a fixture
from test_fanout import NEW, ops
from test_writers import LAMP, PLACE, Clock, only

SECRET = "marzipan"         # in all that the provider sends back
KEY = "sk-or-v1-the-key"
IN_FLIGHT = {"metadata": {"limit_source": "openrouter_in_flight_budget", "reason": "in_flight_budget_exhausted"}}
BUDGET = {"metadata": {"limit_source": "openrouter_guardrail_budget"}}
GONE = Frame(error={"code": 429, "message": SECRET}, choices=[{"delta": {"content": ""}, "finish_reason": "error"}])


def reset_in(seconds):
    return {"X-RateLimit-Reset": str(int((time.time() + seconds) * 1000))}


# (what says a time of day is made when it is played)
# what the provider does -> what kind it is, how often it is asked in all, and whether asking again may help the player
ONCE = [
    ("a rejected key", Status(401), "key_rejected", False),
    ("no credit", Status(402), "out_of_credit", False),
    ("too much for the credit there is", Status(402, metadata={"limit_source": "openrouter_credits", "reason": "weight_exceeds_budget"}), "out_of_credit", False),
    ("a key at its limit, which says when to come back", Status(402, {"Retry-After": "5"}, metadata={"limit_source": "openrouter_key_limit"}), "out_of_credit", False),
    ("a budget that is spent", Status(403, **BUDGET), "out_of_credit", False),
    ("the free requests of the day", lambda: Status(429, reset_in(6 * 3600)), "out_of_credit", False),
    ("a policy", Status(403), "refused", False),
    ("a request it cannot read", Status(400), "refused", False),
    ("an unavailable model", Status(404), "model_unavailable", False),
    ("a mistyped model", Status(400, message="nobody/nothing is not a valid model ID"), "model_unavailable", False),
    ("busy, and no word of when", Status(429), "busy", True),
    ("busy for longer than a turn", Status(429, {"Retry-After": "80"}), "busy", True),
    ("busy until too near the end", Status(429, {"Retry-After": "66"}), "busy", True),
    ("too big for its limit", Status(429, {"Retry-After": "2", "X-Should-Retry": "false"}), "busy", True),
    ("overloaded", Status(529), "busy", True),
    ("too long at the edge", Status(524), "too_slow", True),
    ("no answer to a request that was sent", 31, "too_slow", True),
    ("cut off before a word", httpx.ReadError("cut"), "broke_off", True),
    ("busy, once it had taken it", GONE, "busy", True),
    ("down, once it had taken it", Frame(error={"code": 502, "message": SECRET}), "provider_down", True),
    ("a first line of nonsense, and cut off", 'data: {"choices":[{"delta":{"content":"prose\\n"}}]}', "broke_off", True),
]
TWICE = [
    ("down", Status(500), 1), ("a bad gateway", Status(502), 1), ("nobody has the model now", DOWN, 1), ("down, and says for how long", Status(503, {"Retry-After": "7"}), 7),
    ("busy for a while", Status(429, {"Retry-After": "12"}), 12), ("busy until a time", lambda: Status(429, reset_in(20)), 20),
    ("busy until a date", lambda: Status(429, {"Retry-After": email.utils.formatdate(time.time() + 20, usegmt=True)}), 20),
    ("its credit is set aside", Status(402, {"Retry-After": "4"}, **IN_FLIGHT), 4),
    ("no network", httpx.ConnectError("no route"), 1), ("no way through", httpx.ConnectTimeout("no route"), 1),
]


def script(first):
    first = first() if callable(first) else first
    return [first, httpx.ReadError("cut")] if isinstance(first, str) else [first]


@pytest.mark.parametrize("first,kind,helps", [row[1:] for row in ONCE], ids=[row[0] for row in ONCE])
def test_what_does_not_get_better_or_may_have_been_paid_for_is_asked_once(monkeypatch, caplog, first, kind, helps):
    monkeypatch.setattr(config, "FIRST_TOKEN_SECONDS", 30)
    out, asked, spent = play(monkeypatch, caplog, {"director": [script(first), [CAR, SAY]]})
    assert asked == ["director"] and out[-1] == {"op": "done", "outcome": "failed"}
    (error,) = only(out, "error")
    assert error == {"op": "error", "message": next(k.say for k in provider.KINDS if k.name == kind), "retryable": helps, "kind": kind}
    assert spent["calls"][0]["why"] == kind


@pytest.mark.parametrize("first,wait", [row[1:] for row in TWICE], ids=[row[0] for row in TWICE])
def test_what_nobody_began_on_is_asked_once_more_after_the_time_it_names(monkeypatch, caplog, first, wait):
    out, asked, spent = play(monkeypatch, caplog, {"director": [script(first), [CAR, SAY]]})
    assert asked == ["director"] * 2 and out[-1]["outcome"] == "world_changed" and not only(out, "error")
    assert spent["calls"][1]["began"] == pytest.approx(wait, abs=0.4 if wait < 20 else 1.4)        # (a date has whole seconds)
    assert [c["cost"] for c in spent["calls"]][0] == 0 and spent["calls"][0]["outcome"] == "turned away"
    notes = [s["text"] for s in only(out, "note")]
    assert len(notes) == (wait >= 3) and all("busy: asking again in" in text for text in notes), "who is left standing for longer is told why"
    out, asked, _ = play(monkeypatch, caplog, {"director": script(first)})
    assert asked == ["director"] * 2 and len(only(out, "error")) == 1, "and never a third time"


def test_the_calls_of_one_turn_do_not_all_come_back_at_the_same_moment(monkeypatch):
    monkeypatch.setattr(provider, "JITTER", 0.5)
    waits = {provider.again_in(provider.LLMError(kind=provider.BUSY, wait=5, taken=False)) for _ in range(20)}
    assert len(waits) > 10 and all(5 <= wait <= 5.5 for wait in waits)


@pytest.mark.parametrize("value,seconds", [("0", 0), ("1.5", 1.5), ("-3", None), ("nan", None), ("soon", None), ("Wed, 21 Oct 2015 07:28:00 GMT", 0)])
def test_a_wait_is_a_number_or_a_date_and_nothing_else(value, seconds):
    assert provider.turned_away(429, httpx.Headers({"Retry-After": value}), "", "").wait == seconds


EXTRAS = {"craft": [ROUGH], "detail": [{**LAMP, "id": "d_lamp"}], "play": [SAY], "missing": [MADE]}


@pytest.mark.parametrize("status", [401, 402, 404])
@pytest.mark.parametrize("who", ["craft", "detail", "play", "missing", "repair"])
def test_every_writer_of_a_build_asks_once_when_it_cannot_help(monkeypatch, caplog, who, status):
    unwinnable = [{"op": "when", "event": "grab", "target": "crown", "do": [{"act": "win"}]}, SAY]
    replies = {"director": [*PLACE[:-1], ROUGH, SQUID, PLACE[-1]], **EXTRAS, "play": unwinnable, who: [Status(status)]}
    out, asked, _ = play(monkeypatch, caplog, replies)
    assert asked.count(who) == 1 and out[-1]["outcome"] == "world_changed" and not only(out, "error"), "the place stands without it"


@pytest.mark.parametrize("who,how", [("npc", {"talk_to": "bob"}), ("event", {"text": None, "event": "the bell rang"})])
def test_so_do_characters_and_the_story(monkeypatch, caplog, who, how):
    session = Session("test")
    session.world.apply({"op": "spawn", "id": "bob", "asset": "villager", "at": [0, 0, 3]})
    out, asked, _ = play(monkeypatch, caplog, {who: [Status(401)]}, session=session, **{"text": "hello", **how})
    assert asked == [who] and only(out, "error")[0]["kind"] == "key_rejected"
    _, asked, _ = play(monkeypatch, caplog, {who: [[DOWN], [SAY]]}, session=session, **{"text": "hello", **how})
    assert asked == [who] * 2


@pytest.mark.parametrize("last,kind,begins", [
    (GONE, "busy", provider.BUSY.say), (httpx.ReadError("cut"), "broke_off", "I lost my connection to the AI partway through."),
    (16, "too_slow", "The AI took too long and stopped partway."), (Frame(error={"code": "server_error", "message": SECRET}), "broke_off", "I lost my connection"),
    (Frame(error={"message": SECRET, "metadata": {"error_type": "payment_required"}}), "out_of_credit", provider.OUT_OF_CREDIT.say),
    (Frame(choices=[{"delta": {}, "finish_reason": "content_filter"}]), "refused", provider.REFUSED.say),
])
def test_what_was_built_before_it_broke_off_stays_and_is_not_asked_for_again(monkeypatch, caplog, last, kind, begins):
    session = Session("test")
    out, asked, spent = play(monkeypatch, caplog, {"director": [CAR, last, SAY]}, session=session)
    assert asked == ["director"] and "car" in session.world.things
    (error,) = only(out, "error")
    assert error["message"].startswith(begins) and "What's built so far stays" in error["message"] and error["kind"] == kind
    assert spent["estimated"] == 1 and spent["calls"][0]["cost"] > 0, "it may have been paid for"


def test_a_key_that_is_taken_away_stops_what_has_not_been_sent(monkeypatch, caplog):
    class Forgetful(Status):
        async def aread(self):
            monkeypatch.setattr(config, "OFFLINE", True)
            return self.body
    out, asked, spent = play(monkeypatch, caplog, {"director": [[Forgetful(503)], [CAR, SAY]]})
    assert asked == ["director"] and only(out, "error")[0]["kind"] == "no_key" and [c["outcome"] for c in spent["calls"]] == ["turned away"] * 2


# ---------------------------------------------------------------------------- pictures and voices

class API:
    """Stands where httpx.AsyncClient stands."""

    def __init__(self, monkeypatch, *answers):
        self.answers, self.at = list(answers), []
        monkeypatch.setattr(httpx, "AsyncClient", lambda **_: self)
        for name, value in (("IMAGES", True), ("OFFLINE", False), ("OPENROUTER_API_KEY", KEY), ("TTS_MODE", "openrouter")):
            monkeypatch.setattr(config, name, value)

    async def __aenter__(self):
        return self

    async def __aexit__(self, *_):
        return False

    async def post(self, _url, headers, json):
        self.at.append(asyncio.get_running_loop().time())
        answer = self.answers.pop(0)
        if isinstance(answer, Exception):
            raise answer
        return httpx.Response(answer.status_code, headers=answer.headers, content=answer.body)


@pytest.mark.parametrize("make", [lambda: gen._make("sky", SECRET, "0" * 24), lambda: tts._openrouter(SECRET, "warm")], ids=["a picture", "a voice"])
@pytest.mark.parametrize("answers,times,kind", [
    ([Status(401)], 1, "key_rejected"), ([Status(402)], 1, "out_of_credit"), ([Status(404)], 1, "model_unavailable"), ([Status(429)], 1, "busy"),
    ([httpx.ReadTimeout("quiet")], 1, "too_slow"), ([Status(429, {"Retry-After": "3"}), Status(401)], 2, "key_rejected"), ([DOWN, DOWN], 2, "provider_down"),
    ([Status(429, {"Retry-After": "300"})], 1, "busy"),
])
def test_pictures_and_voices_go_by_the_same_rule(monkeypatch, make, answers, times, kind):
    api = API(monkeypatch, *answers)
    monkeypatch.setattr(provider, "time", type("T", (), {"monotonic": lambda: asyncio.get_running_loop().time(), "time": time.time}))
    with pytest.raises(provider.LLMError) as failure:
        asyncio.run(make(), loop_factory=Clock)
    assert failure.value.kind.name == kind and len(api.at) == times and (times == 1 or api.at[1] in (1, 3))


# ---------------------------------------------------------------------------- what is known of it

def health():
    main.load_files()
    return TestClient(app).get("/v1/health").json()


def test_health_says_what_the_last_answer_said_and_asks_nobody(monkeypatch, caplog):
    assert health()["provider"] == {"state": "unknown", "why": "not_asked", "message": "Nothing has been asked of the AI yet.", "seconds": None}
    _, asked, _ = play(monkeypatch, caplog, {"director": [Status(401, message=SECRET)]})
    for _ in range(3):
        said = health()
        assert said["provider"]["state"] == "not_ready" and said["provider"]["why"] == "key_rejected" and SECRET not in json.dumps(said)
    play(monkeypatch, caplog, {"director": [CAR, SAY]})
    assert (health()["provider"]["state"], health()["provider"]["why"]) == ("ready", None)
    assert asked == ["director"]
    monkeypatch.setattr(config, "OFFLINE", True)
    assert health()["provider"]["why"] == "no_key" and health()["model"] == "offline"


def test_health_has_all_it_had():
    assert set(health()) == {"ok", "language_version", "catalog_version", "model", "stt", "tts", "voice", "images", "depth", "capabilities", "provider"}


def test_only_what_it_has_built_shows_that_it_can(monkeypatch):
    now = [100.0]
    monkeypatch.setattr(provider, "time", type("T", (), {"monotonic": lambda: now[0]}))
    known = provider.Known()

    def state(model="a/b"):
        said = known.tell(model, True)
        return said["state"], said["why"]
    known.accepted()
    assert state() == ("unknown", "key_accepted")
    known.worked("voice/model")
    assert state() == ("unknown", "key_accepted"), "another model has answered: this one is only selected"
    known.failed("a/b", provider.REFUSED)
    assert state() == ("unknown", "key_accepted"), "that was about what was asked"
    known.worked("a/b")
    assert state() == ("ready", None)
    for kind in (provider.BUSY, provider.PROVIDER_DOWN, provider.NO_NETWORK):
        known.worked("a/b")
        known.failed("a/b", kind)
        assert state() == ("not_ready", kind.name)
        now[0] += 61
        assert state() == ("unknown", kind.name), "that was a minute ago, and it may be over"
    for kind in (provider.TOO_SLOW, provider.BROKE_OFF):
        known.failed("a/b", kind)
        assert state() == ("unknown", kind.name)
    known.accepted()
    known.failed("a/b", provider.MODEL_UNAVAILABLE)
    now[0] += 9999
    assert state() == ("not_ready", "model_unavailable") and state("c/d") == ("unknown", "key_accepted")
    known.failed("c/d", provider.KEY_REJECTED)
    assert state("a/b") == state("c/d") == ("not_ready", "key_rejected")
    known.forget()
    assert state() == ("unknown", "not_asked")


@pytest.mark.parametrize("status", [400, 401, 402, 403, 404, 429, 500, 503])
def test_nothing_it_sent_back_is_told_or_logged(monkeypatch, caplog, status):
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", KEY)
    out, _, spent = play(monkeypatch, caplog, {"director": [Status(status, message=f"{SECRET} {KEY}", metadata={"limit_source": SECRET, "remedy_hint": SECRET})]})
    everything = json.dumps([out, spent, health()]) + caplog.text
    assert SECRET not in everything and KEY not in everything and f"(HTTP {status})" in caplog.text


def test_every_kind_says_what_to_do():
    assert len({kind.name for kind in provider.KINDS}) == len(provider.KINDS)
    for kind in provider.KINDS:
        assert any(word in kind.say.lower() for word in ("ask again", "try again", "ask for something else")) and "HTTP" not in kind.say
