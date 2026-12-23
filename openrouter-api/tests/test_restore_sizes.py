"""How big things are, as the server remembers them: after resizes, and after the headset has told it of the place again."""
import json

import pytest

from imagine import saves
from imagine.language import WorldState


class Session:
    def __init__(self):
        self.world, self.history, self.runtime = WorldState(), [], None


def said(*lines) -> WorldState:
    world = WorldState()
    for line in lines:
        world.apply(json.loads(line))
    return world


def told_again(*lines) -> WorldState:
    session = Session()
    assert saves.restore(session, "\n".join(lines).encode()) == len(lines)
    return session.world


def block(name, scale):
    return json.dumps({"op": "spawn", "id": name, "asset": "cube", "at": [0, 0, 20], "scale": scale})


def resize(name, scale):
    return json.dumps({"op": "modify", "id": name, "scale": scale})


def test_a_platform_doubled_twice_is_remembered_the_same_after_a_restore():
    live = said(block("platform", [2, 1, 3]), resize("platform", 2), resize("platform", 2))
    # what the headset has kept of that (see SavesSizesTests.cs)
    again = told_again(block("platform", [2, 1, 3]), '{"op":"modify","id":"platform","scale":[8,4,12]}')
    assert live.things["platform"]["scale"] == again.things["platform"]["scale"] == [8, 4, 12]


def test_a_row_and_one_of_it_are_each_what_they_last_became():
    row = [block("post_1", [2, 1, 3]), block("post_2", 2), block("post_3", [1, 2, 1])]
    live = said(*row, resize("post", 2), resize("post_1", 0.5), resize("post_2", 3), resize("post", 1.5), resize("post_3", 2))
    # one change to all of it, then how big the stretched ones came to be
    again = told_again(*row, resize("post_2", 3), resize("post", 1.5), resize("post_1", [3, 1.5, 4.5]), resize("post_3", [6, 12, 6]))
    for name, scale in {"post_1": [3, 1.5, 4.5], "post_2": 1.5, "post_3": [6, 12, 6]}.items():
        assert live.things[name]["scale"] == again.things[name]["scale"] == scale


@pytest.mark.parametrize("scale", [[40, 1, 40], [60, 60, 60]])
def test_what_has_grown_past_what_can_be_asked_for_at_once_stays_that_big(scale):
    grown = [2 * each for each in scale]
    assert said(block("slab", scale), resize("slab", 2)).things["slab"]["scale"] == grown
    assert told_again(block("slab", scale), resize("slab", grown)).things["slab"]["scale"] == grown
