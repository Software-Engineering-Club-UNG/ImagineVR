#!/usr/bin/env python3
"""What check.sh cannot do in bash 3.2 on a Mac: a time limit, and reading back what a snapshot run made.

    snapshots.py lock DESCRIPTOR              lock the open file; non-zero if somebody else has it
    snapshots.py limit SECONDS command...     run it; stop it and all it started after SECONDS (exit 124)
    snapshots.py verify DIR RUN EXIT TIMES YAWS PROBE script...|host
                                              zero only if run RUN exited well and made every picture
    snapshots.py clear DIR                    clear away the profiles that runs made for themselves in DIR, or nothing
"""

from __future__ import annotations

import fcntl
import json
import os
import shutil
import signal
import struct
import subprocess
import sys
import zlib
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


# colour type: samples in a pixel, the bit depths it may have
_PNG_KINDS = {0: (1, (1, 2, 4, 8, 16)), 2: (3, (8, 16)), 3: (1, (1, 2, 4, 8)), 4: (2, (8, 16)), 6: (4, (8, 16))}
# where each pass of an interlaced picture starts and how far it steps: x, y, dx, dy
_ADAM7 = ((0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2))


def _fault(path: Path) -> str | None:
    """What keeps the file from being decoded as a PNG, or None: every chunk, and every row of pixels."""
    try:
        data = path.read_bytes()
    except OSError as error:
        return error.strerror or "cannot be read"
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        return "not a PNG"
    chunks, at = [], 8
    while not chunks or chunks[-1][0] != b"IEND":
        length = int.from_bytes(data[at:at + 4], "big")
        end = at + 12 + length
        if end > len(data):
            return "cut short"
        if zlib.crc32(data[at + 4:end - 4]) != int.from_bytes(data[end - 4:end], "big"):
            return f"a damaged {data[at + 4:at + 8].decode('latin-1')} chunk"
        chunks.append((data[at + 4:at + 8], data[at + 8:end - 4]))
        at = end
    kind, header = chunks[0]
    if kind != b"IHDR" or len(header) != 13:
        return "no header"
    width, height, depth, colour, packing, filtering, interlace = struct.unpack(">IIBBBBB", header)
    if not width or not height:
        return "no size"
    samples, depths = _PNG_KINDS.get(colour, (0, ()))
    if depth not in depths or packing or filtering or interlace > 1:
        return "a header no PNG has"
    if colour == 3 and all(name != b"PLTE" for name, _ in chunks):
        return "no palette"
    rows = []       # of each pass: how many, and the bytes in each with the one that says how it is filtered
    for x, y, dx, dy in _ADAM7 if interlace else ((0, 0, 1, 1),):
        across, down = (width - x + dx - 1) // dx, (height - y + dy - 1) // dy
        if across and down:
            rows.append((down, 1 + (across * samples * depth + 7) // 8))
    expected = sum(down * stride for down, stride in rows)
    if expected > 1 << 29:
        return f"too large to be a picture of ours ({width} by {height})"
    stream = zlib.decompressobj()
    try:
        pixels = stream.decompress(b"".join(body for name, body in chunks if name == b"IDAT"), expected + 1)
    except zlib.error:
        return "damaged pixel data"
    if len(pixels) != expected or not stream.eof:
        return "the pixel data is not the size the header says"
    start = 0
    for down, stride in rows:
        if max(pixels[start:start + down * stride:stride]) > 4:
            return "damaged pixel data"
        start += down * stride
    return None


def _unseen(script: Path, entries: list[dict]) -> list[str]:
    """What the file beside a fixture asks to be seen (`name.see.json`) and was not: every line of it must have been looked at."""
    beside = script.with_suffix(".see.json")
    if not beside.is_file():
        return []
    try:
        asked = json.loads(beside.read_text(encoding="utf-8"))
        ids = [one["id"] for one in asked]
    except (ValueError, TypeError, KeyError):
        ids = []
    if not ids:
        return [f"{beside} is not a list of things to see"]
    found = {int(e["see"]): e for e in entries if isinstance(e.get("see"), (int, float))}
    out = []
    for i, name in enumerate(ids):
        e = found.get(i)
        if e is None:
            out.append(f"{script}: whether {name} can be seen was never measured")
        elif e.get("verdict") != "Seen":
            out.append(f"{script}: {name} is {e.get('verdict')}")
    return out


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

    def kept(number: float) -> float:
        """A number as the runner writes it down: a C# float, to four places."""
        return round(struct.unpack("f", struct.pack("f", number))[0], 4)

    def same(value, wanted) -> bool:
        if isinstance(wanted, str) or isinstance(value, str):
            return value == wanted
        return value is not None and kept(value) == kept(wanted)

    fresh = []
    claimed: dict[str, tuple] = {}     # file: the one capture it is
    if scripts == ["host"]:
        # the runner has the list of these itself, and says that it is done when it has been through it
        scripts, probe = [], False
        shot = [e for e in entries if e.get("host")]
        if not shot:
            problems.append("no picture of the host's screens")
        for entry in shot:
            path = folder / entry["file"]
            fault = _fault(path)
            if fault or path in fresh:
                problems.append(f"no picture of {entry['host']}: {path}: {fault or 'it is given for two'}")
            else:
                fresh.append(path)
    for script in dict.fromkeys(scripts):
        mine = [e for e in entries if e.get("script") == script]
        if not os.path.isfile(script):
            problems.append(f"missing script {script}")
            continue
        for moment in moments:
            for yaw in directions:
                found = [e for e in mine if same(e.get("time"), moment) and same(e.get("yaw"), yaw)]
                path = folder / found[-1]["file"] if found else None
                label = moment if isinstance(moment, str) else f"t={moment:g}"
                fault = None if path is None else _fault(path)
                if path is None or fault:
                    problems.append(f"no picture of {script} at {label}, yaw {yaw:g}" + (f": {path}: {fault}" if fault else ""))
                    continue
                asked = (script, moment if isinstance(moment, str) else kept(moment), kept(yaw))
                # by its name as a Mac's disk reads it, where capitals do not tell files apart
                first = claimed.setdefault(found[-1]["file"].lower(), asked)
                if first != asked:
                    problems.append(f"{path} is given both for {script} at {label}, yaw {yaw:g} and for another capture")
                elif path not in fresh:
                    fresh.append(path)
        problems += _unseen(Path(script), mine)
        census = [e for e in mine if e.get("census")]
        if not census:
            problems.append(f"no census of {script}")
        elif not census[-1].get("settled"):
            problems.append(f"{script} never settled: its final picture and census are of an unfinished world")
    if probe:
        path = folder / "probe.png"
        made = any(e.get("probe") for e in entries)
        fault = _fault(path) if made else None
        if made and not fault:
            fresh.append(path)
        else:
            problems.append("no instancing probe" + (f": {path}: {fault}" if fault else ""))

    print(f"made by this run ({len(fresh)} pictures):")
    for path in fresh:
        print(f"  {path}")
    for name in ("census.ndjson", "manifest.ndjson"):
        if entries and (folder / name).is_file():
            print(f"  {folder / name}")
    for problem in problems:
        print(f"FAILED: {problem}")
    return 1 if problems else 0


MARKER = ".imaginevr-run"      # as in Profile.cs


def _refusal(folder: Path) -> str | None:
    """Why what is there is not a run's own to clear away, or None: Profile.Clear goes by the same rules."""
    marker = folder / MARKER
    if folder.is_symlink():
        return "it is a link to somewhere else"
    if not folder.is_dir():
        return "it is not a run's folder"
    try:
        ours = not marker.is_symlink() and marker.read_text(encoding="utf-8").strip() == folder.name
    except (OSError, ValueError):
        ours = False
    return None if ours else f"no run called {folder.name} has marked it as its own"


def clear(root: Path) -> int:
    """Clears away the folders that runs made for themselves in `root`, and then `root`. If anything else is there, nothing is touched."""
    if root.is_symlink():
        print(f"FAILED: refusing to clear {root}: it is a link to somewhere else")
        return 1
    if not root.exists():
        return 0
    if not root.is_dir():
        print(f"FAILED: refusing to clear {root}: it is not a folder")
        return 1
    runs = sorted(each for each in root.iterdir() if each.name != ".DS_Store")      # (that is only the Finder's)
    refused = [(run, why) for run in runs if (why := _refusal(run))]
    for run, why in refused:
        print(f"FAILED: refusing to clear {run}: {why}")
    if refused:
        print("nothing was touched: see whose that is and clear it by hand, or give another $CHECK_OUT")
        return 1
    for run in runs:
        for each in sorted(run.iterdir()):
            if each.name == MARKER:
                continue
            if each.is_dir() and not each.is_symlink():
                shutil.rmtree(each)     # (which takes a link in it for what it is, and leaves what it leads to)
            else:
                each.unlink()
        (run / MARKER).unlink()         # last, so that a clearing that was cut short can be gone on with
        run.rmdir()
    (root / ".DS_Store").unlink(missing_ok=True)
    root.rmdir()
    return 0


def main(argv: list[str]) -> int:
    if len(argv) == 2 and argv[0] == "lock":
        return lock(int(argv[1]))
    if len(argv) >= 3 and argv[0] == "limit":
        return limit(float(argv[1]), argv[2:])
    if len(argv) == 2 and argv[0] == "clear":
        return clear(Path(argv[1]))
    if len(argv) >= 7 and argv[0] == "verify":
        return verify(Path(argv[1]), argv[2], int(argv[3]), argv[4], argv[5], argv[6] == "1", argv[7:])
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
