"""A review of a session, made of what is on the Mac's disk (#310). The made-up session and every number counted by hand are in shared/hosted-review.json, for Unity as well."""

import json
import os
import zipfile
from pathlib import Path

import pytest

from imagine import exporter, retention, review

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-review.json").read_text(encoding="utf-8"))
SID, OTHER, W = SAID["session"], SAID["other"], SAID["requests"]
WORDS = ("lighthouse", "my key is", "make it blue instead", "Now it is blue", "somebody else")


def laid_out(data: Path, without: tuple = ()) -> Path:
    """The made-up files where the service keeps them."""
    for folder, files in (("trace", SAID["logs"]), ("feedback", SAID["feedback"]), ("research", SAID["research"])):
        (data / folder).mkdir(parents=True, exist_ok=True)
        for name, lines in files.items():
            if not any(each in name for each in without):
                (data / folder / name).write_text("\n".join(lines) + "\n", encoding="utf-8")
    return data


def pages(data: Path, **asked) -> list[dict]:
    items, after = [], None
    while True:
        answer = review.timeline(data, SID, after=after, **asked)
        items += answer["items"]
        assert answer["total"] >= len(items) and len(answer["items"]) <= review.PAGE
        if (after := answer["next"]) is None:
            assert answer["total"] == len(items)
            return items


def on_disk(data: Path) -> dict:
    return {str(path.relative_to(data)): (path.stat().st_mtime_ns, path.read_bytes() if path.is_file() else None) for path in sorted(data.rglob("*"))}


@pytest.mark.parametrize("name", sorted(SAID["overview"]))
def test_every_number_of_the_made_up_session_is_as_counted_by_hand(tmp_path, name):
    assert review.overview(laid_out(tmp_path), SID)[name] == SAID["overview"][name], SAID["how"].get(name)


def test_the_overview_has_no_field_that_nobody_counted(tmp_path):
    assert set(review.overview(laid_out(tmp_path), SID)) == set(SAID["overview"])
    assert all(any(each == name or each.startswith(name + ".") for each in SAID["how"]) for name in SAID["overview"] if name != "session_id")


@pytest.mark.parametrize("show", sorted(SAID["show"]))
def test_each_filter_shows_what_it_says(tmp_path, show):
    items = pages(laid_out(tmp_path), show=show)
    assert sorted(item["id"] for item in items) == SAID["show"][show]["ids"], SAID["show"][show]["why"]
    if show in ("errors", "slow"):
        assert all(item["error" if show == "errors" else "slow"] for item in items)


def test_all_of_it_comes_in_pages_and_in_order(tmp_path, monkeypatch):
    data = laid_out(tmp_path)
    whole = pages(data)
    assert len(whole) == 77 + 3 and len({item["id"] for item in whole}) == 80
    monkeypatch.setattr(review, "PAGE", 7)
    assert pages(data) == whole
    marks = {item["id"]: n for n, item in enumerate(whole)}
    at = [item["ms"][0] for item in whole if item["kind"] == "feedback"]
    assert at == [15000, 62000, 136000], "since the pairing, by the service's clock"
    liked = marks["feedback-mark-liked"]
    assert whole[liked - 1]["ms"][0] <= 15000 < whole[liked + 1]["ms"][1]
    with pytest.raises(ValueError, match="bad_after"):
        review.timeline(data, SID, after="no-such-line")


@pytest.mark.parametrize("case", SAID["at"], ids=lambda case: case["why"])
def test_a_page_begins_a_little_before_the_item_that_is_asked_for(tmp_path, case):
    answer = review.timeline(laid_out(tmp_path), SID, at=case["at"], show=case["show"])
    ids = [item["id"] for item in answer["items"]]
    assert (ids[0], answer["found"], ids.index(case["at"]) if case["at"] in ids else None) == (case["begins"], case["found"], case["place"])


def test_from_there_it_goes_on_as_ever(tmp_path, monkeypatch):
    data = laid_out(tmp_path)
    whole = pages(data)
    monkeypatch.setattr(review, "PAGE", 9)
    for n, item in enumerate(whole):
        answer, first = review.timeline(data, SID, at=item["id"]), max(0, n - 5)
        assert answer["items"] == whole[first:first + 9] and answer["total"] == 80 and answer["found"] is True
        if first + 9 < 80:
            after = review.timeline(data, SID, after=answer["next"], at="counts for nothing")
            assert after["items"] == whole[first + 9:first + 18] and "found" not in after
        else:
            assert answer["next"] is None
    assert "found" not in review.timeline(data, SID)


def test_a_marker_shows_what_was_around_it(tmp_path):
    data = laid_out(tmp_path)
    answer = review.timeline(data, SID, marker="mark-wrong")
    assert answer["window"] == {"marker_id": "mark-wrong", "before_ms": 60000, "after_ms": 15000, "partial": False, "why": [], "unplaced": 0}
    items = pages(data, marker="mark-wrong")
    service = [item["ms"][0] for item in items if item.get("role") == "service"]
    # from 102000 to 177000 by the service's clock, which the session began at 100000
    assert min(service) == 2000 and max(service) == 61000
    assert {item["id"] for item in items if item["kind"] == "feedback"} == {"feedback-mark-liked", "feedback-mark-wrong"}
    assert not any(item.get("request") == W[3] for item in items), "asked three seconds after the window"
    cut = review.timeline(data, SID, marker="mark-bug")["window"]
    assert cut["partial"] and cut["why"] == ["cut_short"]
    [bug] = [item for item in pages(data, show="feedback") if item["category"] == "bug"]
    assert bug["partial"] and bug["why"] == ["cut_short"] and bug["rating"] is None
    with pytest.raises(LookupError):
        review.timeline(data, SID, marker="mark-other")


def test_a_window_that_left_lines_out_or_was_never_written_is_partial(tmp_path):
    data = laid_out(tmp_path)
    path = data / "feedback" / f"markers-{SID}.ndjson"
    lines = [line.replace('"dropped":0', '"dropped":2') if "mark-liked" in line else line for line in path.read_text().splitlines() if "mark-wrong" not in line]
    path.write_text("\n".join(lines) + "\n")
    assert review.timeline(data, SID, marker="mark-liked")["window"]["why"] == ["dropped"]
    assert review.timeline(data, SID, marker="mark-wrong")["window"]["why"] == ["not_kept"]
    assert review.overview(data, SID)["feedback"]["partial"] == 3


def test_one_wish_from_end_to_end(tmp_path):
    data = laid_out(tmp_path)
    items = pages(data, request=W[2])
    assert [(item["role"], item["event"]) for item in items if item["kind"] == "event"] == [
        ("headset", "asked"), ("service", "transcribed"), ("service", "dispatched"), ("service", "first_token"), ("host", "committed"), ("host", "first_placed"),
        ("headset", "applied"), ("headset", "first_shown"), ("service", "turn_over")]
    assert [item["id"] for item in items if item["kind"] == "feedback"] == ["feedback-mark-wrong"]
    with pytest.raises(ValueError, match="bad_request"):
        review.timeline(data, SID, request="the blue one")


def test_no_word_is_in_an_answer_that_did_not_ask_for_it(tmp_path):
    data = laid_out(tmp_path)
    said = json.dumps([review.overview(data, SID), review.sessions(data), pages(data), pages(data, marker="mark-liked"), pages(data, request=W[2]), pages(data, show="feedback")])
    assert not [word for word in (*WORDS, "sk-or-test") if word in said] and "words" not in review.timeline(data, SID)
    answer = review.timeline(data, SID, request=W[2], include_research=True)
    assert answer["words"] == {W[2]: [{"event": "typed", "text": "make it blue instead"}, {"event": "say", "text": "Now it is blue."}]}
    assert not any("note" in item for item in answer["items"])
    notes = {item["id"]: item.get("note") for item in review.timeline(data, SID, show="feedback", include_notes=True)["items"]}
    assert notes["feedback-mark-liked"].startswith("the lighthouse was lovely") and "sk-or-test" not in notes["feedback-mark-liked"]
    assert notes["feedback-mark-bug"] is None


def test_without_consent_there_are_no_words_to_ask_for(tmp_path):
    data = laid_out(tmp_path, without=("research-",))
    assert review.timeline(data, SID, include_research=True)["words"] == {}


def test_another_wearers_session_is_not_mixed_in(tmp_path):
    data = laid_out(tmp_path)
    with_both = review.overview(data, SID)
    theirs = [name for name in SAID["logs"] if OTHER in name]
    # also when their lines have come into a file of ours
    mine = data / "trace" / next(name for name in SAID["logs"] if SID in name and "service" in name)
    mine.write_text(mine.read_text() + "\n".join(line for name in theirs for line in SAID["logs"][name]) + "\n")
    notes = data / "feedback" / f"notes-{SID}.ndjson"
    notes.write_text(notes.read_text() + SAID["feedback"][f"notes-{OTHER}.ndjson"][0] + "\n")
    assert review.overview(data, SID) == with_both
    assert not any(item["id"].startswith(OTHER) or item["id"] == "feedback-mark-other" for item in pages(data))
    assert review.overview(data, OTHER)["wishes"]["attempted"] == 1


def test_who_wrote_nothing_is_unavailable_and_not_zero(tmp_path):
    data = laid_out(tmp_path, without=("-headset-", "-host-"))
    it = review.overview(data, SID)
    assert it["missing"]["sources"] == ["headset", "host"]
    assert it["wishes"]["usable"] == {"n": None, "of": 5, "unavailable": 5} and it["corrections"]["after_undo"]["n"] is None
    assert it["actions"]["total"] is None and it["refused_actions"]["n"] is None
    assert it["generation"]["asked_to_usable_ms"] == {"n": 0, "of": 5, "unavailable": 5, "why": {"not_written": 5}, "median_ms": None, "worst_ms": None}
    assert it["generation"]["dispatched_to_first_token_ms"]["n"] == 4


def test_a_build_with_three_shapes_was_asked_for_once(tmp_path):
    """And one that the world tried again was asked for once in each try. Only the same job in the same try is another matter (wish 2)."""
    data = laid_out(tmp_path)
    path = next((data / "trace").glob(f"*{SID}-service*"))
    lines = path.read_text().splitlines()
    first = next(e for e in map(json.loads, (line for line in lines if '"dispatched"' in line)) if e["event"] == "dispatched" and e["request_id"] == W[0])
    more = [(1, "craft"), (1, "craft"), (1, "craft"), (1, "voice"), (1, "voice"), (1, "picture"), (1, "picture"), (2, first["details"]["who"])]
    for n, (attempt, who) in enumerate(more):
        lines.append(json.dumps({**first, "sequence": 1000 + n, "event_id": f"more-{n}", "attempt": attempt, "details": {"call": 10 + n, "who": who}}, separators=(",", ":")))
    path.write_text("\n".join(lines) + "\n")
    it = review.overview(data, SID)
    assert it["events"] == SAID["overview"]["events"] + len(more) and it["retries"]["provider_again"] == SAID["overview"]["retries"]["provider_again"]


def test_a_trace_from_before_costs_were_written_is_unknown_and_not_free(tmp_path):
    data = laid_out(tmp_path)
    for path in (data / "trace").glob("*service*"):
        lines = [line for line in path.read_text().splitlines() if '"event":"spent"' not in line]
        for name in review.SPENT:
            lines = [line.replace(f',"{name}":', f',"old_{name}":') for line in lines]
        path.write_text("\n".join(lines) + "\n")
    costs = review.overview(data, SID)["costs"]
    assert costs["wishes"] == {"n": 0, "of": 5, "unavailable": 5}
    assert [costs[name] for name in ("requests", "confirmed", "calculated", "estimated", "unpriced_requests")] == [None] * 5
    assert costs["beside"] == 1, "the voice of a rule is still known to have been asked for"


def test_without_a_clock_two_devices_are_not_compared(tmp_path):
    data = laid_out(tmp_path)
    path = next((data / "trace").glob("*headset*"))
    path.write_text("\n".join(line for line in path.read_text().splitlines() if '"event":"clock"' not in line) + "\n")
    it = review.overview(data, SID)
    assert it["generation"]["asked_to_first_token_ms"]["why"] == {"not_comparable": 4, "not_written": 1}
    assert it["generation"]["asked_to_usable_ms"]["n"] == 2 and it["missing"]["clock_unknown"] == ["headset"]
    assert review.timeline(data, SID, marker="mark-wrong")["window"]["unplaced"] == 21, "the headset has 31 lines: 8 are the beats that are gone, and 2 are of the wish that the marker names"


def test_with_two_runs_of_the_service_a_marker_is_placed_by_the_time_of_day(tmp_path):
    data = laid_out(tmp_path)
    again = dict(json.loads(SAID["logs"][f"trace-{SID}-service-{'c' * 16}.ndjson"][0]), process_id="d" * 16, event_id="again-1", sequence=1, monotonic_ms=5.0, timestamp_utc="2026-12-20T11:00:00.000Z", event="link", details={"what": "open"})
    (data / "trace" / f"trace-{SID}-service-{'d' * 16}.ndjson").write_text(json.dumps(again, separators=(",", ":")) + "\n")
    [liked, *_] = [item for item in pages(data, show="feedback") if item["id"] == "feedback-mark-liked"]
    assert liked["ms"] == [15000, 15000] and liked["partial"] is False


def test_nothing_is_written_by_a_review(tmp_path):
    data = laid_out(tmp_path)
    before = on_disk(data)
    review.sessions(data), review.overview(data, SID), pages(data, include_research=True, include_notes=True), pages(data, marker="mark-bug")
    assert on_disk(data) == before


def test_the_sessions_are_listed_newest_first(tmp_path):
    data = laid_out(tmp_path)
    assert review.sessions(data) == {"sessions": [
        {"session_id": OTHER, "began_utc_ms": SAID["overview"]["began_utc_ms"] + 400000, "ms": 100, "sources": {"headset": 0, "host": 0, "service": 1}, "markers": 1, "notes": False},
        {"session_id": SID, "began_utc_ms": SAID["overview"]["began_utc_ms"], "ms": 140000, "sources": {"headset": 1, "host": 1, "service": 1}, "markers": 3, "notes": False},
    ], "more": 0}
    assert review.sessions(tmp_path / "nothing") == {"sessions": [], "more": 0}


def test_what_is_not_there_or_is_no_name_is_said_so(tmp_path):
    data = laid_out(tmp_path)
    with pytest.raises(LookupError):
        review.overview(data, "0" * 16)
    for bad in ("../../etc", "", None, SID.upper()):
        with pytest.raises(ValueError, match="bad_session"):
            review.overview(data, bad)
    with pytest.raises(ValueError, match="bad_show"):
        review.timeline(data, SID, show="everything")


def test_a_file_that_leads_elsewhere_is_not_read(tmp_path):
    data = laid_out(tmp_path / "data")
    outside = tmp_path / "outside.ndjson"
    path = next((data / "trace").glob(f"*{SID}-host*"))
    path.rename(outside)
    path.symlink_to(outside)
    assert review.overview(data, SID)["missing"]["sources"] == ["host"]
    # the words and the markers are opened by name, without a list to leave a link out of
    for folder, name in (("research", f"research-{SID}.ndjson"), ("feedback", f"notes-{SID}.ndjson")):
        (data / folder / name).rename(tmp_path / name)
        (data / folder / name).symlink_to(tmp_path / name)
    assert review.timeline(data, SID, include_research=True)["words"] == {} and review.overview(data, SID)["feedback"]["markers"] == 0


def test_a_file_that_is_too_long_is_said_to_be_left_out(tmp_path, monkeypatch):
    data = laid_out(tmp_path)
    longest = max((data / "trace").glob(f"*{SID}*"), key=lambda path: path.stat().st_size)
    real = retention.read_regular
    monkeypatch.setattr(retention, "read_regular", lambda folder, name, most=longest.stat().st_size - 1, tail=0: real(folder, name, most, tail))
    assert review.overview(data, SID)["missing"]["unread_files"] == 1


def test_the_archive_has_the_same_figures(tmp_path):
    data = laid_out(tmp_path)
    shown = review.overview(data, SID)
    path = exporter.export(data, SID, date="20261224")["path"]
    with zipfile.ZipFile(path) as archive:
        summary = archive.read("summary.txt").decode("utf-8")
    figures = {line.split(": ", 1)[0].removeprefix("figures."): json.loads(line.split(": ", 1)[1]) for line in summary.splitlines() if line.startswith("figures.")}
    assert figures == {name: value for name, value in shown.items() if name != "session_id"} and figures["wishes"] == SAID["overview"]["wishes"]
    assert not [word for word in (*WORDS, "sk-or-test") if word in summary]


def test_a_marker_without_any_trace_is_still_a_session(tmp_path):
    data = laid_out(tmp_path, without=("trace-",))
    it = review.overview(data, SID)
    assert it["events"] == 0 and it["feedback"]["markers"] == 3 and it["missing"]["sources"] == ["headset", "host", "service"]
    assert it["breaks"]["n"] is None and it["stops"]["n"] is None and it["saves"]["n"] is None and it["setup"]["paired"] is None
    assert [item["why"][-1] for item in pages(data)] == ["no_clock"] * 3
    assert review.sessions(data)["sessions"][-1]["ms"] is None


def test_what_somebody_else_wrote_into_a_trace_breaks_nothing(tmp_path):
    data = laid_out(tmp_path)
    odd = {"schema_version": 1, "session_id": SID, "device_role": "host", "process_id": "f" * 16, "sequence": 1, "event_id": "a line of words", "monotonic_ms": 5.0, "event": "committed",
           "world_generation": [1], "revision": {"a": 1}, "request_id": ["x"], "action": "one", "details": {"code": ["x"], "said": "words that were said"}}
    others = [dict(odd, sequence=2, event_id="b", event="first_placed", request_id=W[2]), dict(odd, sequence=3, event_id="c", event="turn_over", request_id=W[2], details={"outcome": ["x"], "requests": "1"})]
    (data / "trace" / f"trace-{SID}-host-{'f' * 16}.ndjson").write_text("".join(json.dumps(each, separators=(",", ":")) + "\n" for each in (odd, *others)))
    assert review.overview(data, SID)["wishes"]["attempted"] == 5
    whole = pages(data)
    assert len(pages(data, request=W[2])) >= 10 and "words that were said" not in json.dumps(whole) and "a line of words" not in json.dumps(whole)
    for show in review.SHOW:
        pages(data, show=show, marker="mark-wrong")
