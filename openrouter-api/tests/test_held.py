"""What a killed process leaves (#323): docs/hosted-play.md, "If a process ends without closing"."""

import json
import os
import signal
import subprocess
import sys
import time
import zipfile
from pathlib import Path

import pytest

from imagine import exporter, held, keep, retention, review, traces
from test_hosted_logs import GAME, H, made, written
from test_hosted_turns import names
from test_keep import SAID, line

SERVER = Path(__file__).resolve().parents[1]


@pytest.mark.parametrize("case", **names(SAID["held"]))
def test_what_a_writer_has_on_the_disk(tmp_path, case):
    keeper, files = keep.Keeper(), held.Held(tmp_path, GAME, "headset", H)
    for each in case["in"]:
        if each[0] == "away":
            files.away()
        elif each[0] == "close":
            keeper.close(each[1])
            files.flush()
            files.remove()
            continue
        else:
            told = None if each[0] == "tick" else {**line(*each), "session_id": GAME, "process_id": H, "device_role": "headset"}
            made_ = keeper.tick(each[1]) if told is None else keeper.takes(told)
            if any(one["event"] == "health" for one in made_):
                files.summed()
            if told is not None:
                files.told(told)
        files.flush()           # after each, as a writer may at any moment
    for name in ("a", "b"):
        path = tmp_path / f"held-{GAME}-headset-{H}-{name}.ndjson"
        got = [json.loads(raw) for raw in path.read_text().splitlines()] if path.exists() else None
        assert (got and [[one["h"], one["line"]["monotonic_ms"], one["line"]["event"]] if "line" in one else [one["h"], "summed" if one.get("summed") else "away"] for one in got]) == case[name], name


def left_behind(folder: Path, seconds: float = 60) -> None:
    """As if nothing had changed them for so long."""
    for path in folder.glob("held-*.ndjson"):
        os.utime(path, (time.time() - seconds,) * 2)


def killed(tmp_path) -> None:
    """A writer that has told a sample, a grab and its answer, and a refusal and three more, and is not closed."""
    it, clock = made(tmp_path)
    it.write(GAME, "link", what="open")
    for n in range(3):
        clock.by(1)
        it.write(GAME, "sample", poses=n)
        it.tick()
    it.write(GAME, "room", state="active")
    for _ in range(4):
        clock.by(1)
        it.write(GAME, "effect", what="ducks", code="replayed")
    clock.by(11)
    it.write(GAME, "sample", poses=9)          # the refusals are now one line with `times`
    it.tick()
    deadline = time.monotonic() + 5
    while it._queue.qsize():
        assert time.monotonic() < deadline
        time.sleep(0.01)
    time.sleep(0.05)


def test_the_lines_of_a_killed_process_are_read_once_each(tmp_path):
    killed(tmp_path)
    assert review.timeline(tmp_path, GAME)["total"] == len(written(tmp_path)), "they are being changed: left alone"
    left_behind(tmp_path / "trace")
    items = review.timeline(tmp_path, GAME)["items"]
    said = review.overview(tmp_path, GAME)
    assert sum(each["details"].get("times", 1) for each in items if each["event"] == "effect") == 4
    assert [each["details"]["poses"] for each in items if each["event"] == "sample"] == [0, 1, 2, 9]
    assert [each["event"] for each in items].count("link") == [each["event"] for each in items].count("room") == 1
    health = [each["details"] for each in items if each["event"] == "health"]
    assert [(each["seconds"], each["poses"]) for each in health] == [(4, 12)]
    assert said["missing"]["unclosed"] == {"service": 1} and said["missing"]["lost"] == {}
    assert [each["event"] for each in review.timeline(tmp_path, GAME, show="errors")["items"]][-1] == "unclosed"
    assert review.sessions(tmp_path)["sessions"][0]["sources"] == {"headset": 0, "host": 0, "service": 1}


def test_a_minute_that_was_told_as_one_is_not_counted_again(tmp_path):
    it, clock = made(tmp_path)
    for n in range(66):
        clock.by(1)
        it.write(GAME, "sample", poses=1)
        it.tick()
    time.sleep(0.1)
    left_behind(tmp_path / "trace")
    health = [each["details"] for each in review.timeline(tmp_path, GAME)["items"] if each["event"] == "health"]
    assert [each["seconds"] for each in health] == [60, 6] and sum(each["poses"] for each in health) == 66


def test_one_that_was_put_away_is_no_error_and_a_torn_end_is_no_matter(tmp_path):
    folder = tmp_path / "trace"
    files = held.Held(folder, GAME, "headset", H)
    files.told({**line(1000, "link", {"what": "open"}), "session_id": GAME, "process_id": H, "device_role": "headset", "schema_version": 2})
    files.away()
    files.flush()
    with (folder / f"held-{GAME}-headset-{H}-a.ndjson").open("a") as out:
        out.write('{"h":3,"li')
    left_behind(folder)
    items = review.timeline(tmp_path, GAME)["items"]
    assert [(each["event"], each["error"]) for each in items] == [("link", False), ("unclosed", False)]
    assert review.overview(tmp_path, GAME)["missing"]["unclosed"] == {}


def test_closed_nothing_is_left(tmp_path):
    it, clock = made(tmp_path)
    it.write(GAME, "sample", poses=1)
    it.tick()
    time.sleep(0.05)
    assert list((tmp_path / "trace").glob("held-*"))
    for n in range(9):          # nine games: the first is closed to make room
        it.write(f"{n:016x}", "sample", poses=1)
    it.tick()
    it.close()
    assert not list((tmp_path / "trace").glob("held-*"))


def test_they_go_with_their_game_and_a_new_start_leaves_them(tmp_path):
    killed(tmp_path)
    before = {path.name: path.read_bytes() for path in (tmp_path / "trace").glob("held-*")}
    again, _ = made(tmp_path)
    again._process = "d" * 16
    again.write(GAME, "link", what="open")
    again.close()
    assert before and {path.name: path.read_bytes() for path in (tmp_path / "trace").glob("held-*")} == before
    assert retention.prune(tmp_path, most_sessions=0) == [GAME] and not list((tmp_path / "trace").iterdir())


def test_the_archive_and_the_script_have_them(tmp_path):
    killed(tmp_path)
    left_behind(tmp_path / "trace")
    with zipfile.ZipFile(exporter.export(tmp_path, GAME, include_research=False, include_notes=False)["path"]) as archive:
        [name] = [name for name in archive.namelist() if "recovered-" in name]
        assert '"unclosed"' in archive.read(name).decode() and "unclosed" in archive.read("timeline.json").decode()
    script = SERVER.parent / "scripts" / "hosted_trace.py"
    ran = subprocess.run([sys.executable, str(script), str(tmp_path / "trace")], capture_output=True, text=True)
    assert ran.returncode == 0 and "unclosed" in ran.stdout and "0 missing" in ran.stdout, ran.stderr


WRITES = """
import sys, time
from pathlib import Path
from imagine import traces
it = traces.Traces(Path(sys.argv[1]), "c" * 16, "1.0.0-test", time.monotonic)
game = sys.argv[2]
it.write(game, "link", what="open")
n = 0
while True:
    n += 1
    it.write(game, "sample", poses=n)
    it.tick()
    time.sleep(0.05)
    print(n - 1, flush=True)          # by now what was told before the last wait is with the system
"""


@pytest.mark.skipif(not hasattr(signal, "SIGKILL"), reason="no SIGKILL here")
def test_a_process_that_is_killed_leaves_its_last_seconds(tmp_path):
    child = subprocess.Popen([sys.executable, "-c", WRITES, str(tmp_path), GAME], stdout=subprocess.PIPE, text=True, env={**os.environ, "PYTHONPATH": str(SERVER)})
    try:
        while int(child.stdout.readline()) < 30:
            pass
    finally:
        child.send_signal(signal.SIGKILL)
        child.wait(10)
        child.stdout.close()
    assert child.returncode == -signal.SIGKILL
    assert [each["event"] for each in written(tmp_path)] == ["link"], "the trace itself has nothing of a calm game"
    left_behind(tmp_path / "trace")
    items = review.timeline(tmp_path, GAME)["items"]
    seen = [each["details"]["poses"] for each in items if each["event"] == "sample"]
    assert seen == list(range(1, len(seen) + 1)) and len(seen) >= 30
    assert [each["event"] for each in items].count("unclosed") == 1 and items[-1]["event"] == "unclosed" and items[-1]["error"]
    assert review.overview(tmp_path, GAME)["missing"]["unclosed"] == {"service": 1}
