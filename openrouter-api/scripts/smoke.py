"""Check a running server understands the things people actually say.

    uv run scripts/smoke.py                              # the server on this machine
    IMAGINE_URL=http://127.0.0.1:8080 uv run scripts/smoke.py

Run it after setting OPENROUTER_API_KEY, and after changing the prompts.
Each scenario is a fresh session, sent the headers the headset sends. There are two profiles:
`modern` is the shipping app (the third version of the language, with generated pictures);
`legacy` is an app from before it, which must still be answered in words it knows.
Every turn of a conversation is checked, and a scenario stops at the first one that is wrong.
Exit code 0 means every check passed. The app token is never printed.
"""

from __future__ import annotations

import json
import os
import sys
import time
import uuid

import httpx

# TurnClient.Capabilities: what the app offers where the picture shaders run, and what an older one did
PROFILES = {
    "modern": "structures-v1,structures-v2,play-v1,saves-v2,edits-v1,style-v1,prefs-v1,ready-v1,locks-v1,gen-v1,goal-v1",
    "legacy": "structures-v1,structures-v2",
}
# what only the third version of the language has: an older app would not know what to do with these
V3_ONLY = {"road", "zone", "var", "hud", "stage", "fx", "sfx", "music", "speak", "narrate", "story", "sculpt", "joint", "saves"}
BUILDS = {"sky", "terrain", "make", "spawn", "scatter", "give", "ride", "weather", "clear", "when"}


def ops(stmts):
    return [s.get("op") for s in stmts]


def built(stmts):
    return bool(BUILDS & set(ops(stmts)))


def nothing_built(stmts):
    return not built(stmts)


def has(op, **fields):
    def check(stmts):
        return any(s.get("op") == op and all(s.get(k) == v for k, v in fields.items()) for s in stmts)
    return check


def alive(stmts):
    """Something the user can fight or chase: living creatures."""
    return any(s.get("behavior") in ("chase", "wander", "flee") for s in stmts)


def count(op, at_least):
    return lambda stmts: sum(s.get("op") == op for s in stmts) >= at_least


def made_and_used(op):
    """A thing the catalog lacks was made from parts, with some care, and then put to use."""
    def check(stmts):
        made = {s["name"]: len(s["parts"]) for s in stmts if s.get("op") == "make"}
        return any(s.get("op") == op and s.get("asset") in made and made[s["asset"]] >= 8 for s in stmts)
    return check


def every(*checks):
    return lambda stmts: all(c(stmts) for c in checks)


def deep(stmts):
    """A first build has a sky, ground with character, several kinds of scenery, life, and something to do."""
    return (has("sky")(stmts) and has("terrain")(stmts) and count("scatter", 4)(stmts) and alive(stmts)
            and any(s.get("physics") or s.get("op") in ("give", "ride", "when") for s in stmts))


def character(stmts):
    """The id of someone in these statements who can be spoken to."""
    return next((s["id"] for s in stmts if s.get("op") == "spawn" and s.get("id") and (s.get("persona") or s.get("name"))), None)


def gentle(stmts):
    return has("sky")(stmts) and "clear" not in ops(stmts) and "terrain" not in ops(stmts)


# A turn is (what is sent, what its answer must be like). What is sent is the user's words, or a story
# event from the world, or words to a character an earlier turn made.
def event(note):
    return {"event": note}


def to_character(text):
    return {"talk": text}


CASES = [
    ("small talk builds nothing", [("Hello man hows it going", nothing_built)]),
    ("a reaction builds nothing", [("whoa this is so cool", nothing_built)]),
    ("a question gets an answer and builds nothing", [("what can you do", every(nothing_built, has("say")))]),
    # the director, the detail pass and the play pass all answer: a game to play, and one closing word
    ("a place has depth and something to do", [("put me in a misty pine forest by a lake",
                                               every(deep, has("when"), lambda s: ops(s).count("say") == 1))]),
    ("a city to drive through", [("take me to a street in tokyo at night and let me drive",
                                 every(has("ride"), count("scatter", 3), lambda s: any(x.get("solid") for x in s)))]),
    ("a gun the catalog lacks is made, in detail, and fires", [("give me an AK-47",
        every(made_and_used("give"), lambda s: any(x.get("op") == "make" and "fires" in x for x in s)))]),
    ("a ride nobody has seen before", [("let me ride a giant rubber duck with wheels", made_and_used("ride"))]),
    ("the world reacts", [("a field with sheep", built),
                          ("when I shoot a sheep make it explode into confetti", every(has("when", event="hit"), lambda s: "clear" not in ops(s)))]),
    ("an activity from loose physics, with no special mode", [("set up ten pin bowling",
        lambda s: any(x.get("physics") for x in s) and any("pin" in str(x.get("asset")) for x in s))]),
    ("a game keeps score", [("a shooting gallery where I score points", every(has("var"), has("hud"), has("when")))]),
    ("getting in and out of a car", [("a farm", built), ("put me in a car", has("ride")), ("ok let me out", has("ride", asset="none"))]),
    ("a small change does not rebuild", [("a beach", built), ("make it sunset", gentle)]),
    ("unhappy means more depth, not a question", [("a beach", built),
        ("it's kind of empty and boring", every(count("scatter", 2), lambda s: "clear" not in ops(s)))]),
    ("something to hold", [("give me a sword", has("give", asset="sword"))]),
    ("a character answers for themselves", [("a village square with a baker called Bob I can talk to", character),
        (to_character("what are you baking today?"), every(has("speak"), lambda s: "clear" not in ops(s) and "terrain" not in ops(s)))]),
    ("the story goes on when something happens in it", [("I'm a knight on a quest to rescue a princess from a dragon", built),
        (event("the knight has slain the dragon at the foot of the tower: bring out the princess"), lambda s: bool({"spawn", "speak", "narrate", "say"} & set(ops(s))))]),
]

COMPATIBILITY = [
    ("an older app is still answered", [("give me a sword", has("give", asset="sword"))]),
    ("an older app can change what it built", [("a beach", built), ("make it sunset", gentle)]),
]


def turn(client, base, headers, body):
    """One request: its statements, the seconds to the first that shows anything, and to the end."""
    stmts, first = [], None
    started = time.perf_counter()
    with client.stream("POST", f"{base}/v1/turn", headers=headers, json=body) as response:
        if response.status_code != 200:
            raise RuntimeError(f"HTTP {response.status_code}: {response.read().decode('utf-8', 'replace')[:200]}")
        for line in response.iter_lines():
            if line.strip():
                stmt = json.loads(line)
                if not isinstance(stmt, dict) or "op" not in stmt:
                    raise RuntimeError("a line that is not a statement")
                if first is None and stmt["op"] not in ("status", "transcript"):
                    first = time.perf_counter() - started
                stmts.append(stmt)
    return stmts, first or 0.0, time.perf_counter() - started


def wrong_with(stmts, check, profile):
    """Why this turn's answer will not do, or None."""
    errors = [str(s.get("message", "")) for s in stmts if s.get("op") == "error"]
    if errors:
        return "error: " + errors[0]
    done = [s for s in stmts if s.get("op") == "done"]
    if len(done) != 1:
        return f"{len(done)} `done` statements, not one"
    if stmts[-1] is not done[0]:
        return "statements after `done`"
    if done[0].get("outcome") in ("failed", "not_understood"):
        return f"the turn ended {done[0]['outcome']}"
    if profile == "legacy":
        unknown = sorted(V3_ONLY & set(ops(stmts))) + (["image_url"] if any("image_url" in s for s in stmts) else [])
        if unknown:
            return "an older app was sent " + ", ".join(unknown)
    if not check(stmts):
        return "not what was asked for"
    return None


def scenario(client, base, headers, profile, turns):
    """Plays one conversation: (None or what failed and where, the timing of each turn, the last statements)."""
    so_far, timings, stmts = [], [], []
    for number, (said, check) in enumerate(turns, 1):
        sent = headers
        if isinstance(said, str):
            body = {"text": said}
        elif "event" in said:
            body = {"event": said["event"]}
        else:
            body = {"text": said["talk"]}
            who = character(so_far)
            if who:
                sent = {**headers, "X-Talk-To": who}
        where = f"turn {number} of {len(turns)} {json.dumps(next(iter(body.values())))}"
        stmts = []
        if isinstance(said, dict) and "talk" in said and "X-Talk-To" not in sent:
            return f"{where}: nobody has been made to talk to", timings, stmts
        try:
            stmts, first, total = turn(client, base, sent, body)
            timings.append(f"{number}: first {first:.1f}s, total {total:.1f}s")
            problem = wrong_with(stmts, check, profile)
        except Exception as exc:  # noqa: BLE001 - whatever went wrong is this turn's failure
            problem = f"{type(exc).__name__}: {exc}"
        if problem:
            return f"{where}: {problem}", timings, stmts
        so_far += stmts
    return None, timings, stmts


def run(client, base, token, suites, out=print) -> int:
    """Plays every scenario of every (profile, cases) pair and returns the process's exit code."""
    def say(text):
        out(text.replace(token, "***") if token else text)

    health = client.get(f"{base}/v1/health").json()
    say(f"{base}  model: {health.get('model')}  catalog: {health.get('catalog_version')}  stt: {health.get('stt')}  images: {health.get('images')}")
    if health.get("model") == "offline":
        say("The server has no OPENROUTER_API_KEY: there is no model to check.")
        return 1
    failed = total = 0
    for profile, cases in suites:
        say(f"-- {profile}: {PROFILES[profile]}")
        if profile == "modern" and "play-v1" not in health.get("capabilities", []):
            say("FAIL this server does not offer play-v1")
            failed += len(cases)
            total += len(cases)
            continue
        for what, turns in cases:
            headers = {"X-Client-Capabilities": PROFILES[profile], "X-App-Token": token, "X-Session-Id": uuid.uuid4().hex,
                       "Accept": "application/x-ndjson"}
            if health.get("catalog_version"):
                headers["X-Catalog-Version"] = str(health["catalog_version"])
            problem, timings, stmts = scenario(client, base, headers, profile, turns)
            total += 1
            failed += problem is not None
            say(f"{'FAIL' if problem else 'ok  '} [{profile}] {what}  ({'; '.join(timings)})")
            if problem:
                say(f"     {problem}")
                for s in stmts:
                    if s.get("op") != "status":
                        say("       " + json.dumps(s)[:160])
    say(f"{total - failed} of {total} passed")
    return 1 if failed else 0


def main() -> int:
    base = os.environ.get("IMAGINE_URL", "http://127.0.0.1:8080").rstrip("/")
    token = os.environ.get("IMAGINE_APP_TOKEN", "dev-token")
    with httpx.Client(timeout=90.0) as client:
        return run(client, base, token, (("modern", CASES), ("legacy", COMPATIBILITY)))


if __name__ == "__main__":
    sys.exit(main())
