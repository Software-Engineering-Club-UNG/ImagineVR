"""What of a trace is written (#323): the cases of shared/hosted-trace.json that all three writers are held to."""

import json
from pathlib import Path

import pytest

from imagine import keep
from imagine.keep import Keeper
from test_hosted_turns import names

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-trace.json").read_text(encoding="utf-8"))


def line(at: float, event: str, details: dict, more: dict | None = None) -> dict:
    more = more or {}
    return {"event": event, "monotonic_ms": at, "details": details, **({"request_id": more["request"]} if "request" in more else {}), **({"action": more["action"]} if "action" in more else {})}


def many(steps: list) -> list:
    """`["many", ms, count, event, details]` is that many, a millisecond apart."""
    return [each for step in steps for each in ([[step[1] + n, step[3], step[4]] for n in range(step[2])] if step[0] == "many" else [step])]


@pytest.mark.parametrize("case", **names(SAID["keeping"]))
def test_what_is_written(case):
    keeper, out = Keeper(), []
    for each in many(case["in"]):
        out += getattr(keeper, each[0])(each[1]) if each[0] in ("tick", "keep", "close") else keeper.takes(line(*each))
    want = many(case["out"])
    assert [[each["monotonic_ms"], each["event"]] for each in out] == [each[:2] for each in want]
    for got, (_, _, details) in zip(out, want):
        assert {name: got["details"].get(name) for name in details} == details, got


@pytest.mark.parametrize("bytes_each", [10, 5_000])
def test_what_is_held_in_memory_has_a_limit(bytes_each):
    keeper = Keeper()
    for n in range(2000):
        keeper.takes(line(n, "applied", {"changes": 1, "more": "x" * bytes_each}))
    assert len(keeper._held) <= keep.MOST_HELD and keeper._bytes <= keep.MOST_HELD_BYTES and keeper._held[-1][0]["monotonic_ms"] == 1999
    assert (len(keeper._held) == keep.MOST_HELD) == (bytes_each == 10)
