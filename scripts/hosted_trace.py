#!/usr/bin/env python3
"""Joins the traces that the headset, the Mac's world and its service wrote of a hosted game.

    python3 scripts/hosted_trace.py FILE_OR_FOLDER...          # each game as one timeline
    python3 scripts/hosted_trace.py --json FILE_OR_FOLDER...   # the same for a program

The headset's come with `scripts/headset_log.py pull`, the Mac's are in `trace/` in the service's folder. docs/hosted-play.md, "Traces",
says what is in them. Nobody's time of day is believed: a duration is from one process alone, and what is said about two is a range.
What nobody wrote down is unknown, and never 0.
"""

from __future__ import annotations

import json
import re
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "openrouter-api"))     # the reading and joining are the server's too

from imagine import held  # noqa: E402
from imagine.joined import _ID, _WORD, Game, _event, _number, _word, join, read  # noqa: E402, F401 - the tests take them from here

# ---------------------------------------------------------------------------- for people

def _ms(value) -> str:
    if value is None:
        return "unknown"
    if isinstance(value, list):
        low, high = value
        return f"{(low + high) / 2:.0f} ms ± {(high - low) / 2:.0f}" if high - low >= 1 else f"{low:.0f} ms"
    return f"{value:.0f} ms"


def _about(e: dict) -> str:
    said = [f"{name} {_word(value) or (value if _number(value) else '?')}" for name, value in e["details"].items() if _WORD.fullmatch(name) and value is not None]
    named = [f"{short} {e[name]}" for name, short in (("epoch", "epoch"), ("world_generation", "world"), ("revision", "rev"), ("action", "action"), ("attempt", "attempt")) if type(e.get(name)) is int]
    if isinstance(e.get("request_id"), str) and _ID.fullmatch(e["request_id"]):
        named.append(f"request {e['request_id'][:6]}")
    return ", ".join(said) + (f"  ({', '.join(named)})" if named else "")


def tell(joined: dict, texts, everything: bool = False) -> list[str]:
    events = {e["event_id"]: e for its in read(texts)[0].values() for e in its}
    out = [f"{joined['repeated']} events were there more than once, and count once. {joined['unreadable']} lines could not be read."]
    for game in joined["games"]:
        out += ["", f"game {game['game']}"]
        for one in game["processes"]:
            more = [f"{one['missing']} missing"] + [f"{count} left out: {why or '?'}" for why, count in one["dropped"].items()] + [f"its time of day moved by {jump['ms'] / 1000:+.1f} s" for jump in one["clock_moved"]]
            build = one["build"] if re.fullmatch(r"[0-9A-Za-z.+_-]{1,64}", one["build"]) else "?"
            out.append(f"  {one['role']:8} {one['process'][:6]}  build {build}, {one['events']} events, " + ", ".join(more) + ("" if one["clock_known"] else ", its clock is unknown: only the order holds"))
        out.append("  what happened, in seconds on the service's clock")
        for each in game["timeline"]:
            e = events[each["id"]]
            if e["event"] in ("sample", "health", "clock") and not everything:
                continue
            when = "        ?       " if each["ms"] is None else f"{sum(each['ms']) / 2000:9.3f}" + (f" ±{(each['ms'][1] - each['ms'][0]) / 2000:.3f}" if each["ms"][1] - each["ms"][0] >= 1 else "       ")
            out.append(f"    {when:16} {e['device_role']:8} {e['event']}  {_about(e)}")
        for a in game["actions"]:
            out.append(f"  action {a['action']} ({a['do'] or '?'}, {a['code'] or 'outcome unknown'}): from the hand to its answer {_ms(a['input_to_confirmed_ms'])}, to the world {_ms(a['input_to_acted_ms'])}, "
                       f"from the world to the picture {_ms(a['committed_to_applied_ms'])}")
        for r in game["requests"]:
            out.append(f"  request {r['request'][:6]} attempt {r['attempt'] or '?'} ({r['outcome'] or 'outcome unknown'}{', ' + r['code'] if r['code'] else ''}), {'?' if r['calls'] is None else r['calls']} asked of a provider: transcription {_ms(r['transcription_ms'])}, first token {_ms(r['dispatched_to_first_token_ms'])}, "
                       f"then placed {_ms(r['first_token_to_placed_ms'])}, then shown {_ms(r['placed_to_shown_ms'])}; from the asking to the first thing shown {_ms(r['asked_to_shown_ms'])}, to when it could be used {_ms(r['asked_to_usable_ms'])}")
        for each in game["away"]:
            out.append(f"  away ({each['why'] or '?'}) for {_ms(each['ms'])}, then {each['until'] or 'unknown'}")
        for each in game["saves"]:
            out.append(f"  save: {each['outcome'] or 'outcome unknown'} after {_ms(each['ms'])}")
    return out


def main() -> None:
    args = sys.argv[1:]
    wants = [a for a in args if not a.startswith("--")]
    if not wants or set(args) - set(wants) - {"--json", "--all"}:
        sys.exit(__doc__)
    files = [file for each in map(Path, wants) for file in (sorted(each.glob("trace-*.ndjson")) if each.is_dir() else [each])]
    if not files:
        sys.exit("there is no trace in it")
    texts = [file.read_text(encoding="utf-8", errors="replace") for file in files]
    left = [file for each in map(Path, wants) if each.is_dir() for file in sorted(each.glob("held-*.ndjson"))]          # of a process that was killed
    found = [(file.name, file.read_text(encoding="utf-8", errors="replace"), file.stat().st_mtime) for file in left]
    if fresh := [name for name, _, changed in found if time.time() - changed < held.LEFT_AFTER]:
        print(f"{len(fresh)} held files were changed in the last {held.LEFT_AFTER:.0f} s and are left alone: their game may still be running. Ask again.", file=sys.stderr)
    texts += held.taken_in(texts, found, time.time()).values()
    joined = join(texts)
    print(json.dumps(joined, indent=1) if "--json" in args else "\n".join(tell(joined, texts, "--all" in args)))


if __name__ == "__main__":
    main()
