#!/usr/bin/env python3
"""What check.sh cannot do in bash 3.2 on a Mac: a time limit, and reading back what a snapshot run made.

    snapshots.py lock DESCRIPTOR              lock the open file; non-zero if somebody else has it
    snapshots.py limit SECONDS command...     run it; stop it and all it started after SECONDS (exit 124)
    snapshots.py verify DIR RUN EXIT TIMES YAWS PROBE script...
                                              zero only if run RUN exited well and made every picture
"""

from __future__ import annotations

import fcntl
import json
import os
import signal
import subprocess
import sys
from pathlib import Path


def _stop(process: subprocess.Popen) -> None:
    """Ends the process and everything under it. Not by process group: whoever limits check.sh as a whole does that."""
    table = subprocess.run(["ps", "-A", "-o", "pid=,ppid="], capture_output=True, text=True).stdout
    children: dict[int, list[int]] = {}
    for line in table.splitlines():
        pid, parent = (int(word) for word in line.split())
        children.setdefault(parent, []).append(pid)
    found = [process.pid]
    for pid in found:
        found.extend(children.get(pid, []))
    for pid in found:
        try:
            os.kill(pid, signal.SIGKILL)
        except (ProcessLookupError, PermissionError):
            pass
    process.wait()


def limit(seconds: float, command: list[str]) -> int:
    try:
        process = subprocess.Popen(command)
    except OSError as error:
        print(f"could not start {command[0]}: {error.strerror}")
        return 127

    def interrupted(number, _frame):
        _stop(process)
        sys.exit(128 + number)

    for number in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
        signal.signal(number, interrupted)
    try:
        code = process.wait(seconds)
    except subprocess.TimeoutExpired:
        _stop(process)
        print(f"TIMED OUT after {seconds:g} s: {Path(command[0]).name} was stopped")
        return 124
    return code if code >= 0 else 128 - code


def lock(descriptor: int) -> int:
    """The lock belongs to the open file, so the shell that handed it over keeps it after this has ended."""
    try:
        fcntl.flock(descriptor, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        return 1
    return 0


def _manifest(folder: Path, run: str) -> list[dict]:
    lines = []
    try:
        text = (folder / "manifest.ndjson").read_text(encoding="utf-8")
    except OSError:
        return lines
    for line in text.splitlines():
        try:
            entry = json.loads(line)
        except ValueError:      # a line cut short by a crash
            continue
        if isinstance(entry, dict) and entry.get("run") == run:
            lines.append(entry)
    return lines


def _is_picture(path: Path) -> bool:
    try:
        with path.open("rb") as picture:
            return picture.read(8) == b"\x89PNG\r\n\x1a\n"
    except OSError:
        return False


def verify(folder: Path, run: str, exit_code: int, times: str, yaws: str, probe: bool, scripts: list[str]) -> int:
    try:
        moments = [float(word) for word in times.split(",")] + ["final"]
        directions = [float(word) for word in yaws.split(",")]
    except ValueError:
        print(f"FAILED: SNAP_TIMES and SNAP_YAWS are lists of numbers, not '{times}' and '{yaws}'")
        return 2

    entries = _manifest(folder, run)
    problems = []
    if exit_code:
        problems.append(f"the run exited with code {exit_code}")
    done = [e for e in entries if e.get("done")]
    if not done:
        problems.append("the run did not finish")
    elif done[-1].get("code") != 0:
        problems.append(f"the run reported failure {done[-1].get('code'):g} (see the log)")

    def same(value, wanted) -> bool:
        if isinstance(wanted, str) or isinstance(value, str):
            return value == wanted
        return value is not None and abs(value - wanted) < 1e-3

    fresh = []
    for script in scripts:
        mine = [e for e in entries if e.get("script") == script]
        if not os.path.isfile(script):
            problems.append(f"missing script {script}")
            continue
        for moment in moments:
            for yaw in directions:
                found = [e for e in mine if same(e.get("time"), moment) and same(e.get("yaw"), yaw)]
                path = folder / found[-1]["file"] if found else None
                label = moment if isinstance(moment, str) else f"t={moment:g}"
                if path is None or not _is_picture(path):
                    problems.append(f"no picture of {script} at {label}, yaw {yaw:g}")
                else:
                    fresh.append(path)
        census = [e for e in mine if e.get("census")]
        if not census:
            problems.append(f"no census of {script}")
        elif not census[-1].get("settled"):
            problems.append(f"{script} never settled: its final picture and census are of an unfinished world")
    if probe:
        path = folder / "probe.png"
        if any(e.get("probe") for e in entries) and _is_picture(path):
            fresh.append(path)
        else:
            problems.append("no instancing probe")

    print(f"made by this run ({len(fresh)} pictures):")
    for path in fresh:
        print(f"  {path}")
    for name in ("census.ndjson", "manifest.ndjson"):
        if entries and (folder / name).is_file():
            print(f"  {folder / name}")
    for problem in problems:
        print(f"FAILED: {problem}")
    return 1 if problems else 0


def main(argv: list[str]) -> int:
    if len(argv) == 2 and argv[0] == "lock":
        return lock(int(argv[1]))
    if len(argv) >= 3 and argv[0] == "limit":
        return limit(float(argv[1]), argv[2:])
    if len(argv) >= 7 and argv[0] == "verify":
        return verify(Path(argv[1]), argv[2], int(argv[3]), argv[4], argv[5], argv[6] == "1", argv[7:])
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
