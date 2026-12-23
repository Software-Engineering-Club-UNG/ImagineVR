"""What the server remembers of a turn in which things were renamed, waited, were refused or never came back.

test_frames.py, test_targets.py and test_dialogue.py say what a statement does to the memory. Here the statements
come from several calls at once (test_writers.py): only what the headset is sent may leave a mark.
"""

import json

import pytest
from test_dialogue import JENNY, JOHN, SECRET, ask, tell
from test_writers import AFTER_THE_LOAD, CAR, MAKE, PLACE, matches_what_was_sent, only, run

from imagine import saves
from imagine.session import Session

AWAY = [100, 30, 90]
RED = "#FF0000"
CLEAR = {"op": "clear"}
BOX = {"op": "spawn", "id": "box", "asset": "cube", "at": [0, 0, 4]}


@pytest.fixture
def session(monkeypatch):
    """A world whose guide has let the secret out."""
    session = Session("t")
    tell(monkeypatch, session, JOHN)
    ask(monkeypatch, session, f"Listen: {SECRET}.")
    return session


# ---------------------------------------------------------------------------- what was turned away

@pytest.mark.parametrize("wipe", [CLEAR, {"op": "clear", "everything": True}], ids=["clear", "full clear"])
@pytest.mark.parametrize("who", ["event", "npc", "detail", "play"])
def test_a_clear_that_is_refused_sends_nobody_home(monkeypatch, session, who, wipe):
    how = {"event": {"event": "the bell rang", "text": None}, "npc": {"talk_to": "guide"}}.get(who, {"text": "turn this into a game"})
    place = [{"op": "road", "id": "lane"}, CAR, {**CAR, "id": "van"}] if who in ("detail", "play") else []
    out, _, _ = run(monkeypatch, {"director": place, who: [wipe, BOX]}, session=session, frame=AWAY, **how)
    box = only(out, "spawn")[-1]
    assert not only(out, "clear") and (box["at"], box["frame"]) == ([0, 0, 4], AWAY), "the user is where they were"
    assert "guide" in session.world.things and SECRET in ask(monkeypatch, session)


@pytest.mark.parametrize("who", ["director", "event", "npc", "play"])
def test_a_load_that_comes_to_nothing_costs_no_memory(monkeypatch, session, who):
    how = {"event": {"event": "the bell rang", "text": None}, "npc": {"talk_to": "guide"}}.get(who, {"text": "turn this into a game"})
    lead = [{"op": "road", "id": "lane"}, CAR, {**CAR, "id": "van"}] if who == "play" else []
    out, _, _ = run(monkeypatch, {"director": lead, who: AFTER_THE_LOAD if who == "director" else [AFTER_THE_LOAD[0], BOX]}, session=session, frame=AWAY, **how)
    assert len(only(out, "saves")) == (who == "director"), "only the user's own words bring a place back"
    if who != "director":
        assert only(out, "spawn")[-1]["frame"] == AWAY
    assert "guide" in session.world.things and SECRET in ask(monkeypatch, session), "the headset found nothing of that name: the place still stands"
    saves.restore(session, json.dumps(JOHN).encode())
    assert SECRET not in ask(monkeypatch, session), "the guide of a place that was loaded is as he was when it was kept"


# ---------------------------------------------------------------------------- what waited

NEW_GUIDE = {**JENNY, "asset": "zzzqqq", "at": [0, 0, 5]}


@pytest.mark.parametrize("made", [True, False], ids=["made", "stood in for"])
def test_someone_who_had_to_be_made_first_has_not_heard_it_either(monkeypatch, session, made):
    out, _, _ = run(monkeypatch, {"director": [NEW_GUIDE, {"op": "modify", "id": "guide", "tint": RED}], "missing": [MAKE] if made else []}, session=session, frame=AWAY)
    assert [s["op"] for s in out if s.get("id") == "guide"] == ["spawn", "modify"] and only(out, "spawn")[0]["frame"] == AWAY
    assert session.world.things["guide"]["tint"] == RED and matches_what_was_sent(out, session)
    asked = ask(monkeypatch, session)
    assert "Jenny" in asked and SECRET not in asked


def test_someone_who_waited_and_was_cleared_away_leaves_the_place_as_it_is(monkeypatch, session):
    out, _, _ = run(monkeypatch, {"director": [NEW_GUIDE, CLEAR, JOHN, BOX, MAKE]}, session=session, frame=AWAY)
    assert [s["id"] for s in only(out, "spawn")] == ["guide", "box"] and not any("frame" in s for s in out)
    asked = ask(monkeypatch, session)
    assert "John" in asked and SECRET not in asked


def test_a_gift_that_waited_through_a_clear_is_given_to_the_user_at_home(monkeypatch):
    gift = [{"op": "give", "asset": "zzzqqq"}, {"op": "modify", "id": "zzzqqq", "tint": RED}]
    out, _, session = run(monkeypatch, {"director": [*gift, CLEAR, BOX, MAKE]}, frame=AWAY)
    assert [s["op"] for s in out if s["op"] in ("clear", "give", "modify")] == ["clear", "give", "modify"]
    assert not any("frame" in s for s in out) and session.world.things["zzzqqq"]["tint"] == RED
    assert matches_what_was_sent(out, session)


# ---------------------------------------------------------------------------- what was renamed

def test_a_change_to_what_was_renamed_is_remembered_of_that_and_nothing_else(monkeypatch):
    pins = [{"op": "spawn", "id": f"pins_{n}", "asset": "cube", "at": [n, 0, 5]} for n in (1, 2)]
    place = PLACE[:-1] + [{**pins[0], "id": "pins_old"}] + PLACE[-1:]
    out, _, session = run(monkeypatch, {"director": place, "play": [*pins, {"op": "modify", "id": "pins", "tint": RED}, {"op": "modify", "id": "pins_2", "scale": 2}]})
    red = {key for key, thing in session.world.things.items() if thing.get("tint") == RED}
    assert red == {"p_pins_1", "p_pins_2"} and session.world.things["p_pins_2"]["scale"] == 2
    assert matches_what_was_sent(out, session)


def test_what_travels_under_another_name_still_goes_as_fast_as_it_may(monkeypatch):
    path = [[0, 0, 20], [40, 0, 20]]
    place = PLACE[:-1] + [{**CAR, "id": "convoy"}, {**CAR, "id": "patrol_boat"}] + PLACE[-1:]
    buses = [{"op": "spawn", "id": f"{name}_{n}", "asset": "cube", "path": path, "speed": 9} for name in ("convoy", "patrol") for n in (1, 2)]
    out, _, session = run(monkeypatch, {"director": place, "play": [
        *buses, {"op": "modify", "id": "patrol", "speed": 25}, {"op": "modify", "id": "convoy_1", "speed": 25}, {"op": "modify", "id": "convoy", "speed": 25}]})
    assert [(s["id"], s["speed"]) for s in only(out, "modify")] == [("p_patrol", 25), ("p_convoy_1", 25), ("convoy", 6)], "the convoy it was shown stands still"
    assert [session.world.things[f"p_patrol_{n}"]["speed"] for n in (1, 2)] == [25, 25] and matches_what_was_sent(out, session)


def test_someone_a_pass_gave_the_guides_name_to_is_someone_else(monkeypatch, session):
    run(monkeypatch, {"director": [{"op": "road", "id": "lane"}, CAR, {**CAR, "id": "van"}], "detail": [JENNY]}, text="turn this into a game", session=session)
    assert session.world.things["d_guide"]["name"] == "Jenny" and session.world.things["guide"]["name"] == "John"
    asked = ask(monkeypatch, session)
    assert "John" in asked and SECRET in asked


# ---------------------------------------------------------------------------- a clear, and what the headset said before it

@pytest.mark.parametrize("cleared", [True, False])
def test_the_passes_are_not_told_where_the_user_was_before_a_clear(monkeypatch, cleared):
    place = [*[CLEAR] * cleared, *PLACE[:-1], BOX]
    _, calls, _ = run(monkeypatch, {"director": place}, frame=AWAY, user_state="riding taxi; structure house; room hall", play_state="score 7")
    asked = {c["who"]: c["content"] for c in calls}
    assert "room hall" in asked["director"] and "score 7" in asked["director"]
    for who in ("detail", "play"):
        assert ("riding taxi" in asked[who], "room hall" in asked[who], "score 7" in asked[who]) == (not cleared,) * 3, who
        assert '"id":"box","asset":"cube","at":[0.0,0.0,4.0]' in asked[who]
