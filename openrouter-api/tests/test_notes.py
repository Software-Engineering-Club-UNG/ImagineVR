"""
The notes of a session (#324): docs/desktop-service.md, "Session notes". The session is the made-up one of shared/hosted-review.json, and whoever
is asked is played: nothing here costs money.
"""

import asyncio
import json
import re
import time
import zipfile
from pathlib import Path

import pytest

import played_sessions
from imagine import budget, claude, config, exporter, llm, notes, provider, retention, review, settings, spending, trouble
from played_sessions import SID as PLAYED
from desktop import until
from headset import carrier
from test_claude import BALL, Asked, Play, Raw, chosen, listening, mac  # noqa: F401 - the fixtures
from test_desktop_service import home, outside, start  # noqa: F401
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
    asked = Model(monkeypatch, "```json\n" + answer(["g1"], ["g999"], ["g1", "nobody-1"], [], [groups[1]["examples"][0]["id"]]) + "\n```")
    told = make(data)
    assert len(asked.asked) == 1 and asked.asked[0][2] == settings.now().notes_model and told["by"] == "openrouter" and told["why"] is None
    assert [note["title"] for note in sorted(told["notes"], key=lambda note: note["title"])] == ["trouble 0", "trouble 4"], "what names nothing, or what is not there, is dropped"
    first = next(note for note in told["notes"] if note["title"] == "trouble 0")
    assert first["times"] == groups[0]["times"] and first["area"] in notes.AREAS and first["weight"] in notes.WEIGHTS and (first["seen"], first["of"]) == (1, 1)
    assert {each["id"] for each in groups[0]["examples"]} <= set(first["evidence"]) and len(told["page"].splitlines()) <= notes.PAGE_LINES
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


def test_the_export_takes_the_page_along_and_with_words_only_when_words_go(tmp_path):
    worded, silent = laid_out(tmp_path / "with"), laid_out(tmp_path / "without", without=("research",))
    make(worded), make(silent)
    for data, research, there in ((worded, False, False), (worded, True, True), (silent, False, True)):
        assert ("notes.md" in exporter.preview(data, SID, include_research=research)["included_files"]) == there
        made = exporter.export(data, SID, include_research=research)
        with zipfile.ZipFile(data / "exports" / made["filename"]) as archive:
            assert ("notes.md" in archive.namelist()) == there
            if there:
                assert archive.read("notes.md").decode() == json.loads((data / "notes" / f"notes-{SID}.json").read_text())["page"]


# ---- through the service's own door

async def made(app, session) -> dict:
    return await asyncio.to_thread(until, lambda: (said := app.get(f"notes?session_id={session}"))["state"] == "made" and said, 20, "no notes")


def test_the_app_asks_for_them_and_an_ended_session_has_them_by_itself(chosen, home):  # noqa: F811
    async def plays():
        app = chosen()
        app.post("settings", {"by": "openrouter", "notes": True})
        assert app.get("settings")["notes"]["on"] is True
        laid_out(app.data)
        assert app.get(f"notes?session_id={SID}") == {"session_id": SID, "state": "none"}
        assert app.post("notes", {"session_id": "nonsense"}, 422)["code"] == "not_understood"
        assert app.post("notes", {"session_id": "0" * 16}, 404)["code"] == "no_such"
        assert app.post("settings", {"notes": False})["notes"]["on"] is False
        assert app.post("notes", {"session_id": SID})["state"] == "making"
        told = await made(app, SID)
        assert told["why"] == "off" and told["notes"] and "keys" not in told
        assert any(one["session_id"] == SID and one["notes"] for one in app.get("reviews")["sessions"])
        assert app.get("spending")["notes"]["requests"] == 0

        app.post("settings", {"notes": True})
        play = await Play().open(app, carrier)
        trace = play.wearer.admitted["trace"]
        assert app.post("notes", {"session_id": trace}, 409)["code"] == "busy"
        await asyncio.sleep(1.5)        # the service looks once a second which session there is
        app.post("room/end")
        assert (await made(app, trace))["notes"] == [], "a calm session, and nobody asked"
        await play.close()
    asyncio.run(plays())


def test_claude_writes_them_in_place_of_a_request_and_a_wish_goes_before(mac):
    async def plays():
        mac.post("settings", {"notes": True})
        laid_out(mac.data)
        raw = Raw(mac)
        waits = asyncio.create_task(raw.ask("next", {"wait_seconds": 30}))
        await listening(mac)
        mac.post("notes", {"session_id": SID})
        job = await waits
        assert job["kind"] == "notes" and "evidence" in job["do"] and json.loads(job["case"])["groups"] and "player_said" not in job
        said = await raw.ask("build", {"job": job["job"], "lines": [{"title": "the boat", "evidence": ["g1"]}, "not a note"], "done": True})
        assert [each["became"] for each in said["lines"]] == ["done", "not_built"] and said["done"], said
        told = await made(mac, SID)
        assert told["by"] == "claude" and [note["title"] for note in told["notes"]] == ["the boat"] and told["cost"] == 0

        waits = asyncio.create_task(raw.ask("next", {"wait_seconds": 30}))
        await listening(mac)
        mac.post("notes", {"session_id": SID})
        notes_job = await waits
        waits = asyncio.create_task(raw.ask("next", {"wait_seconds": 30}))
        turn = Asked(mac, "a ball", who="before-the-notes")
        job = await waits
        began = time.monotonic()
        while job.get("job") == notes_job["job"]:             # the notes' job again, until it is put aside
            assert time.monotonic() - began < 15, "the wish waits for the notes"
            await asyncio.sleep(0.2)
            job = await raw.ask("next", {"wait_seconds": 30})
        assert job["kind"] == "wish" and job["player_said"] == "a ball", job
        await raw.ask("build", {"job": job["job"], "lines": [BALL], "done": True})
        assert (await turn.over())[-1]["outcome"] == "world_changed"
        assert (await made(mac, SID))["why"] == "wish_first"
    asyncio.run(plays())


# ---- what the case shows, and the page without an AI

def of(tmp_path, played) -> dict:
    return notes.case(played.write(tmp_path), PLAYED)


def test_the_case_shows_that_something_was_seen_long_before_it_could_be_used(tmp_path):
    made = of(tmp_path, played_sessions.door_seen_before_it_opens())
    groups = {f"{g['kind']}:{g['code']}": g for g in made["case"]["groups"]}
    assert set(groups) == {"usable:late", "acted:no_such", "confirmed:no_such"}
    late = groups["usable:late"]["examples"][0]
    assert groups["usable:late"]["took_ms"] == [4200, 4200]
    around = {(line["kind"], line["ms"], line.get("same_wish", False)) for line in late["around"]}
    assert ("first_shown", -4200, True) in around and {("acted", line[1]) for line in around if line[0] == "acted"}
    assert [line["code"] for line in late["around"] if line["kind"] == "acted"].count("no_such") == 3
    assert groups["acted:no_such"]["times"] == 3 and groups["confirmed:no_such"]["id"] in groups["acted:no_such"]["always_with"]
    assert groups["acted:no_such"]["examples"][0]["details"] == {"do": "door", "code": "no_such"}
    assert groups["acted:no_such"]["means"] == "Opening a door was refused: the Mac's world had no such thing (not yet, or not any more)"
    assert groups["usable:late"]["refused_between"] == 3
    follower = groups["confirmed:no_such"]
    assert follower["follows"] == groups["acted:no_such"]["id"] and follower["also"] == "seen from the headset as well"
    assert not any("around" in e for e in follower["examples"]) and "around" in groups["acted:no_such"]["examples"][0]
    page = make(tmp_path, PLAYED)["page"]
    assert "Opening a door was refused" in page and "4.2 s from being seen to being usable, and three tries in between were refused." in page
    assert made["case"]["figures"]["wishes"]["attempted"] == 3 and made["case"]["figures"]["frames"]["per_second"] == 72


def test_a_line_lost_every_minute_is_one_note_with_its_rhythm(tmp_path):
    made = of(tmp_path, played_sessions.line_lost_every_minute())
    link = next(g for g in made["case"]["groups"] if g["kind"] == "link")
    assert link["times"] == 6 and 59_000 < link["every_ms"] < 61_000, "both ends saw each, and it was once"
    assert link["weight"] == "hurts" and link["means"] == "The line between the headset and the Mac was lost"
    figures = made["case"]["figures"]["breaks"]
    assert figures["n"] == 6 and len(figures["recovery_ms"]) == 6
    [note] = notes.plain(made)
    assert note["title"] == link["means"] and note["times"] == 6
    page = make(tmp_path, PLAYED)["page"]
    assert link["took_ms"] == [3200, 3800] and "back after 3.2 to 3.8 s. 6 times" in page
    assert "6 times, first after 1:00, last after 6:01, evenly every 1:00" in page and "seen in" not in page
    assert page.count("**") == 2, "what only follows from it is not a note of its own"
    line = next(line for line in page.splitlines() if line.startswith("What happened"))
    assert line.endswith(")") and "\u2026" in line and PLAYED not in line, "the ids at the end, and short"


def ended(tmp_path, *more) -> tuple[list, dict]:
    """A session with one wish and one break that was mended, which ends as `more` says."""
    played = played_sessions.Session()
    played.begins()
    played.add(20_000, "service", "link", what="closed", code=None)
    played.add(20_010, "service", "room", state="suspended", why="closed")
    played.add(22_000, "service", "link", what="open")
    played.add(22_100, "service", "room", state="active", why=None)
    for at, role, event, details in more:
        played.add(at, role, event, **details)
    made = of(tmp_path, played)
    return [(note["weight"], note["title"]) for note in notes.plain(made)], made["case"]["figures"]["breaks"]


def reviewed(tmp_path) -> tuple:
    """What the Mac's Review page counts of the session that `ended` wrote."""
    breaks = review.overview(tmp_path, PLAYED)["breaks"]
    return breaks["n"], breaks["recovered"], breaks["never_came_back"], breaks["app_left_ms"]


MENDED = ("hurts", "The line between the headset and the Mac was lost")
GONE = "The headset went and did not come back: it was switched off, left, or lost the network"
LOST = [(90_000, "service", "link", {"what": "closed", "code": None}), (90_010, "service", "room", {"state": "suspended", "why": "closed"}),
        (150_000, "service", "room", {"state": "ending", "why": "too_late"})]


def test_a_goodbye_after_it_was_taken_off_is_no_break_either(tmp_path):
    ended(tmp_path, *LOST[:2], (95_000, "service", "link", {"what": "closed", "code": "left"}))
    assert reviewed(tmp_path) == (1, 1, 0, 90_010)


def test_a_goodbye_is_no_trouble(tmp_path):
    said, breaks = ended(tmp_path, (90_000, "service", "link", {"what": "closed", "code": "left"}))
    assert said == [MENDED] and "never_came_back" not in breaks and reviewed(tmp_path) == (1, 1, 0, None)


@pytest.mark.parametrize("sign, since", [((89_000, "headset", "unclosed", {"code": "away"}), 90_010), ((80_000, "service", "room", {"state": "suspended", "why": "not_ready"}), 80_000)])
def test_an_app_that_was_put_away_is_how_somebody_stopped(tmp_path, sign, since):
    said, breaks = ended(tmp_path, sign, *LOST)
    assert said == [MENDED]
    assert breaks["never_came_back"] == 1 and breaks["app_left_ms"] == 90_000
    assert reviewed(tmp_path) == (1, 1, 0, since) and breaks["n"] == 1, "the end is no break, by either"


def test_a_headset_that_just_went_is_odd_and_apart_from_the_breaks_that_were_mended(tmp_path):
    said, breaks = ended(tmp_path, *LOST)
    assert said == [MENDED, ("odd", GONE)] and breaks["never_came_back"] == 1 and "app_left_ms" not in breaks
    assert reviewed(tmp_path) == (2, 1, 1, None) and breaks["n"] == 2


@pytest.mark.parametrize("sign", [(91_000, "headset", "unclosed", {}), (120_000, "headset", "link", {"what": "closed", "code": "wrong_version"})])
def test_it_stopped_play_only_when_something_says_so(tmp_path, sign):
    said, _ = ended(tmp_path, *LOST, sign)
    assert ("stopped", GONE) in said


def test_slow_speech_is_trouble(tmp_path):
    made = of(tmp_path, played_sessions.speech_takes_nine_seconds())
    group = next(g for g in made["case"]["groups"] if g["kind"] == "transcribed")
    [note] = notes.plain(made)
    assert note["title"] == group["means"] and note["times"] == 4, "that they were slow to be seen only follows from it"
    assert "It took 8.9 to 9.6 s. 4 times" in make(tmp_path, PLAYED)["page"]
    assert (group["kind"], group["code"], group["times"], group["means"]) == ("transcribed", "slow", 4, "Turning speech into words took long")
    assert made["case"]["figures"]["transcribed_ms"] == {"n": 4, "median_ms": 9200, "worst_ms": 9600}
    assert [e["details"]["seconds"] for e in group["examples"]] == [8.9, 9.1, 9.6]


def test_a_wish_that_failed_hurt_and_did_not_stop(tmp_path):
    made = notes.case(laid_out(tmp_path), SID)
    assert {g["weight"] for g in made["groups"] if g["kind"] == "turn_over"} == {"hurts"}
    assert {g["weight"] for g in made["groups"] if g["kind"] == "saved" and g["code"] == "failed"} == {"stopped"}


def test_what_was_next_to_it_goes_first_and_then_the_details(tmp_path, monkeypatch):
    whole = of(tmp_path, played_sessions.door_seen_before_it_opens())["case"]["groups"]
    examples = sum(len(g["examples"]) for g in whole)
    around = sum("follows" not in g for g in whole)
    assert sum("around" in e for g in whole for e in g["examples"]) == around == len(whole) - 1

    def kept(most: int) -> tuple[int, int, int]:
        monkeypatch.setattr(notes, "MOST_CASE", most)
        groups = notes.case(tmp_path, PLAYED)["case"]["groups"]
        return tuple(sum(name in e for g in groups for e in g["examples"]) for name in ("id", "around", "details"))

    full = len(notes.case(tmp_path, PLAYED)["text"])
    assert kept(full) == (examples, around, examples)
    assert kept(full - 1) == (examples, around - 1, examples)
    monkeypatch.setattr(notes, "MOST_CASE", 100_000)
    without = json.loads(notes.case(tmp_path, PLAYED)["text"])
    for group in without["groups"]:
        for example in group["examples"]:
            example.pop("around", None)
    bare = len(json.dumps(without, ensure_ascii=False, separators=(",", ":")))
    assert kept(bare) == (examples, 0, examples) and kept(bare - 1) == (examples, 0, examples - 1)


# ---- a sentence for everything that can be trouble

def test_everything_that_can_be_trouble_has_a_sentence():
    root = Path(__file__).resolve().parents[2]
    said = json.loads((root / "shared" / "hosted-trace.json").read_text(encoding="utf-8"))
    missing = [event for event in [*said["events"], "unclosed"] if event not in trouble.QUIET and event not in trouble.SENTENCES]      # unclosed: what our joining makes
    missing += [f"do:{do}" for do in [*said["objects"]["did"], "stop"] if do not in trouble.DOING]
    seen: set[tuple[str, str]] = set()

    def walk(value):
        if isinstance(value, dict):
            if value.get("event") in said["events"] and isinstance(details := value.get("details"), dict):
                event = value["event"]
                name = {"room": "why", "link": "what", "saved": "what", "dropped": None, "transcribed": "outcome"}.get(event, "code")
                if name and isinstance(code := details.get(name), str):
                    seen.add((event, code))
            for each in value.values():
                walk(each)
        elif isinstance(value, list):
            if len(value) >= 3 and isinstance(value[1], str) and value[1] in said["events"] and isinstance(value[2], dict):
                walk({"event": value[1], "details": value[2]})
            for each in value:
                walk(each)
    walk(said)
    # what never is trouble: that all went well, that the wearer left or has no headset on
    fine = {("acted", "done"), ("confirmed", "done"), ("saved", "begun"), ("saved", "durable"), ("link", "open"), ("room", "left"), ("room", "new_world"), ("room", "not_ready"),
            ("transcribed", "heard"), ("link", "spare"), ("link", "websocket")}
    actions = set(re.findall(r'"([a-z_]+)"', " ".join(re.findall(r'(?:return|\?|:) "[a-z_]+"', (root / "client" / "Assets" / "ImagineVR" / "Scripts" / "Hosted" / "Authority.Actions.cs").read_text(encoding="utf-8")))))
    assert {"too_far", "no_such", "locked", "held"} <= actions
    seen |= {("acted", code) for code in actions - {"done"}} | {("turn_over", kind.name) for kind in provider.KINDS} | {("turn_over", kind) for kind in claude.SORRY}
    seen |= {("effect", code) for code in re.findall(r'"code": "([a-z_]+)"', (root / "openrouter-api" / "imagine" / "effects.py").read_text(encoding="utf-8"))}
    missing += sorted(f"{event}:{code}" for event, code in seen - fine if f"{event}:{code}" not in trouble.SENTENCES)
    assert not missing
    assert trouble.sentence("acted", "brand_new") == "acted: brand_new"
