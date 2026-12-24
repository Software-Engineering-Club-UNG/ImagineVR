"""scripts/compare.py (#271), with scripted providers for both configurations. No network and nothing that costs money."""

import importlib.util
import json
from pathlib import Path

import pytest

from imagine import config, llm

PATH = Path(__file__).resolve().parents[1] / "scripts" / "compare.py"
spec = importlib.util.spec_from_file_location("compare", PATH)
compare = importlib.util.module_from_spec(spec)
spec.loader.exec_module(compare)

LIGHT = {"id": "lighthouse", "category": "creation", "turns": [
    {"say": "a lighthouse on the rocks", "need": [{"any": ["lighthouse"]}, {"any": ["rock"]}]}]}
TENT = {"id": "tent", "category": "edit", "turns": [
    {"say": "a tent beside a barrel", "need": [{"any": ["tent"]}, {"any": ["barrel"]}]},
    {"say": "make the tent red", "need": [{"changed": ["tent"]}]}]}


def spawn(key, asset, x):
    return json.dumps({"op": "spawn", "id": key, "asset": asset, "at": [x, 0, 9]})


GOOD = {"a lighthouse on the rocks": [spawn("lighthouse", "lighthouse", 0), spawn("rock", "rock", 6)],
        "a tent beside a barrel": [spawn("tent", "tent", 0), spawn("barrel", "barrel", 5)],
        "make the tent red": ['{"op":"modify","id":"tent","tint":"#FF0000"}']}
# one leaves out the lighthouse, the other moves the scenery about when asked only for the tent
OMITS = {**GOOD, "a lighthouse on the rocks": [spawn("rock", "rock", 6)]}
MEDDLES = {**GOOD, "make the tent red": GOOD["make the tent red"] + ['{"op":"remove","id":"barrel"}']}


def scripted(answers, seen=None, timeout_on=None, usage=None):
    async def provider(system_prompt, content, model=None):
        if seen is not None:
            seen.append(model)
        if compare.who_is_asked(content) != "director":
            return
        said = content.rsplit('USER SAYS: "', 1)[-1].split('"', 1)[0]
        if said == timeout_on:
            raise llm.LLMTimeout("too slow")
        for line in answers[said]:
            yield line
        if usage and (tell := llm.on_usage.get()):
            tell(usage)

    return provider


def write(tmp_path, name, answers, cases=(LIGHT, TENT), prices=None, repeats=1, limit=100, **how):
    recording = compare.record({"name": name, "depth": 0, "prices": prices or {}, "model": "stub/" + name},
                               list(cases), scripted(answers, **how), limit, repeats)
    path = tmp_path / f"{name}.json"
    path.write_text(json.dumps(recording), encoding="utf-8")
    return path


@pytest.fixture
def cases(tmp_path):
    path = tmp_path / "cases.json"
    path.write_text(json.dumps({"cases": [LIGHT, TENT]}), encoding="utf-8")
    return path


@pytest.fixture
def no_provider(monkeypatch):
    def refuse(*args, **kwargs):
        raise AssertionError("the real provider was asked")

    monkeypatch.setattr(llm, "stream_lines", refuse)
    monkeypatch.setattr(llm, "client", refuse)


def report(capsys, a, b, cases, code=0):
    assert compare.main([str(a), str(b), "--cases", str(cases), "--json"]) == code
    return json.loads(capsys.readouterr().out)


def test_what_is_left_out_and_what_is_meddled_with_are_each_found(tmp_path, cases, capsys, no_provider):
    before = config.MODEL, config.DEPTH
    a, b = write(tmp_path, "omits", OMITS), write(tmp_path, "meddles", MEDDLES)
    found = report(capsys, a, b, cases)
    light, tent = found["cases"]["lighthouse"], found["cases"]["tent"]
    assert light["omits"]["coverage"] == 0.5 and light["meddles"]["coverage"] == 1 and light["better"] == ["coverage"]
    assert tent["omits"]["unnecessary"] == 0 and tent["meddles"]["unnecessary"] == 1 and tent["worse"] == ["unnecessary"]
    assert found["categories"]["creation"]["better"] == ["coverage"] and found["categories"]["edit"]["worse"] == ["unnecessary"]
    assert found["totals"]["omits"]["samples"] == 2 and found["totals"]["meddles"]["failed"] == 0
    assert found["ranking"] == ["meddles", "omits"], "more of what was asked for counts before changes nobody asked for"
    assert (config.MODEL, config.DEPTH) == before, "the server's settings are as they were"


def test_a_moment_more_or_less_is_no_difference():
    same = {"failed": 0, "coverage": 1.0, "unnecessary": 0, "cost": None}
    for x, y, says in ((0.0, 0.05, []), (0.02, 0.1, []), (10.0, 10.4, []), (10.0, 11.0, ["seconds"]), (0.5, 0.7, ["seconds"])):
        assert compare.verdict({**same, "seconds": x}, {**same, "seconds": y})["worse"] == says, (x, y)


def test_a_recording_played_again_says_the_same(tmp_path, cases, capsys, no_provider):
    a, b = write(tmp_path, "omits", OMITS, repeats=3), write(tmp_path, "meddles", MEDDLES, repeats=3)
    first = report(capsys, a, b, cases)
    assert first == report(capsys, a, b, cases) and first["totals"]["omits"]["samples"] == 6
    assert compare.main([str(a), str(b), "--cases", str(cases)]) == 0
    said = capsys.readouterr().out
    assert "lighthouse  [better: coverage]" in said and "n=3" in said and "ranked" in said


def test_a_timeout_and_a_missing_completion_are_failures(tmp_path, cases, capsys, no_provider):
    a = write(tmp_path, "slow", GOOD, timeout_on="a lighthouse on the rocks")
    b = write(tmp_path, "short", GOOD)
    recording = json.loads(b.read_text(encoding="utf-8"))
    recording["runs"][1]["turns"][1]["calls"] = []
    b.write_text(json.dumps(recording), encoding="utf-8")
    found = report(capsys, a, b, cases)
    assert found["totals"]["slow"]["failed"] == 1 and found["totals"]["short"]["failed"] == 1
    assert found["cases"]["lighthouse"]["slow"]["coverage"] == 0
    assert any("timed out" in why for why in found["failures"]["slow"])
    assert any("tent #1 turn 2: no completion for director" in why for why in found["failures"]["short"])


def test_a_price_nobody_gave_is_unknown_and_an_estimate_says_that_it_is_one(tmp_path, cases, capsys, no_provider):
    priced = {"stub/priced": [1.0, 2.0]}
    exact = write(tmp_path, "priced", GOOD, prices=priced, usage={"prompt_tokens": 1000, "completion_tokens": 500})
    unknown = write(tmp_path, "unpriced", GOOD)
    found = report(capsys, exact, unknown, cases)
    assert found["totals"]["priced"]["cost"] == pytest.approx(3 * 0.002) and found["totals"]["priced"]["estimated"] == 0
    assert found["totals"]["unpriced"]["cost"] is None
    assert "cost" not in found["cases"]["tent"]["better"] + found["cases"]["tent"]["worse"]
    guessed = write(tmp_path, "priced", GOOD, prices=priced)
    found = report(capsys, guessed, unknown, cases)
    assert found["totals"]["priced"]["cost"] > 0 and found["totals"]["priced"]["estimated"] == 2
    assert "estimated" in compare.shown(found["totals"]["priced"]) and "cost=unknown" in compare.shown(found["totals"]["unpriced"])


def test_asking_the_models_needs_a_limit_and_stops_at_it(tmp_path, cases, capsys):
    configs = []
    for name in ("one", "two"):
        configs += ["--config", str(tmp_path / f"{name}.json")]
        (tmp_path / f"{name}.json").write_text(json.dumps({"name": name, "depth": 0}), encoding="utf-8")
    asked = []
    live = ["--live", *configs, "--out", str(tmp_path / "out"), "--cases", str(cases)]
    with pytest.raises(SystemExit):
        compare.main(live, scripted(GOOD, asked))
    assert not asked
    assert compare.main([*live, "--max-requests", "3"], scripted(GOOD, asked)) == 1
    assert len(asked) <= 3 and "STOPPED at the request limit" in capsys.readouterr().out
    asked.clear()
    assert compare.main([*live, "--max-requests", "6"], scripted(GOOD, asked)) == 0 and len(asked) == 6
    assert "tent" in capsys.readouterr().out


def test_nothing_to_compare_is_not_a_comparison(tmp_path, cases, capsys, no_provider):
    a, b = write(tmp_path, "one", GOOD, cases=[LIGHT]), write(tmp_path, "two", GOOD, cases=[TENT])
    assert compare.main([str(a), str(b), "--cases", str(cases)]) == 1
    assert "nothing to compare" in capsys.readouterr().out


def test_the_kept_cases_are_their_own_and_well_formed():
    cases = json.loads(compare.CASES.read_text(encoding="utf-8"))["cases"]
    examples = " ".join(path.read_text(encoding="utf-8").splitlines()[0] for path in (compare.SERVER.parent / "shared" / "playbook").glob("*.ndjson"))
    assert len({c["id"] for c in cases}) == len(cases) >= 8 and len({c["category"] for c in cases}) >= 4
    for case in cases:
        for turn in case["turns"]:
            assert turn["say"] not in examples and turn["need"], case["id"]
            assert all(set(need) <= {"any", "op", "changed", "gone"} and len(need) == 1 for need in turn["need"]), case["id"]
