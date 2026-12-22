"""Weather and time that do something: wind, lightning, a running clock."""

from pathlib import Path

from imagine.catalog import Catalog
from imagine.language import Checker, WorldState
from imagine.router import modules_for

CATALOG = Catalog.load(Path(__file__).resolve().parents[2] / "shared" / "catalog.json")


def checker(play=True, world=None):
    return Checker(CATALOG, world or WorldState(), structures=True, wide=True, play=play)


def test_wind_alone_leaves_the_rain_alone():
    c = checker()
    assert c.check({"op": "weather", "wind": 3, "wind_dir": 90, "gusts": True}) == {"op": "weather", "wind": 1.0, "wind_dir": 90.0, "gusts": 0.6}
    assert c.check({"op": "weather", "type": "windy"}) == {"op": "weather", "wind": 0.6}
    assert c.check({"op": "wind", "strength": "strong"}) == {"op": "weather", "wind": 0.75}


def test_storms_and_strikes_however_they_are_said():
    c = checker()
    assert c.check({"op": "weather", "type": "thunderstorm"}) == {"op": "weather", "type": "rain", "lightning": 0.5}
    assert c.check({"op": "lightning", "target": "tower"}) == {"op": "weather", "strike": "tower"}
    assert c.check({"op": "lightning"}) == {"op": "weather", "strike": "any"}
    assert c.check({"op": "weather", "type": "snow"}) == {"op": "weather", "type": "snow"}


def test_an_older_headset_gets_what_it_always_got():
    c = checker(play=False)
    assert c.check({"op": "weather", "type": "rain", "wind": 1, "lightning": 1}) == {"op": "weather", "type": "rain"}
    assert c.check({"op": "weather", "wind": 1}) == {"op": "weather", "type": "none"}
    assert c.check({"op": "lightning"}) is None


def test_the_world_remembers_the_weather_but_not_a_strike():
    world = WorldState()
    c = checker(world=world)
    c.check({"op": "weather", "type": "rain", "lightning": 0.5})
    c.check({"op": "weather", "wind": 0.5})
    c.check({"op": "weather", "strike": "oak"})
    assert world.globals["weather"] == {"op": "weather", "type": "rain", "lightning": 0.5, "wind": 0.5}
    c.check({"op": "weather", "type": "snow"})
    assert world.globals["weather"] == {"op": "weather", "type": "snow", "wind": 0.5}
    c.check({"op": "weather", "type": "none"})
    assert "weather" not in world.globals


def test_the_clock():
    c = checker()
    assert c.check({"op": "sky", "cycle": 5}) == {"op": "sky", "cycle": 30.0}
    assert c.check({"op": "sky", "cycle": 0}) == {"op": "sky", "cycle": 0.0}
    assert c.check({"op": "sky", "hour": 30}) == {"op": "sky", "hour": 24.0}
    assert c.check({"op": "sky", "sun_elevation": 20})["cycle"] == 0.0


def test_rules_listen_for_the_sky_and_call_lightning():
    c = checker()
    out = c.check({"op": "when", "event": "sunset", "do": [{"act": "smite", "target": "tower"}]})
    assert out["event"] == "dusk" and out["do"] == [{"act": "lightning", "target": "tower"}]
    assert c.check({"op": "when", "event": "lightning", "do": [{"act": "lightning"}]})["event"] == "lightning"


def test_who_is_told_about_it():
    assert "weather" in modules_for("a thunderstorm over the sea")
    assert "weather" not in modules_for("take me bowling")
