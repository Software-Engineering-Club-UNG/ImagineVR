#!/usr/bin/env python3
"""Reads the session logs the app keeps on the headset.

    python3 scripts/headset_log.py pull            # copy every log off the plugged-in headset, show the newest
    python3 scripts/headset_log.py pull beta       # the same of the beta, which is an app of its own
    python3 scripts/headset_log.py show [file]     # print one log as a timeline (newest pulled one by default)
    python3 scripts/headset_log.py show --all      # ...including the two-second position samples
    python3 scripts/headset_log.py trace [file] --server server.log
                                                   # each request from the asking to the end, on both sides

Needs `adb` for `pull`. Logs land in headset-logs/, which Git ignores: they contain what people said.
"""

from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path

DEVICE = "/sdcard/Android/data/%s/files/logs"
APPS = {"": "com.hacklanta.imaginevr", "beta": "com.hacklanta.imaginevr.beta"}
LOCAL = Path(__file__).resolve().parent.parent / "headset-logs"


def pull(edition: str = "") -> None:
    if edition not in APPS:
        sys.exit(f"there is no edition called {edition}: pull, or pull beta")
    LOCAL.mkdir(exist_ok=True)
    done = subprocess.run(["adb", "pull", DEVICE % APPS[edition] + "/.", str(LOCAL)], text=True, capture_output=True)
    print((done.stdout or done.stderr).strip())
    if done.returncode != 0:
        sys.exit("adb could not copy the logs: is the headset plugged in, awake, and allowed to debug?")


def newest() -> Path:
    files = sorted(LOCAL.glob("session-*.ndjson"))
    if not files:
        sys.exit(f"no logs in {LOCAL}; run `pull` first")
    return files[-1]


def one_line(e: dict) -> str | None:
    """What one log entry means, in a few words. None for entries that are only noise."""
    k = e["kind"]
    if k == "start":
        return f"APP STARTED  {e.get('device')}, server {e.get('server')} ({e.get('settings_from')})"
    if k == "server":
        return f"server {'ONLINE' if e.get('online') else 'OFFLINE'}  {e.get('health') or ''}"
    if k == "press":
        return f"pressed {e.get('button')}" + (f" (holding {e['holding']})" if e.get("holding") else "")
    if k == "voice":
        extra = ", ".join(f"{n} {e[n]}" for n in ("seconds", "why", "loudest") if e.get(n) is not None)
        return f"voice: {e.get('what')}" + (f" ({extra})" if extra else "")
    if k == "send":
        pose = f", user at {e['pose']}" if e.get("pose") else ""
        return f"-> turn {e.get('turn')} sent{pose}  {e.get('text') or '(audio, %s bytes)' % e.get('bytes')}"
    if k == "recv":
        return f"<- {e.get('line')}" + ("" if e.get("understood") else "   [NOT UNDERSTOOD]")
    if k == "reply":
        return (f"turn {e.get('turn')} over: http {e.get('status')}, {e.get('lines')} lines in {e.get('seconds')}s"
                + ("" if e.get("finished") else f"   [NO `done`: {e.get('result')} {e.get('error') or ''}]"))
    if k == "play":
        return None  # the same statements as `recv`, at the moment they were applied
    if k == "placed":
        where = f"{e.get('metres_from_user')} m away, {e.get('degrees_from_gaze')} deg from where they looked"
        flags = "".join([
            "   [STAND-IN BOX: not in the library]" if e.get("stand_in") else "",
            # a scatter is logged by its middle and a ride by its seat: both are where the user stands
            "   [NOT IN VIEW]" if not e.get("in_view") and not e.get("problem") and e.get("op") not in ("scatter", "ride") else "",
            f"   [{e['problem']}]" if e.get("problem") else "",
        ])
        swap = "" if e.get("asked") == e.get("used") or not e.get("used") else f" (asked for {e.get('asked')})"
        return f"   {e.get('op')} {e.get('used') or e.get('asked')}{swap}: {where}{flags}"
    if k == "grab":
        return f"{e.get('hand')} hand: {e.get('result')} {e.get('asset') or ''} {('by ' + e['how']) if e.get('how') else ''}".rstrip()
    if k == "release":
        return f"{e.get('hand')} hand let go of {e.get('asset')}" + (" (thrown)" if e.get("thrown") else "")
    if k == "recover":
        return f"returned {e.get('asset')} to reach: {e.get('why')} ({e.get('from')} -> {e.get('to')})"
    if k == "terminal":
        return "terminal tucked away" if e.get("collapsed") else "terminal opened"
    if k == "reset":
        return f"RESET {e.get('what')}" + (f" ({e['why']})" if e.get("why") else "")
    if k == "home":
        return f"user brought to the middle (moved {e.get('moved')} m, turned {e.get('turned')} deg)"
    if k == "hint":
        return f"hint shown: {e.get('what')}" + (f" ({e['asset']})" if e.get("asset") else "")
    if k == "unity":
        text = f"UNITY {e.get('level')}: {e.get('text')}"
        return text + ("\n" + str(e["stack"]).rstrip() if e.get("stack") else "") if e.get("level") != "info" else text
    if k == "state":
        return (f"at {e.get('head')} facing {e.get('yaw')}, {e.get('fps')} fps, {'dark room' if e.get('dark') else 'in a world'}"
                f"{', passthrough' if e.get('passthrough') else ''}"
                f"{', riding ' + e['riding'] if e.get('riding') else ''}"
                f"{', stick %s, moving %s m/s' % (e.get('stick'), e.get('speed')) if e.get('stick') else ''}, terminal {e.get('terminal')}"
                f"{' (tucked away)' if e.get('collapsed') else ''}, holding {e.get('left')}/{e.get('right')}")
    rest = {n: v for n, v in e.items() if n not in ("t", "clock", "kind")}
    return f"{k}: {json.dumps(rest, ensure_ascii=False)}"


def show(path: Path, everything: bool) -> None:
    print(f"# {path}")
    for raw in path.read_text(encoding="utf-8").splitlines():
        if not raw.strip():
            continue
        try:
            e = json.loads(raw)
        except json.JSONDecodeError:
            print(f"?? {raw}")
            continue
        if e.get("kind") == "state" and not everything:
            continue
        text = one_line(e)
        if text is not None:
            print(f"{e.get('clock', ''):12} {e.get('t', 0):8.2f}  {text}")


# ---------------------------------------------------------------------------- one request, on both sides
#
# A request has a name made of chance, which the headset sends with every attempt at it and both write down. The two
# clocks are not set by each other, so every time here is from one of them alone: the headset's from the asking, the
# server's from when that attempt reached it. Nothing that was said, and no name of a save, is printed.

_USED = re.compile(r"turn of \S+ used (\{.*\})\s*$")
_AWAY = re.compile(r"turned away: .*\(request ([0-9a-f]+) attempt (\d)\)")

# what the server marks in a turn (budget.py), in the order it comes to them
SERVER_STAGES = (("waited", "its turn came"), ("transcribed", "heard"), ("first_token", "first token"), ("first_edit", "first edit sent"),
                 ("usable", "all it takes sent"), ("done", "done sent"))


def entries(path: Path) -> list[dict]:
    found = []
    for raw in path.read_text(encoding="utf-8", errors="replace").splitlines():
        try:
            e = json.loads(raw)
        except json.JSONDecodeError:
            continue
        if isinstance(e, dict) and "kind" in e:
            found.append(e)
    return found


def server_attempts(lines) -> dict[str, dict[int, dict]]:
    """request -> attempt -> what the server's log says of it."""
    found: dict[str, dict[int, dict]] = {}
    for line in lines:
        if used := _USED.search(line):
            try:
                turn = json.loads(used[1])
            except json.JSONDecodeError:
                continue
            if turn.get("request"):
                found.setdefault(turn["request"], {})[turn.get("attempt", 1)] = turn
        elif away := _AWAY.search(line):
            found.setdefault(away[1], {})[int(away[2])] = {"outcome": "turned away: the server did not know the place"}
    return found


def _after(seconds) -> str:
    """A time, or that there is none: never 0 for what did not happen or was not written down."""
    if not isinstance(seconds, (int, float)):
        return "unknown"
    return "never" if seconds < 0 else f"+{seconds:.2f}s"


def _ending(reply: dict) -> str:
    if reply.get("result") == "timed out":
        return "timed out"
    if reply.get("finished"):
        return f"answered (http {reply.get('status')})"
    return f"not finished (http {reply.get('status')}, {reply.get('result')})"


def trace(headset: list[dict], server: list[str]) -> list[str]:
    """A timeline for each request, in the order the headset asked (then those only the server knows of)."""
    asked: dict[str, list[dict]] = {}
    unnamed = 0
    for e in headset:
        if e.get("request"):
            asked.setdefault(e["request"], []).append(e)
        elif e.get("kind") == "send" and "turn" in e:
            unnamed += 1
    theirs = server_attempts(server)
    out = []
    for request in [*asked, *(r for r in theirs if r not in asked)]:
        mine = asked.get(request, [])

        def last(kind: str, attempt: int | None = None) -> dict | None:
            return next((e for e in reversed(mine) if e["kind"] == kind and (attempt is None or e.get("attempt") == attempt)), None)

        attempts = sorted({e["attempt"] for e in mine if e["kind"] in ("send", "reply") and e.get("attempt")} | set(theirs.get(request, {})))
        played, stopped = last("played"), last("stop") or last("withdraw")
        final = attempts and theirs.get(request, {}).get(attempts[-1], {}).get("outcome")
        if played and played.get("outcome"):
            outcome = played["outcome"]
        elif stopped:
            outcome = "stopped by the user"
        elif final:
            outcome = f"{final} (the server's word: the headset did not write down the end)"
        else:
            outcome = "unknown"
        out.append(f"request {request}: {outcome}" + ("" if mine else "   [no headset log of it]"))
        for attempt in attempts:
            out.append(f"  attempt {attempt}")
            sent, reply = last("send", attempt), last("reply", attempt)
            if sent or reply:
                sent, reply = sent or {}, reply or {}
                out.append(f"    headset, from the asking: sent {_after(sent.get('waited'))}, first line of the reply {_after(reply.get('first'))}, "
                           + (_ending(reply) if reply else "no end of the reply written down"))
            else:
                out.append("    headset: nothing written down")
            turn = theirs.get(request, {}).get(attempt)
            if turn is None:
                out.append("    server: no log of it")
            elif "seconds" not in turn:
                out.append(f"    server: {turn['outcome']}")
            else:
                seconds = turn["seconds"]
                out.append("    server, from when it got it: " + ", ".join(f"{words} {_after(seconds.get(key))}" for key, words in SERVER_STAGES
                                                                            if key in seconds) + f"; {turn.get('outcome')}")
        if any(e["kind"] == "send" and e.get("result") == "server behind" for e in mine):
            out.append("  not sent: the server could not be given the place")
        if mine:
            p = played or {}
            usable = p.get("usable", (last("usable") or {}).get("seconds"))
            # -1 is what the headset writes for what never came; with no `played` it is not known either way
            out.append(f"  headset, from the asking: first placement {_after(p.get('built'))}, first usable action "
                       + (_after(usable) if usable != -1 else "not known") + f", end of playback {_after(p.get('seconds'))}")
    if unnamed:
        out.append(f"{unnamed} sent without a request id (an older app): see `show` for those")
    if not out:
        out.append("no requests in these logs")
    return out


def main() -> None:
    args = sys.argv[1:]
    if args[:1] == ["trace"]:
        args, servers = args[1:], []
        while "--server" in args:
            i = args.index("--server")
            servers += Path(args[i + 1]).read_text(encoding="utf-8", errors="replace").splitlines()
            del args[i:i + 2]
        print("\n".join(trace(entries(Path(args[0]) if args else newest()), servers)))
        return
    everything = "--all" in args
    args = [a for a in args if a != "--all"]
    command = args[0] if args else "show"
    if command == "pull":
        pull(args[1] if len(args) > 1 else "")
        show(newest(), everything)
    elif command == "show":
        show(Path(args[1]) if len(args) > 1 else newest(), everything)
    else:
        sys.exit(__doc__)


if __name__ == "__main__":
    main()
