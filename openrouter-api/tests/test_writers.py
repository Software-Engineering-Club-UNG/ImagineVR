"""One turn, several writers: who may change what, what their things are called, and what waits for what.

The model is a script, as in test_fanout.py, and time is a script too: a number among the lines is that many
seconds of silence, which pass at once (`Clock`).
"""

import asyncio
import json

import pytest

from imagine import config, llm, saves, turn
from imagine.language import WorldState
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
PLACE = [{"op": "terrain", "type": "flat"}, CAR, {"op": "spawn", "id": "tower", "asset": "lighthouse", "at": [0, 0, 20]},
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
    place = PLACE[:-1] + [{"op": "scatter", "id": "crowd", "asset": "pirate", "count": 5}, {"op": "ride", "asset": "horse"}] + PLACE[-1:]
    plain, _, untouched = run(monkeypatch, {"director": place, who: [{"op": "spawn", "id": "extra", "asset": "barrel"}]})
    out, _, session = run(monkeypatch, {"director": place, who: [raw, {"op": "spawn", "id": "extra", "asset": "barrel"}]})
    assert only(out, "spawn")[-1]["asset"] == "barrel" and out == plain, "it neither reaches the headset nor costs the pass what it may add"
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


# ---------------------------------------------------------------------------- two calls that think of the same name

def means(target, thing):
    """Whether the headset takes a rule about `target` to be about this thing, by its id: Rules.Names, without what it does with assets."""
    return thing["id"] == target or thing["id"].startswith((target + "_", target + "."))


def met(out, target):
    return [s["id"] for s in out if s["op"] in ("spawn", "scatter") and means(target, s)]


LONG = "the_very_long_name_of_a_rather_ordinary_barrel_by_the_"      # past what an id may be, before it says which
SAME_NAME = [("car", "Car"), ("car", "car"), ("car", "CAR!"), ("car", " car "), ("race car", "race-car"), (LONG + "door", LONG + "gate"),
             (LONG + "door", LONG + "door"), ("car", "car_2"), ("car_2", "car"), ("pins_1", "pins"), ("p_car", "car"), ("p", "p_car")]


@pytest.mark.parametrize("theirs,mine", SAME_NAME, ids=["%.12s-%.12s" % pair for pair in SAME_NAME])
@pytest.mark.parametrize("waits", [(0, 0), (5, 0), (0, 5)], ids=["together", "play first", "detail first"])
def test_things_that_were_given_one_name_are_two_things_to_the_headset(monkeypatch, theirs, mine, waits):
    place = [PLACE[0], {**CAR, "id": theirs}, PLACE[2], PLACE[3]]
    extra = {"op": "spawn", "id": mine, "asset": "cube"}
    out, _, session = run(monkeypatch, {
        "director": place, "detail": [waits[0], {**extra, "at": [1, 0, 1]}],
        "play": [waits[1], {**extra, "at": [2, 0, 2]}, {"op": "rule", "id": "Bump", "event": "hit", "target": mine, "do": [{"act": "tint", "target": mine, "color": "#FF0000"}]}]})
    ids = [s["id"] for s in only(out, "spawn")]
    assert len(set(ids)) == 4 and all(len(i) <= 40 for i in ids) and set(session.world.things) == set(ids)
    rule = only(out, "when")[0]
    played = next(s["id"] for s in only(out, "spawn") if s["at"] == [2, 0, 2])
    assert met(out, rule["target"]) == met(out, rule["do"][0]["target"]) == [played], "its rule is about its own, and about nothing else"
    assert len(met(out, ids[0])) == 1, "and one about the director's is still about the director's alone"


GAME_OF_ITS_OWN = [
    {"op": "zone", "id": "goal", "at": [0, 0, 9]}, {"op": "spawn", "id": "ball", "asset": "sphere", "physics": True},
    {"op": "spawn", "id": "pins_1", "asset": "cube"}, {"op": "spawn", "id": "pins_2", "asset": "cube"},
    {"op": "zone", "id": "halo", "on": "ball"}, {"op": "fx", "id": "trail", "kind": "sparks", "on": "ball"},
    {"op": "joint", "id": "ball", "kind": "rope", "a": "ball", "to": "pins_1", "length": 2},
    {"op": "when", "id": "in", "event": "enter", "target": "goal", "do": [
        {"act": "teleport", "who": "ball", "to": "pins_1"}, {"act": "reset", "target": "pins"}, {"act": "disable", "rule": "in"},
        {"act": "set", "var": "ball", "to": "count(pins) + ball"}, {"act": "spawn", "asset": "cube", "id": "spare", "at": "goal"}]},
    {"op": "when", "event": "becomes", "test": "standing(pins) == 0 and dist(ball, goal) < 2 and ball > 1", "do": [{"act": "remove", "target": "spare"}]},
    {"op": "stage", "id": "goal", "enter": [{"act": "modify", "target": "ball", "tint": "#00FF00"}]},
    {"op": "speak", "id": "ball", "text": "Ball."},
]


def test_everything_a_call_says_of_its_things_follows_them(monkeypatch):
    place = PLACE[:-1] + [{"op": "zone", "id": "goal"}, {"op": "spawn", "id": "ball", "asset": "barrel"}, {"op": "spawn", "id": "pins_1", "asset": "barrel"},
                          {"op": "when", "id": "in", "event": "enter", "zone": "goal", "do": ["sound"]}] + PLACE[-1:]
    out, _, _ = run(monkeypatch, {"director": place, "play": GAME_OF_ITS_OWN})
    by = {s["id"]: s for s in out if "id" in s and s["op"] != "stage"}
    assert by["halo"]["on"] == by["trail"]["on"] == "p_ball"
    joint = only(out, "joint")[0]
    assert (joint["a"], joint["to"]) == ("p_ball", "p_pins_1") and joint["id"] not in ("ball", "p_ball"), "removing the joint must not take the ball"
    entered = by["p_in"]
    assert entered["zone"] == "p_goal" and entered["target"] == "player"
    teleport, reset, disable, sums, spawn = entered["do"]
    assert (teleport["who"], teleport["to"], reset["target"], disable["rule"]) == ("p_ball", "p_pins_1", "p_pins", "p_in")
    assert sums["var"] == "ball" and sums["to"] == "count(p_pins) + ball", "a counter is not a thing"
    assert spawn["at"] == "p_goal"
    test = only(out, "when")[-1]
    assert test["test"] == "standing(p_pins) == 0 and dist(p_ball, p_goal) < 2 and ball > 1" and test["do"][0]["target"] == spawn["id"]
    assert only(out, "stage")[0]["enter"][0]["target"] == "p_ball" and only(out, "speak")[0]["id"] == "p_ball"


def test_what_a_call_did_not_make_it_can_still_speak_of(monkeypatch):
    place = PLACE[:-1] + [{"op": "scatter", "id": "sheep", "asset": "sheep", "count": 5}] + PLACE[-1:]
    out, _, session = run(monkeypatch, {"director": place, "detail": [{"op": "spawn", "id": "sheep_dog", "asset": "dog"}], "play": [
        {"op": "modify", "id": "Car", "name": "Old Red"}, {"op": "when", "id": "p_a", "event": "hit", "target": "tower", "do": [{"act": "score"}]},
        {"op": "when", "id": "p_b", "event": "hit", "target": "sheep", "do": [{"act": "score"}]}, {"op": "when", "id": "p_c", "event": "hit", "target": "zombies", "do": [{"act": "score"}]}]})
    assert only(out, "modify")[0]["id"] == "car" and session.world.things["car"]["name"] == "Old Red"
    assert [s["target"] for s in only(out, "when")] == ["tower", "sheep", "zombies"], "the director's things, and a kind of thing"
    assert met(out, "sheep") == ["sheep"], "the dog another call named after them is not one of them"


def test_a_rule_written_before_its_target_finds_it(monkeypatch):
    rule = {"op": "when", "id": "r", "event": "hit", "target": "gizmo", "do": [{"act": "score"}]}
    gizmo = {"op": "spawn", "id": "gizmo", "asset": "cube"}
    for waits in (0, 3):      # another call takes the name after the rule was written, and before
        out, _, _ = run(monkeypatch, {"director": PLACE, "play": [2, rule, 2, gizmo], "detail": [waits, {**gizmo, "asset": "barrel"}]})
        target = only(out, "when")[0]["target"]
        assert [s["asset"] for s in only(out, "spawn") if means(target, s)] == ["cube"]


def test_things_nobody_named_do_not_replace_each_other(monkeypatch):
    place = PLACE[:-1] + [{"op": "spawn", "id": "barrel", "asset": "barrel"}, {"op": "give", "asset": "blaster"}] + PLACE[-1:]
    more = [{"op": "spawn", "id": "barrel_1", "asset": "barrel"}] + [{"op": "spawn", "asset": "barrel"}] * 3 + [{"op": "give", "asset": "blaster"}]
    out, _, session = run(monkeypatch, {"director": place, "detail": more, "play": more})
    given = [s["id"] for s in out if s["op"] in ("spawn", "give")]
    assert len(set(given)) == len(given) == 4 + 5 + 5 and set(given) == set(session.world.things)


def test_a_call_that_makes_an_asset_of_a_name_already_used_makes_another(monkeypatch):
    goblin = {"op": "make", "name": "goblin", "kind": "person", "health": 3, "parts": [{"shape": "capsule"}]}
    other = {"op": "make", "name": "Goblin", "parts": [{"shape": "cube"}] * 2}
    out, _, session = run(monkeypatch, {"director": PLACE[:-1] + [goblin, {"op": "spawn", "id": "chief", "asset": "goblin"}] + PLACE[-1:], "detail": [
        other, {"op": "spawn", "id": "d_statue", "asset": "goblin"}]})
    assert [s["name"] for s in only(out, "make")] == ["goblin", "d_goblin"] and session.world.made["goblin"]["kind"] == "person"
    assert session.world.things["chief"]["asset"] == "goblin" and session.world.things["d_statue"]["asset"] == "d_goblin"


def test_names_are_new_even_where_an_earlier_turn_used_the_same_ones(monkeypatch):
    session = Session("t")
    detail = [{"op": "spawn", "id": "d_lamp", "asset": "cube"}, {"op": "spawn", "id": "d_lamp_2", "asset": "cube"}]
    run(monkeypatch, {"director": PLACE, "detail": detail}, session=session)
    out, _, _ = run(monkeypatch, {"director": [{"op": "road", "id": "lane"}] + PLACE[1:], "detail": detail}, text="now make it a game", session=session)
    old, new = ["d_lamp", "d_lamp_2"], [s["id"] for s in only(out, "spawn")[2:]]
    assert set(session.world.things) == {"car", "tower", *old, *new} and len(new) == 2 and not set(old) & set(new)
    assert not any(means(o, {"id": n}) or means(n, {"id": o}) for o in old for n in new)


# ---------------------------------------------------------------------------- waiting for something to be made

def matches_what_was_sent(out, session):
    """The world the next turn is told of is the one the headset was sent."""
    sent = WorldState()
    for stmt in out:
        sent.apply({k: v for k, v in stmt.items() if k not in ("audio", "image_url")})
    return sent.render() == session.world.render()


BOB = {"op": "spawn", "id": "bob", "asset": "zzzqqq", "at": [0, 0, 5]}
RED = {"op": "change", "id": "bob", "tint": "#FF0000"}
MAKE = {"op": "make", "name": "zzzqqq", "kind": "animal", "parts": [{"shape": "sphere"}]}
LAMP = {"op": "spawn", "id": "lamp", "asset": "barrel"}
SAY = {"op": "say", "text": "Meet Bob."}


def test_what_changes_a_thing_that_waits_waits_behind_it(monkeypatch):
    about = [RED, {"op": "when", "id": "r", "event": "becomes", "test": "tipped(bob) > 0", "do": ["cheer"]}, {"op": "when", "id": "r", "event": "hit", "target": "bob", "do": ["tint"]},
             {"op": "zone", "id": "halo", "attach": "bob"}, {"op": "when", "id": "s", "event": "enter", "target": "halo", "do": ["score"]}, {"op": "speak", "npc": "bob", "text": "Hi."}]
    out, _, session = run(monkeypatch, {"director": [BOB, *about, LAMP, 5, MAKE, SAY]})
    assert [s.get("id") or s.get("name") or s["op"] for s in out] == ["status", "status", "lamp", "zzzqqq", "bob", "bob", "r", "halo", "s", "bob", "say", "done"]
    assert ops(out)[4:6] == ["spawn", "modify"] and session.world.things["bob"]["tint"] == "#FF0000", "it stands there red"
    assert matches_what_was_sent(out, session)


@pytest.mark.parametrize("made", [True, False])
def test_what_the_model_is_asked_to_make_is_waited_for_and_what_it_will_not_make_is_stood_in_for(monkeypatch, made):
    out, calls, session = run(monkeypatch, {"director": [BOB, LAMP, RED, SAY], "missing": [2, MAKE] if made else [2, {"op": "say", "text": "No."}, LAMP]})
    assert asked(calls) == ["director", "missing"]
    assert ops(out) == ["status", "status", "spawn", "note"] + ["make"] * made + ["spawn", "modify", "say", "done"]
    assert session.world.things["bob"]["tint"] == "#FF0000" and matches_what_was_sent(out, session)


def test_what_they_asked_for_is_made_before_the_place_is_dressed(monkeypatch):
    out, _, session = run(monkeypatch, {"director": PLACE[:-1] + [LAMP, BOB, SAY], "missing": [1, MAKE], "detail": [20, {**LAMP, "id": "d_lamp"}, {**BOB, "id": "d_bob", "asset": "qqqzzz"}],
                                        "play": [2, {"op": "modify", "id": "bob", "name": "Bob"}]})
    assert [s["id"] for s in only(out, "spawn")] == ["car", "tower", "lamp", "bob", "d_lamp", "d_bob"]
    assert session.world.things["bob"]["name"] == "Bob" and len(only(out, "note")) == 2 and matches_what_was_sent(out, session)


ENDS = {      # what overtakes it, and what they are left with besides what was written after
    "removed": ({"op": "delete", "id": "Bob"}, {"key": "key"}),
    "cleared": ({"op": "clear"}, {"key": "key"}),
    "wiped": ({"op": "clear", "everything": True}, {}),
    "replaced": ({**BOB, "asset": "cone"}, {"key": "key", "bob": "cone"}),
}


@pytest.mark.parametrize("end", ENDS)
@pytest.mark.parametrize("made", [True, False])
def test_what_was_overtaken_while_it_waited_never_turns_up(monkeypatch, end, made):
    monkeypatch.setattr(config, "DEPTH", 0)
    session = Session("t")
    run(monkeypatch, {"director": [{"op": "give", "asset": "key"}]}, session=session)
    last, left = ENDS[end]
    tied = [] if end == "replaced" else [{"op": "zone", "id": "halo", "on": "bob"}, {"op": "joint", "id": "rope", "a": "bob", "to": "key"}]
    out, calls, _ = run(monkeypatch, {"director": [BOB, RED, *tied, last, *([MAKE] if made else []), LAMP, SAY], "missing": [MAKE]}, session=session)
    assert asked(calls) == ["director"], "nothing is made for what will never be there"
    assert not [s for s in out if s["op"] in ("modify", "zone", "joint") or s.get("asset") == "zzzqqq"]
    assert {k: v["asset"] for k, v in session.world.things.items()} == {**left, "lamp": "barrel"} and out[-2] == SAY
    world = told_next(monkeypatch, session)
    assert '"asset":"zzzqqq"' not in world and "halo" not in world and "rope" not in world and "#FF0000" not in world


def test_what_is_put_in_their_hands_outlasts_a_clear_whether_or_not_it_was_made_yet(monkeypatch):
    gift = {"op": "give", "asset": "zzzqqq"}
    out, _, session = run(monkeypatch, {"director": [gift, {"op": "modify", "id": "zzzqqq", "tint": "#00FF00"}, BOB, {"op": "clear"}, MAKE]})
    assert ops(out) == ["status", "status", "clear", "make", "give", "modify", "done"]
    assert list(session.world.things) == ["zzzqqq"] and session.world.things["zzzqqq"]["tint"] == "#00FF00"
    gone, _, session = run(monkeypatch, {"director": [gift, {"op": "clear", "everything": True}, MAKE]})
    assert not only(gone, "give") and not session.world.things


def test_the_last_ride_written_is_the_one_they_are_in(monkeypatch):
    out, _, session = run(monkeypatch, {"director": [{"op": "ride", "asset": "zzzqqq"}, {"op": "modify", "id": "ride", "speed": 2}, {"op": "ride", "asset": "horse"}, MAKE]})
    assert [s["asset"] for s in only(out, "ride")] == ["horse"] and not only(out, "modify") and session.world.globals["ride"]["asset"] == "horse"


def test_an_edit_of_one_thing_does_not_overtake_an_edit_of_all_of_them(monkeypatch):
    pins = [{"op": "spawn", "id": "pins_1", "asset": "cube"}, {"op": "spawn", "id": "pins_2", "asset": "zzzqqq"}, {"op": "modify", "id": "pins", "tint": "#FF0000"},
            {"op": "modify", "id": "pins_1", "tint": "#0000FF"}, {"op": "spawn", "id": "pins_1_flag", "asset": "qqqzzz"}]
    out, _, _ = run(monkeypatch, {"director": [*pins, MAKE, 9], "missing": [{**MAKE, "name": "qqqzzz"}]})
    assert [(s["id"], s.get("tint")) for s in out if s["op"] in ("spawn", "modify")] == [
        ("pins_1", None), ("pins_2", None), ("pins", "#FF0000"), ("pins_1", "#0000FF"), ("pins_1_flag", None)]


def test_a_thing_with_no_name_at_all_costs_only_itself(monkeypatch):
    out, _, _ = run(monkeypatch, {"director": [{"op": "spawn", "asset": "!!!"}, {"op": "give", "asset": "???"}, LAMP]})
    assert ops(out) == ["status", "status", "spawn", "done"]


def test_furniture_for_rooms_that_have_been_replaced_is_not_moved_into_the_new_ones(monkeypatch):
    out, _, session = run(monkeypatch, {"director": [{"op": "structure", "id": "keep"}, {**BOB, "room": "entry"}, {"op": "structure", "id": "ship"}, MAKE, LAMP]})
    assert [s["id"] for s in only(out, "spawn")] == ["lamp"] and "bob" not in session.world.things
