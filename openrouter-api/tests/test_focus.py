"""A world too big to show whole: what bears on the request is shown word for word, the rest is summed up, and none of it is lost."""

import copy
import json
import logging
import re

import pytest

from imagine import config, feedback, turn
from imagine.focus import HEAD, Look, view
from imagine.language import Checker, WorldState, parse_line
from imagine.session import Session
from test_fanout import CATALOG, PROMPTS, ROOT, ops
from test_writers import SAY, only, run

KEY = {"op": "spawn", "id": "brass_key", "asset": "key", "at": [2, 1, 3]}
DOOR = {"op": "spawn", "id": "shop_door", "asset": "plank", "at": [1, 0, 5], "solid": True}
SHOP = {"op": "spawn", "id": "corner_shop", "asset": "shop", "at": [0, 0, 8], "label": "Rosa's Flowers"}
OPENS = {"op": "when", "id": "unlocks", "event": "near", "target": "brass_key", "radius": 2, "if": "locked > 0 and dist(brass_key, shop_door) < 3",
         "do": [{"act": "remove", "target": "shop_door"}, {"act": "set", "var": "locked", "to": 0}]}
LOCKED = {"op": "var", "name": "locked", "value": 1}
OLD_TOWN = [SHOP, DOOR, KEY, LOCKED, OPENS]
RELEVANT = {"corner_shop", "shop_door", "brass_key", "unlocks", "locked"}


def built(*places, world=None):
    """`places`: (where the user stood, what was written there)."""
    world = world or WorldState(CATALOG)
    for frame, statements in places:
        checker = Checker(CATALOG, world, frame, structures=True, wide=True, play=True)
        for stmt in statements:
            assert checker.check(stmt, strict=False), stmt
    return world


def district(n, each=60):
    """A part of town that has nothing to do with the shop: buildings, a crowd, a counter and rules of its own."""
    out = [{"op": "var", "name": f"n_{n}", "label": f"Hits {n}"}]
    for i in range(each // 6):
        at = [(i % 5) * 9 - 20, 0, 12 + i // 5 * 9]
        out += [{"op": "spawn", "id": f"house_{n}_{i}", "asset": "house", "at": at}, {"op": "spawn", "id": f"lamp_{n}_{i}", "asset": "street_lamp", "at": [at[0] + 3, 0, at[2]]},
                {"op": "spawn", "id": f"crate_{n}_{i}", "asset": "crate", "at": [at[0], 0, at[2] - 4], "physics": True},
                {"op": "zone", "id": f"yard_{n}_{i}", "at": at, "radius": 3},
                {"op": "when", "id": f"hit_{n}_{i}", "event": "hit", "target": f"crate_{n}_{i}", "do": [{"act": "add", "var": f"n_{n}"}]},
                {"op": "spawn", "id": f"tree_{n}_{i}", "asset": "oak_tree", "at": [at[0] - 3, 0, at[2] + 3]}]
    return out[:each]


def town(statements):
    """The old shop at the middle of the world, and then district after district further and further off."""
    return built((None, [{"op": "sky", "preset": "dusk"}, {"op": "terrain", "type": "flat", "size": "vast"}, *OLD_TOWN]),
                 *(([200.0 * (n + 1), 100.0, 90.0], district(n)) for n in range((statements - 7) // 60)))


def looked(world, room, said, frame=None, user_state="", play_state="", **kwargs):
    return view(world, room, frame, user_state, play_state, Look(0, said, **kwargs))


def lines_of(world, frame=None):
    return {key.split(":", 1)[1]: line for key, _, line in world.entries(frame) if key}


def named(text):
    """The ids that a text gives: of what it shows, and of what it only sums up."""
    shown = {s.get("id") or s.get("name") for s in map(parse_line, text.split("\n")) if s} - {None}
    summed = set()
    for ids in re.findall(r"^\(\d+ [^:]*: (.*)\)$", text, re.M):
        for one in ids.split(", "):
            first, _, last = one.partition("..")
            stem = re.fullmatch(r"(.*?)(\d+)", first)
            summed |= {first} if not last else {stem.group(1) + str(i) for i in range(int(stem.group(2)), int(last[len(stem.group(1)):]) + 1)}
    return shown, summed


# ---------------------------------------------------------------------------- what fits is left alone

def test_a_world_that_fits_is_shown_as_it_always_was():
    for path in sorted((ROOT / "shared" / "playbook").glob("*.ndjson")):
        world = WorldState(CATALOG)
        checker = Checker(CATALOG, world, [3.0, 4.0, 30.0], structures=True, wide=True, play=True)
        for line in path.read_text().splitlines()[1:]:
            checker.check(parse_line(line), strict=False)
        whole = world.render(None, "hands empty", "score 3")
        assert looked(world, len(whole), "make it night", None, "hands empty", "score 3").text == whole
    assert looked(WorldState(), 10_000, "a town").text == "(empty: the dark room)"


def test_a_full_place_makes_the_prompts_it_always_made(monkeypatch):
    """140 things and all that goes with them, which is as many as a headset holds."""
    def prompts(limit):
        monkeypatch.setattr(config, "PROMPT_LETTERS", limit)
        session = Session("t")
        session.world = town(247)
        assert sum(s["op"] == "spawn" for s in session.world.things.values()) >= 140
        _, calls, _ = run(monkeypatch, {"director": [{"op": "terrain", "type": "flat"}, *OLD_TOWN, SAY]}, text="add a road race", session=session)
        return sorted((c["who"], c["content"]) for c in calls)

    shipped = config.PROMPT_LETTERS
    assert prompts(shipped) == prompts(0) and len(prompts(0)) == 3


# ---------------------------------------------------------------------------- what does not

@pytest.mark.parametrize("statements", [127, 487, 1507])
@pytest.mark.parametrize("said", ["change the brass key to gold", "make the key to Rosa's Flowers huge", "unlock the shop"])
def test_what_is_asked_about_is_there_with_all_it_depends_on(statements, said):
    world = town(statements)
    room = 6000
    far_off = [900.0, 100.0, 45.0]
    whole = world.render(far_off)
    seen = looked(world, room, said, far_off)
    assert len(whole) > room >= len(seen.text) and seen.over == 0 and seen.missed == ()
    shown, summed = named(seen.text)
    assert RELEVANT <= shown and '"op":"sky"' in seen.text and '"op":"terrain"' in seen.text and HEAD in seen.text
    lines = lines_of(world, far_off)
    assert all(lines[name] in seen.text.split("\n") for name in shown & lines.keys()), "word for word, from where they stand now"
    assert seen.of == len(lines) and seen.shown == len(shown & lines.keys()) and seen.shown > 20, "and the room is used"


def test_the_prompt_stops_growing_and_the_world_does_not():
    sizes = {n: (len(town(n).render()), len(looked(town(n), 20_000, "change the brass key").text)) for n in (247, 487, 967, 1927)}
    assert sizes[1927][0] > 7 * sizes[247][0] and all(14_000 < shown <= 20_000 for whole, shown in sizes.values() if whole > 20_000)


def test_everything_left_out_can_still_be_named():
    world = town(487)
    seen = looked(world, 30_000, "change the brass key")
    shown, summed = named(seen.text)
    assert shown | summed >= set(lines_of(world)) and not shown & summed and " more)" not in seen.text
    # what stands together is summed up together, where it is from here: this district was laid out facing east from 1400, 100
    near = [tuple(map(int, at)) for at in re.findall(r"^\(\d+ house near \[(-?\d+),0,(-?\d+)\]: house_6_\d", seen.text, re.M)]
    assert near and all(abs(x - 1416) < 12 and abs(z - 102) < 25 for x, z in near)
    turned = looked(world, 30_000, "change the brass key", [1400.0, 100.0, 90.0])
    assert "house_6_0" not in named(turned.text)[1] and "house_0_0" in named(turned.text)[1], "now it is the others that are far away"


def test_showing_a_part_changes_nothing():
    world = town(487)
    before = copy.deepcopy({k: v for k, v in vars(world).items() if k != "catalog"})
    looked(world, 5000, "change the brass key", [10.0, 0.0, 20.0], "holding key in the right hand", "locked 1")
    assert before == {k: v for k, v in vars(world).items() if k != "catalog"}


def test_what_was_left_out_is_found_when_it_is_asked_for():
    world = town(967)
    assert "crate_12_3" not in named(looked(world, 8000, "change the brass key").text)[0]
    shown, _ = named(looked(world, 8000, "blow up crate 12 3").text)
    assert {"crate_12_3", "hit_12_3", "n_12"} <= shown, "with its rule and what that counts"


@pytest.mark.parametrize("edit", [
    {"op": "modify", "id": "brass_key", "tint": "#FFD700"},
    {"op": "when", "id": "unlocks", "event": "near", "target": "brass_key", "radius": 5, "do": [{"act": "remove", "target": "shop_door"}]},
    {"op": "modify", "id": "house", "tint": "#0000FF"},                 # a crowd by its name, most of it only summed up
    {"op": "modify", "id": "tree_4_4", "scale": 3},                     # one that was only summed up
    {"op": "remove", "id": "crate_5_1"}])
def test_an_edit_comes_to_the_same_whatever_was_shown(monkeypatch, edit):
    results = []
    for limit in (0, 45_000):
        monkeypatch.setattr(config, "PROMPT_LETTERS", limit)
        session = Session("t")
        session.world = town(487)
        out, calls, _ = run(monkeypatch, {"director": [edit, SAY]}, text="change the key", session=session)
        results.append((out, session.world.render()))
        assert (HEAD in calls[0]["content"]) == bool(limit) and len(only(out, edit["op"])) == 1
    assert results[0] == results[1]


# ---- what else matters

def far_town():
    """The shop is nowhere near, nobody speaks of it, and it was built first."""
    return town(967), [2800.0, 100.0, 90.0]


def shown_of(world, room=7000, **kwargs):
    return named(looked(world, room, **{"said": "make it bigger", **kwargs}).text)[0]


def test_what_is_held_near_changed_lately_or_in_play_comes_next():
    world, here = far_town()
    assert not RELEVANT - {"locked"} & shown_of(world, frame=here) and "house_13_0" in shown_of(world, frame=here), "what is round them is"
    assert {"brass_key", "unlocks", "shop_door"} <= shown_of(world, frame=here, before="what does the brass key do?"), "it: what they spoke of last"
    built((None, [{"op": "modify", "id": "brass_key", "tint": "#FFD700"}]), world=world)
    assert {"brass_key", "unlocks"} <= shown_of(world, frame=here), "it: what was changed last"

    world, here = far_town()
    built((None, [{"op": "give", "asset": "lantern"}, {"op": "stage", "id": "break_in", "goal": "Open up", "enter": [{"act": "tint", "target": "shop_door", "color": "#FF0000"}]},
                  *district(20)]), world=world)
    assert "lantern" in shown_of(world, frame=here, user_state="holding lantern in the right hand; on foot")
    assert {"break_in", "shop_door"} <= shown_of(world, frame=here, play_state="locked 1; stage break_in; objective Open up")


def test_in_a_room_what_is_in_it_is_near():
    world, here = far_town()
    built((None, [{"op": "structure", "id": "keep", "rooms": [{"id": "vault", "size": [6, 6]}, {"id": "attic", "size": [6, 6]}]},
                  *({"op": "spawn", "id": f"{room}_{i}", "asset": "barrel", "room": room} for i in range(20) for room in ("vault", "attic")),
                  *district(21)]), world=world)
    shown = shown_of(world, room=9000, frame=here, user_state="on foot; structure keep; room vault")
    assert {f"vault_{i}" for i in range(20)} <= shown and not {f"attic_{i}" for i in range(20)} <= shown


def test_a_door_of_the_interior_leads_to_what_works_it():
    world, here = far_town()
    built((None, [{"op": "structure", "id": "keep", "rooms": [{"id": "vault", "size": [6, 6]}, {"id": "attic", "size": [6, 6]}]}]), world=world)
    door = next(d["id"] for d in world.structure["doors"] if "attic" in d["id"])
    built((None, [{"op": "spawn", "id": "bell_pull", "asset": "bell", "at": [0, 1, 9]},
                  {"op": "when", "id": "creaks", "event": "use", "target": "bell_pull", "do": [{"act": "door", "id": door, "state": "open"}]}, *district(21)]), world=world)
    assert not {"creaks", "bell_pull"} & shown_of(world, frame=here)
    assert {"creaks", "bell_pull"} <= shown_of(world, frame=here, said="open the attic")


def test_a_thing_is_found_by_whatever_it_goes_by():
    """By what is written on it, by another word for what it is (as the headset looks names up), and a group by its name in a rule."""
    world, here = far_town()
    built((None, [{"op": "spawn", "id": "unit_7", "asset": "house", "at": [0, 0, 30], "sign": "Ye Olde Bakery"},
                  {"op": "spawn", "id": "k9", "asset": "car", "at": [-150, 0, -150]},
                  *({"op": "spawn", "id": f"pins_{i}", "asset": "bowling_pin", "at": [i, 0, 40]} for i in range(3)),
                  {"op": "when", "id": "strike", "event": "becomes", "test": "tipped(pins) == 3", "do": [{"act": "tint", "target": "unit_7", "color": "#FF0000"}]},
                  *district(20)]), world=world)
    before = shown_of(world, frame=here)
    assert not {"unit_7", "k9", "strike", "pins_1"} & before
    found = shown_of(world, frame=here, said="paint the bakery")
    assert {"unit_7", "strike", "pins_0", "pins_1", "pins_2"} <= found and "k9" not in found
    found = shown_of(world, frame=here, said="paint the automobile")
    assert "k9" in found and "unit_7" not in found


def test_what_this_turn_has_built_comes_before_what_was_there():
    world, here = far_town()
    new = {f"tree_2_{i}" for i in range(9)}
    assert not new & shown_of(world, frame=here) and new <= shown_of(world, frame=here, lately=new)


def test_a_crowd_does_not_push_out_the_one_thing_that_was_named():
    world = town(1507)
    shown = named(looked(world, 6000, "put the brass key in one of the houses").text)[0]
    assert RELEVANT <= shown and sum(name.startswith("house_") for name in shown) < 40


# ---- when even that is too much

def test_whatever_the_room_it_is_kept_to_or_said_to_be_too_small():
    world = town(487)
    whole = len(world.render(None, "hands empty"))
    fits_from = None
    for room in [*range(0, 3000, 149), *range(3000, whole + 3000, 2999)]:
        seen = looked(world, room, "change the brass key", None, "hands empty")
        assert seen.over == max(len(seen.text) - room, 0) and seen.text.endswith("USER RIGHT NOW: hands empty")
        fits_from = fits_from or (room if not seen.over else None)
        assert not (fits_from and seen.over), "once it fits it goes on fitting"
        assert ("brass_key" in named(seen.text)[0]) != ("brass_key" in seen.missed), "and what they named is shown or said to be missing"
    assert fits_from < 800


def record(caplog):
    return json.loads([r.getMessage() for r in caplog.records if " used {" in r.getMessage()][-1].split(" used ", 1)[1])


def test_a_prompt_that_cannot_be_made_to_fit_says_so_and_goes(monkeypatch, caplog):
    caplog.set_level(logging.INFO)
    monkeypatch.setattr(config, "PROMPT_LETTERS", 1000)
    session = Session("t")
    session.world = town(487)
    out, calls, _ = run(monkeypatch, {"director": [{"op": "modify", "id": "brass_key", "tint": "#FFD700"}, SAY]}, text="change the brass key", session=session)
    assert len(calls) == 1 and out[-1]["outcome"] == "world_changed"
    spent = record(caplog)
    assert spent["over"]["director"] > 20_000 and spent["world"]["director"] == {"shown": 0, "of": 485, "missed": 1}
    said = [r.getMessage() for r in caplog.records if r.levelno == logging.WARNING]
    assert any("letters more than the 1000 it may be" in line for line in said) and any("what it was asked about: (9 letters)" in line for line in said)


def test_every_call_of_a_turn_keeps_to_the_limit(monkeypatch, caplog):
    caplog.set_level(logging.INFO)
    told = []
    starts = turn._Lines.start
    monkeypatch.setattr(turn._Lines, "start", lambda self, source, ask, *a: told.append((source[0], ask)) or starts(self, source, ask, *a))
    new = [{"op": "spawn", "id": f"tent_{i}", "asset": "tent", "at": [i, 0, 9]} for i in range(12)]
    rough = {"op": "make", "name": "stall", "parts": [{"shape": "cube"}], "refine": "a market stall"}

    def asked(limit):
        told.clear()
        caplog.clear()
        monkeypatch.setattr(config, "PROMPT_LETTERS", limit)
        session = Session("t")
        session.world = town(1507)
        session.history.extend([("a town", "Done.")] * 6)
        run(monkeypatch, {"director": [{"op": "road", "id": "lane", "points": [[0, 0, 0], [0, 0, 50]]}, *new, rough,
                                       {"op": "spawn", "id": "it", "asset": "zorblax", "at": [0, 0, 20]}, SAY]},
            text="a market by Rosa's Flowers", session=session, frame=[700.0, 0.0, 0.0])
        assert sorted(who for who, _ in told) == ["craft", "detail", "director", "missing", "play"]
        for who, ask in told:
            assert len(ask.system) + len(ask.content) <= limit and (who == "craft" or HEAD in ask.content and '"id":"corner_shop"' in ask.content)
            assert who in ("craft", "director", "missing") or named(ask.content)[0] >= {s["id"] for s in new}, "what this turn has built is what the others are to work on"
            assert who != "missing" or ask.content.endswith("colour doing half the work.")
        assert record(caplog)["over"] == {}
        return dict(told)

    # whoever makes what nobody has is told the same as the director and more, or, where that is too much, anew: of the world as it is by now.
    # How much the director leaves over is as it comes, so this looks for a limit at which it is too little
    full = next(full for full in map(asked, range(50_000, 52_000, 100)) if not full["missing"].content.startswith(full["director"].content))
    assert named(full["missing"].content)[0] >= {s["id"] for s in new} and record(caplog)["world"].keys() == {"director", "detail", "missing", "play"}


def test_somebody_in_a_big_town_knows_who_they_are_and_what_is_round_them(monkeypatch):
    monkeypatch.setattr(config, "PROMPT_LETTERS", 10_000)
    session = Session("t")
    session.world = built(([5.0, 0.0, 0.0], [{"op": "spawn", "id": "rosa", "asset": "wizard", "name": "Rosa", "persona": "Sells flowers.", "at": [0, 0, 2]}]), world=town(487))
    out, calls, _ = run(monkeypatch, {"npc": [{"op": "speak", "text": "Lost it."}]}, text="where is the brass key?", talk_to="rosa", session=session, frame=[5.0, 0.0, 0.0])
    content = calls[0]["content"]
    assert "WHO YOU ARE: Sells flowers." in content and {"rosa", "brass_key", "shop_door"} <= named(content)[0] and len(PROMPTS.npc()) + len(content) <= 10_000
    assert only(out, "speak")[0]["id"] == "rosa"


def test_an_older_headset_is_kept_to_it_too(monkeypatch):
    monkeypatch.setattr(config, "PROMPT_LETTERS", 45_000)
    session = Session("t")
    session.world = town(487)
    out, calls, _ = run(monkeypatch, {"director": [{"op": "modify", "id": "brass_key", "tint": "#FFD700"}, SAY]}, text="change the brass key", session=session, capabilities="structures-v1")
    assert HEAD in calls[0]["content"] and "brass_key" in named(calls[0]["content"])[0] and ops(out) == ["status", "status", "modify", "say", "done"]


# ---------------------------------------------------------------------------- what is gone

def counted(monkeypatch):
    """Every name that is looked for among the things, from now on."""
    asked = []
    looks = WorldState.targets
    monkeypatch.setattr(WorldState, "targets", lambda self, name: asked.append(name) or looks(self, name))
    return asked


def kept_beside(world):
    """How much is remembered beside the statements themselves."""
    return sum(len(vars(world)[name]) for name in ("edits", "source", "came", "undone", "brought", "went", "talk"))


OLD = {f"{asset}_{i}" for asset in ("oak_tree", "rock") for i in range(100)}
SCENE = [{"op": "spawn", "id": name, "asset": name.rsplit("_", 1)[0], "at": [i % 14, 0, i // 14]} for i, name in enumerate(sorted(OLD))]


@pytest.mark.parametrize("reports", [True, False])
@pytest.mark.parametrize("clear", [{"op": "clear", "everything": True}, {"op": "clear"}, {"op": "clear", "keep": ["sky"]}, "one by one"])
def test_a_place_that_was_cleared_away_is_no_part_of_what_the_next_one_is_about(monkeypatch, clear, reports):
    asked = counted(monkeypatch)
    session = Session("t")
    session.world, sizes = WorldState(CATALOG), []
    for cycle in range(1, 11):
        feedback.take(session, feedback.Report(cycle, (cycle, 1), []) if reports else None)
        session.world.unsent = feedback.UNSENT if reports else None
        built((None, [{"op": "sky", "preset": "dusk"}, {"op": "give", "id": "lamp_in_hand", "asset": "lantern"}, *SCENE, {"op": "modify", "id": "oak_tree", "tint": "#00FF00"},
                      *([clear] if isinstance(clear, dict) else [{"op": "remove", "id": name} for name in OLD]),
                      {"op": "spawn", "id": "oak_tree_house", "asset": "house", "at": [0, 0, 5]}]), world=session.world)
        asked.clear()
        assert HEAD in looked(session.world, 60, "make it bigger").text, "too small to show it whole"
        assert not OLD & set(asked) and "oak_tree" not in asked
        sizes.append(kept_beside(session.world))
        session.world.apply({"op": "remove", "id": "oak_tree_house"})
    assert sizes == sizes[:1] * 10 and sizes[0] <= 2 * 3, "a sky, what is in their hand and a house"


def test_making_and_removing_leaves_as_little_as_there_is_left():
    world = built((None, [{"op": "var", "name": "score"}, KEY]))
    left = kept_beside(world)
    for i in range(20):
        built((None, [{"op": "when", "id": f"r{i}", "event": "use", "target": f"button_{i}", "do": [{"act": "spawn", "id": f"rat_{i}", "asset": "mouse"}]},
                      {"op": "spawn", "id": f"button_{i}", "asset": "cube"}, {"op": "stage", "id": f"s{i}", "first": True}, {"op": "speak", "id": f"nobody_{i}", "text": "Boo."},
                      {"op": "saves", "act": "save", "name": f"place {i}"}, {"op": "modify", "id": f"nothing_{i}", "tint": "#00FF00"},
                      {"op": "scatter", "id": f"pins_{i}", "asset": "bowling_pin", "count": 3}, {"op": "modify", "id": f"pins_{i}", "count": 0},
                      *({"op": "remove", "id": f"{name}{i}"} for name in ("button_", "s", "r", "rat_"))]), world=world)
        assert kept_beside(world) == left and world.edits.keys() == {"score", "brass_key"}


def test_what_outlasts_a_clear_is_still_what_was_changed_last(monkeypatch):
    world, here = far_town()
    built((None, [{"op": "give", "id": "relic", "asset": "lantern"}, {"op": "make", "name": "totem", "parts": [{"shape": "cube"}]}, {"op": "modify", "id": "relic", "tint": "#FFD700"},
                  {"op": "clear"}]), world=world)
    assert world.edits.keys() == {"relic", "totem"} and world.edits["relic"] > world.edits["totem"]
    built((None, [*district(20), *district(21)]), world=world)
    assert "relic" in shown_of(world, room=3000, lately=["relic"])


def test_a_crowd_that_was_changed_is_known_by_its_members():
    """`crate` named many, and is not one of them: what the statement changed is what it is remembered by."""
    world = town(247)
    crowd = {key for key, thing in world.things.items() if thing["asset"] == "crate"}
    built((None, [{"op": "modify", "id": "crate", "tint": "#0000FF"}]), world=world)
    assert {name for name, when in world.edits.items() if when == max(world.edits.values())} == crowd and len(crowd) > 20
    world.apply({"op": "remove", "id": "crate_0_1"})
    assert "crate_0_1" in world.edits, "a rule is still about it, and playable.py asks when it went"
    world.apply({"op": "remove", "id": "hit_0_1"})
    assert not {"crate_0_1", "hit_0_1"} & world.edits.keys() and crowd - {"crate_0_1"} <= world.edits.keys()
