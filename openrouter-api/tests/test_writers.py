"""One turn, several writers: who may change what, what their things are called, and what waits for what.

The model is a script, as in test_fanout.py, and time is a script too: a number among the lines is that many
seconds of silence, which pass at once (`Clock`).
"""

import asyncio
import json

import pytest

from imagine import config, llm, saves, turn
from imagine.session import Session
from test_fanout import CATALOG, NEW, PLAYBOOK, PROMPTS, asked, ops, who_is_asked


class Clock(asyncio.SelectorEventLoop):
    """An event loop whose time passes only when nothing is left to do: an hour's wait takes none of ours."""

    now = 0.0

    def time(self):
        return self.now

    def _run_once(self):
        due = [handle._when for handle in self._scheduled if not handle._cancelled]
        if due and not self._ready:
            self.now = max(self.now, min(due))
        super()._run_once()


def run(monkeypatch, replies, text="a town with a car", session=None, capabilities=NEW, **kwargs):
    """
    Plays one turn. `replies` maps who is asked (director, craft, detail, play, npc, event, missing) to its lines, or to a
    list of such lists, one for each time it is asked; an exception among the lines is raised there.
    """
    calls = []

    async def fake(system_prompt, content, model=None):
        who = "missing" if "not in the CATALOG" in content else who_is_asked(content)
        reply = replies.get(who, [])
        if reply and isinstance(reply[0], list):
            reply = reply[min(sum(c["who"] == who for c in calls), len(reply) - 1)]
        calls.append({"who": who, "content": content})
        for line in reply:
            await asyncio.sleep(line if isinstance(line, (int, float)) else 0)
            if isinstance(line, Exception):
                raise line
            if isinstance(line, dict):
                yield json.dumps(line)

    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(llm, "stream_lines", fake)
    session = session or Session("test")

    async def collect():
        return [s async for s in turn.run_turn(session, CATALOG, PROMPTS, text=text, capabilities=capabilities, playbook=PLAYBOOK, **kwargs)]

    return asyncio.run(collect(), loop_factory=Clock), calls, session


def only(out, op):
    return [s for s in out if s["op"] == op]


def told_next(monkeypatch, session):
    """The world as the next turn's model is shown it."""
    _, calls, _ = run(monkeypatch, {"director": [{"op": "say", "text": "ok"}]}, session=session)
    return calls[0]["content"].split("CURRENT WORLD:")[1].split("RECENT CONVERSATION")[0]


CAR = {"op": "spawn", "id": "car", "asset": "sports_car", "at": [3, 0, 8]}
PLACE = [{"op": "terrain", "type": "flat"}, CAR, {"op": "spawn", "id": "tower", "asset": "clock_tower", "at": [0, 0, 20]},
         {"op": "say", "text": "A town."}]


# ---------------------------------------------------------------------------- who may write what

def a_world_with_progress(monkeypatch):
    session = Session("t")
    run(monkeypatch, {"director": [{"op": "sky", "preset": "dusk"}, CAR, {"op": "give", "asset": "key"}, {"op": "var", "name": "score", "value": 3},
                                   {"op": "structure", "id": "keep", "enter": True}, {"op": "spawn", "id": "chair", "asset": "chair", "room": "entry"},
                                   {"op": "say", "text": "Go on."}]}, session=session)
    return session


@pytest.mark.parametrize("wipe", [{"op": "clear", "everything": True}, {"op": "clear"}, {"op": " Clear ", "keep": ["sky"]},
                                  {"op": "structure", "id": "ruin"}])
@pytest.mark.parametrize("capabilities", [NEW, "structures-v1,structures-v2"])
def test_a_story_that_goes_on_by_itself_cannot_empty_the_world(monkeypatch, wipe, capabilities):
    session = a_world_with_progress(monkeypatch)
    before = dict(session.world.things), dict(session.world.extras), dict(session.world.globals), session.world.structure
    nxt = [wipe, {"op": "saves", "act": "load", "name": "home"}, {"op": "narrate", "text": "The bell rang."}, {"op": "stage", "id": "bell", "goal": "Find it"}]
    who = "event" if capabilities == NEW else "director"
    out, calls, _ = run(monkeypatch, {who: nxt}, text=None, event="the bell rang", session=session, capabilities=capabilities)
    assert asked(calls) == [who] and not {"clear", "structure", "saves"} & set(ops(out))
    things, extras, globals_, structure = before
    assert session.world.things == things and session.world.globals == globals_ and session.world.structure == structure
    assert extras.items() <= session.world.extras.items()
    if capabilities == NEW:
        assert ops(out) == ["status", "narrate", "status", "stage", "done"] and out[-1]["outcome"] == "world_changed", "the story still goes on"
        assert "stage:bell" in session.world.extras
    assert '"id":"car"' in told_next(monkeypatch, session)


def test_the_user_can_still_empty_it(monkeypatch):
    session = a_world_with_progress(monkeypatch)
    out, _, _ = run(monkeypatch, {"director": [{"op": "clear", "everything": True}, {"op": "say", "text": "Gone."}]}, text="reset everything", session=session)
    assert only(out, "clear") == [{"op": "clear", "everything": True}] and not session.world.things and not session.world.extras


# every way there is of writing what a pass may not
SPELT = {
    "remove": [{"op": "remove", "id": "car"}, {"op": "delete", "id": "car"}, {"op": "DELETE ", "id": "car"}],
    "clear": [{"op": "clear"}],
    "sky": [{"op": "sky", "preset": "noon"}],
    "weather": [{"op": "weather", "type": "rain"}, {"op": "storm"}, {"op": "lightning"}, {"op": "wind", "strength": 1}],
    "physics": [{"op": "physics", "gravity": 0}, {"op": "gravity", "gravity": 0}],
    "ambience": [{"op": "ambience", "loop": "city"}, {"op": "sound", "loop": "city"}],
    "saves": [{"op": "saves", "act": "load"}, {"op": "load", "name": "home"}, {"op": "save"}],
    "structure": [{"op": "structure", "id": "keep"}],
    "ride": [{"op": "ride", "asset": "none"}],
    "modify": [{"op": "modify", "id": "crowd", "count": 0}, {"op": "change", "id": "crowd", "count": 0}],
}
GAME = {
    "when": [{"op": "when", "event": "hit", "target": "car", "do": ["remove"]}, {"op": "rule", "event": "hit", "target": "car", "do": ["remove"]}],
    "var": [{"op": "var", "name": "n"}, {"op": "variable", "name": "n"}, {"op": "counter", "name": "n"}, {"op": "timer", "name": "n", "seconds": 5}],
    "zone": [{"op": "zone", "id": "z"}, {"op": "trigger", "id": "z"}, {"op": "area", "id": "z"}],
    "hud": [{"op": "hud", "objective": "x"}, {"op": "objective", "text": "x"}, {"op": "banner", "text": "x"}, {"op": "scoreboard", "show": ["n"]}],
    "stage": [{"op": "stage", "id": "s"}, {"op": "quest", "id": "s"}, {"op": "chapter", "id": "s"}],
    "player": [{"op": "player", "health": 5}],
    "story": [{"op": "story", "title": "Another"}],
}
FORBIDDEN = [("detail", op, raw) for table in (SPELT, GAME) for op, raws in table.items() for raw in raws] + \
            [("play", op, raw) for op, raws in SPELT.items() for raw in raws]


@pytest.mark.parametrize("who,op,raw", FORBIDDEN, ids=[f"{w}-{r['op'].strip()}-{o}" for w, o, r in FORBIDDEN])
def test_a_pass_may_not_do_by_another_name_what_it_may_not_do(monkeypatch, who, op, raw):
    place = PLACE[:-1] + [{"op": "scatter", "id": "crowd", "asset": "villager", "count": 5}, {"op": "ride", "asset": "horse"}] + PLACE[-1:]
    plain, _, untouched = run(monkeypatch, {"director": place, who: [{"op": "spawn", "id": "extra", "asset": "barrel"}]})
    out, _, session = run(monkeypatch, {"director": place, who: [raw, {"op": "spawn", "id": "extra", "asset": "barrel"}]})
    assert out == plain, "it neither reaches the headset nor costs the pass what it may add"
    assert session.world.render() == untouched.world.render(), "and the world is remembered as if it had never been written"


def test_the_director_may_still_use_every_spelling(monkeypatch):
    out, _, session = run(monkeypatch, {"director": [CAR, {"op": "timer", "name": "left", "seconds": 30}, {"op": "rule", "event": "hit", "target": "car", "do": ["remove"]},
                                                     {"op": "delete", "id": "car"}]})
    assert ops(out) == ["status", "status", "spawn", "var", "when", "remove", "done"] and not session.world.things


# ---------------------------------------------------------------------------- a saved place replaces this one

AFTER_THE_LOAD = [{"op": "saves", "act": "load", "name": "nowhere"}, {"op": "spawn", "id": "cube", "asset": "cube"}, {"op": "delete", "id": "tower"},
                  {"op": "rule", "id": "r", "event": "hit", "target": "tower", "do": ["remove"]}, {"op": "clear", "everything": True},
                  {"op": "make", "name": "gizmo", "refine": "a brass gizmo", "parts": [{"shape": "cube"}]}, {"op": "spawn", "asset": "zzzqqq"},
                  {"op": "say", "text": "Here it is."}]


def test_what_is_written_after_a_load_is_neither_sent_nor_remembered(monkeypatch):
    session = Session("t")
    run(monkeypatch, {"director": [PLACE[1], PLACE[2]]}, session=session)
    before = session.world.render()
    out, calls, _ = run(monkeypatch, {"director": AFTER_THE_LOAD}, text="load nowhere", session=session)
    assert ops(out) == ["status", "saves", "say", "done"]
    assert asked(calls) == ["director"], "and nothing is modelled for it"
    # nothing of that name: the headset restores nothing, and the world is the one that was there
    assert session.world.render() == before and told_next(monkeypatch, session).strip().startswith(before)


def test_a_load_that_works_is_followed_by_the_loaded_place(monkeypatch):
    session = Session("t")
    run(monkeypatch, {"director": [PLACE[1], PLACE[2]]}, session=session)
    run(monkeypatch, {"director": AFTER_THE_LOAD}, text="load the harbour", session=session)
    saves.restore(session, json.dumps({"op": "spawn", "id": "boat", "asset": "sailboat", "at": [0, 0, 9]}).encode())
    world = told_next(monkeypatch, session)
    assert '"id":"boat"' in world and "cube" not in world and '"id":"car"' not in world and "gizmo" not in world


def test_a_load_calls_off_what_was_being_built_before_it(monkeypatch):
    rough = {"op": "make", "name": "gizmo", "refine": "a brass gizmo", "parts": [{"shape": "cube"}]}
    fine = {"op": "make", "name": "gizmo", "parts": [{"shape": "cube"}] * 9}
    waits_for_a_make = {"op": "spawn", "id": "late", "asset": "zzzqqq"}
    out, calls, session = run(monkeypatch, {"director": PLACE[:-1] + [rough, waits_for_a_make, AFTER_THE_LOAD[0], {"op": "say", "text": "Here."}], "craft": [30, fine]})
    assert asked(calls) == ["craft", "director"], "no pass dresses it, and nobody makes what was missing"
    assert len(only(out, "make")) == 1 and "late" not in session.world.things and session.world.made["gizmo"]["parts"] == 1
    assert out[-2] == {"op": "say", "text": "Here."}
