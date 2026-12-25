"""What the model is told about ground that has water of its own, and about ways that open. Both from worlds that a model really wrote: a slab for a sea before cliffs that have one, and a castle gate that shrank to nothing."""

import re

from test_fanout import CATALOG, PROMPTS

from imagine import config


def test_ground_with_water_of_its_own_is_named_and_no_other_is():
    line = next(each for each in CATALOG.render().split("\n") if each.startswith("Terrain types: "))
    types, wet = re.fullmatch(r"Terrain types: (\S+) \(these have their water, never lay any: (.+)\)", line).groups()
    assert set(wet.split(", ")) == {"island", "beach", "lake", "ocean", "wetlands", "archipelago", "cliffs"}
    assert set(wet.split(", ")) < set(types.split(",")) and "flat" in types.split(",")


def test_it_is_told_how_a_gate_opens():
    text = (config.PROMPTS_DIR / "core.md").read_text(encoding="utf-8")
    assert "a gate that opens and is no structure's door. Never shrink it." in text
