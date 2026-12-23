"""With IMAGINE_DEPTH=0 one call does everything: nothing it is told speaks of others who will finish its work."""

import re

import pytest

from imagine import config, structures
from imagine.prompts import MODULES, Prompts

from test_fanout import CATALOG, PLAYBOOK, PROMPTS, run

KART = {"op": "make", "name": "soapbox_kart", "kind": "vehicle", "refine": "a plank kart on pram wheels",
        "parts": [{"shape": "cube", "position": [0, 0.3, 0], "scale": [0.8, 0.1, 1.6], "color": "#B08040"}] * 14}
SCENE = [{"op": "sky", "preset": "golden_hour"}, KART, {"op": "spawn", "id": "kart", "asset": "soapbox_kart", "at": [0, 0, 4]}, {"op": "say", "text": "Climb in."}]


def at_depth(monkeypatch, depth, text="build me a soapbox kart", lines=SCENE, **kwargs):
    monkeypatch.setattr(config, "DEPTH", depth)
    return run(monkeypatch, {"director": lines}, text=text, **kwargs)


@pytest.mark.parametrize("text", ["build me a soapbox kart", "a haunted castle with a quest", "make the sky darker", *[e.ask for e in PLAYBOOK.examples]])
def test_nothing_it_is_told_promises_help(monkeypatch, text):
    _, calls, _ = at_depth(monkeypatch, 0, text, [{"op": "say", "text": "Done."}])
    told = calls[0]["system"] + calls[0]["content"]
    assert not re.search(r"refine|modeller|two more writers|Write ONE line|MODEL THIS|\{\{", told)
    assert "You do all of it yourself" in told and "Silhouette first" in told
    assert len(calls) == 1 and len(calls[0]["system"]) < 42_000      # (47,000 when it was given all that the modeller is told)


def test_a_made_thing_is_whole_and_placed_and_then_the_turn_is_closed(monkeypatch):
    out, calls, _ = at_depth(monkeypatch, 0)
    assert [s["op"] for s in out if s["op"] in ("make", "spawn", "say", "note")] == ["make", "spawn", "say"] and len(calls) == 1
    made = next(s for s in out if s["op"] == "make")
    assert len(made["parts"]) == 14 and "refine" not in made and out[-1]["outcome"] == "world_changed"


def test_a_small_edit_is_only_that(monkeypatch):
    out, calls, _ = at_depth(monkeypatch, 0, "make the sky darker", [{"op": "sky", "preset": "night_stars"}, {"op": "say", "text": "Night it is."}])
    assert [s["op"] for s in out if s["op"] not in ("status", "think")] == ["sky", "say", "done"] and len(calls) == 1


@pytest.mark.parametrize("depth", [1, 2])
def test_with_modellers_it_is_told_of_them(monkeypatch, depth):
    out, calls, _ = at_depth(monkeypatch, depth)
    told = calls[0]["system"]
    assert "a modeller replaces it" in told and "You do all of it yourself" not in told and "Silhouette first" not in told and "{{" not in told
    craft = next(call["system"] for call in calls if call["who"] == "craft")
    assert craft.startswith("You are the modeller") and "Write ONE line" in craft and "Silhouette first" in craft and "{{" not in craft


def test_a_section_that_is_not_there_is_done_without(monkeypatch, tmp_path):
    for name in ("core", "make", "play"):
        (tmp_path / f"{name}.md").write_text((config.PROMPTS_DIR / f"{name}.md").read_text(encoding="utf-8"), encoding="utf-8")
    few = Prompts.load(config.PROMPT_PATH, tmp_path, CATALOG)
    out, calls, _ = at_depth(monkeypatch, 0, prompts=few)
    assert out[-1]["outcome"] == "world_changed" and "{{" not in calls[0]["system"] + few.craft()


def test_the_longest_it_can_be():
    sections = PROMPTS.alone
    assert len(sections["core"]) < 24_000
    assert sum(len(sections[name]) for name in ("core", *MODULES, "style", "geometry", "alone")) + len(structures.PROMPT) < 50_000
