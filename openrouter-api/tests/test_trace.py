"""One request followed from the asking to the end, over the headset's log and the server's (scripts/headset_log.py trace, #272)."""

import json
import logging
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "scripts"))

import headset_log
from imagine import budget
from test_playbooks import server

A, B, C = "a" * 16, "b" * 16, "c" * 16
SECRETS = "my secret castle"


def heard(clock: str, kind: str, **fields) -> dict:
    return {"t": 0, "clock": clock, "kind": kind, **fields}


def used(request: str, attempt: int, outcome: str = "world_changed", **seconds) -> str:
    """As the server writes it, on a machine whose clock is hours from the headset's."""
    all_of = {"waited": 0.0, "transcribed": None, "first_status": 0.01, "first_token": None, "first_edit": None, "usable": None, "done": None, **seconds}
    return "2031-01-01 23:59:59,000 imagine INFO turn of 5e551011 used " + json.dumps(
        {"turn": "t", "outcome": outcome, "request": request, "attempt": attempt, "seconds": all_of})


# A is turned away and tried again; B, asked while A waits, times out; C is from a headset whose log has no end for it
HEADSET = [
    heard("10:00:00", "send", turn=1, request=A, attempt=1, waited=0.02, text=SECRETS),
    heard("10:00:00", "send", turn=2, request=B, attempt=1, waited=0.5),
    heard("10:00:01", "reply", turn=1, request=A, attempt=1, result="ProtocolError", status=409, seconds=0.1, first=-1.0, finished=False),
    heard("10:00:01", "send", result="server forgot", request=A, attempt=1),
    heard("10:00:01", "saves", what="server restore", result="Success", status=204, request=A),
    heard("10:00:02", "send", turn=3, request=A, attempt=2, waited=1.4, text=SECRETS),
    heard("10:00:09", "reply", turn=3, request=A, attempt=2, result="Success", status=200, seconds=7.0, first=1.75, finished=True),
    heard("10:00:10", "usable", seconds=4.0, request=A),
    heard("10:00:12", "played", first=1.8, built=2.5, usable=4.0, seconds=10.5, request=A, outcome="world_changed"),
    heard("10:00:30", "reply", turn=2, request=B, attempt=1, result="timed out", seconds=15.0, first=-1.0),
    heard("10:00:30", "played", first=-1.0, built=-1.0, usable=-1.0, seconds=30.0, request=B, outcome="failed"),
    heard("10:01:00", "send", turn=4, request=C, attempt=1, waited=0.0),
]
SERVER = [
    f"... imagine INFO turn for 5e551011 turned away: its place is not known here (request {A} attempt 1)",
    used(A, 2, first_token=0.9, first_edit=1.2, usable=3.0, done=6.5),
    used(B, 1, outcome="abandoned"),
    used(C, 1, first_token=0.5, first_edit=0.6, done=2.0),
]


def blocks(lines: list[str]) -> dict[str, str]:
    found, name = {}, None
    for line in lines:
        if line.startswith("request "):
            name = line.split()[1].rstrip(":")
        assert name, line
        found[name] = found.get(name, "") + line + "\n"
    return found


def test_a_restore_and_retry_is_one_request_with_two_attempts_and_one_outcome():
    a = blocks(headset_log.trace(HEADSET, SERVER))[A]
    assert a.startswith(f"request {A}: world_changed\n") and a.count("request ") == 1
    first, second = a.split("  attempt 2")
    assert "http 409" in first and "turned away" in first
    assert "sent +1.40s, first line of the reply +1.75s, answered (http 200)" in second
    assert "its turn came +0.00s" in second and "first token +0.90s, first edit sent +1.20s, all it takes sent +3.00s, done sent +6.50s" in second


def test_the_stages_of_the_headset_are_told_apart_and_in_order():
    a = blocks(headset_log.trace(HEADSET, SERVER))[A]
    assert "first placement +2.50s, first usable action +4.00s, end of playback +10.50s" in a


def test_what_did_not_happen_or_was_not_written_down_is_never_no_time_at_all():
    found = blocks(headset_log.trace(HEADSET, SERVER))
    b, c = found[B], found[C]
    assert b.startswith(f"request {B}: failed\n") and "timed out" in b and "first line of the reply never" in b
    assert "first placement never, first usable action not known, end of playback +30.00s" in b
    assert "heard unknown" in b and "first token unknown" in b and "abandoned" in b
    assert "first placement unknown, first usable action unknown, end of playback unknown" in c and "no end of the reply" in c
    assert c.startswith(f"request {C}: world_changed (the server's word")


def test_no_time_is_worked_out_from_the_two_clocks():
    """The server's clock here is years and hours from the headset's, and the answer is the same whatever either says."""
    moved = [{**e, "clock": "03:00:00", "t": 1e6} for e in HEADSET]
    assert headset_log.trace(moved, SERVER) == headset_log.trace(HEADSET, [line.replace("2031-01-01 23:59:59", "1999-09-09 01:01:01") for line in SERVER])


def test_nothing_said_is_printed():
    assert SECRETS not in "\n".join(headset_log.trace(HEADSET, SERVER))


def test_logs_from_before_requests_had_names_still_show_and_trace(tmp_path, capsys):
    old = [heard("10:00:00", "send", turn=1, type="application/json", pose="home", text="a castle"),
           heard("10:00:02", "reply", turn=1, result="Success", status=200, seconds=2.0, lines=4, finished=True)]
    path = tmp_path / "session-old.ndjson"
    path.write_text("\n".join(map(json.dumps, old)) + "\nnot json\n", encoding="utf-8")
    headset_log.show(path, False)
    assert "-> turn 1 sent" in capsys.readouterr().out
    assert headset_log.trace(headset_log.entries(path), []) == ["1 sent without a request id (an older app): see `show` for those"]
    assert headset_log.trace([], []) == ["no requests in these logs"]


def test_the_server_writes_what_the_trace_reads(caplog):
    caplog.set_level(logging.INFO, "imagine")
    headers = {"X-App-Token": "t", "X-Session-Id": "traced-session", "X-Request-Id": A}
    with server() as (client, model):
        model.director = ['{"op":"spawn","id":"lamp","asset":"lantern","at":[0,0,3]}']
        away = client.post("/v1/turn", headers={**headers, "X-Request-Attempt": "1", "X-Session-Expected": "yes"}, json={"text": SECRETS})
        assert away.status_code == 409
        answered = client.post("/v1/turn", headers={**headers, "X-Request-Attempt": "2"}, json={"text": SECRETS})
        assert answered.status_code == 200
    lines = [f"x {r.name} {r.levelname} {r.getMessage()}" for r in caplog.records]
    said = "\n".join(headset_log.trace([], lines))
    assert f"request {A}: world_changed" in said and "attempt 1" in said and "turned away" in said
    assert "first token +" in said and "first edit sent +" in said and SECRETS not in said


def test_a_header_that_is_not_a_name_made_of_chance_is_not_written():
    assert budget.traced(A, "2") == (A, 2)
    assert budget.traced(A, None) == (A, 1) and budget.traced(A, "12") == (A, 1)
    for wrong in (None, "", "my castle", A + "\nturn of x used {}", "a" * 40, "ABCDEF0123"):
        assert budget.traced(wrong, "1") == ("", 0)
