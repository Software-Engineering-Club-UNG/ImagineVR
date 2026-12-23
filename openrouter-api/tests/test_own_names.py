"""A `make` named after something in the headset's own library: the headset would draw its own, so it goes out under another name (Checker.makes)."""

import json

import pytest

from imagine import saves
from imagine.language import Checker, WorldState
from imagine.session import Session

from test_fanout import CATALOG, NEW, run

DOME = {"op": "make", "name": "dome", "kind": "thing", "parts": [{"shape": "sphere", "scale": [8, 4, 8], "color": "#D8E8F0"}] * 5, "refine": "a glazed Victorian dome"}
FINE = {"op": "make", "name": "anything", "parts": [{"shape": "sphere", "scale": [8, 4, 8], "color": "#D8E8F0"}] * 20}


def sent(out, *ops):
    return [s for s in out if s["op"] in ops]


def checker(world=None, **kwargs):
    return Checker(CATALOG, world or WorldState(), **{"structures": True, "play": True, **kwargs})


@pytest.mark.parametrize("name", ["dome", "table"])
def test_it_goes_out_under_a_name_of_its_own_and_all_that_means_it_follows(monkeypatch, name):
    session = Session("t")
    lines = [{**DOME, "name": name}, {"op": "spawn", "id": "middle", "asset": name, "at": [0, 0, 9]}, {"op": "scatter", "id": "few", "asset": name, "count": 3},
             {"op": "when", "event": "hit", "target": name, "do": [{"act": "spawn", "asset": name}]}]
    out, calls, _ = run(monkeypatch, {"director": lines, "craft": [FINE]}, text="a dome on a hill", session=session)
    makes = sent(out, "make")
    assert [len(s["parts"]) for s in makes] == [5, 20] and {s["name"] for s in makes} == {f"own_{name}"}, "the finer one takes the place of the rough one"
    assert [s["asset"] for s in sent(out, "spawn", "scatter")] == [f"own_{name}"] * 2
    rule = sent(out, "when")[0]
    assert rule["do"][0]["asset"] == f"own_{name}" and session.world.targets(rule["target"]) == ["middle", "few"], "a rule about it is about what stands"

    # and later, when the place has been told to them under that name
    later = [{"op": "spawn", "id": "another", "asset": name, "at": [4, 0, 9]}, {"op": "modify", "id": name, "tint": "#FF0000"}, {**DOME, "name": name, "parts": DOME["parts"][:2]}]
    out, calls, _ = run(monkeypatch, {"director": later, "craft": []}, text="another one, and all of them red", session=session)
    assert f'you made "own_{name}"' in calls[0]["content"]
    assert sent(out, "spawn")[0]["asset"] == sent(out, "make")[0]["name"] == f"own_{name}"
    assert {t["tint"] for t in session.world.things.values()} == {"#FF0000"}


def test_an_older_headset_gets_it_too(monkeypatch):
    out, _, _ = run(monkeypatch, {"director": [DOME, {"op": "spawn", "id": "a", "asset": "dome"}]}, capabilities="")
    assert sent(out, "make")[0]["name"] == sent(out, "spawn")[0]["asset"] == "own_dome"


def test_what_the_library_has_not_keeps_its_name():
    assert checker().check({**DOME, "name": "lamp"})["name"] == "lamp", "two things in the library answer to it, and neither is called that"
    assert checker().check({"op": "give", "asset": "table"}) == {"op": "give", "id": "table", "asset": "table"}


def test_what_it_is_made_of_is_the_librarys():
    one = checker()
    lit = {"op": "make", "name": "table", "parts": [{"shape": "asset", "asset": "table"}, {"shape": "cube"}]}
    for _ in range(2):
        assert one.check(lit)["parts"][0]["asset"] == "table", "a thing is no part of itself"
    assert one.check({**lit, "name": "set_of_two"})["parts"][0]["asset"] == "own_table"


def test_a_floor_is_a_floor_whatever_was_named_after_the_shape():
    one = checker()
    one.check({**DOME, "name": "cube"})
    assert one.check({"op": "spawn", "asset": "cube", "scale": [6, 0.02, 14]})["asset"] == "cube"
    assert one.check({"op": "spawn", "asset": "cube", "scale": 2})["asset"] == "own_cube"


def test_once_none_is_left_the_name_is_the_librarys_again():
    world = WorldState()
    first = checker(world)
    first.check({**DOME, "name": "table"})
    first.check({"op": "give", "asset": "table"})
    assert world.things.keys() == {"table"}, "in their hands it goes by the name it was given"
    assert checker(world).check({"op": "spawn", "asset": "table"})["asset"] == "own_table"
    checker(world).check({"op": "clear", "everything": False})
    assert checker(world).check({"op": "spawn", "asset": "table"})["asset"] == "own_table", "they still hold one"
    checker(world).check({"op": "remove", "id": "table"})
    checker(world).check({"op": "clear"})
    assert checker(world).check({"op": "spawn", "asset": "table"})["asset"] == "table"


def test_one_the_headset_failed_on_is_not_meant():
    from imagine.feedback import Came
    world = WorldState()
    checker(world).check(DOME)
    checker(world).check({"op": "spawn", "id": "a", "asset": "dome"})
    world.came["made:own_dome"] = Came("failed", "no")
    assert checker(world).check({"op": "spawn", "id": "b", "asset": "dome"})["asset"] == "dome"


def test_what_another_writer_named_so_at_the_same_time_is_that_writers_own(monkeypatch):
    from test_fanout import DIRECTOR
    detail = [{**DOME, "name": "table"}, {"op": "spawn", "id": "d_1", "asset": "table", "at": [3, 0, 3]}]
    play = [{"op": "spawn", "id": "p_1", "asset": "table", "at": [-3, 0, 3]}, {**DOME, "name": "table"}, {"op": "spawn", "id": "p_2", "asset": "table", "at": [-3, 0, 5]}]
    out, _, _ = run(monkeypatch, {"director": DIRECTOR, "detail": detail, "play": play, "craft": []})
    stands = {s["id"]: s["asset"] for s in sent(out, "spawn")}
    makes = [s["name"] for s in sent(out, "make")]
    assert stands["d_1"] in makes and stands["p_2"] in makes and stands["d_1"] != stands["p_2"], "each its own"
    assert stands["p_1"] == "table"


def test_a_saved_world_with_such_a_make_loads_as_it_did():
    lines = [{"op": "make", "name": "dome", "kind": "thing", "parts": [{"shape": "sphere"}]}, {"op": "spawn", "id": "a", "asset": "dome", "at": [0, 0, 5]}]
    session = Session("t")
    assert saves.restore(session, "\n".join(map(json.dumps, lines)).encode(), CATALOG) == 2
    assert session.world.things["a"] == lines[1] and list(session.world.made) == ["dome"]
    # it stands there as the headset has it, and a new one is a new one
    assert checker(session.world).check({"op": "spawn", "id": "b", "asset": "dome"})["asset"] == "dome"
    assert checker(session.world).check(DOME)["name"] == "own_dome"
