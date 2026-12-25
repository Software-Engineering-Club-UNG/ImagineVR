"""
Sessions that are written out as the three ends would write them, each with one fault (#324): for the tests of the notes, and to be read by
somebody who is to find the fault from the page alone.
"""

import datetime
import json
from pathlib import Path

SID = "a3f0c4417b2e9d05"
PROCESS = {"headset": "7d1e4a90c2b35f68", "host": "2c9b61f0ad84e317", "service": "f4506d28b19c7ae3"}
CATEGORY = {"paired": "session", "link": "session", "unclosed": "session", "room": "session", "clock": "session", "input": "action", "confirmed": "action", "acted": "action", "committed": "action", "applied": "action",
            "asked": "turn", "transcribed": "turn", "dispatched": "turn", "first_token": "turn", "turn_over": "turn", "first_placed": "turn", "first_shown": "turn", "usable": "turn",
            "saved": "save", "health": "health", "sample": "health"}
BEGAN = datetime.datetime(2026, 12, 20, 18, 0, tzinfo=datetime.timezone.utc)


class Session:
    """Times are in ms since the headset was paired."""

    def __init__(self):
        self.lines: list[tuple[int, str, str, dict, dict]] = []

    def add(self, at: int, role: str, event: str, more: dict | None = None, **details):
        self.lines.append((at, role, event, details, more or {}))

    def begins(self):
        self.add(0, "service", "paired", way="device")
        for role in ("headset", "host"):
            self.add(50, role, "clock", low_ms=0, high_ms=0, to=PROCESS["service"])
        self.add(100, "service", "link", what="open")
        self.add(100, "headset", "link", what="open")
        self.add(200, "service", "room", state="connected", why=None)
        self.add(2_000, "service", "room", state="active", why=None)

    def wish(self, at: int, n: int, *, speech: float = 0.7, shown: int = 3_500, usable: int = 4_200):
        """Asked at `at`, and everything that comes of it."""
        of = {"request_id": f"{n:016x}"}
        heard = at + round(speech * 1000)
        self.add(at, "headset", "asked", of)
        self.add(heard, "service", "transcribed", of, seconds=speech, outcome="heard")
        self.add(heard + 80, "service", "dispatched", of, call=1, who="director")
        self.add(heard + 1_100, "service", "first_token", of, call=1, who="director")
        placed = heard + shown - 250
        self.add(placed, "host", "first_placed", of)
        self.add(placed, "host", "committed", changes=3, bytes=900)
        self.add(placed + 100, "headset", "applied", changes=3, bytes=900)
        self.add(heard + shown, "headset", "first_shown", of)
        self.add(heard + usable, "headset", "usable", of)
        self.add(heard + max(usable, 4_000) + 600, "service", "turn_over", of, seconds=round((max(usable, 4_000) + 600) / 1000, 1), outcome="done", code=None, calls=1)

    def hand(self, at: int, do: str, code: str = "done", n: int = 1):
        self.add(at, "headset", "input", {"action": n}, do=do)
        self.add(at + 30, "host", "acted", {"action": n}, do=do, code=code)
        self.add(at + 75, "headset", "confirmed", {"action": n}, do=do, code=code)

    def minutes(self, many: int):
        """What the headset says of itself once a minute."""
        for n in range(1, many + 1):
            self.add(n * 60_000 - 200, "headset", "health", seconds=60, frames=4310 + n % 3 * 3, slow_frames=n % 2, poses=4300, answered_ms=58, answered_ms_worst=130)

    def write(self, data: Path, session: str = SID) -> Path:
        (data / "trace").mkdir(parents=True, exist_ok=True)
        written: dict[str, list[str]] = {}
        for at, role, event, details, more in sorted(self.lines, key=lambda line: line[0]):
            lines = written.setdefault(role, [])
            stamp = (BEGAN + datetime.timedelta(milliseconds=at)).isoformat(timespec="milliseconds").replace("+00:00", "Z")
            lines.append(json.dumps({"schema_version": 1, "build_id": "1.0.0-beta", "session_id": session, "device_role": role, "process_id": PROCESS[role], "sequence": len(lines) + 1,
                                     "event_id": f"{session}-{PROCESS[role]}-{len(lines) + 1}", "timestamp_utc": stamp, "monotonic_ms": 500_000 + at, "category": CATEGORY[event], "event": event,
                                     "severity": "info", "details": details, **more}))
        for role, lines in written.items():
            (data / "trace" / f"trace-{session}-{role}-{PROCESS[role]}.ndjson").write_text("\n".join(lines) + "\n", encoding="utf-8")
        return data


def door_seen_before_it_opens() -> Session:
    it = Session()
    it.begins()
    it.wish(8_000, 1)
    it.hand(20_000, "grab")
    it.hand(23_000, "release", n=2)
    it.wish(70_000, 2, shown=3_400, usable=7_600)
    for n, at in enumerate((74_500, 75_600, 76_900), 3):
        it.hand(at, "door", "no_such", n=n)
    it.hand(78_900, "door", n=6)
    it.wish(150_000, 3)
    it.hand(170_000, "grab", n=7)
    it.minutes(4)
    return it


def line_lost_every_minute() -> Session:
    it = Session()
    it.begins()
    it.wish(9_000, 1)
    it.hand(30_000, "grab")
    for n in range(6):
        at = 61_000 + n * 60_000 + n * 150
        it.add(at, "headset", "link", what="closed", code=None)
        it.add(at + 240, "service", "link", what="closed", code=None)
        it.add(at + 260, "service", "room", state="suspended", why="closed")
        back = at + 3_200 + n % 3 * 300
        it.add(back, "headset", "link", what="open")
        it.add(back + 40, "service", "link", what="open")
        it.add(back + 90, "service", "room", state="active", why=None)
    it.wish(100_000, 2)
    it.wish(280_000, 3)
    it.minutes(7)
    return it


def speech_takes_nine_seconds() -> Session:
    it = Session()
    it.begins()
    for n, (at, speech) in enumerate(((8_000, 8.9), (60_000, 9.3), (125_000, 9.1), (200_000, 9.6)), 1):
        it.wish(at, n, speech=speech)
        it.hand(at + 25_000, "grab", n=n)
    it.minutes(4)
    return it


READ = (door_seen_before_it_opens, line_lost_every_minute, speech_takes_nine_seconds)
