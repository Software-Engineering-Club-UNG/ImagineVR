"""An edit of a place that stands is only that: nobody dresses it again, and nobody gives it a game."""

import pytest

from imagine.router import asks_for_a_game
from imagine.session import Session

from test_fanout import PLAY, asked, ops, run

TOWN = [{"op": "terrain", "type": "flat", "material": "grass"}, {"op": "road", "id": "main", "kind": "street", "points": [[0, -40], [0, 40]], "width": 6},
        {"op": "spawn", "id": "left_kerb", "asset": "fence", "at": [-4, 0, 0]}, {"op": "spawn", "id": "right_kerb", "asset": "fence", "at": [4, 0, 0]},
        {"op": "spawn", "id": "bakery", "asset": "diner", "at": [-12, 0, 10]},
        {"op": "when", "id": "bell", "event": "press", "target": "bakery", "do": [{"act": "sound", "name": "bell"}]}]
WIDER = [{"op": "road", "id": "main", "kind": "street", "points": [[0, -40], [0, 40]], "width": 12},
         {"op": "modify", "id": "left_kerb", "tint": "#FFFFFF"}, {"op": "modify", "id": "right_kerb", "tint": "#FFFFFF"}]
SAY = {"op": "say", "text": "Twice as wide."}
UNWANTED = {"detail": [{"op": "scatter", "id": "unwanted", "asset": "cactus", "count": 30, "area": "around"}],
            "play": [{"op": "var", "name": "unwanted_score"}, {"op": "when", "id": "unwanted_rule", "event": "hit", "target": "cactus", "do": [{"act": "win"}]},
                     {"op": "say", "text": "Shoot the cacti!"}]}


def in_town(monkeypatch, director, text, **kwargs):
    session = Session("t")
    for stmt in TOWN:
        session.world.apply(stmt)
    out, calls, _ = run(monkeypatch, {"director": director, **UNWANTED}, text=text, session=session, **kwargs)
    return out, asked(calls), session


def houses(many, first=0):
    return [{"op": "spawn", "id": f"house_{n}", "asset": "house", "at": [-60 + 12 * n, 0, 60]} for n in range(first, first + many)]


def test_a_road_made_wider_is_not_a_new_game(monkeypatch):
    out, who, session = in_town(monkeypatch, [*WIDER, SAY], "widen the main road and paint both kerbs white")
    assert who == ["director"] and [s["text"] for s in out if s["op"] == "say"] == [SAY["text"]]
    assert [op for op in ops(out) if op not in ("status", "think")] == ["road", "modify", "modify", "say", "done"]
    assert list(session.world.rules) == ["bell"] and "unwanted" not in str(session.world.render())
    assert session.world.extras["road:main"]["width"] == 12 and session.world.things["left_kerb"]["tint"] == "#FFFFFF"
    _, calls, _ = run(monkeypatch, {"director": [SAY]}, text="what did you do?", session=session)
    assert '"width":12' in calls[0]["content"].replace(" ", "") and "#FFFFFF" in calls[0]["content"], "and the next call is shown it"


@pytest.mark.parametrize("director,text", [
    ([TOWN[0] | {"material": "sand"}, *WIDER], "make the ground sand and the road wider"),
    ([*WIDER, {"op": "road", "id": "lane", "kind": "street", "points": [[0, 0], [30, 0]]}, *houses(2)], "add a side street with two houses"),
])
def test_nor_is_a_small_addition(monkeypatch, director, text):
    assert in_town(monkeypatch, [*director, SAY], text)[1] == ["director"]


@pytest.mark.parametrize("director,text", [
    ([{"op": "clear"}, *TOWN[:5]], "build me a different town"),
    ([{"op": "road", "id": "north", "kind": "street", "points": [[-80, 60], [80, 60]]}, *houses(6)], "add a whole village to the north"),
    (WIDER, "make the road wider and turn this into a zombie game"),
])
def test_a_new_place_or_a_game_that_was_asked_for_gets_both_writers(monkeypatch, director, text):
    out, who, session = in_town(monkeypatch, [*director, SAY], text)
    assert who == ["detail", "director", "play"] and any("unwanted_rule" in name for name in session.world.rules)
    assert [s["text"] for s in out if s["op"] == "say"][-1].startswith("Shoot the cacti!") or "Shoot the cacti!" in out[-2].get("text", "")


def test_so_does_a_town_where_there_was_nothing(monkeypatch):
    _, calls, _ = run(monkeypatch, {"director": [*TOWN[:5], SAY], "play": PLAY}, text="build me a town")
    assert {"detail", "play"} < set(asked(calls))


@pytest.mark.parametrize("text,game", [
    ("add a road race", True), ("add another race here", True), ("turn it into a zombie survival game", True), ("give me a quest", True), ("make it playable", True),
    ("widen the race track", False), ("paint the road to match the kerb", False), ("widen the main road and paint both kerbs white", False), ("make the battle tower taller", False), ("", False),
])
def test_what_asks_for_a_game(text, game):
    assert asks_for_a_game(text) is game


def test_a_game_asked_for_where_nothing_is_laid_out_is_the_directors_to_write(monkeypatch):
    game = [{"op": "var", "name": "score"}, {"op": "when", "id": "ring", "event": "press", "target": "bakery", "do": [{"act": "add", "var": "score"}]}]
    _, who, session = in_town(monkeypatch, [*game, SAY], "make a game of ringing the bell")
    assert who == ["director"] and set(session.world.rules) == {"bell", "ring"}
