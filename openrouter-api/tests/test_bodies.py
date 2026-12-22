"""The bodies in the sky: asked for by name they are found, and an older headset is offered none of them."""

import json
from pathlib import Path

from imagine.catalog import Catalog
from imagine.language import Checker, WorldState

ROOT = Path(__file__).resolve().parents[2]
CATALOG = Catalog.load(ROOT / "shared" / "catalog.json")
BODIES = {a["id"] for a in json.loads((ROOT / "scripts" / "catalog_additions.json").read_text(encoding="utf-8"))["recipe_assets"]}
NAMES = {"mercury": "rocky_planet", "venus": "cloudy_planet", "earth": "earth", "the earth": "earth", "mars": "red_planet",
         "jupiter": "gas_giant", "saturn": "ringed_planet", "neptune": "ice_planet", "uranus": "ice_planet", "moon": "moon",
         "the moon": "moon", "sun": "sun", "the sun": "sun", "star": "sun", "planet": "planet"}


def checker(catalog=CATALOG):
    return Checker(catalog, WorldState(), None, structures=True, wide=True, play=True, gen=False)


def test_each_body_is_found_by_its_name():
    for said, wanted in NAMES.items():
        assert checker().check({"op": "spawn", "asset": said})["asset"] == wanted, said


def test_an_older_headset_is_offered_none_of_them():
    old = CATALOG.before(3)
    assert not any(old.has("asset", body) for body in BODIES)
    assert old.alias("asset", "mars") == "planet" and old.alias("asset", "jupiter") == "ringed_planet"


def test_the_solar_system_tour_uses_the_bodies():
    lines = [json.loads(line) for line in (ROOT / "shared" / "playbook" / "learn.ndjson").read_text(encoding="utf-8").splitlines() if line]
    spawned = {line["id"]: line for line in lines if line.get("op") == "spawn"}
    for name in ("sun", "mercury", "venus", "earth", "mars", "jupiter", "saturn"):
        assert spawned[name]["asset"] == NAMES[name] and "tint" not in spawned[name], name
