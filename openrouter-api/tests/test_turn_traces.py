"""
Whole turns, written down: what was sent, in which order, whom that asked for what, and what the server remembers of it.

They are for changing how a turn is carried out and not what it does. After a change that is meant to do something else,
look at what is different and then write them down again:

    uv run --no-project --python 3.13 --with-requirements requirements-dev.txt python tests/test_turn_traces.py

The prompts are not in them, only who was asked. `python tests/test_turn_traces.py everything` prints them with a mark of
each prompt too, to hold two versions of the server against each other.
"""

import asyncio
import hashlib
import json
import sys
from contextlib import aclosing
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))      # run by hand, the package is not on it

from imagine import config, gen, llm, provider, stt, tts, turn
from imagine.budget import Ledger
from imagine.session import Session

from test_fanout import CATALOG, DETAIL, DIRECTOR, FINE_CAR, NEW, PLAY, PLAYBOOK, PROMPTS, who_is_asked
from test_writers import Clock

WRITTEN = Path(__file__).parent / "traces" / "turns.json"
HANGS = 1000
DOWN = llm.LLMError("down", provider.PROVIDER_DOWN, taken=False)       # turned away, so it may be asked again
SAY = {"op": "say", "text": "Here you are."}
TOWN = [{"op": "terrain", "type": "flat"}, {"op": "structure", "id": "house", "entry": "entry", "zones": [{"id": "entry", "x": 0, "z": 0, "width": 6, "depth": 6}]},
        {"op": "spawn", "id": "tom", "asset": "pirate", "at": [3, 0, 12], "persona": "Gruff."}, {"op": "spawn", "id": "car", "asset": "sports_car", "at": [8, 0, 12]},
        {"op": "var", "name": "score"}, {"op": "when", "id": "bell", "event": "press", "target": "car", "do": [{"act": "add", "var": "score"}]}]
BOB = {"op": "spawn", "id": "bob", "asset": "zzzqqq", "at": [0, 0, 5]}
MADE = {"op": "make", "name": "zzzqqq", "kind": "animal", "parts": [{"shape": "sphere"}]}
BUILT = {"director": DIRECTOR, "craft": [FINE_CAR], "detail": DETAIL, "play": PLAY}
UNPLAYABLE = [{"op": "var", "name": "gold"}, {"op": "when", "id": "p_rich", "event": "becomes", "test": "silver > 3", "do": [{"act": "win"}]},
              {"op": "when", "id": "p_hit", "event": "hit", "target": "nobody_at_all", "do": [{"act": "add", "var": "gold"}]}, {"op": "say", "text": "Get rich."}]

# name -> what the models say, and how the turn is asked for. `town` has a place standing before it; `leave` hangs up after so many statements
TURNS = {
    "build": (BUILT, {"text": "a desert highway with a muscle car"}),
    "build, with voices and pictures": ({**BUILT, "director": [{"op": "sky", "preset": "dusk", "image": "a red sky"}, *DIRECTOR[2:-1],
                                         {"op": "spawn", "id": "ad", "asset": "cube", "at": [2, 0, 9], "image": "a diner"},
                                         {"op": "spawn", "id": "tree", "asset": "pine_tree", "at": [2, 0, 12], "image": "bark"},
                                         {"op": "narrate", "text": "It is late."}, DIRECTOR[-1]]}, {"text": "a desert highway", "media": True}),
    "build, by one call": ({"director": DIRECTOR}, {"text": "a desert highway", "depth": 0}),
    "a dependency that is made": ({"director": [*TOWN[:1], BOB, {"op": "modify", "id": "bob", "tint": "#FF0000"}, SAY], "missing": [MADE]}, {"text": "meet bob"}),
    "a dependency nobody makes": ({"director": [BOB, {"op": "modify", "id": "bob", "tint": "#FF0000"}, SAY], "missing": [DOWN]}, {"text": "meet bob"}),
    "a dependency of the extras": ({**BUILT, "detail": [{**BOB, "id": "d_bob"}], "missing": [MADE]}, {"text": "a desert highway"}),
    "a writer that is blocked": ({**BUILT, "detail": [DETAIL[1], HANGS, DETAIL[2]]}, {"text": "a desert highway"}),
    "a pass and a modeller that fail": ({**BUILT, "play": [PLAY[0], llm.LLMError("down")], "craft": [llm.LLMError("down")]}, {"text": "a desert highway"}),
    "a game put right": ({**BUILT, "play": UNPLAYABLE, "repair": [{"op": "when", "id": "p_hit", "event": "hit", "target": "cactus", "do": [{"act": "add", "var": "gold"}]},
                                                                   {"op": "clear"}, {"op": "say", "text": "Shoot."}]}, {"text": "a desert highway"}),
    "a game that is not": ({**BUILT, "play": UNPLAYABLE, "repair": [llm.LLMError("down")]}, {"text": "a desert highway"}),
    "the director is cut off": ({"director": [*DIRECTOR[:5], llm.LLMError("cut")]}, {"text": "a desert highway"}),
    "the director says nothing": ({"director": [HANGS]}, {"text": "a desert highway"}),
    "asked again": ({"director": [[DOWN], [DIRECTOR[1], SAY]]}, {"text": "make it dusk", "town": True}),
    "left early": (BUILT, {"text": "a desert highway", "leave": 4}),
    "left while the extras write": ({**BUILT, "detail": [DETAIL[1], HANGS]}, {"text": "a desert highway", "leave": 12}),
    "an edit": ({"director": [{"op": "modify", "id": "car", "tint": "#00FF00"}, {"op": "think", "text": "Green."}, SAY]}, {"text": "make the car green", "town": True}),
    "an edit of nothing": ({"director": [{"op": "modify", "id": "car"}, {"op": "say", "text": "I made it green."}]}, {"text": "make the car green", "town": True}),
    "another place": ({**BUILT, "director": [{"op": "clear"}, *DIRECTOR]}, {"text": "a desert instead", "town": True, "user_state": "riding car; room hall", "play_state": "score 7"}),
    "a load": ({"director": [ROUGH := DIRECTOR[3], {"op": "saves", "act": "load", "name": "home"}, BOB, {"op": "sky", "preset": "dusk"}, SAY]}, {"text": "load home", "town": True}),
    "a question": ({"director": [{"op": "door", "id": "way", "open": True}, SAY, {"op": "clear"}]}, {"text": "how do I get in?", "town": True, "play_state": "score 7"}),
    "nothing for us": ({"director": [{"op": "ignore"}]}, {"text": "um", "town": True}),
    "nothing of use": ({"director": ["not json", {"op": 7}, {"op": "spawn"}]}, {"text": "blah", "town": True}),
    "talk": ({"npc": [{"op": "say", "text": "Arr."}, {"op": "speak", "id": "tom", "text": "Who asks?"}, {"op": "clear"}, {"op": "give", "asset": "sword"}, {"op": "sky", "preset": "dusk"}]},
             {"text": "hello", "talk_to": "tom", "town": True, "media": True}),
    "talk without an answer": ({"npc": []}, {"text": "hello", "talk_to": "tom", "town": True}),
    "an event": ({"event": [{"op": "narrate", "text": "It tolls."}, {"op": "clear"}, {"op": "structure", "id": "other", "zones": []}, {"op": "spawn", "id": "bat", "asset": "crow", "count": 3}]},
                 {"text": None, "event": "the bell rang", "town": True, "media": True}),
    "an event nothing comes of": ({"event": []}, {"text": None, "event": "the bell rang", "town": True}),
    "an older headset": ({"director": [*DIRECTOR, *PLAY]}, {"text": "a desert highway", "capabilities": "structures-v1"}),
    "said aloud": ({"director": [DIRECTOR[1], SAY]}, {"text": None, "audio": b"wav", "town": True}),
}


class Put:
    """What a test's monkeypatch does, for when there is no test."""

    def __init__(self):
        self.was = []

    def setattr(self, where, name, value, raising=True):
        self.was.append((where, name, getattr(where, name)))
        setattr(where, name, value)

    def undo(self):
        while self.was:
            setattr(*self.was.pop())


def played(put, replies, text=None, town=False, leave=None, media=False, depth=2, capabilities=NEW, everything=False, **how):
    calls, ledgers, asked = [], [], []

    async def model(system, content, model=None):
        who = "missing" if "not in the CATALOG" in content else who_is_asked(content)
        reply = replies.get(who, [])
        if reply and isinstance(reply[0], list):
            reply = reply[min(sum(c["who"] == who for c in calls), len(reply) - 1)]
        calls.append({"who": who, "options": dict(llm.options.get() or {})} |
                     ({"prompt": hashlib.sha256(f"{system}\0{content}".encode()).hexdigest()[:16]} if everything else {}))
        for line in reply:
            await asyncio.sleep(line if isinstance(line, (int, float)) else 0)
            if isinstance(line, Exception):
                raise line
            if not isinstance(line, (int, float)):
                yield line if isinstance(line, str) else json.dumps(line)

    class Kept(Ledger):
        def __init__(self, *args, **kwargs):
            super().__init__(*args, **kwargs)
            ledgers.append(self)

    async def transcribe(audio, hint="", replying=False):
        return "make it dusk"

    put.setattr(config, "OFFLINE", False)
    put.setattr(config, "DEPTH", depth)
    put.setattr(config, "TURN_SECONDS", 70)
    put.setattr(provider, "JITTER", 0)
    put.setattr(llm, "stream_lines", model)
    put.setattr(turn, "Ledger", Kept)
    put.setattr(turn, "_stt_slots", asyncio.Semaphore(1))
    put.setattr(stt, "transcribe", transcribe)
    put.setattr(tts, "enabled", lambda: media)
    put.setattr(tts, "start", lambda words, voice=None: asked.append(["voice", words, voice]) or f"clip{len(asked)}.mp3")
    put.setattr(gen, "enabled", lambda: media)
    put.setattr(gen, "start", lambda kind, prompt: asked.append([kind, prompt]) or f"picture{len(asked)}")
    session = Session("trace")
    for stmt in TOWN if town else []:
        session.world.apply(stmt)
    sent = []

    async def turned():
        async with aclosing(turn.run_turn(session, CATALOG, PROMPTS, text=text, capabilities=capabilities, playbook=PLAYBOOK, base_url="http://here", **how)) as statements:
            async for stmt in statements:
                sent.append(stmt)
                if len(sent) == leave:
                    break
        return len([t for t in asyncio.all_tasks() if t is not asyncio.current_task()])

    left = asyncio.run(turned(), loop_factory=Clock)
    used = ledgers[0].summary()
    world = session.world
    trace = {
        "sent": sent, "asked": calls, "media": asked, "still running": left,
        "world": world.render([0.0, 0.0, 0.0]).split("\n"), "edits": sorted(world.edits), "rules": sorted(world.rules), "made": sorted(world.made),
        "history": [list(each) for each in session.history], "talk": {who: [list(each) for each in talk] for who, talk in world.talk.items()},
        "budget": {name: used[name] for name in ("outcome", "requests", "retries", "out", "skipped", "late", "over", "voices", "pictures")},
        "calls": [{name: call[name] for name in ("who", "attempt", "outcome", "out", "began", "first", "ended") + (("in",) if everything else ())} for call in used["calls"]],
    }
    return json.loads(json.dumps(trace))


@pytest.mark.parametrize("name", TURNS)
def test_a_turn_goes_as_it_was_written_down(monkeypatch, name):
    replies, how = TURNS[name]
    written = json.loads(WRITTEN.read_text(encoding="utf-8"))
    now = played(monkeypatch, replies, **how)
    for part in written[name]:
        assert now[part] == written[name][part], part
    assert now["still running"] == 0


def test_nothing_is_written_down_that_is_not_played():
    assert set(json.loads(WRITTEN.read_text(encoding="utf-8"))) == set(TURNS)


def all_of_them(everything=False):
    traces = {}
    for name, (replies, how) in TURNS.items():
        put = Put()
        try:
            traces[name] = played(put, replies, everything=everything, **how)
        finally:
            put.undo()
    return json.dumps(traces, indent=1, ensure_ascii=False, sort_keys=False) + "\n"


if __name__ == "__main__":
    if sys.argv[1:] == ["everything"]:
        sys.stdout.write(all_of_them(everything=True))
    else:
        WRITTEN.parent.mkdir(exist_ok=True)
        WRITTEN.write_text(all_of_them(), encoding="utf-8")
        print("written down:", len(TURNS), "turns in", WRITTEN)
