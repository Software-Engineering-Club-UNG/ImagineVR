"""An asset modelled in detail looks better and does exactly what the rough one did."""

import json
from pathlib import Path

import pytest

from imagine import config, llm, refine
from imagine.language import Checker, WorldState
from test_fanout import CATALOG
from test_writers import asked, only, run

# What the headset is sent for each of these, first rough and then modelled, is replayed in Unity (ClientTests RefineTests.cs).
FIXTURE = Path(__file__).resolve().parents[2] / "client" / "Assets" / "ImagineVR" / "Tests" / "Refined.txt"

BLOCK = [{"shape": "cube", "scale": [1.8, 1.0, 4.0], "position": [0, 0.7, 0], "color": "#C02020"}]
FINE = [{"shape": "slab", "outline": [[-2, 0.3], [-2, 1], [2, 0.8], [2, 0.3]], "thickness": 1.8}, {"shape": "sphere", "position": [0, 1.1, 0]},
        {"shape": "cylinder", "position": [0.8, 0.35, 1.3], "rotation": [0, 0, 90], "scale": [0.7, 0.2, 0.7], "role": "wheel", "mirror": "x"}]
ROUGH = {
    "buggy": {"kind": "vehicle", "drive": "car", "seat": [-0.3, 1.3, -0.2], "health": 40, "parts": BLOCK,
              "fires": {"sound": "boom", "every": 1.5, "speed": 40, "damage": 7, "blast": 2, "ammo": 5, "muzzle": [0, 1, 2]}},
    "zapper": {"kind": "tool", "grip": [0, -0.1, 0], "fires": {"sound": "laser", "every": 0.1, "auto": True, "damage": 3, "hitscan": True, "recoil": 0.3},
               "parts": [{"shape": "cube", "scale": [0.05, 0.1, 0.5]}]},
    "mallet": {"kind": "tool", "strike": {"power": 2.5, "loft": 12}, "parts": [{"shape": "cube", "scale": [0.1, 0.1, 0.9]}]},
    "beanpole": {"kind": "thing", "climb": True, "health": 12, "parts": [{"shape": "cylinder", "scale": [0.3, 6, 0.3], "position": [0, 3, 0]}]},
}


def played(monkeypatch, rough, fine, more=()):
    """The two `make`s the headset is sent for an asset, the second of them None when there is none."""
    out, calls, session = run(monkeypatch, {"director": [{"op": "make", "name": "it", **rough, "refine": "it, in detail"}, *more], "craft": [fine] if isinstance(fine, dict) else fine})
    makes = only(out, "make")
    assert asked(calls) == ["craft", "director"] and out[-1]["outcome"] == "world_changed" and not any("refine" in m for m in makes)
    assert session.world.made["it"]["parts"] == len(makes[-1]["parts"])
    return makes[0], makes[1] if len(makes) > 1 else None, calls


def but(make, *keys):
    return {k: v for k, v in make.items() if k not in keys}


@pytest.mark.parametrize("name", ROUGH)
@pytest.mark.parametrize("extra", [{}, {"kind": "person", "drive": "boat", "seat": [9, 9, 9], "health": 1, "fires": {"sound": "pop", "damage": 99}, "climb": False,
                                        "strike": {"power": 0.2}, "refine": "more", "detail": "still more"}], ids=["shape only", "ideas of its own"])
def test_a_modelled_asset_does_what_the_rough_one_did(monkeypatch, name, extra):
    rough, fine, _ = played(monkeypatch, ROUGH[name], {"op": "blueprint", "name": "something_else", "parts": FINE, **extra})
    assert len(fine["parts"]) == 3 and but(fine, "parts") == {**but(rough, "parts"), **({"drive": "boat", "seat": [9, 9, 9]} if extra and name != "buggy" else {})}


def test_where_on_the_shape_a_hand_or_a_muzzle_goes_is_the_modellers_to_say(monkeypatch):
    line = {"op": "make", "parts": FINE, "grip": [0, 0, 0.2], "fires": {"muzzle": [0, 0, 1.1], "damage": 50}}
    rough, fine, _ = played(monkeypatch, ROUGH["zapper"], line)
    assert fine["grip"] == [0, 0, 0.2] and fine["fires"] == {**rough["fires"], "muzzle": [0, 0, 1.1]}


def test_what_the_rough_shape_was_good_for_is_not_lost_with_it(monkeypatch):
    ladder = {"shape": "cube", "scale": [0.6, 0.1, 0.1], "position": [0, 1, 0], "climb": True}
    sat_in = {"kind": "vehicle", "parts": BLOCK + [ladder, {"shape": "cube", "role": "seat", "position": [0.2, 0.6, -0.4]}]}
    _, fine, _ = played(monkeypatch, sat_in, {"op": "make", "parts": FINE})
    assert fine["climb"] is True and fine["seat"] == [0.2, 1.35, -0.4]
    _, fine, _ = played(monkeypatch, sat_in, {"op": "make", "parts": FINE + sat_in["parts"][1:]})
    assert "climb" not in fine and "seat" not in fine, "it says so itself"


def test_guns_come_with_a_shape_that_has_them_and_with_no_other(monkeypatch):
    tank = {"op": "make", "parts": BLOCK + [{"shape": "cylinder", "role": "turret", "position": [0, 1.5, 0], "scale": [1.2, 0.5, 1.2]},
                                            {"shape": "cylinder", "role": "gun", "position": [0, 1.5, 1.8], "rotation": [90, 0, 0], "scale": [0.2, 2.4, 0.2]}], "fires": {"damage": 99}}
    _, fine, _ = played(monkeypatch, {"kind": "vehicle", "parts": BLOCK}, tank)
    assert fine["fires"]["damage"] == 5 and fine["kind"] == "vehicle"
    for rough in ({"kind": "vehicle", "fires": False, "parts": BLOCK}, {"kind": "thing", "parts": BLOCK}):
        _, fine, _ = played(monkeypatch, rough, tank)
        assert "fires" not in fine and fine["kind"] == rough["kind"]


@pytest.mark.parametrize("fine", [[llm.LLMError("down")], ["prose"], {"op": "make", "name": "it"}, {"op": "make", "parts": []}, {"op": "make", "parts": ["a wheel", 4]},
                                  {"op": "spawn", "asset": "it"}], ids=["fails", "prose", "no parts", "empty", "junk", "another line"])
def test_a_modeller_that_models_nothing_leaves_the_rough_one_standing(monkeypatch, fine):
    _, second, _ = played(monkeypatch, ROUGH["buggy"], fine, more=[{"op": "spawn", "id": "b", "asset": "it"}])
    assert second is None


def test_the_modeller_is_told_what_is_settled(monkeypatch):
    _, _, calls = played(monkeypatch, ROUGH["buggy"], {"op": "make", "parts": FINE})
    asked_for = next(c["content"] for c in calls if c["who"] == "craft")
    assert "WHAT IT DOES" in asked_for and '"seat":[-0.3,1.3,-0.2]' in asked_for and '"muzzle":[0.0,1.0,2.0]' in asked_for
    _, _, calls = played(monkeypatch, {"kind": "thing", "parts": BLOCK}, {"op": "make", "parts": FINE})
    assert "WHAT IT DOES" not in next(c["content"] for c in calls if c["who"] == "craft")


def test_an_asset_written_again_is_modelled_as_it_was_last_written(monkeypatch):
    first = {"op": "make", "name": "it", **ROUGH["buggy"], "refine": "a red buggy"}
    again = {**first, "health": 90, "refine": "a blue buggy"}
    out, calls, _ = run(monkeypatch, {"director": [first, 1, again, 5], "craft": [[0, {"op": "make", "parts": FINE}], [2, {"op": "make", "parts": FINE * 2}]]})
    assert [(m["health"], len(m["parts"])) for m in only(out, "make")] == [(40, 1), (40, 3), (90, 1), (90, 6)]
    out, calls, _ = run(monkeypatch, {"director": [first, 1, but(again, "refine"), 5], "craft": [3, {"op": "make", "parts": FINE}]})
    assert [(m["health"], len(m["parts"])) for m in only(out, "make")] == [(40, 1), (90, 1)], "the one being modelled was not the one meant"
    monkeypatch.setattr(config, "CRAFTS", 2)
    _, calls, _ = run(monkeypatch, {"director": [first] * 5, "craft": [9]})
    assert asked(calls).count("craft") == 2


def sent() -> str:
    """Every pair of `make`s above, as the headset is sent them."""
    lines = []
    for name, rough in ROUGH.items():
        checker = Checker(CATALOG, WorldState(), None, play=True)
        first = checker.check({"op": "make", "name": name, **rough})
        lines += [first, checker.check(refine.over(first, {"op": "make", "parts": FINE}))]
    return "".join(json.dumps(line, separators=(",", ":")) + "\n" for line in lines)


def test_unity_replays_what_the_server_sends():
    assert FIXTURE.read_text(encoding="utf-8") == sent(), "run this file with python to write it again"


if __name__ == "__main__":
    FIXTURE.write_text(sent(), encoding="utf-8")
