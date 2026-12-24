"""What a turn asks of models is counted once, set aside before it is spent, and never costs the user the answer itself.

The provider is a script (`provider`): the real client reads its frames, at the times they say. Time is scripted too
(test_writers.Clock), and so are the prices.
"""

import asyncio
import json
import logging
import runpy
from contextlib import asynccontextmanager
from types import SimpleNamespace

import dotenv
import httpx
import pytest

from imagine import budget, config, llm, provider as provider_rules, turn
from imagine.budget import Ledger, Price
from imagine.session import Session
from test_fanout import CATALOG, NEW, PLAYBOOK, PROMPTS, ops, who_is_asked
from test_writers import BOB, CAR, LAMP, PLACE, Clock, only

MODEL = "some/model"
TABLE = {MODEL: Price(1.0, 5.0, 0.1)}
SAY = {"op": "say", "text": "Go."}
ROUGH = {"op": "make", "name": "kiosk", "parts": [{"shape": "cube"}], "refine": "a kiosk"}
SQUID = {"op": "spawn", "id": "squid", "asset": "zorblax", "at": [0, 0, 9]}
MADE = {"op": "make", "name": "zorblax", "parts": [{"shape": "sphere"}]}
MANY = 'that is as much as I can do in one go'


@pytest.fixture(autouse=True)
def limits(monkeypatch):
    monkeypatch.setattr(provider_rules, "JITTER", 0)
    monkeypatch.setattr(config, "TURN_SECONDS", 70)
    monkeypatch.setattr(config, "OFFLINE", False)
    for name in ("MODEL", "CRAFT_MODEL", "PASS_MODEL", "NPC_MODEL"):
        monkeypatch.setattr(config, name, MODEL)
    monkeypatch.setattr(budget, "PRICES", TABLE)


def used(read, wrote, **more):
    return {"prompt_tokens": read, "completion_tokens": wrote, "total_tokens": read + wrote, **more}


class Frame(dict):
    """A frame just as the provider sends it."""


class Status:
    """Turned away with a status of its own: no provider has taken the request, so nothing was paid."""

    def __init__(self, status, headers=None, message="no", **error):
        self.status_code, self.headers = status, httpx.Headers(headers or {})
        self.body = json.dumps({"error": {"code": status, "message": message, **error}}).encode()

    async def aread(self):
        return self.body


DOWN = Status(503)


def told(*usage):
    """Usage as OpenRouter sends it: after the last words, beside a choice that is empty but for why the writing stopped."""
    return [Frame(choices=[{"delta": {"content": ""}, "finish_reason": "stop"}], usage=u) for u in usage]


def provider(monkeypatch, replies):
    """
    `replies`: who is asked -> the frames it answers with, or a list of such lists, one for each time. A number is a silence, a
    string sent raw, and a function is called when it is its turn. A `Status`, or an error in connecting, is instead of an answer.
    """
    asked = []

    @asynccontextmanager
    async def stream(_method, _url, headers=None, json=None):
        content = json["messages"][1]["content"]
        who = "missing" if "not in the CATALOG" in content else who_is_asked(content)
        script = replies.get(who, [])
        if script and isinstance(script[0], list):
            script = script[min(asked.count(who), len(script) - 1)]
        asked.append(who)
        first = next((part for part in script if not isinstance(part, (int, float))), None)
        if isinstance(first, (Status, httpx.ConnectError, httpx.ConnectTimeout)):
            await asyncio.sleep(sum(script[:script.index(first)]))
            if isinstance(first, Exception):
                raise first
            yield first
            return
        yield SimpleNamespace(status_code=200, aiter_lines=lambda: frames(script))

    async def frames(script):
        for part in script:
            await asyncio.sleep(part if isinstance(part, (int, float)) else 0)
            if isinstance(part, Exception):
                raise part
            if callable(part):
                part()
            elif isinstance(part, str):
                yield part
            elif isinstance(part, Frame):
                yield "data: " + json.dumps(part)
            elif isinstance(part, dict):
                yield "data: " + json.dumps({"choices": [{"delta": {"content": json.dumps(part) + "\n"}}]})
        yield "data: [DONE]"

    monkeypatch.setattr(llm, "_client", SimpleNamespace(stream=stream))
    monkeypatch.setattr(llm, "time", SimpleNamespace(monotonic=lambda: asyncio.get_running_loop().time()))
    return asked


def play(monkeypatch, caplog, replies, text="a town with a car", capabilities=NEW, session=None, **kwargs):
    """One turn: what was sent, who was asked, and the record it left in the log."""
    asked = provider(monkeypatch, replies)
    caplog.clear()
    caplog.set_level(logging.INFO, "imagine.turn")

    async def collect():
        return [s async for s in turn.run_turn(session or Session("test"), CATALOG, PROMPTS, text=text, capabilities=capabilities, playbook=PLAYBOOK, **kwargs)]

    out = asyncio.run(collect(), loop_factory=Clock)
    assert ops(out).count("done") == 1 and out[-1].keys() == {"op", "outcome"}, "one end, with nothing new in it for an older headset to read"
    return out, asked, record(caplog)


def record(caplog):
    found = [r.getMessage().split(" used ", 1)[1] for r in caplog.records if r.name == "imagine.turn" and " used " in r.getMessage()]
    assert len(found) == 1, "one record for a turn"
    return json.loads(found[0])


# ---------------------------------------------------------------------------- counting

def test_usage_that_comes_alone_or_twice_is_counted_once(monkeypatch, caplog):
    last = Frame(choices=[{"delta": {}, "finish_reason": "stop"}], usage=used(1000, 200))
    _, _, spent = play(monkeypatch, caplog, {"director": [SAY, last, Frame(choices=[], usage=used(1000, 200)), *told(used(1000, 200, cost=0.5))]})
    assert (spent["requests"], spent["in"], spent["out"], spent["cost"], spent["estimated"]) == (1, 1000, 200, 0.5, 0)
    assert spent["calls"][0]["cost_from"] == "provider" and spent["calls"][0]["who"] == "director"


@pytest.mark.parametrize("usage,table,cost,unpriced,how", [
    ([used(1000, 200, cost=0)], TABLE, 0, 0, "provider"),                       # the provider says it was free
    ([used(1000, 200)], TABLE, 0.002, 0, "prices"),
    ([used(1000, 200, prompt_tokens_details={"cached_tokens": 900})], TABLE, 0.00119, 0, "prices"),
    ([used(1000, 200)], {}, None, 1, "unknown"),
    ([used(1000, 200, cost=None)], {}, None, 1, "unknown"),
    ([used(1000, 200, cost=0, is_byok=True)], {}, None, 1, "unknown"),          # free of the router's fee, not of the provider's
    ([used(1000, 200, cost=0.01, is_byok=True, cost_details={"upstream_inference_cost": 0.2})], {}, 0.21, 0, "provider"),
    ([], {}, None, 1, "unknown"),
])
def test_what_is_not_known_to_have_cost_anything_is_not_nothing(monkeypatch, caplog, usage, table, cost, unpriced, how):
    monkeypatch.setattr(budget, "PRICES", table)
    _, _, spent = play(monkeypatch, caplog, {"director": [SAY, *told(*usage)]})
    assert spent["cost"] == cost and spent["unpriced"] == unpriced and spent["calls"][0]["cost_from"] == how
    assert spent["estimated"] == (not usage) and spent["out"] == (200 if usage else 7), "28 letters, when nobody counted"


def test_what_nobody_counted_is_an_estimate_and_says_so(monkeypatch, caplog):
    _, _, spent = play(monkeypatch, caplog, {"director": [SAY]})
    call = spent["calls"][0]
    assert call["estimated"] and call["cost_from"] == "estimate" and call["in"] > 5000
    assert call["cost"] == pytest.approx((call["in"] * 1 + call["out"] * 5) / 1e6, abs=1e-6)


def test_each_time_it_is_asked_is_counted(monkeypatch, caplog):
    out, asked, spent = play(monkeypatch, caplog, {"director": [[2, DOWN], [1, SAY, *told(used(1000, 100))]]})
    assert asked == ["director"] * 2 and out[-1]["outcome"] == "answered"
    assert (spent["requests"], spent["retries"], spent["in"], spent["out"], spent["cost"]) == (2, 1, 1000, 100, 0.0015), "one that was turned away cost nothing"
    assert [(c["attempt"], c["outcome"], c["began"], c["first"], c["ended"]) for c in spent["calls"]] == [(1, "turned away", 0, None, 2), (2, "ok", 3, 4, 4)]


def test_an_answer_that_was_too_long_is_paid_for_too(monkeypatch, caplog):
    cut = Frame(choices=[{"delta": {"content": '{"op": "sp'}, "finish_reason": "length"}])
    out, _, spent = play(monkeypatch, caplog, {"director": [CAR, cut, 0.2, *told(used(1000, 7000)), 60]})
    assert out[-1]["outcome"] == "failed" and spent["out"] == 7000 and not spent["estimated"] and spent["seconds"]["done"] == 0.2
    out, _, spent = play(monkeypatch, caplog, {"director": [CAR, cut, 60]})
    assert out[-1]["outcome"] == "failed" and spent["estimated"] == 1 and spent["seconds"]["done"] == llm.USAGE_SECONDS, "and it is not waited for long"


def test_a_whole_turn_adds_up(monkeypatch, caplog):
    """A detailed village, one request that failed and one extra that is slow."""
    out, asked, spent = play(monkeypatch, caplog, {
        "director": [[2, DOWN], [2, *PLACE[:-1], ROUGH, {**ROUGH, "name": "stall"}, 1, PLACE[-1], *told(used(10_000, 1000))]],
        "craft": [[4, {**ROUGH, "parts": [{"shape": "cube"}] * 20}, *told(used(3000, 2000, cost=0.02))], [4, httpx.ReadError("cut")]],
        "detail": [25, LAMP, *told(used(8000, 500))],
        "play": [1, SAY, *told(used(9000, 400))]})
    assert sorted(asked) == ["craft", "craft", "detail", "director", "director", "play"] and out[-1]["outcome"] == "world_changed"
    assert spent["seconds"] == {"waited": 0, "transcribed": None, "first_status": 0, "first_token": 5, "first_edit": 5, "usable": None, "done": 31}
    assert (spent["requests"], spent["retries"], spent["estimated"], spent["unpriced"], spent["skipped"]) == (6, 1, 1, 0, [])
    by = {(c["who"], c["attempt"]): c for c in spent["calls"] if c["outcome"] != "failed"}
    failed = next(c for c in spent["calls"] if c["outcome"] == "failed")
    assert failed["who"] == "craft" and failed["why"] == "broke_off" and failed["estimated"] and failed["out"] == 0 and by["detail", 1]["ended"] == 31
    assert by["craft", 1]["cost"] == 0.02 and (by["director", 1]["cost"], by["director", 1]["in"], by["director", 1]["why"]) == (0, 0, "provider_down")
    assert spent["out"] == 3900 and spent["in"] == 30_000 + failed["in"]
    assert spent["cost"] == pytest.approx(0.015 + 0.02 + 0.0105 + 0.011 + failed["in"] / 1e6, abs=2e-6)


def test_a_headset_that_hangs_up_leaves_a_record(monkeypatch, caplog):
    provider(monkeypatch, {"director": [CAR, 60, SAY]})
    caplog.set_level(logging.INFO, "imagine.turn")

    async def leave():
        statements = turn.run_turn(Session("test"), CATALOG, PROMPTS, text="a car", capabilities=NEW)
        while (await anext(statements))["op"] != "spawn":
            pass
        await statements.aclose()

    asyncio.run(leave(), loop_factory=Clock)
    spent = record(caplog)
    assert spent["outcome"] == "abandoned" and spent["seconds"]["done"] is None and spent["calls"][0]["outcome"] == "cut off" and spent["estimated"] == 1


def test_a_call_that_was_never_sent_is_known_to_have_cost_nothing():
    ledger = Ledger(lambda: 0.0, table={})
    ledger.open("craft", MODEL, 4000, 9000).over("cut off")
    spent = ledger.summary()
    assert spent["cost"] == 0 and spent["unpriced"] == spent["in"] == spent["estimated"] == 0 and spent["calls"][0]["outcome"] == "never sent"


# ---------------------------------------------------------------------------- what there is room for

BUILDS = [*PLACE[:-1], ROUGH, PLACE[-1], *told(used(10_000, 1000))]
EXTRAS = {"craft": [ROUGH, *told(used(3000, 2000))], "detail": [{**LAMP, "id": "d_lamp"}, *told(used(8000, 500))], "play": [{"op": "say", "text": "Race."}, *told(used(9000, 400))]}


@pytest.mark.parametrize("tokens,asked,skipped", [
    (0, ["craft", "detail", "director", "play"], []),                   # no limit
    (32_000, ["craft", "detail", "director", "play"], []),              # 7000 + 7000 + 4500 + 4500 + 9000: just room for all that might come
    (31_999, ["detail", "director", "play"], ["craft"]),                # a finer model would leave too little for what may matter more
    (10_000, ["detail", "director", "play"], ["craft"]),                # 1000 written, 4500 and 4500
    (9_999, ["director", "play"], ["craft", "detail"]),                 # either of the two would fit, and both would not
    (5_499, ["director"], ["craft", "detail", "play"]),
    (1, ["director"], ["craft", "detail", "play"]),
])
def test_calls_that_run_at_once_do_not_each_have_what_is_left(monkeypatch, caplog, tokens, asked, skipped):
    monkeypatch.setattr(config, "TURN_TOKENS", tokens)
    out, who, spent = play(monkeypatch, caplog, {"director": BUILDS, **EXTRAS})
    assert sorted(who) == asked and spent["skipped"] == skipped
    assert [s["id"] for s in only(out, "spawn")][:2] == ["car", "tower"] and out[-1]["outcome"] == "world_changed", "what they asked for is there whatever is not"
    assert [s["text"] for s in only(out, "say")] == ["Race." if "play" in asked else "A town."]
    notes = [s["text"] for s in only(out, "note")]
    assert len(notes) == bool(skipped) and all(MANY in text and "ask for more" in text for text in notes)


def test_the_answer_is_asked_for_again_whatever_is_left(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_TOKENS", 1)
    out, asked, spent = play(monkeypatch, caplog, {"director": [[DOWN], [CAR, SAY]]})
    assert asked == ["director"] * 2 and out[-1]["outcome"] == "world_changed" and not spent["skipped"] and not only(out, "note")


def test_what_there_was_no_room_to_make_is_stood_in_for_and_said(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_TOKENS", 5000)
    out, asked, spent = play(monkeypatch, caplog, {"director": [CAR, SQUID, SAY], "missing": [MADE]})
    assert asked == ["director"] and spent["skipped"] == ["missing"] and [s["id"] for s in only(out, "spawn")] == ["car", "squid"]
    assert [s["text"] for s in only(out, "note")] == ["no zorblax in the library, and too much else to make at once, so something close stands in; ask again and I'll make it"]
    assert out[-2]["text"] == "Go." and out[-1]["outcome"] == "world_changed"


def test_what_they_asked_for_by_name_comes_before_the_extras(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_TOKENS", 12_000)
    out, asked, spent = play(monkeypatch, caplog, {"director": [*PLACE[:-1], SQUID, PLACE[-1], *told(used(10_000, 500))], "missing": [MADE], **EXTRAS})
    assert sorted(asked) == ["director", "missing", "play"] and spent["skipped"] == ["detail"] and only(out, "make")


def test_one_that_was_turned_away_has_used_no_room(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_TOKENS", 10_000)
    out, asked, spent = play(monkeypatch, caplog, {"director": [CAR, SQUID, SAY, *told(used(9000, 3000))], "missing": [[DOWN], [MADE]]})
    assert asked == ["director", "missing", "missing"] and spent["skipped"] == [] and only(out, "make") and out[-1]["outcome"] == "world_changed"


def test_an_older_headset_and_a_story_keep_what_was_asked_for(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_TOKENS", 1)
    out, asked, _ = play(monkeypatch, caplog, {"director": [PLACE[2], SAY]}, capabilities="structures-v1")
    assert asked == ["director"] and ops(out) == ["status", "status", "spawn", "say", "done"]
    out, asked, _ = play(monkeypatch, caplog, {"event": [CAR, SAY]}, text=None, event="the bell rang")
    assert asked == ["event"] and ops(out) == ["status", "status", "spawn", "say", "done"]


# ---- in money

def test_a_limit_in_money_is_set_aside_the_same_way(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_TOKENS", 0)
    replies = {"director": [*PLACE, *told(used(10_000, 1000))], **EXTRAS}
    letters = []
    opened = Ledger.open
    monkeypatch.setattr(Ledger, "open", lambda self, who, model, sent, *a, **k: letters.append((who, sent)) or opened(self, who, model, sent, *a, **k))
    play(monkeypatch, caplog, replies)
    worst = {who: sent // 4 / 1e6 + 4500 * 5 / 1e6 for who, sent in letters if who != "director"}
    both = 0.015 + worst["play"] + worst["detail"]
    for limit, asked in ((both + 1e-9, ["detail", "director", "play"]), (both - 1e-9, ["director", "play"]), (0.001, ["director"])):
        monkeypatch.setattr(config, "TURN_COST", limit)
        out, who, spent = play(monkeypatch, caplog, replies)
        assert sorted(who) == asked and out[-1]["outcome"] == "world_changed" and len(only(out, "note")) == (len(asked) < 3)


def test_what_has_no_known_price_cannot_be_shown_to_fit(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_COST", 1000.0)
    monkeypatch.setattr(budget, "PRICES", {})
    out, asked, spent = play(monkeypatch, caplog, {"director": BUILDS, **EXTRAS})
    assert asked == ["director"] and spent["cost"] is None and spent["unpriced"] == 1 and out[-1]["outcome"] == "world_changed"
    assert budget.unpriced() == [MODEL]
    monkeypatch.setattr(config, "TURN_COST", 0)
    _, asked, _ = play(monkeypatch, caplog, {"director": BUILDS, **EXTRAS})
    assert len(asked) == 4 and budget.unpriced() == [], "with no such limit nobody needs to know"


def test_prices_are_read_and_never_made_up():
    assert budget.prices("") == {} and budget.prices("nonsense") == {} and budget.prices("[1]") == {}
    assert budget.prices('{"a": [1, 5], "b": [1, 5, 0.1], "c": [1], "d": [1, "x"], "e": [1, -5], "f": 3}') == {"a": Price(1, 5, 1), "b": Price(1, 5, 0.1)}


# ---- in time

def test_an_extra_is_not_begun_for_the_last_few_seconds(monkeypatch, caplog):
    replies = {"director": [66, *PLACE], **EXTRAS}
    monkeypatch.setattr(config, "FIRST_TOKEN_SECONDS", 100)
    out, asked, spent = play(monkeypatch, caplog, replies)
    assert asked == ["director"] and out[-1]["outcome"] == "world_changed" and spent["seconds"]["done"] == 66
    assert spent["late"] == ["detail", "play"] and not spent["skipped"]
    assert [s["text"] for s in only(out, "note")] == ["ran out of time, so some of the detail is left out"]
    out, asked, _ = play(monkeypatch, caplog, {**replies, "director": [64, *PLACE]})
    assert sorted(asked) == ["detail", "director", "play"] and not only(out, "note")
    out, asked, _ = play(monkeypatch, caplog, {"director": [66, CAR, SQUID, SAY]})
    assert asked == ["director"] and "no time left to make it" in only(out, "note")[0]["text"] and len(only(out, "note")) == 1


MAKES = {"director": [CAR, SQUID, SAY]}


@pytest.fixture
def patient(monkeypatch):
    """A model may be silent for longer than a turn lasts, before it is given up."""
    monkeypatch.setattr(config, "FIRST_TOKEN_SECONDS", 100)


@pytest.mark.parametrize("left,tries", [(1, 1), (5.8, 1), (6, 2), (40, 2)])
def test_an_extra_is_not_asked_for_again_for_the_last_few_seconds(monkeypatch, caplog, patient, left, tries):
    """Of 70 seconds the last 4.9 are too few to begin anything the turn can do without, the first time or the second; and one is left alone first."""
    missing = [[70 - left, DOWN], [0.5, MADE, *told(used(1000, 100))]]
    out, asked, spent = play(monkeypatch, caplog, {**MAKES, "missing": missing})
    assert asked == ["director", *["missing"] * tries] and out[-1]["outcome"] == "world_changed" and out[-2]["text"] == "Go."
    assert [(c["who"], c["attempt"], c["outcome"]) for c in spent["calls"]] == [("director", 1, "ok"), ("missing", 1, "turned away"), ("missing", 2, "ok")][:1 + tries]
    assert spent["late"] == ["missing"] * (tries == 1) and spent["skipped"] == [], "it was time there was none of, and not room"
    assert len(only(out, "make")) == tries - 1 and [s["id"] for s in only(out, "spawn")] == ["car", "squid"], "stood in for, when nobody made it"
    assert spent["seconds"]["done"] == pytest.approx(70 - left + 1.5 * (tries == 2)) and not only(out, "error")


def test_nor_is_the_answer_itself_when_nothing_could_come_of_it_any_more(monkeypatch, caplog, patient):
    out, asked, spent = play(monkeypatch, caplog, {"director": [[64, DOWN], [0.5, CAR, SAY]]})
    assert asked == ["director"] * 2 and out[-1]["outcome"] == "world_changed" and spent["late"] == [] and spent["seconds"]["done"] == 65.5
    out, asked, spent = play(monkeypatch, caplog, {"director": [[65, DOWN], [0.5, CAR, SAY]]})
    assert asked == ["director"] and out[-1]["outcome"] == "failed" and spent["late"] == ["director"] and len(only(out, "error")) == 1
    out, asked, spent = play(monkeypatch, caplog, {"director": [[60, CAR, httpx.ReadError("cut")], [SAY]]})
    assert asked == ["director"] and out[-1]["outcome"] == "failed" and len(only(out, "error")) == 1, "what has begun to answer is not asked twice"


@pytest.mark.parametrize("after", [1, 69])
def test_an_extra_that_broke_off_partway_is_not_asked_for_again(monkeypatch, caplog, patient, after):
    out, asked, spent = play(monkeypatch, caplog, {**MAKES, "missing": [[after, {**MADE, "name": "other"}, httpx.ReadError("cut")], [MADE]]})
    assert asked == ["director", "missing"] and (spent["requests"], spent["late"], spent["skipped"]) == (2, [], []), "nobody thought of asking, so nobody was refused"
    assert out[-1]["outcome"] == "world_changed"


def test_want_of_time_and_want_of_room_are_told_apart(monkeypatch, caplog, patient):
    director = [CAR, SQUID, SAY, *told(used(9000, 3000))]
    for room, wait, who, late, skipped in ((9999, 1, ["director"], [], ["missing"]), (10_000, 68, ["director", "missing"], ["missing"], [])):
        monkeypatch.setattr(config, "TURN_TOKENS", room)
        _, asked, spent = play(monkeypatch, caplog, {"director": director, "missing": [[wait, DOWN], [MADE]]})
        assert asked == who and (spent["late"], spent["skipped"]) == (late, skipped)


# ---- by default

def test_by_default_everything_a_turn_does_today_still_fits(monkeypatch, caplog):
    """Every call there can be, each writing all it may, and nothing is left out."""
    monkeypatch.setattr(dotenv, "load_dotenv", lambda *a, **k: None)
    for crafts in (4, 8, 0):
        monkeypatch.setenv("IMAGINE_CRAFTS", str(crafts))
        monkeypatch.delenv("IMAGINE_TURN_TOKENS", raising=False)
        shipped = runpy.run_path(config.__file__)
        monkeypatch.setattr(config, "CRAFTS", crafts)
        monkeypatch.setattr(config, "TURN_TOKENS", shipped["TURN_TOKENS"])
        assert shipped["TURN_COST"] == 0 and shipped["PRICES"] == ""
        makes = [{**ROUGH, "name": f"kiosk_{i}"} for i in range(crafts)]
        out, asked, spent = play(monkeypatch, caplog, {
            "director": [*PLACE[:-1], *makes, SQUID, PLACE[-1], *told(used(10_000, 7000))],
            "missing": [[1, MADE, *told(used(10_000, 7000))], [1, {**MADE, "name": "quibble"}, *told(used(10_000, 7000))]],
            "craft": [2, ROUGH, *told(used(3000, 9000))],
            # its game waits for something that is not there, which it takes one more call to put right
            "play": [3, {"op": "when", "event": "grab", "target": "crown", "do": [{"act": "win"}]}, SAY, *told(used(9000, 4500))],
            "repair": [{"op": "spawn", "id": "crown", "asset": "crown", "at": [0, 1, 4]}, *told(used(9000, 2000))],
            "detail": [3, {**BOB, "id": "d_bob", "asset": "quibble"}, *told(used(8000, 4500))]})
        assert len(asked) == 6 + crafts and asked.count("missing") == 2 and asked[-1] == "repair" and spent["skipped"] == []
        assert spent["out"] == config.TURN_TOKENS and out[-1]["outcome"] == "world_changed", "and the limit is no more than that"
