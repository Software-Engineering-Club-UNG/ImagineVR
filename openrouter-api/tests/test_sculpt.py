"""`sculpt`: the ground changed after it is made."""

from pathlib import Path

from imagine.catalog import Catalog
from imagine.language import Checker, WorldState
from imagine.router import modules_for

ROOT = Path(__file__).resolve().parents[2]
CATALOG = Catalog.load(ROOT / "shared" / "catalog.json")


def check(raw, play=True):
    return Checker(CATALOG, WorldState(), structures=True, wide=True, play=play).check(raw)


def test_the_statement_is_repaired():
    assert check({"op": "sculpt"}) == {"op": "sculpt", "mode": "dig", "radius": 3.0, "depth": 1.0, "at": [0.0, 0.0, 5.0]}
    out = check({"op": "flatten", "at": [2, 7], "radius": 900, "depth": "x"})
    assert out["mode"] == "flatten" and out["radius"] == 30 and out["depth"] == 1.0 and out["at"] == [2.0, 0.0, 7.0]
    assert check({"op": "raise", "height": 40})["depth"] == 8
    assert check({"op": "sculpt", "mode": "nonsense", "depth": -2})["depth"] == 2


def test_an_older_headset_is_not_sent_it():
    assert check({"op": "sculpt"}, play=False) is None
    assert check({"op": "dig"}, play=False) is None


def test_it_is_a_rule_action_too():
    out = check({"op": "when", "event": "hit", "target": "rock", "do": [{"act": "crater", "radius": 2}, {"act": "sculpt", "mode": "raise", "at": [0, 0, 4]}]})
    crater, mound = out["do"]
    assert {k: v for k, v in crater.items() if k != "delay"} == {"act": "sculpt", "mode": "crater", "radius": 2.0, "depth": 1.0}
    assert mound["mode"] == "raise" and mound["at"] == [0.0, 0.0, 4.0]


def test_the_section_is_sent_only_when_the_ground_is_asked_about():
    assert "ground" in modules_for("dig me a big hole")
    assert "ground" not in modules_for("make it night")
    assert len((ROOT / "openrouter-api" / "imagine" / "prompts" / "ground.md").read_text()) < 1500
