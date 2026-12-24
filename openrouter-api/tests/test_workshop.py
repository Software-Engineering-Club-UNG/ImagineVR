"""
The workshop's script (imagine/workshop.ndjson), without a headset: that it passes the server's own checks as it is written, that its
steps go by what happens, and that its words are a first-time player's. shared/workshop-play.json is played by Unity too.
"""

import json
import re
from pathlib import Path

import pytest

from imagine import brief, delivered, expr, main, playable, usable, workshop
from imagine.language import WorldState
from imagine.turn import Caps
from test_playbooks import CATALOG, follow_lines

SHARED = Path(__file__).resolve().parents[2] / "shared"
PLAY = json.loads((SHARED / "workshop-play.json").read_text(encoding="utf-8"))
OLD_CAPS = "structures-v2"
CAPS = "play-v1,edits-v1,structures-v2,ready-v1"


def catalog():
    main.load_files(force=True)
    return Caps(CAPS).library(main.state.files.catalog)


def checked(world: WorldState | None = None) -> tuple[list[dict], WorldState]:
    caps = Caps(CAPS)
    world = world or WorldState()
    checker = caps.checker(catalog(), world)
    return [checker.check(raw) for raw in workshop.lines()], world


def test_every_line_passes_the_checker_as_it_is_written():
    sent, _ = checked()
    assert None not in sent
    follow_lines([json.dumps(raw) for raw in workshop.lines()], sent)
    assert [stmt["op"] for stmt in sent] == [raw["op"] for raw in workshop.lines()], "nothing was made another statement"
    assert sent[0] == {"op": "clear", "everything": True} and sent[-1]["op"] == "say"
    assert all(stmt["asset"] in CATALOG | {"cube", "sphere"} for stmt in sent if stmt["op"] == "spawn")
    assert len({stmt["id"] for stmt in sent if "id" in stmt}) == len([stmt for stmt in sent if "id" in stmt])


def test_it_can_be_played_and_used_and_nothing_asked_for_is_missing():
    world, text = WorldState(), "let's play a basketball game"
    before = playable.Now(world, "")            # as a turn does: what was there is noted before the first line
    turn = type("Turn", (), {"kind": "user", "stood": False, "cleared": False})()
    can = usable.Usable(text, brief.Brief(text, world, ()), [], turn, world, catalog())
    wanted = delivered.Wanted().asked("a ball, two red buttons and a lever", [], False, world, catalog())
    checked(world)
    game = playable.Game(world, before)
    assert [str(fault) for fault in game.faults()] == [] and {"rule:scored", "rule:took"} <= game.alive
    assert wanted.missing(world, catalog()) == []
    assert "thing:ball" in can.found(), "there is something to do, and all that it takes is there"
    assert {"thing:ball", "zone:goal", "var:goals"} <= set(can._rule(world.rules["scored"]))


def test_what_is_in_reach_is_near_enough_and_at_hand_height():
    spawns = {raw["id"]: raw for raw in workshop.lines() if raw["op"] == "spawn"}
    for name in ("ball", "return_button", "light_switch", "skip_button"):
        x, _, z = spawns[name]["at"]
        assert (x * x + z * z) ** 0.5 <= 0.6, name
    top = spawns["stand"]["scale"][1]
    assert 0.75 <= spawns["ball"]["at"][1] + 0.12 <= 1.1 and top <= spawns["ball"]["at"][1], "the ball lies on the stand"
    for name, high in (("return_button", 1.09), ("light_switch", 0.99), ("skip_button", 1.09)):
        assert 0.75 <= high * spawns[name]["scale"] <= 1.1, name
    goal = next(raw for raw in workshop.lines() if raw["op"] == "zone")
    assert 0.75 <= goal["at"][1] <= 1.1 and goal["at"][1] - goal["size"][1] / 2 == pytest.approx(spawns["goal_floor"]["at"][1] + 0.04), "from the floor of the goal up"


def test_nothing_speaks_and_nothing_names_a_control():
    said = []
    for raw in workshop.lines():
        said += [raw.get("text"), raw.get("label"), raw.get("objective")]
        for action in raw.get("do", []):
            assert action["act"] not in ("speak", "narrate", "direct", "win", "lose"), "a voice is asked of a provider"
            said.append(action.get("text"))
    control = re.compile(r"\b([Tt]rigger|[Gg]rip|[Tt]humbstick|[Ll]eft stick|[Rr]ight stick|Esc|Space|Enter|mouse|[Cc]lick|[Kk]ey)\b|\b[Pp]ress (the )?([A-Z]\b|menu)")
    assert [text for text in said if text and (control.search(text) or len(text) > 90)] == []


class Rules:
    """As much of Rules.cs as the workshop needs: what goes off, every `if` asked before anything is done, and the counters."""

    def __init__(self):
        sent, _ = checked()
        self.rules = [stmt for stmt in sent if stmt["op"] == "when"]
        self.counters = {stmt["name"]: stmt["value"] for stmt in sent if stmt["op"] == "var"}
        self.objective = next(stmt["objective"] for stmt in sent if stmt["op"] == "hud")
        self.done: list[dict] = []

    def _says(self, text: str | None) -> bool:
        return text is None or bool(expr.evaluate(expr.parse(text), self.counters))

    def fire(self, event: str, target: str, zone: str | None = None) -> None:
        for rule in self.rules:
            if (rule["event"], rule["target"], rule.get("zone")) != (event, target, zone) or not self._says(rule.get("if")):
                continue
            for action in [action for action in rule["do"] if self._says(action.get("if"))]:
                self.done.append(action)
                if action["act"] == "objective":
                    self.objective = action["text"]
                elif action["act"] in ("set", "add"):
                    value = action.get("to") if action["act"] == "set" else action.get("by", 1)
                    value = expr.evaluate(expr.parse(value), self.counters) if isinstance(value, str) else value
                    self.counters[action["var"]] = value + (self.counters[action["var"]] if action["act"] == "add" else 0)


@pytest.mark.parametrize("play", PLAY["plays"], ids=[play["why"] for play in PLAY["plays"]])
def test_the_steps_go_by_what_happens(play):
    rules = Rules()
    for number, step in enumerate(play["steps"]):
        do = step["do"]
        if do == "replay":
            rules = Rules()
        elif do == "grab":
            rules.fire("grab", "ball")
        elif do == "throw_in":
            rules.fire("enter", "ball", "goal")
        elif do == "press":
            rules.fire("press", step["what"])
        else:
            assert do in ("miss", "roll"), do
        then = dict(step["then"])
        assert then.pop("objective", rules.objective) == rules.objective, (number, step)
        assert {name: rules.counters[name] for name in then} == then, (number, step)


def test_the_button_brings_the_ball_back_and_the_switch_turns_the_light_and_turns_it_back():
    rules = Rules()
    rules.fire("press", "return_button")
    assert {"act": "reset", "target": "ball"} in rules.done
    lit = next(raw for raw in workshop.lines() if raw.get("id") == "lamp")
    for colour in ("#4090FF", "#FFC070"):
        rules.done.clear()
        rules.fire("press", "light_switch")
        [change] = [action for action in rules.done if action["act"] == "modify"]
        assert (change["target"], change["tint"], change["light"]["color"]) == ("lamp", colour, colour)
    assert lit["light"]["color"] == "#FFC070", "the second turn is back to what it was"


def test_a_ball_that_lies_in_the_goal_is_one_goal():
    [scored] = [stmt for stmt in checked()[0] if stmt.get("id") == "scored"]
    assert (scored["event"], scored["zone"], scored["cooldown"]) == ("enter", "goal", 1.5), "it goes off as the ball goes in, not while it is in"
