"""The preset, the models and the limit on spending: chosen while the server runs, put to use between turns (#297).

The provider is a script (test_budget.provider), and so is its list of models. Time and money are scripts too.
"""

import asyncio
import dataclasses
import json
import time

import httpx
import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import budget, config, gen, llm, main, offered, provider, settings, spending, tts, turn
from imagine.budget import Price
from imagine.session import Session
from test_budget import BUILDS, CAR, DOWN, EXTRAS, MADE, MODEL, ROUGH, SAY, SQUID, Frame, Status, limits, play, provider as scripted, told, used  # noqa: F401 - `limits` is a fixture
from test_fanout import CATALOG, NEW, PLAYBOOK, PROMPTS, ops, who_is_asked
from test_writers import LAMP, PLACE, Clock, only

HAIKU = offered.RECOMMENDED


def row(id, prompt="0.000002", completion="0.000008", takes=("text",), gives=("text",), context=200_000, writes=64_000, **more):
    pricing = {"prompt": prompt, "completion": completion, **more.pop("pricing", {})}
    return {"id": id, "name": id.upper(), "created": 1, "context_length": context, "architecture": {"input_modalities": list(takes), "output_modalities": list(gives)},
            "pricing": pricing, "top_provider": {"context_length": context, "max_completion_tokens": writes}, "expiration_date": None,
            "endpoints": ["/api/v1/chat/completions"], **more}


ROWS = [row(HAIKU, "0.0000001", "0.0000005"), row("maker/old", created=5), row("maker/cheaper", "0.000001", "0.000004", created=7), row("maker/dearer", "0.00001", "0.00004", created=9),
        row(MODEL, "0.000001", "0.000005"), row("other/new", "0.000003", "0.000009"), row("some/free:free", "0", "0"), row("some/router", "-1", "-1"),
        row("some/model:batch", endpoints=["/api/v1/batches"]), row("some/painter", gives=("image", "text")), row("some/listener", takes=("audio",)),
        row("some/short", context=16_000), row("some/terse", writes=5000), row("some/ends", expiration_date="2020-01-01"), {"id": 7}, "nonsense"]


class Shop:
    """Where the list of models comes from."""

    def __init__(self, monkeypatch):
        self.rows, self.asked, self.answer = ROWS, [], None
        real = httpx.AsyncClient
        monkeypatch.setattr(httpx, "AsyncClient", lambda **how: real(transport=httpx.MockTransport(self), **how))

    def __call__(self, request):
        self.asked.append(request)
        if isinstance(self.answer, Exception):
            raise self.answer
        return self.answer or httpx.Response(200, json={"data": self.rows})


@pytest.fixture
def shop(monkeypatch):
    return Shop(monkeypatch)


@pytest.fixture
def listed(shop):
    assert asyncio.run(offered.refresh())
    return shop


def asking(monkeypatch):
    """Who is asked which model, by the real client."""
    models, real = [], llm.stream_lines

    async def spy(system, content, model=None):
        models.append(("missing" if "not in the CATALOG" in content else who_is_asked(content), model))
        async for line in real(system, content, model):
            yield line

    monkeypatch.setattr(llm, "stream_lines", spy)
    return models


# ---------------------------------------------------------------------------- with nothing chosen

def test_with_nothing_chosen_it_is_what_the_environment_says(monkeypatch):
    for name, value in (("MODEL", "a/b"), ("CRAFT_MODEL", "c/d"), ("PASS_MODEL", "a/b"), ("NPC_MODEL", "a/b"), ("DEPTH", 1), ("CRAFTS", 3), ("EXAMPLES", 0), ("TURN_TOKENS", 77), ("TURN_COST", 0.5)):
        monkeypatch.setattr(config, name, value)
    at = settings.now()
    assert dataclasses.astuple(dataclasses.replace(at, prices={})) == (0, "balanced", "a/b", "c/d", "a/b", "a/b", 1, 3, 0, 77, 0.5, 0.0, {}, "openrouter", False, settings.now().notes_model)
    assert dict(at.prices) == budget.PRICES
    with pytest.raises(dataclasses.FrozenInstanceError):
        at.model = "x/y"
    with pytest.raises(TypeError):
        at.prices["x/y"] = Price(0, 0, 0)


def test_balanced_is_what_it_was_before_there_was_a_choice():
    assert settings.change({"preset": "balanced"}) == settings.now() and settings.now().revision == 0, "it was that already"
    settings.change({"preset": "fast"})
    back = settings.change({"preset": "balanced"})
    assert dataclasses.replace(back, revision=0) == settings._made(settings.Chosen())
    assert (config.DEPTH, config.CRAFTS, config.EXAMPLES, back.turn_tokens, back.ceiling) == (back.depth, back.crafts, back.examples, config.TURN_TOKENS, 0)


# ---------------------------------------------------------------------------- between turns

def test_a_turn_under_way_keeps_what_it_began_with(monkeypatch, caplog, listed):
    """Everything there is to choose is changed as the director writes its first line, and once more while the extras write."""
    def change(**wanted):
        return lambda: settings.change(wanted)

    models = asking(monkeypatch)
    monkeypatch.setattr(budget, "PRICES", {})
    makes = [{**ROUGH, "name": f"kiosk_{i}"} for i in range(8)]
    unwinnable = [{"op": "when", "event": "grab", "target": "crown", "do": [{"act": "win"}]}, SAY]
    other = {"builder": "other/new", "modelling": "maker/dearer", "detail": "maker/dearer", "characters": "maker/dearer"}
    replies = {"director": [CAR, change(preset="quality", models=other, ceiling=0.000001), *PLACE[:-1], *makes, SQUID, PLACE[-1], *told(used(1000, 100))],
               "missing": [[DOWN], [MADE]], "craft": [ROUGH], "detail": [change(preset="fast"), {**LAMP, "id": "d_lamp"}], "play": unwinnable, "repair": [SAY]}
    out, asked, spent = play(monkeypatch, caplog, replies)
    assert {model for _, model in models} == {MODEL} and sorted({who for who, _ in models}) == ["craft", "detail", "director", "missing", "play", "repair"]
    assert asked.count("craft") == config.CRAFTS == 4 and asked.count("missing") == 2 and spent["skipped"] == [] and spent["settings"] == 0
    assert spent["calls"][0]["cost"] == 0.0015 and out[-1]["outcome"] == "world_changed", "at the price that it began with"
    assert settings.now().revision == 2 and settings.now().model == "other/new"

    models.clear()
    settings.change({"ceiling": None, "preset": "quality"})
    out, asked, spent = play(monkeypatch, caplog, {**replies, "director": [part for part in replies["director"] if not callable(part)], "detail": [LAMP], "missing": [MADE]})
    assert dict(models) == {"director": "other/new", "missing": "other/new", "craft": "maker/dearer", "detail": "maker/dearer", "play": "maker/dearer", "repair": "maker/dearer"}
    assert asked.count("craft") == 6 and spent["settings"] == 3


def test_a_character_speaks_with_its_own_model(monkeypatch, caplog):
    session = Session("test")
    session.world.apply({"op": "spawn", "id": "bob", "asset": "villager", "at": [0, 0, 3]})
    models = asking(monkeypatch)
    settings.change({"models": {"characters": "talk/er"}})
    play(monkeypatch, caplog, {"npc": [SAY]}, text="hello", talk_to="bob", session=session)
    play(monkeypatch, caplog, {"director": [CAR, SAY]}, session=session)
    assert models == [("npc", "talk/er"), ("director", MODEL)]


def test_two_players_at_once_each_have_what_was_chosen_when_they_asked(monkeypatch):
    models = asking(monkeypatch)
    scripted(monkeypatch, {"director": [1, CAR, SAY]})

    async def one(name):
        return [s async for s in turn.run_turn(Session(name), CATALOG, PROMPTS, text="a car", capabilities=NEW, playbook=PLAYBOOK)]

    async def both():
        first = asyncio.create_task(one("a"))
        await asyncio.sleep(0.5)
        settings.change({"models": {"builder": "other/new"}})
        return await asyncio.gather(first, one("b"))

    asyncio.run(both(), loop_factory=Clock)
    assert models == [("director", MODEL), ("director", "other/new")]


# ---------------------------------------------------------------------------- the presets

def test_the_presets_only_set_what_there_was(monkeypatch, caplog):
    monkeypatch.setattr(config, "TURN_TOKENS_SET", False)
    makes = [{**ROUGH, "name": f"kiosk_{i}"} for i in range(8)]
    build = {"director": [*PLACE[:-1], *makes, PLACE[-1]], **EXTRAS}
    made = {}
    for preset in settings.PRESETS:
        settings.change({"preset": preset})
        at = settings.now()
        _, asked, spent = play(monkeypatch, caplog, build, text="a town with a car and a market")
        made[preset] = {who: asked.count(who) for who in dict.fromkeys(asked)}
        assert (at.depth, at.examples, at.models(), spent["skipped"]) == (2, 2, dict.fromkeys(settings.ROLES, MODEL), []) and not gen.enabled()
        assert at.turn_tokens == 32_000 + 9000 * at.crafts and 0 < at.crafts <= 6
    assert made == {"fast": {"director": 1}, "balanced": {"director": 1, "craft": 4, "detail": 1, "play": 1}, "quality": {"director": 1, "craft": 6, "detail": 1, "play": 1}}


def test_what_the_operator_limits_quality_does_not_loosen(monkeypatch):
    monkeypatch.setattr(config, "TURN_TOKENS_SET", True)
    monkeypatch.setattr(config, "TURN_TOKENS", 20_000)
    assert settings.change({"preset": "quality"}).turn_tokens == 20_000
    monkeypatch.setattr(config, "TURN_TOKENS_SET", False)
    monkeypatch.setattr(config, "TURN_TOKENS", 0)
    assert settings.now().turn_tokens == 0, "no limit is still none"
    monkeypatch.setattr(config, "CRAFTS", 8)
    assert settings.now().crafts == 8


def test_fast_sketches_a_new_place_changes_one_with_one_call_and_adds_detail_when_asked(monkeypatch):
    from test_fanout import run
    settings.change({"preset": "fast"})
    session = Session("test")
    replies = {"director": PLACE, "craft": [ROUGH], "detail": [{**LAMP, "id": "d_lamp"}], "play": [SAY]}
    _, calls, _ = run(monkeypatch, replies, text="a town with a car and a market", session=session)
    assert [c["who"] for c in calls] == ["director"] and "This one is a quick sketch" in calls[0]["system"]
    _, calls, _ = run(monkeypatch, {**replies, "director": [ROUGH, SAY]}, text="make the car green", session=session)
    assert [c["who"] for c in calls] == ["director"] and "quick sketch" not in calls[0]["system"]
    _, calls, _ = run(monkeypatch, {**replies, "director": [{**ROUGH, "name": "sports_car"}, SAY]}, text="add detail", session=session)
    assert "detail" in [c["who"] for c in calls], "they have asked for that"


# ---------------------------------------------------------------------------- choosing

@pytest.mark.parametrize("wanted,codes", [
    ({"preset": "best"}, ["unknown_preset"]), ({"preset": 3}, ["unknown_preset"]), ({"depth": 3}, ["unknown_field"]), ({"models": ["a/b"]}, ["not_models"]),
    ({"models": {"painter": "a/b"}}, ["unknown_role"]), ({"models": {"builder": "haiku"}}, ["not_a_model"]), ({"models": {"builder": "a/b\nX-Evil: 1"}}, ["not_a_model"]),
    ({"models": {"builder": 5}}, ["not_a_model"]), ({"ceiling": -1}, ["not_an_amount"]), ({"ceiling": float("nan")}, ["not_an_amount"]), ({"ceiling": True}, ["not_an_amount"]),
    ({"ceiling": "5"}, ["not_an_amount"]), ({"ceiling": 1e9}, ["not_an_amount"]), ("fast", ["not_settings"]), ({"preset": "fast", "revision": 9}, ["changed_since"]),
    ({"preset": "fast", "models": {"builder": "x"}, "ceiling": -1}, ["not_an_amount", "not_a_model"]),
])
def test_with_one_thing_wrong_nothing_is_changed(wanted, codes):
    settings.change({"preset": "quality", "ceiling": 2})
    was = settings.now()
    with pytest.raises(settings.Refused) as refused:
        settings.change(wanted)
    assert [problem["code"] for problem in refused.value.problems] == codes and all(problem["message"].endswith(".") for problem in refused.value.problems)
    assert settings.now() == was


@pytest.mark.parametrize("role,model,why", [
    ("builder", "some/model:batch", "batch_only"), ("builder", "some/painter", "not_text"), ("builder", "some/listener", "not_text"), ("builder", "some/short", "reads_too_little"),
    ("builder", "some/terse", "writes_too_little"), ("modelling", "some/terse", "writes_too_little"), ("builder", "some/ends", "expired"), ("builder", "who/knows", "not_offered"),
    ("detail", "some/terse", None), ("characters", "some/terse", None), ("builder", "other/new", None), ("builder", "some/router", None),
])
def test_only_what_can_do_that_can_be_chosen_for_it(listed, role, model, why):
    if why is None:
        assert settings.change({"models": {role: model}}).models()[role] == model
        return
    with pytest.raises(settings.Refused) as refused:
        settings.change({"models": {role: model}})
    assert {"field": f"models.{role}", "code": why, "message": offered.WHY[why]} in refused.value.problems and settings.now().revision == 0


def test_the_others_are_as_the_builder_until_they_are_chosen(listed):
    assert set(settings.change({"models": {"builder": "other/new"}}).models().values()) == {"other/new"}
    assert settings.change({"models": {"detail": "maker/old"}}).models() == {"builder": "other/new", "modelling": "other/new", "detail": "maker/old", "characters": "other/new"}
    assert set(settings.change({"models": {"detail": None, "builder": None}}).models().values()) == {MODEL}


def test_what_is_chosen_is_there_after_a_restart(tmp_path):
    settings.keep_in(tmp_path)
    settings.change({"preset": "fast", "models": {"builder": "a/b", "characters": "c/d"}, "ceiling": 2.5})
    settings.change({"ceiling": None})
    was = settings.now()
    settings.forget()
    assert settings.now().revision == 0
    settings.keep_in(tmp_path)
    assert settings.now() == was and was.revision == 2 and settings.described()["problems"] == []
    (tmp_path / settings.FILE).write_text('{"revision": 3, "preset"')
    settings.keep_in(tmp_path)
    assert settings.now().revision == 0 and settings.now().preset == "balanced"
    assert settings.change({"preset": "balanced"}).revision == 1 and json.loads((tmp_path / settings.FILE).read_text())["revision"] == 1, "and it can be put right"


def test_character_voices_are_on_until_they_are_switched_off(tmp_path):
    """Those of the Mac cost nothing, so the app begins with them. A server without the app has no such switch."""
    settings.change({"preset": "fast"})
    assert config.MAC_VOICES is False
    settings.keep_in(tmp_path)
    assert config.MAC_VOICES is True and settings.described()["voices"] is True
    with pytest.raises(settings.Refused):
        settings.change({"voices": "loud"})
    settings.change({"voices": False})
    assert config.MAC_VOICES is False and settings.described()["voices"] is False
    settings.keep_in(tmp_path)
    assert config.MAC_VOICES is False
    settings.change({"voices": None})
    assert config.MAC_VOICES is True


def test_settings_that_cannot_be_kept_are_used_and_that_is_said(tmp_path):
    settings.keep_in(tmp_path / "nowhere")
    assert settings.change({"preset": "fast"}).preset == "fast"
    assert [problem["code"] for problem in settings.described()["problems"]] == ["not_saved"]


# ---------------------------------------------------------------------------- the list of models

def test_the_list_is_fetched_when_it_is_asked_for_without_a_key(monkeypatch, shop, tmp_path):
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", "sk-or-v1-secret")
    offered.keep_in(tmp_path)
    assert settings.described()["catalogue"]["state"] == "none" and not shop.asked, "looking asks nobody"

    async def several():
        return await asyncio.gather(*(offered.refresh() for _ in range(5)))
    assert asyncio.run(several()) == [True] * 5 and len(shop.asked) == 1
    request = shop.asked[0]
    assert (request.method, request.url.path) == ("GET", "/api/v1/models") and "authorization" not in request.headers and "secret" not in str(request.headers)
    assert offered.state()["state"] == "fresh" and offered.state()["count"] == 14, "what makes no sense is passed over"
    by = {entry["id"]: entry for entry in offered.listed()}
    assert by["maker/old"]["price"] == {"in": 2, "out": 8, "cached_in": 2, "each_request": 0, "above": []} and by["maker/old"]["roles"] == list(settings.ROLES)
    assert by["some/router"]["price"] is None and by["some/free:free"]["price"]["in"] == 0 and by["some/model:batch"]["why_not"] == "batch_only" and by["some/terse"]["roles"] == ["detail", "characters"]
    assert [entry["id"] for entry in offered.listed() if entry["recommended"]] == [HAIKU]

    was = offered.listed()
    offered.forget()
    offered.keep_in(tmp_path)
    assert offered.listed() == was and len(shop.asked) == 1, "it is there without a network"


@pytest.mark.parametrize("answer,why", [
    (httpx.ConnectError("no route"), "no_network"), (httpx.Response(503), "provider_down"), (httpx.Response(429), "busy"), (httpx.Response(200, text="<html>"), "provider_down"),
    (httpx.Response(200, json={"data": []}), "provider_down"), (httpx.Response(200, json={"data": [row("a/b", gives=("image",))]}), "provider_down"),
])
def test_when_another_cannot_be_had_the_last_one_stays_and_is_called_old(listed, answer, why):
    was, listed.answer = offered.listed(), answer
    assert not asyncio.run(offered.refresh())
    assert offered.listed() == was and (offered.state()["state"], offered.state()["why"]) == ("stale", why)
    listed.answer = None
    assert asyncio.run(offered.refresh()) and offered.state()["state"] == "fresh"


def test_a_list_of_the_day_before_is_old(monkeypatch, listed):
    now = time.time()
    monkeypatch.setattr(offered, "time", type("T", (), {"time": lambda: now + 25 * 3600}))
    assert offered.state()["state"] == "stale"


def test_a_list_that_was_spoiled_is_none(tmp_path):
    (tmp_path / offered.FILE).write_text('{"fetched": 5, "offers": [{"id": 1}]')
    offered.keep_in(tmp_path)
    assert offered.state()["state"] == "none" and settings.change({"models": {"builder": "any/thing"}}).model == "any/thing"


def test_a_model_that_has_gone_stays_until_they_choose_and_something_no_dearer_is_named(monkeypatch, caplog, listed):
    settings.change({"models": {"builder": "maker/old", "characters": "maker/cheaper"}})
    listed.rows = [r for r in ROWS if not isinstance(r, dict) or r["id"] not in ("maker/old", "maker/cheaper")]
    asyncio.run(offered.refresh())
    said = settings.described()
    builder = said["models"]["builder"]
    assert (builder["id"], builder["state"], builder["why"]) == ("maker/old", "unusable", "not_offered") and settings.now().model == "maker/old", "nothing is chosen for them"
    assert builder["instead"]["id"] == HAIKU and builder["instead"]["dearer"] is False, "and not maker/dearer"
    assert ("models.builder", "not_offered") in [(p["field"], p["code"]) for p in said["problems"]]
    listed.rows = [r for r in ROWS if not isinstance(r, dict) or r["id"] != "maker/old"]
    asyncio.run(offered.refresh())
    assert settings.described()["models"]["builder"]["instead"]["id"] == "maker/cheaper"
    settings.change({"preset": "fast", "models": {"builder": "maker/old"}})     # what they had is no new choice
    models = asking(monkeypatch)
    out, asked, _ = play(monkeypatch, caplog, {"director": [Status(404)]})
    assert models == [("director", "maker/old")] and only(out, "error")[0]["kind"] == "model_unavailable", "and it is asked for once, and nothing in its place"


def test_what_to_take_instead_says_when_it_is_dearer(listed):
    listed.rows = [row(HAIKU, "0.00001", "0.00005"), row("a/cheap", "0.0000001", "0.0000001")]
    asyncio.run(offered.refresh())
    assert offered.instead("maker/old", "builder")["dearer"] is True and offered.instead("who/knows", "builder")["dearer"] is None


def test_a_model_that_must_think_is_not_told_not_to(monkeypatch, listed):
    listed.rows = [*ROWS, row("deep/thought", reasoning={"mandatory": True})]
    asyncio.run(offered.refresh())
    bodies = []
    monkeypatch.setattr(config, "REASONING", "off")
    for model in ("deep/thought", MODEL):
        scripted(monkeypatch, {"director": [SAY]})
        inner = llm._client.stream
        monkeypatch.setattr(llm, "_client", type("C", (), {"stream": staticmethod(lambda *a, json, **k: bodies.append(json) or inner(*a, json=json, **k))}))
        asyncio.run(_all(llm.stream_lines("s", "USER SAYS", model)), loop_factory=Clock)
    assert "reasoning" not in bodies[0] and bodies[1]["reasoning"] == {"enabled": False}
    assert next(entry for entry in offered.listed() if entry["id"] == "deep/thought")["thinks_first"]


async def _all(lines):
    return [line async for line in lines]


# ---------------------------------------------------------------------------- prices

def test_a_price_for_a_token_is_made_one_for_a_million_once():
    price = offered.read(json.dumps({"data": [row("a/b", "0.000002", "0.000008", pricing={"input_cache_read": "0.0000002"})]}))["a/b"].price
    assert price == Price(2, 8, 0.2, 2, 0.0) and price.of(1000, 250) == pytest.approx(0.004) and price.of(1000, 250, 900) == pytest.approx(0.0002 + 0.00018 + 0.002)


@pytest.mark.parametrize("prompt,completion,known", [("0", "0", True), ("-1", "-1", False), ("0.1", "-1", False), ("NaN", "1", False), ("Infinity", "1", False), ("cheap", "1", False), (None, "1", False), ("0", "0.000001", True)])
def test_a_price_that_makes_no_sense_is_not_known_and_nothing_is_nothing(prompt, completion, known):
    offer = offered.read(json.dumps({"data": [row("a/b", prompt, completion), row("c/d")]}))["a/b"]
    assert bool(offer.price) == known and (offer.price is None or offer.price.read == 0)


def test_a_price_that_changes_is_taken_at_what_it_could_be():
    longer = {"min_prompt_tokens": 1000, "prompt": "0.000004", "completion": "0.00001"}
    night, day = {"utc_start": 0, "utc_end": 900, "prompt": "0.000001", "completion": "0.000001"}, {"utc_start": 900, "utc_end": 0, "prompt": "0.000003", "completion": "0.000009"}
    by = offered.read(json.dumps({"data": [row("a/long", pricing={"overrides": [longer]}), row("a/day", pricing={"overrides": [night, day]}), row("a/fee", pricing={"request": "0.01"})]}))
    price = by["a/long"].price
    assert price.of(999, 0) == pytest.approx(0.001998) and price.of(1000, 0) == pytest.approx(0.004) and price.most(999, 1) == pytest.approx(0.002006) and price.most(1000, 1) == pytest.approx(0.00401)
    assert (by["a/day"].price.read, by["a/day"].price.write) == (3, 9)
    assert by["a/fee"].price.of(0, 0) == pytest.approx(0.01) and Price(1, 5, 0.1, 1.25).most(1_000_000, 0) == 1.25 and Price(1, 5, 0.1, 1.25).of(100, 0, 50, 40) == pytest.approx((10 + 5 + 50) / 1e6)


# ---------------------------------------------------------------------------- what is spent

def test_what_was_confirmed_worked_out_guessed_and_not_known_are_four_things(monkeypatch, caplog):
    monkeypatch.setattr(budget, "PRICES", {MODEL: Price(1, 5, 0.1)})
    play(monkeypatch, caplog, {"director": [CAR, SAY, *told(used(1000, 200, cost=0.25)), Frame(choices=[], usage=used(1000, 200, cost=0.25))]})
    assert spending.purse.last == {"requests": 1, "in": 1000, "out": 200, "confirmed": 0.25, "calculated": 0, "estimated": 0, "unpriced": 0, "by": {"director": 1}, "pictures": 0, "voices": 0}
    play(monkeypatch, caplog, {"director": [CAR, SAY, *told(used(1000, 200))]})
    assert spending.purse.last["calculated"] == 0.002 and spending.purse.last["confirmed"] == 0
    play(monkeypatch, caplog, {"director": [[DOWN], [CAR, SAY]]})
    guessed = spending.purse.last["estimated"]
    assert guessed > 0 and spending.purse.last["requests"] == 1, "one that was turned away is none"
    monkeypatch.setattr(budget, "PRICES", {})
    play(monkeypatch, caplog, {"director": [CAR, SAY]})
    said = spending.purse.tell()
    assert spending.purse.last["unpriced"] == 1 and said["session"] | {"in": 0, "out": 0} == {"requests": 4, "in": 0, "out": 0, "confirmed": 0.25, "calculated": 0.002, "estimated": guessed, "unpriced": 1}
    assert said["unresolved_at_most"] > guessed and said["under_way"] == {"requests": 0, "at_most": 0, "unpriced": 0} and said["ceiling"] is said["left"] is None


def test_pictures_and_voices_are_in_it(monkeypatch):
    def answers(request):
        if request.url.path.endswith("/images"):
            return httpx.Response(200, json={"data": [{"b64_json": "aGk="}], "usage": {"cost": 0.04}})
        return httpx.Response(200, content=b"mp3")
    real = httpx.AsyncClient
    monkeypatch.setattr(httpx, "AsyncClient", lambda **how: real(transport=httpx.MockTransport(answers), **how))
    monkeypatch.setattr(gen, "finish", lambda kind, raw: raw)
    monkeypatch.setattr(config, "IMAGES", True)
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", "k")

    async def go():
        await gen._make("sky", "red", "0" * 24)
        await tts._openrouter("hello", None)
    asyncio.run(go())
    assert (spending.purse.money.sums["confirmed"], spending.purse.money.unpriced) == (0.04, 1)


# ---- and a limit on it

def most(monkeypatch, caplog):
    """The most that the director's call can cost, as it is set aside."""
    seen, real = [], spending.Purse.admit
    monkeypatch.setattr(spending.Purse, "admit", lambda self, request, most, ceiling: seen.append((request.who, most)) or real(self, request, most, ceiling))
    play(monkeypatch, caplog, {"director": [CAR, SAY, *told(used(1000, 200, cost=0))]})
    monkeypatch.setattr(spending.Purse, "admit", real)
    spending.purse.empty()
    return dict(seen)["director"]


def test_there_is_none_until_it_is_set(monkeypatch, caplog):
    monkeypatch.setattr(budget, "PRICES", {})
    _, asked, _ = play(monkeypatch, caplog, {"director": BUILDS, **EXTRAS})
    assert len(asked) == 4 and settings.now().ceiling == 0


def test_two_at_once_near_the_limit_do_not_both_go(monkeypatch, caplog):
    one = most(monkeypatch, caplog)
    settings.change({"ceiling": round(one * 1.5, 6)})
    asked = scripted(monkeypatch, {"director": [1, CAR, SAY, *told(used(1000, 200, cost=0.0001))]})

    async def ask(name):
        return [s async for s in turn.run_turn(Session(name), CATALOG, PROMPTS, text="a town with a car", capabilities=NEW, playbook=PLAYBOOK)]

    async def both():
        return await asyncio.gather(ask("a"), ask("b"))

    first, second = asyncio.run(both(), loop_factory=Clock)
    assert asked == ["director"] and first[-1]["outcome"] == "world_changed" and second[-1]["outcome"] == "failed"
    assert only(second, "error") == [{"op": "error", "message": provider.SPENDING_LIMIT.say, "retryable": False, "kind": "spending_limit"}]
    again = asyncio.run(ask("b"), loop_factory=Clock)
    assert again[-1]["outcome"] == "world_changed", "what the first did not use is there again"


def test_the_answer_itself_is_held_to_it_and_so_are_the_extras_and_asking_again(monkeypatch, caplog):
    one = most(monkeypatch, caplog)
    settings.change({"ceiling": round(one * 0.9, 6)})
    out, asked, spent = play(monkeypatch, caplog, {"director": [CAR, SAY]})
    assert asked == [] and ops(out) == ["status", "error", "done"] and spent["skipped"] == ["director"] and spending.purse.money.requests == 0
    settings.change({"ceiling": round(one * 1.05, 6)})
    out, asked, _ = play(monkeypatch, caplog, {"director": [*PLACE[:-1], SQUID, PLACE[-1], *told(used(1000, 200, cost=one * 0.9))], **EXTRAS, "missing": [MADE]})
    assert asked == ["director"] and out[-1]["outcome"] == "world_changed" and [s["text"] for s in only(out, "note")] == [
        "no zorblax in the library, and the spending limit leaves no room to make it, so something close stands in", "the spending limit leaves no room for more, so some of the detail is left out"]
    spending.purse.empty()
    _, asked, _ = play(monkeypatch, caplog, {"director": [[DOWN], [CAR, SAY]]})
    assert asked == ["director"] * 2, "one that was turned away has used none of it"


@pytest.mark.parametrize("who,how", [("npc", {"talk_to": "bob", "text": "hello"}), ("event", {"text": None, "event": "the bell rang"})])
def test_and_characters_and_the_story(monkeypatch, caplog, who, how):
    session = Session("test")
    session.world.apply({"op": "spawn", "id": "bob", "asset": "villager", "at": [0, 0, 3]})
    settings.change({"ceiling": 0.000001})
    out, asked, _ = play(monkeypatch, caplog, {who: [SAY]}, session=session, **how)
    assert asked == [] and only(out, "error")[0]["kind"] == "spending_limit"


def test_what_has_no_known_price_is_not_asked_and_that_is_said(monkeypatch, caplog):
    monkeypatch.setattr(budget, "PRICES", {})
    settings.change({"ceiling": 100})
    out, asked, _ = play(monkeypatch, caplog, {"director": [CAR, SAY]})
    assert asked == [] and only(out, "error")[0]["kind"] == "price_unknown"
    assert [p["code"] for p in settings.described()["problems"]] == ["price_unknown"] * 4
    monkeypatch.setattr(budget, "PRICES", {MODEL: Price(0, 0, 0)})
    _, asked, _ = play(monkeypatch, caplog, {"director": [CAR, SAY]})
    assert asked == ["director"], "and one that is free fits any limit"


def test_what_was_cut_off_goes_on_counting_for_all_it_could_have_cost(monkeypatch, caplog):
    one = most(monkeypatch, caplog)
    settings.change({"ceiling": round(one * 1.5, 6)})
    play(monkeypatch, caplog, {"director": [CAR, httpx.ReadError("cut")]})
    out, asked, _ = play(monkeypatch, caplog, {"director": [CAR, SAY]})
    assert asked == [] and only(out, "error")[0]["kind"] == "spending_limit"
    said = spending.purse.tell(settings.now().ceiling)
    assert said["session"]["estimated"] + said["unresolved_at_most"] == pytest.approx(one, abs=2e-6) and said["left"] == pytest.approx(one * 0.5, abs=2e-6)


def test_the_most_is_really_the_most(monkeypatch, caplog):
    """Whatever language it is in: a token is never less than a byte, and a letter may be four."""
    ledger = budget.Ledger(lambda: 0.0, table={MODEL: Price(1, 5, 0.1, 1.25)}, ceiling=1.0)
    ask = turn.Ask("s" * 1000, "\N{DRAGON}" * 1000, MODEL, {"max_tokens": 700})
    ledger.open("npc", *ask.takes(), size=ask.size())
    assert spending.purse.aside == pytest.approx(((1000 + 4000 + budget.WRAPPING) * 1.25 + 700 * 5) / 1e6)


def test_what_a_turn_sets_aside_is_what_it_sends_counted_in_bytes(monkeypatch, caplog):
    sizes, real = [], turn.Ask.size
    monkeypatch.setattr(turn.Ask, "size", lambda self: sizes.append(real(self)) or sizes[-1])
    one = most(monkeypatch, caplog)
    assert sizes[0] > 1000 and one == pytest.approx(budget.PRICES[MODEL].most(sizes[0] + budget.WRAPPING, llm.MAX_TOKENS))


def test_with_a_limit_nothing_is_made_whose_price_comes_afterwards(monkeypatch, caplog):
    begun = []
    monkeypatch.setattr(config, "IMAGES", True)
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", "k")
    monkeypatch.setattr(config, "TTS_MODE", "openrouter")
    monkeypatch.setattr(gen, "start", lambda *a: begun.append(a) or "picture")
    monkeypatch.setattr(tts, "start", lambda *a: begun.append(a) or "clip.mp3")
    place = [{"op": "sky", "preset": "dusk", "image": "a red sky"}, CAR, {"op": "narrate", "text": "It is late."}, SAY]
    client = TestClient(app)
    main.load_files()

    def said():
        return client.post("/v1/speak", headers={"X-App-Token": config.APP_TOKEN, "X-Session-Id": "s"}, json={"text": "Hello."}).json()["audio"]
    settings.change({"ceiling": 100})
    out, _, _ = play(monkeypatch, caplog, {"director": place})
    assert begun == [] and not any("image_url" in s or "audio" in s for s in out) and said() is None
    assert "media_off" in [p["code"] for p in settings.described()["problems"]]
    settings.change({"ceiling": None})
    out, _, _ = play(monkeypatch, caplog, {"director": place})
    assert len(begun) == 3 and said()


# ---------------------------------------------------------------------------- the key is no setting

def test_a_key_is_in_use_at_once_and_gone_at_once(monkeypatch):
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", "")
    monkeypatch.setattr(config, "OFFLINE", True)
    config.use_key("sk-or-v1-other")
    assert not config.OFFLINE and "sk-or" not in json.dumps([dataclasses.asdict(dataclasses.replace(settings.now(), prices={})), settings.described()])
    config.use_key("")
    assert config.OFFLINE and config.OPENROUTER_API_KEY == ""


def test_health_says_what_the_next_turn_will_use():
    main.load_files()
    config_model = TestClient(app).get("/v1/health").json()["model"]
    settings.change({"models": {"builder": "a/b"}})
    assert config_model != "a/b" and TestClient(app).get("/v1/health").json()["model"] == "a/b"
