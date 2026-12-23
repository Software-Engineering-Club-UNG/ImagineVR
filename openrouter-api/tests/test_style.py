"""The colours and finishes a place is built in (style.py): said once by its director, and told to everyone who adds to it."""

import json

import pytest

from imagine import config, saves, style
from imagine.brief import HEADING
from imagine.language import Checker, WorldState
from imagine.router import styles
from imagine.session import Session

from test_brief import by
from test_fanout import CATALOG, NEW, asked, run

WITH = NEW + ",style-v1"
RED = "#D02020"
BRASS = {"op": "style", "look": "riveted brass and teal", "palette": {"main": "#B08D57", "second": "#1F6F78", "accent": "#E8C872"}, "finishes": ["metal"],
         "except": ["the emergency lever is red"]}
GREENS = {"op": "style", "palette": {"main": "#F4F4EC", "second": "#3E7C4F"}, "finishes": ["paint", "glass"]}


def rough(name, colour="#999999", brief="as it should be"):
    return {"op": "make", "name": name, "kind": "thing", "parts": [{"shape": "cube", "scale": [1, 1, 1], "color": colour}], "refine": brief}


def place(*made, first=(), style=None):
    """What a director writes of a new place: its style, some things to be modelled, and where they stand."""
    return [{"op": "think", "text": "Laid out."}, *first, *([style] if style else []), {"op": "sky", "preset": "dusk"}, {"op": "terrain", "type": "flat", "material": "stone"}, *made,
            *({"op": "spawn", "id": f"the_{make['name']}", "asset": make["name"], "at": [2 * n, 0, 8]} for n, make in enumerate(made)), {"op": "say", "text": "There."}]


def modeller(content):
    """One that does as it is told: the brief's own colour if it has one, else the palette it was given."""
    name = content.split('"')[1]
    told = json.loads(content.split("THE STYLE OF THIS PLACE: ")[1].split(". In it")[0]) if "THE STYLE OF THIS PLACE" in content else {}
    shades = [RED] if "red" in content.split("WHAT IT IS: ")[1].split("\n")[0] else list(told.get("palette", {"none": "#777777"}).values())
    return [{"op": "make", "name": name, "kind": "thing", "parts": [{"shape": "cube", "position": [0, n * 0.1, 0], "color": shades[n % len(shades)]} for n in range(12)]}]


def build(monkeypatch, text, lines, session=None, **more):
    out, calls, session = run(monkeypatch, {"director": lines, "craft": modeller, **more.pop("others", {})}, text=text, session=session, capabilities=more.pop("capabilities", WITH), **more)
    return out, by(calls), session


def painted(out, name):
    return {part["color"] for part in [s for s in out if s["op"] == "make" and s["name"] == name][-1]["parts"]}


def observatory(monkeypatch, session=None, **more):
    return build(monkeypatch, "a brass-and-teal observatory with a red emergency lever",
                 place(rough("orrery"), rough("dome"), rough("emergency_lever", RED, "a red emergency lever on a plate"), style=BRASS), session, **more)


# ---------------------------------------------------------------------------- one place

def test_all_who_build_an_observatory_are_told_one_palette(monkeypatch):
    out, who, session = observatory(monkeypatch)
    assert set(who) == {"director", "orrery", "dome", "emergency_lever", "detail", "play"}, "and nobody is asked just for the style"
    assert '{"op":"style"' in who["director"]["system"] and "once for a new place" in who["director"]["system"].lower()
    for name in ("orrery", "dome", "detail", "play"):
        for role, shade in BRASS["palette"].items():
            assert f'"{role}":"{shade}"' in who[name]["content"], (name, role)
        assert style.HOW in who[name]["content"] and "the emergency lever is red" in who[name]["content"], name
    assert not any('{"op":"style"' in who[name]["system"] for name in ("orrery", "detail", "play")), "it is not theirs to set"
    assert painted(out, "orrery") == painted(out, "own_dome") == set(BRASS["palette"].values())
    assert [s for s in out if s["op"] == "style"] == [BRASS], "and the headset has it, to keep with the place"


def test_a_red_lever_stays_red(monkeypatch):
    out, who, session = observatory(monkeypatch)
    assert painted(out, "emergency_lever") == {RED} and "a red emergency lever" in who["emergency_lever"]["content"].split("THEY ASKED FOR: ")[1]
    # and nothing here paints over what a writer chose: only it knows what a lamp is red for
    lamp = {"op": "spawn", "id": "d_warning", "asset": "lamp", "at": [3, 0, 3], "tint": "#FF0000", "light": "#FF0000"}
    out, _, session = observatory(monkeypatch, others={"detail": [lamp]})
    sent = next(s for s in out if s.get("id") == "d_warning")
    assert sent["tint"] == "#FF0000" and session.world.things["d_warning"]["tint"] == "#FF0000"


def test_a_telescope_added_later_inherits_it(monkeypatch):
    _, _, session = observatory(monkeypatch)
    out, who, _ = build(monkeypatch, "add a telescope", [rough("star_telescope"), {"op": "spawn", "id": "scope", "asset": "star_telescope", "at": [4, 0, 4]}, {"op": "say", "text": "Look."}], session)
    assert set(who) == {"director", "star_telescope"}
    assert '"main":"#B08D57"' in who["director"]["content"].split(HEADING)[0] and style.HOW in who["director"]["content"].split(HEADING)[1]
    assert painted(out, "star_telescope") == set(BRASS["palette"].values())


# ---------------------------------------------------------------------------- another place, and another style

def test_a_greenhouse_after_it_has_nothing_of_it(monkeypatch):
    _, _, session = observatory(monkeypatch)
    out, who, _ = build(monkeypatch, "take me to a white and green greenhouse instead", place(rough("potting_bench"), first=[{"op": "clear"}], style=GREENS), session)
    assert painted(out, "potting_bench") == set(GREENS["palette"].values())
    for name in ("potting_bench", "detail", "play"):
        assert "#3E7C4F" in who[name]["content"] and not any(told in who[name]["content"] for told in ("#B08D57", "#E8C872", "lever is red")), name
    _, who, session = build(monkeypatch, "take me to a harbour instead", place(rough("crane"), first=[{"op": "clear"}]), session)
    assert "THE STYLE" not in who["crane"]["content"] and "style" not in session.world.globals, "and one that is given none has none"
    session.reset()
    assert not style.of(session.world)


def test_a_style_written_before_the_clear_is_of_the_place_to_come(monkeypatch):
    _, _, session = observatory(monkeypatch)
    out, who, _ = build(monkeypatch, "take me to a white and green greenhouse instead", [GREENS, {"op": "clear"}, *place(rough("potting_bench"))], session)
    assert "#3E7C4F" in who["potting_bench"]["content"] and "#B08D57" not in who["potting_bench"]["content"]
    assert [s for s in out if s["op"] == "style"][-1] == GREENS and style.of(session.world)["palette"] == GREENS["palette"]


def test_another_style_is_for_what_comes_after_it(monkeypatch):
    out, _, session = observatory(monkeypatch)
    stood = json.dumps([session.world.things, session.world.made])
    copper = {"op": "style", "palette": {"main": "#B87333"}}
    out, who, _ = build(monkeypatch, "from now on build in copper", [copper, {"op": "say", "text": "Copper it is."}], session)
    assert [s["op"] for s in out if s["op"] not in ("status", "say", "done")] == ["style"] and json.dumps([session.world.things, session.world.made]) == stood
    now = style.of(session.world)
    assert now["palette"] == {**BRASS["palette"], "main": "#B87333"} and now["except"] == BRASS["except"], "what was not spoken of stays, and the lever is still red"
    assert "look" not in now, "riveted brass it is no more"
    out, who, _ = build(monkeypatch, "add a telescope", [rough("star_telescope"), {"op": "say", "text": "Look."}], session)
    assert "#B87333" in painted(out, "star_telescope") and "#B08D57" not in painted(out, "star_telescope")


# ---------------------------------------------------------------------------- who may, and who hears

@pytest.mark.parametrize("who, how", [("detail", {}), ("play", {}), ("event", {"event": "the bell rang", "text": None}), ("npc", {"talk_to": "keeper"})])
def test_only_the_director_sets_it(monkeypatch, who, how):
    session = Session("s")
    session.world.apply({"op": "spawn", "id": "keeper", "asset": "person", "at": [0, 0, 3], "persona": "Keeps the light."})
    out, _, _ = run(monkeypatch, {"director": place(rough("orrery"), style=BRASS), who: [GREENS]}, session=session, capabilities=WITH, **{"text": "make a game of an observatory", **how})
    assert GREENS not in out and "#3E7C4F" not in str(session.world.globals)


def test_an_older_headset_is_not_sent_it_and_its_writers_still_agree(monkeypatch):
    out, who, _ = observatory(monkeypatch, capabilities=NEW)
    assert not [s for s in out if s["op"] == "style"] and painted(out, "orrery") == set(BRASS["palette"].values())
    _, calls, _ = run(monkeypatch, {"director": [{"op": "say", "text": "Hi."}, BRASS]}, text="an observatory", capabilities="")
    assert '"style"' not in calls[0]["system"]


def test_it_comes_back_with_the_place(monkeypatch):
    session = Session("back")
    lines = [BRASS, {"op": "terrain", "type": "flat", "material": "stone"}, {"op": "spawn", "id": "dome", "asset": "cube", "at": [0, 0, 9]}]
    assert saves.restore(session, "\n".join(map(json.dumps, lines)).encode(), CATALOG) == 3
    out, _, _ = build(monkeypatch, "add a telescope", [rough("star_telescope"), {"op": "say", "text": "Look."}], session)
    assert painted(out, "star_telescope") == set(BRASS["palette"].values())


@pytest.mark.parametrize("kept", [{"op": "style"}, {"op": "style", "palette": 7, "except": {"a": [1]}, "look": ["x"]}, {"op": "style", "palette": {"main": "x" * 5000}}])
def test_a_saved_style_that_is_none_is_none(monkeypatch, kept):
    session = Session("back")
    saves.restore(session, json.dumps(kept).encode(), CATALOG)
    _, who, _ = build(monkeypatch, "add a telescope", [rough("star_telescope")], session)
    assert "xxxxx" not in who["star_telescope"]["content"] and "palette" not in who["star_telescope"]["content"]


def test_a_small_edit_is_not_told_how_to_write_one(monkeypatch):
    _, _, session = observatory(monkeypatch)
    _, who, _ = build(monkeypatch, "make the dome red", [{"op": "modify", "id": "the_dome", "tint": RED}], session)
    assert "colours and finishes" not in who["director"]["system"] and HEADING not in who["director"]["content"]
    assert len(who["director"]["system"]) + len(who["director"]["content"]) < config.PROMPT_LETTERS
    assert [styles(text, True) for text in ("make the dome red", "make everything copper from now on", "change the colour scheme")] == [False, True, True] and styles("add a telescope", False)


# ---------------------------------------------------------------------------- what is written

def written(**raw):
    return Checker(CATALOG, WorldState(), play=True).check({"op": "style", **raw})


def test_what_is_written_is_mended_and_never_refused():
    assert written(palette=["#abc", "#112233"]) == {"op": "style", "palette": {"main": "#AABBCC", "second": "#112233"}}
    assert written(palette={"primary": "#B08D57", "trim": "e8c872", "sparkle": "#FFFFFF", "glow": "teal"})["palette"] == {"main": "#B08D57", "accent": "#E8C872"}
    assert written(materials=["Metal", "brass", "metal", "wood"]) == {"op": "style", "finishes": ["metal", "wood"]}
    assert written(**{"except": {"emergency lever": "#D02020"}, "look": "x" * 200}) == {"op": "style", "look": "x" * 80, "except": ["emergency lever: #D02020"]}
    assert written() is None and written(palette={}, finishes="shiny", look="") is None
    assert Checker(CATALOG, WorldState(), play=False).check(BRASS) is None
