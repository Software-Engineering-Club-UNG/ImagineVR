"""
The notes of a session (#324): docs/desktop-service.md, "Session notes". The session is the made-up one of shared/hosted-review.json, and whoever
is asked is played: nothing here costs money.
"""

import asyncio
import json

import pytest

from imagine import budget, config, llm, notes, provider, retention, review, settings, spending
from test_review import OTHER, SAID, SID, WORDS, laid_out

PLAYER = ("lighthouse", "my key is", "make it blue instead", "somebody else")


@pytest.fixture(autouse=True)
def fresh(monkeypatch):
    settings.forget()
    spending.purse.empty()
    monkeypatch.setattr(config, "OFFLINE", False)
    yield
    settings.forget()
    spending.purse.empty()


class Model:
    """Who is asked. `answers` in turn: a text, or what is raised."""

    def __init__(self, monkeypatch, *answers):
        self.asked: list[tuple[str, str, str]] = []
        self.answers = list(answers)

        async def stream_lines(system, content, model=None):
            self.asked.append((system, content, model))
            said = self.answers.pop(0) if self.answers else "{}"
            if callable(said):
                said = await said()
            if isinstance(said, BaseException):
                raise said
            llm.on_usage.get()({"prompt_tokens": 900, "completion_tokens": 120, "cost": 0.004})
            for line in said.splitlines():
                yield line

        monkeypatch.setattr(llm, "stream_lines", stream_lines)


def calm(data):
    """A session in which a headset came and nothing else happened."""
    (data / "trace").mkdir(parents=True)
    for name, lines in SAID["logs"].items():
        for line in lines:
            said = json.loads(line)
            if said.get("session_id") == SID and said["event"] == "paired":
                (data / "trace" / name).write_text(line + "\n", encoding="utf-8")
                return data
    raise AssertionError("no such line")


def make(data, session=SID):
    return asyncio.run(notes.Maker(data).make(session))


def answer(*named):
    return json.dumps({"notes": [{"title": f"trouble {n}", "what": "it did not work", "likely": "a guess", "next": "look", "evidence": each} for n, each in enumerate(named)]})


def noted(data):
    """With a note written on the mark of what was built wrong."""
    for path in (data / "feedback").glob(f"notes-{SID}.ndjson"):
        lines = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
        for line in lines:
            if line["event_id"] == "mark-wrong":
                line["note"] = "the boat was a house " * 20
        path.write_text("".join(json.dumps(line) + "\n" for line in lines), encoding="utf-8")
    return data


def test_the_case_holds_the_trouble_and_words_only_with_leave(tmp_path):
    worded = notes.case(noted(laid_out(tmp_path / "with")), SID)
    silent = notes.case(noted(laid_out(tmp_path / "without", without=("research",))), SID)
    assert worded["groups"] and len(worded["groups"]) <= notes.MOST_GROUPS and len(worded["text"]) <= notes.MOST_CASE
    assert worded["worded"] and not silent["worded"] and "words" not in silent["case"]
    assert any(each in worded["text"] for each in PLAYER) and not any(each in silent["text"] for each in PLAYER + WORDS)
    assert "boat was a house" not in silent["text"] and not any("note" in mark for mark in silent["case"]["marks"])
    assert [len(mark["note"]) for mark in worded["case"]["marks"] if "note" in mark] == [notes.MOST_WORD]
    assert silent["liked"] == 1 and all(mark["category"] != "liked" for mark in silent["case"]["marks"])


def test_a_case_is_never_longer_than_it_may_be(tmp_path, monkeypatch):
    monkeypatch.setattr(notes, "MOST_CASE", 900)
    made = notes.case(laid_out(tmp_path), SID)
    assert len(made["text"]) <= 900 and json.loads(made["text"])["session_id"] == SID and "words" not in made["case"]


def test_nothing_wrong_asks_nobody(tmp_path, monkeypatch):
    settings.change({"notes": True})
    asked = Model(monkeypatch)
    told = make(calm(tmp_path))
    assert not asked.asked and told["by"] == "nobody" and told["why"] is None and told["notes"] == [] and told["cost"] == 0
    assert "Nothing went wrong and nothing was marked. Nobody was asked." in told["page"]


def test_switched_off_the_groups_are_the_notes(tmp_path, monkeypatch):
    asked = Model(monkeypatch)
    told = make(laid_out(tmp_path))
    assert not asked.asked and told["why"] == "off" and told["notes"] and len(told["notes"]) <= 5
    assert [note["weight"] for note in told["notes"]] == sorted((note["weight"] for note in told["notes"]), key=notes.WEIGHTS.index)


def test_one_request_and_every_number_is_ours(tmp_path, monkeypatch):
    settings.change({"notes": True})
    data = laid_out(tmp_path)
    groups = notes.case(data, SID)["case"]["groups"]
    asked = Model(monkeypatch, "```json\n" + answer(["g1"], ["g999"], ["g1", "nobody-1"], [], [groups[1]["examples"][0]]) + "\n```")
    told = make(data)
    assert len(asked.asked) == 1 and asked.asked[0][2] == settings.now().notes_model and told["by"] == "openrouter" and told["why"] is None
    assert [note["title"] for note in sorted(told["notes"], key=lambda note: note["title"])] == ["trouble 0", "trouble 4"], "what names nothing, or what is not there, is dropped"
    first = next(note for note in told["notes"] if note["title"] == "trouble 0")
    assert first["times"] == groups[0]["times"] and first["area"] in notes.AREAS and first["weight"] in notes.WEIGHTS and (first["seen"], first["of"]) == (1, 1)
    assert set(groups[0]["examples"]) <= set(first["evidence"]) and len(told["page"].splitlines()) <= notes.PAGE_LINES
    assert told["cost"] == 0.004 and spending.purse.notes.told()["requests"] == 1 and spending.purse.notes.told()["confirmed"] == 0.004 == spending.purse.money.told()["confirmed"]
    assert json.loads((data / "notes" / f"notes-{SID}.json").read_text())["keys"] and (data / "notes" / f"notes-{SID}.md").read_text() == told["page"]


@pytest.mark.parametrize("said", ["I think the door is broken.", '{"notes": "none"}', '{"notes": []}', answer(["made-up-7"])])
def test_an_answer_that_cannot_be_used_leaves_the_groups(tmp_path, monkeypatch, said):
    settings.change({"notes": True})
    Model(monkeypatch, said)
    told = make(laid_out(tmp_path))
    assert told["why"] == "bad_answer" and told["notes"] and told["by"] == "openrouter"


def test_a_request_that_may_have_been_paid_for_is_not_made_again(tmp_path, monkeypatch):
    settings.change({"notes": True})
    asked = Model(monkeypatch, llm.LLMError("cut off", provider.BROKE_OFF), answer(["g1"]))
    told = make(laid_out(tmp_path))
    assert len(asked.asked) == 1 and told["why"] == "failed" and told["by"] == "nobody" and told["notes"]


def test_over_the_limit_or_without_a_key_nobody_is_asked(tmp_path, monkeypatch):
    asked = Model(monkeypatch)
    monkeypatch.setitem(budget.PRICES, config.NOTES_MODEL, budget.Price(1.0, 5.0, 0.1))
    settings.change({"notes": True, "ceiling": 0.000001})
    assert make(laid_out(tmp_path / "poor"))["why"] == "limit" and not asked.asked
    settings.change({"ceiling": 0})
    monkeypatch.setattr(config, "OFFLINE", True)
    assert make(laid_out(tmp_path / "keyless"))["why"] == "no_key" and not asked.asked


def test_a_session_that_ends_has_its_notes_and_one_from_before_has_none(tmp_path, monkeypatch):
    settings.change({"notes": True})
    asked = Model(monkeypatch, answer(["g1"]), answer(["g1"]))
    data = laid_out(tmp_path)

    async def test():
        maker = notes.Maker(data)
        maker.settle = 0
        maker.follow(None)
        maker.follow(SID)
        maker.follow(SID)
        assert not maker.making, "nothing while it goes on, and nothing of an empty room"
        maker.follow(OTHER)
        maker.follow(None)
        maker.follow(None)
        assert sorted(maker.making) == sorted([SID, OTHER])
        await asyncio.gather(*maker.making.values())
        assert maker.told(SID)["state"] == "made" and maker.told(OTHER)["state"] in ("made", "none")

    asyncio.run(test())
    assert 1 <= len(asked.asked) <= 2


def test_with_the_switch_off_the_end_of_a_session_starts_nothing(tmp_path):
    async def test():
        maker = notes.Maker(laid_out(tmp_path))
        maker.follow(SID)
        maker.follow(None)
        assert not maker.making

    asyncio.run(test())


def test_closed_while_it_asks_leaves_nothing_and_make_notes_is_one_at_a_time(tmp_path, monkeypatch):
    settings.change({"notes": True})

    async def never():
        await asyncio.sleep(60)

    asked = Model(monkeypatch, never)
    data = laid_out(tmp_path)

    async def test():
        playing = [SID]
        maker = notes.Maker(data, lambda: playing[0])
        with pytest.raises(notes.Refused):
            maker.ask(SID)
        playing[0] = None
        assert maker.ask(SID) == {"session_id": SID, "state": "making"}
        with pytest.raises(notes.Refused):
            maker.ask(OTHER)
        while not asked.asked:
            await asyncio.sleep(0.05)
        await maker.close()
        assert maker.told(SID) == {"session_id": SID, "state": "none"}
        with pytest.raises(LookupError):
            maker.ask("0" * 16)

    asyncio.run(test())
    assert spending.purse.notes.told()["requests"] == 1, "what was on its way is counted"


def test_notes_are_listed_and_go_with_their_session(tmp_path):
    data = laid_out(tmp_path)
    assert not any(one["notes"] for one in review.sessions(data)["sessions"])
    make(data)
    assert [one["session_id"] for one in review.sessions(data)["sessions"] if one["notes"]] == [SID]
    assert retention.delete_session(data, SID) and not list((data / "notes").iterdir())


def test_seen_in_counts_the_sessions_that_had_the_same(tmp_path):
    data = laid_out(tmp_path)
    make(data)
    before = json.loads((data / "notes" / f"notes-{SID}.json").read_text())
    earlier = before | {"session_id": OTHER, "began_utc_ms": before["began_utc_ms"] - 1}
    (data / "notes" / f"notes-{OTHER}.json").write_text(json.dumps(earlier))
    assert all((note["seen"], note["of"]) == (2, 2) for note in make(data)["notes"])
