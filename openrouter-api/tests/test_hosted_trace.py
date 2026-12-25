"""What became of a hosted game, written by three processes and joined into one story (#305). The logs are in shared/hosted-trace.json, for Unity as well."""

import asyncio
import json
import os
import random
import re
import subprocess
import sys
import threading
import time
from itertools import pairwise
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts"))

import hosted_trace  # noqa: E402 - it lives in scripts/
from hosting import Moved, plays, settles  # noqa: E402
from imagine import joined, traces  # noqa: E402
from imagine.traces import EVENTS, NUMBERS, Traces  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
SAID = json.loads((ROOT / "shared" / "hosted-trace.json").read_text(encoding="utf-8"))
TEXTS = ["\n".join(lines) for lines in SAID["logs"].values()]
TRUE = SAID["true_ms"]
GAME, OTHER = "5c0f9a1be2d34876", "77aa00bb11cc22dd"
EVERY = {e["event_id"]: e for text in TEXTS for e in map(hosted_trace._event, text.splitlines()) if e}


def report(*texts) -> dict:
    return next(game for game in hosted_trace.join(texts or TEXTS)["games"] if game["game"] == GAME)


# ---------------------------------------------------------------------------- three clocks

def test_the_logs_join_to_what_is_in_the_file():
    assert hosted_trace.join(TEXTS) == SAID["joined"]
    assert hosted_trace.join(TEXTS[::-1])["games"][-1] == SAID["joined"]["games"][0], "whatever file is read first"


def test_every_event_is_there_once_and_in_the_order_in_which_it_was():
    names = [each["id"] for each in report()["timeline"]]
    assert sorted(names) == sorted(name for name in TRUE if name.startswith(GAME))
    when = {each["id"]: each["ms"] for each in report()["timeline"]}
    for a, b in pairwise(names):        # those that no clock can tell apart may stand either way round
        assert TRUE[a] <= TRUE[b] or when[a][1] >= when[b][0], (a, b)
    kinds = [(EVERY[name]["event"], EVERY[name].get("action")) for name in names]
    assert [each for each in kinds if each[1] == 1] == [("input", 1), ("acted", 1), ("committed", 1), ("confirmed", 1)]


def test_what_is_said_of_two_devices_holds_the_truth():
    begun = min(TRUE[name] for name in TRUE if name.startswith(GAME))
    for each in report()["timeline"]:
        low, high = each["ms"]
        assert low - 0.2 <= TRUE[each["id"]] - begun <= high + 0.2 and high - low < 20, each
    first = report()["actions"][0]
    assert first["input_to_acted_ms"][0] <= 12 <= first["input_to_acted_ms"][1] and first["committed_to_applied_ms"][0] <= 8.5 <= first["committed_to_applied_ms"][1]


def test_what_one_process_measured_is_as_it_was_and_the_rest_is_unknown():
    game = report()
    assert [(a["do"], a["code"], a["input_to_confirmed_ms"]) for a in game["actions"]] == [("grab", "done", 24.0), ("stop", "done", 23.0), ("release", "done", 25.0)]
    assert game["actions"][2]["input_to_acted_ms"] is None, "nobody has that line"
    [asked] = game["requests"]
    assert (asked["outcome"], asked["transcription_ms"], asked["dispatched_to_first_token_ms"]) == ("stopped", 840.0, 1300.0)
    assert asked["asked_to_usable_ms"] == pytest.approx(2900, abs=0.2) and asked["asked_to_shown_ms"] is None and asked["placed_to_shown_ms"] is None
    assert game["away"] == [{"why": "closed", "until": "active", "ms": 4189.9}] and game["saves"] == [{"outcome": "durable", "ms": 450.0}]
    told = "\n".join(hosted_trace.tell(hosted_trace.join(TEXTS), TEXTS))
    assert "then shown unknown; from the asking to the first thing shown unknown" in told and "release, done): from the hand to its answer 25 ms, to the world unknown" in told


def test_what_was_repeated_lost_or_left_out_is_counted():
    joined = hosted_trace.join(TEXTS)
    assert (joined["repeated"], joined["unreadable"]) == (4, 1)
    first, again, world, service = report()["processes"]
    assert [one["role"] for one in (first, again, world, service)] == ["headset", "headset", "host", "service"]
    assert [one["missing"] for one in (first, again, world, service)] == [0, 0, 2, 0] and first["dropped"] == {"unknown_field": 3}


def test_a_request_that_was_asked_again_is_one():
    """What was turned away took no time of what came after it, and neither the headset nor the world knows of an attempt."""
    asked = {"request_id": "a" * 16}
    lines = [_e("service", 1, 0, "dispatched", **asked, attempt=1, details={"call": 1, "who": "director"}), _e("service", 2, 900, "dispatched", **asked, attempt=2, details={"call": 2, "who": "director"}),
             _e("service", 3, 1000, "first_token", **asked, attempt=2, details={"call": 2, "who": "director"}), _e("headset", 1, 0, "asked", **asked), _e("headset", 2, 1500, "usable", **asked),
             _e("service", 4, 1600, "turn_over", **asked, attempt=2, details={"outcome": "failed", "code": "busy", "calls": 2})]
    joined = hosted_trace.join(["\n".join(lines)])
    [one] = joined["games"][0]["requests"]
    assert (one["attempt"], one["outcome"], one["code"], one["calls"]) == (2, "failed", "busy", 2)
    assert (one["dispatched_to_first_token_ms"], one["asked_to_usable_ms"]) == (100, 1500)
    assert "(failed, busy), 2 asked of a provider" in "\n".join(hosted_trace.tell(joined, lines))


def test_a_clock_that_was_set_is_shown_and_changes_nothing_else():
    first, *others = report()["processes"]
    [moved] = first["clock_moved"]
    assert moved["ms"] == -3_600_000 and EVERY[moved["at"]]["event"] == "clock" and not any(one["clock_moved"] for one in others)
    asleep = [re.sub(r'"timestamp_utc":"[^"]*"', '"timestamp_utc":"nonsense"', text) for text in TEXTS]
    game = report(*asleep)
    assert (game["timeline"], game["actions"], game["requests"]) == (report()["timeline"], report()["actions"], report()["requests"])


def test_another_game_is_another_game_also_in_the_same_file():
    joined = hosted_trace.join(["\n".join(TEXTS)])
    assert [(game["game"], len(game["timeline"])) for game in joined["games"]] == [(GAME, 52), (OTHER, 3)] and report("\n".join(TEXTS)) == report()


def test_without_a_bound_for_its_clock_the_order_is_all_there_is():
    lines = ["\n".join(line for line in text.splitlines() if '"event":"clock"' not in line) for text in TEXTS]
    game = report(*lines)
    assert not game["processes"][0]["clock_known"] and game["actions"][0]["input_to_acted_ms"] is None and game["actions"][0]["input_to_confirmed_ms"] == 24.0
    kinds = [(EVERY[each["id"]]["event"], EVERY[each["id"]].get("action")) for each in game["timeline"]]
    assert kinds.index(("input", 1)) < kinds.index(("acted", 1)) < kinds.index(("committed", 1)) < kinds.index(("confirmed", 1))
    seen = [(EVERY[each["id"]]["event"], EVERY[each["id"]].get("world_generation"), EVERY[each["id"]].get("revision")) for each in game["timeline"]]
    assert seen.index(("committed", 3, 1)) < seen.index(("applied", 3, 1)) and seen.index(("committed", 4, 1)) < seen.index(("applied", 4, 1))
    names = [each["id"] for each in game["timeline"]]
    [back] = [name for name in names if EVERY[name]["event"] == "paired" and EVERY[name]["epoch"] == 2]
    assert all(names.index(name) > names.index(back) for name in names if "c1c2c3c4c5c6c7c8" in name), "the headset that was started again"
    assert {each["ms"] is None for each in game["timeline"] if EVERY[each["id"]]["device_role"] != "service"} == {True}
    assert "its clock is unknown" in "\n".join(hosted_trace.tell(hosted_trace.join(lines), lines))


def _e(role, n, ms, event, process=None, **more):
    process = process or {"headset": "a", "host": "b", "service": "c"}[role] * 16
    details = more.pop("details", {})
    return json.dumps({"schema_version": 1, "session_id": GAME, "device_role": role, "process_id": process, "sequence": n, "event_id": f"{process}-{n}", "monotonic_ms": ms, "event": event, "details": details, **more})


def test_a_world_that_was_replaced_has_revisions_of_its_own():
    """Revision 1 is there twice. What the headset saw of the first is not taken for the second."""
    clocks = [_e(role, 1, 0, "clock", details={"low_ms": 0, "high_ms": 2, "to": "c" * 16}) for role in ("headset", "host")]
    game = report(clocks[0], _e("headset", 2, 100, "applied", world_generation=3, revision=1), _e("headset", 3, 520, "applied", world_generation=4, revision=1),
                  clocks[1], _e("host", 2, 500, "committed", world_generation=4, revision=1, action=1))
    assert game["actions"][0]["committed_to_applied_ms"] == [17.9, 22.1]


def test_a_save_took_as_long_as_the_headset_says():
    """The service has lines of it too, for a game of which the headset's are lost."""
    theirs = [_e("headset", 1, 1000, "saved", details={"what": "begun"}), _e("headset", 2, 1040, "saved", details={"what": "durable"})]
    ours = [_e("service", 1, 5000, "saved", details={"what": "begun", "code": None}), _e("service", 2, 5100, "saved", details={"what": "durable", "code": None}), _e("service", 3, 5200, "saved", details={"what": "failed", "code": "too_slow"})]
    assert report(*theirs, *ours)["saves"] == [{"outcome": "durable", "ms": 40.0}]
    assert report(*ours)["saves"] == [{"outcome": "durable", "ms": 100.0}, {"outcome": "failed", "ms": None}]


def test_a_headset_that_was_started_again_has_another_clock():
    game = report(_e("headset", 1, 5, "input", action=1), _e("headset", 2, 900, "confirmed", process="d" * 16, action=1))
    assert game["actions"][0]["input_to_confirmed_ms"] is None


def test_all_that_a_cause_had_comes_after_it():
    applied = [_e("headset", 1, 5, "applied", process=each * 16, world_generation=4, revision=1) for each in "ad"]
    game = report(*applied, _e("host", 1, 900, "committed", process="e" * 16, world_generation=4, revision=1))
    assert [each["id"][0] for each in game["timeline"]] == ["e", "a", "d"]
    names = [json.loads(line) for line in (_e("headset", 1, 0, "input"), _e("host", 1, 0, "acted"), _e("host", 2, 0, "committed"), _e("headset", 2, 0, "applied"))]
    assert hosted_trace.Game(names)._causes() == [], "what has no number is about nothing"


def test_nothing_ever_took_less_than_no_time():
    """Bounds that cannot be, a clock that goes back, an answer before the question: unknown, and not a number that somebody believes."""
    beats = [_e("headset", 1, 0, "clock", details={"low_ms": 100, "high_ms": 110, "to": "c" * 16}), _e("headset", 2, 10, "clock", details={"low_ms": 500, "high_ms": 510, "to": "c" * 16})]
    act = [_e("headset", 3, 20, "input", action=1), _e("headset", 4, 5, "confirmed", action=1)]
    game = report("\n".join(beats + act), _e("service", 1, 0, "room"))
    assert game["actions"][0]["input_to_confirmed_ms"] is None and [each["ms"] for each in game["timeline"]].count(None) == 4
    fine = _e("headset", 1, 0, "clock", details={"low_ms": 0, "high_ms": 4, "to": "c" * 16})
    known = _e("host", 1, 0, "clock", details={"low_ms": 0, "high_ms": 4, "to": "c" * 16})
    game = report(fine, _e("headset", 2, 100, "input", action=1), known, _e("host", 2, 99, "acted", action=1), _e("service", 1, 0, "room"))
    assert game["actions"][0]["input_to_acted_ms"] == [0.0, 3.0]        # it can have been the other way round by their clocks, but not in the world
    game = report(fine, _e("headset", 2, 100, "input", action=1), known, _e("host", 2, 50, "acted", action=1), _e("service", 1, 0, "room"))
    assert game["actions"][0]["input_to_acted_ms"] is None


def test_any_file_can_be_read_and_nothing_in_it_reaches_the_screen_as_it_is():
    bad = ["", "null", "[]", "{", '{"schema_version":2}', "[" * 9999, _e("headset", 1, 0, "room").replace(GAME, "x"), _e("headset", True, 0, "room"), _e("headset", 1, 0, "room", details=[]), _e("king", 1, 0, "room", process="a" * 16)]
    odd = [_e("headset", 1, 0, "input", action="\x1b[2J", details={"do": "\x1b[2J words that were said", "\x1b": 1}, request_id="\x1b[2J", build_id="\x1b[2J"), _e("headset", 2, 0, "confirmed", action=1, details={"do": {}, "code": 5}, attempt=[]),
           _e("service", 1, 0, "transcribed", request_id=GAME, details={"seconds": "x"}), _e("service", 2, 0, "saved", details={"what": None}), _e("service", 3, 0, "dropped", details={"count": "x"}), _e("service", 4, 0, "clock", details={"to": {}, "low_ms": 1, "high_ms": 2}),
           _e("headset", 3, 0, "clock", details={"to": "c" * 16, "low_ms": "x", "high_ms": 2}), _e("headset", 4, 0, "clock", details={"to": "c" * 16, "low_ms": 1})]
    joined = hosted_trace.join(["\n".join(bad), "\n".join(odd)])
    assert joined["unreadable"] == len(bad) - 1 and "\x1b" not in "".join(hosted_trace.tell(joined, ["\n".join(odd)], True)) and "said" not in json.dumps(joined)


def test_from_the_command_line(tmp_path):
    for name, lines in SAID["logs"].items():
        (tmp_path / name).write_text("\n".join(lines))
    (tmp_path / "session-2026.ndjson").write_text('{"kind": "start"}')       # the logs that there were before are read by their own tool
    done = subprocess.run([sys.executable, "-I", ROOT / "scripts" / "hosted_trace.py", "--json", tmp_path], capture_output=True, text=True, check=True)
    joined = json.loads(done.stdout)
    assert joined["unreadable"] == 1 and {game["game"] for game in joined["games"]} == {GAME, OTHER}
    assert subprocess.run([sys.executable, "-I", ROOT / "scripts" / "hosted_trace.py"], capture_output=True).returncode != 0


# ---------------------------------------------------------------------------- what may be written

def test_the_page_the_file_and_the_service_name_the_same_events():
    mine = {name: one for name, one in SAID["events"].items() if "service" in one["by"]}
    def details(one):
        return [*one["details"], *one.get("service_details", [])]

    assert set(EVENTS) == set(mine) and all(EVENTS[name][0] == one["category"] and set(EVENTS[name][1]) <= set(details(one)) for name, one in mine.items())
    names = {each for one in SAID["events"].values() for each in details(one)}
    assert not set(NUMBERS) & set(SAID["codes"]) and {each for _, some in EVENTS.values() for each in some} <= set(NUMBERS) | set(SAID["codes"]) | set(SAID["objects"])
    assert all(set(allowed) == traces._PRESSURE for name, allowed in SAID["objects"].items() if name != "did")
    page = (ROOT / "docs" / "hosted-play.md").read_text(encoding="utf-8")
    page = page[page.index("## Traces"):page.index("**Joining them.**")]
    for name in [*SAID["events"], *names]:
        assert f"`{name}`" in page, name
    for name, one in SAID["events"].items():
        [row] = [line for line in page.splitlines() if re.match(r"\|[^|]*`%s`" % name, line) and line.count("|") == 4]
        assert all(f"`{each}`" in row for each in details(one)), name
        assert {"headset": "H", "host": "W", "service": "S"}[one["by"][0]] in row.split("|")[2] or "all" in row


def test_the_logs_in_the_file_hold_to_it():
    for e in EVERY.values():
        one = SAID["events"][e["event"]]
        assert e["device_role"] in one["by"] and e["category"] == one["category"] and set(e["details"]) <= set(one["details"])
        assert all(value is None or (hosted_trace._word(value) if name in SAID["codes"] else name == "to" or hosted_trace._number(value)) for name, value in e["details"].items())


def lines(tmp_path, trace=GAME) -> list[dict]:
    [path] = (tmp_path / "trace").glob(f"trace-{trace}-service-*.ndjson")
    return [json.loads(line) for line in path.read_text().splitlines()]


def made(tmp_path, **more) -> Traces:
    clock = Moved()
    return Traces(tmp_path, "1" * 16, "1.0.0-test", clock.now, **more)


def test_what_has_no_name_here_is_left_out_and_counted(tmp_path):
    it = made(tmp_path, utc=lambda: 1_798_000_000.5)
    it.write(None, "room", state="waiting")
    it.write(GAME, "room", epoch=1, g=3, rev=0, state="active", why=None, said="marker")
    it.write(GAME, "room", state="put a red ball there", why="/Users/ana")
    it.write(GAME, "words", said="a marker")
    it.write(GAME, "transcribed", request="a marker", attempt=1, seconds=float("nan"), outcome="heard")
    it.tell_lost(GAME)
    it.close()
    first, second, third, *lost = lines(tmp_path)
    assert first == {"schema_version": 2, "build_id": "1.0.0-test", "session_id": GAME, "device_role": "service", "process_id": "1" * 16, "sequence": 1, "event_id": f"{GAME}-{'1' * 16}-1", "timestamp_utc": "2026-12-23T04:26:40.500Z",
                     "monotonic_ms": 1_000_000.0, "epoch": 1, "world_generation": 3, "revision": 0, "category": "session", "event": "room", "severity": "info", "details": {"state": "active", "why": None}}
    assert second["details"] == {} and third["details"] == {"outcome": "heard"} and "request_id" not in third
    assert {each["details"]["why"]: each["details"]["count"] for each in lost} == {"unknown_field": 1, "bad_value": 4, "unknown_event": 1}
    [path] = (tmp_path / "trace").iterdir()
    assert path.stat().st_mode & 0o777 == 0o600 and path.parent.stat().st_mode & 0o777 == 0o700


def test_a_disk_that_does_not_keep_up_holds_up_nobody(tmp_path, monkeypatch):
    it, writes, slow = made(tmp_path), os.write, [True]

    def write(file, data):
        while slow[0]:
            time.sleep(0.005)
        return writes(file, data)
    monkeypatch.setattr(traces.os, "write", write)

    def plays_on():
        for _ in range(500):
            it.write(GAME, "link", what="open")
        for _ in range(100):
            it.write(GAME, "sample", poses=30)          # held, and then all brought out at once
        it.keep(GAME)
        for _ in range(600):
            it.write(GAME, "link", what="open")
    game = threading.Thread(target=plays_on, daemon=True)
    game.start()
    game.join(2)
    held_up, slow[0] = game.is_alive(), False
    assert not held_up
    deadline = time.monotonic() + 5
    while it._queue.qsize():
        assert time.monotonic() < deadline
        time.sleep(0.005)
    it.tell_lost(GAME)
    it.close()
    *written, last = [each for each in lines(tmp_path) if each["event"] != "health"]       # the samples that were held are also told as one
    kinds = [each["event"] for each in written]
    assert 10 <= kinds.count("sample") <= 15 and 1005 <= kinds.count("link") <= 1015, "samples are the first to go"
    assert (last["event"], last["details"]) == ("dropped", {"count": 1200 - len(written), "why": "busy"}) and last["sequence"] == 1201


def test_a_disk_that_is_full_costs_lines_and_says_how_many(tmp_path, monkeypatch, caplog):
    it, writes, full = made(tmp_path), os.write, [False]

    def write(file, data):
        if full[0]:
            writes(file, data[:20])
            raise OSError(28, "No space left on device")
        return writes(file, data)
    monkeypatch.setattr(traces.os, "write", write)

    def written():
        deadline = time.monotonic() + 5
        while it._queue.qsize() or it._lost.total() < 3 and full[0]:
            assert time.monotonic() < deadline
            time.sleep(0.002)
    it.write(GAME, "link", what="open")
    written()
    time.sleep(0.02)
    full[0] = True
    for _ in range(3):
        it.write(GAME, "link", what="open")
    written()
    it.tell_lost(GAME)                          # and that cannot be written either
    deadline = time.monotonic() + 5
    while it._lost != {"storage": 4}:
        assert time.monotonic() < deadline, it._lost
        time.sleep(0.002)
    full[0] = False
    it.tell_lost(GAME)
    it.close()
    [path] = (tmp_path / "trace").iterdir()
    game = hosted_trace.join([path.read_text()])
    assert game["games"][0]["processes"][0]["dropped"] == {"storage": 4} and game["games"][0]["processes"][0]["missing"] == 4
    assert caplog.text.count("a trace cannot be written: OSError") == 1


def test_the_oldest_games_go_first_and_nothing_else_does(tmp_path, monkeypatch):
    folder = tmp_path / "trace"
    folder.mkdir()
    for i in range(22):
        for role in ("service", "host"):
            path = folder / f"trace-{i:016x}-{role}-{'2' * 16}.ndjson"
            path.write_text("x" * 100)
            os.utime(path, (1000 + i, 1000 + i))
    os.utime(folder / f"trace-{0:016x}-host-{'2' * 16}.ndjson", (5000, 5000))      # the world wrote on in it
    (folder / "trace-notes.ndjson").write_text("mine")
    it = made(tmp_path)
    it.write(GAME, "link", what="open")
    it.close()
    left = {path.name.split("-")[1] for path in folder.glob("trace-*-service-*")}
    assert left == {f"{i:016x}" for i in (0, *range(4, 22))} | {GAME} and len(left) == traces.MOST_SESSIONS and (folder / "trace-notes.ndjson").exists()
    monkeypatch.setattr(traces, "MOST_BYTES", traces.MOST_OF_ONE + 650)
    it = made(tmp_path)
    it.write(OTHER, "link", what="open")
    it.close()
    left = sorted(path.name.split("-")[1] for path in folder.glob("trace-*-service-*"))
    assert GAME in left and OTHER in left and len(left) == 3


def test_one_game_does_not_fill_the_disk(tmp_path, monkeypatch):
    monkeypatch.setattr(traces, "MOST_OF_ONE", 1000)
    it = made(tmp_path)
    for _ in range(20):
        it.write(GAME, "link", what="open")
    it.close()
    [path] = (tmp_path / "trace").iterdir()
    assert path.stat().st_size <= 1000 and it._lost["full"] == 20 - len(lines(tmp_path))


# ---------------------------------------------------------------------------- a game

def test_a_game_from_the_code_to_the_last_word(tmp_path):
    """It is played through both doors, and all that is secret, was said or tells who and where somebody is stays out of what is written."""
    never = {"127.0.0.1", str(tmp_path), "ImagineVR K7Q2", "a marker that somebody said"}

    async def test(mac):
        app = await mac.app()
        wearer = await mac.paired()
        never.update((wearer.admitted["device"], wearer.admitted["secret"], wearer.admitted["pass"], mac.who.host, mac.who.pin.hex(), mac.hosting.label))
        await asyncio.gather(app.stands(), wearer.enters())
        await settles(lambda: mac.room.state == "active")
        await wearer.act("a marker that somebody said")
        await settles(lambda: mac.hosting._counts["acts"])
        await wearer.pose()
        await settles(lambda: mac.hosting._counts["poses"])
        mac.passes(1.1)
        await wearer.line.close()
        await settles(lambda: mac.room.state == "suspended")
        mac.passes(3)
        line = await mac.knocks()
        again = await line.asks("device", device=wearer.admitted["device"], secret=wearer.admitted["secret"])
        never.add(again["pass"])
        assert again["trace"] == wearer.admitted["trace"]
        await settles(lambda: mac.room.state == "recovering")
        mac.room.end("ended")
        mac.hosting.flush()
        await settles(lambda: not mac.hosting._ends - {mac.hosting.world})
        await asyncio.sleep(0.02)
        mac.hosting.traces.close()
        [path] = (tmp_path / "trace").iterdir()
        text = path.read_text()
        assert not [each for each in never if each in text]
        [game] = hosted_trace.join([text])["games"]
        assert game["game"] == again["trace"] and game["processes"][0]["missing"] == 0
        story = [(e["event"], *(value for name, value in e["details"].items() if name in ("state", "why", "what", "way", "code") and value)) for e in map(json.loads, text.splitlines()) if e["event"] not in ("sample", "health")]
        assert story == [("paired", "qr"), ("link", "open"), ("room", "connected"), ("room", "active"), ("link", "closed"), ("room", "suspended", "closed"), ("paired", "device"), ("link", "open"), ("room", "recovering"), ("room", "ending", "ended"), ("link", "closed", "ended")]
        assert game["away"] == [{"why": "closed", "until": "ending", "ms": 3000.0}]
        samples = [e["details"] for e in map(json.loads, text.splitlines()) if e["event"] == "sample"]
        assert samples[0]["poses"] >= 1 and samples[0]["acts"] == 1 and len(samples) == 4 and "waiting" not in {name for name, value in samples[-1].items() if value is not None}
        assert set(samples[0]["headset_queue"]) == set(samples[0]["world_queue"]) == traces._PRESSURE
        assert samples[-1]["headset_queue"] is None
    plays(tmp_path, test, pairs=True)


def test_the_beats_are_looked_up_and_say_what_all_of_them_together_say():
    """A day of them is thousands, so they are not gone through for every line."""
    some = random.Random(310)
    for _ in range(200):
        beats = [(some.uniform(0, 1e8), low := some.uniform(-5000, 5000), low + some.uniform(0, 3000)) for _ in range(some.randint(1, 12))]
        looked_up = joined._Bounds(beats)
        for at in (some.uniform(-1e7, 1.1e8), beats[0][0]):
            assert looked_up.at(at) == (max(low - abs(at - then) * joined.DRIFT for then, low, _ in beats), min(high + abs(at - then) * joined.DRIFT for then, _, high in beats))
