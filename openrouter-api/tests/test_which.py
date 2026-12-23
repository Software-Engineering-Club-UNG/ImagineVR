"""One thing is to go and there are several it could be: they are asked which, and only that one goes (which.py)."""

import time

import pytest

from imagine import saves, which
from imagine.language import Checker
from imagine.session import Session

from test_fanout import CATALOG, NEW, run

EXACT = NEW + ",edits-v1"
NEARER = {"op": "spawn", "id": "tower_1", "asset": "tower", "at": [-3, 0, 6]}
FURTHER = {"op": "spawn", "id": "tower_2", "asset": "tower", "at": [5, 0, -14]}
TOWERS = [NEARER, FURTHER, {"op": "spawn", "id": "tower_door", "asset": "cube", "at": [-3, 0, 5]}, {"op": "spawn", "id": "oak", "asset": "oak_tree", "at": [1, 0, 9]}]
# a director who takes away the wrong one, by its id or by a name that both have, or puts something in its place
WRONG = [{"op": "remove", "id": "tower_1"}, {"op": "remove", "id": "tower_2"}, {"op": "remove", "id": "tower"}, {"op": "spawn", "id": "tower_1", "asset": "barrel"}, {"op": "say", "text": "Gone."}]


def here(*things):
    session = Session("t")
    for stmt in things or TOWERS:
        session.world.apply(dict(stmt))
    return session


def says(monkeypatch, session, text, lines=WRONG, **kwargs):
    """What is sent for it, and how many models were asked."""
    kwargs.setdefault("capabilities", EXACT)
    out, calls, _ = run(monkeypatch, {"director": lines}, text=text, session=session, **kwargs)
    return [s for s in out if s["op"] not in ("status", "think")], calls


def towers(session):
    return {key for key, thing in session.world.things.items() if thing["asset"] == "tower"}


def gone(out):
    return [s["id"] for s in out if s["op"] == "remove"]


# ---------------------------------------------------------------------------- asked first

@pytest.mark.parametrize("capabilities", [EXACT, NEW, ""])
def test_two_towers_are_asked_about_before_anything_is_done(monkeypatch, capabilities):
    session = here()
    out, calls = says(monkeypatch, session, "remove the tower", capabilities=capabilities)
    assert not calls and [s["op"] for s in out] == ["say", "done"] and out[-1]["outcome"] == "answered", "nothing that the headset would note an undo for"
    assert out[0]["text"] == 'Which tower do you mean: the one 7 m ahead on your left or the one 15 m behind you on the right? Say "the nearer one", or never mind.'
    assert towers(session) == {"tower_1", "tower_2"} and session.history[-1] == ("remove the tower", out[0]["text"])


@pytest.mark.parametrize("answer,goes", [("the nearer one", "tower_1"), ("The far one, please.", "tower_2"), ("the one on the left", "tower_1"), ("the one behind me", "tower_2"), ("number two", "tower_2")])
def test_the_one_they_choose_goes_whatever_the_model_writes(monkeypatch, answer, goes):
    session = here()
    says(monkeypatch, session, "remove the tower")
    out, calls = says(monkeypatch, session, answer)
    assert gone(out) == [goes] and towers(session) == {"tower_1", "tower_2"} - {goes}
    assert 'USER SAYS: "remove the tower"' in calls[0]["content"] and f": {goes}. Do what they ask to that and to no other" in calls[0]["content"]
    assert session.choice is None and session.history[-1] == (answer, "Gone.")


def test_it_is_the_one_that_was_nearer_when_they_were_asked_wherever_they_look_and_stand_by_then(monkeypatch):
    for frame in ([0.0, 0.0, 180.0], [5.0, -13.0, 90.0]):
        session = here()
        says(monkeypatch, session, "remove the tower")
        assert gone(says(monkeypatch, session, "the nearer one", frame=frame)[0]) == ["tower_1"]
        session = here()
        says(monkeypatch, session, "remove the tower")
        assert gone(says(monkeypatch, session, "the one on the left", frame=frame)[0]) == ["tower_1"], "left as they were told, and not as they stand now"


def test_that_one_is_the_one_they_look_at_now(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    assert gone(says(monkeypatch, session, "that one", frame=[0.0, 0.0, 160.0])[0]) == ["tower_2"]


def test_in_an_interior_they_are_told_by_their_rooms(monkeypatch):
    house = {"op": "structure", "id": "house", "rooms": [{"id": "kitchen", "size": [6, 6]}, {"id": "hall", "size": [6, 6]}]}
    session = here()
    checker = Checker(CATALOG, session.world, None, structures=True, wide=True, play=True)
    for stmt in (house, {"op": "spawn", "id": "lamp_1", "asset": "lantern", "room": "kitchen", "at": [1, 0, 0]}, {"op": "spawn", "id": "lamp_2", "asset": "lantern", "room": "hall", "at": [1, 0, 0]}):
        checker.check(stmt)
    out, _ = says(monkeypatch, session, "delete the lamp")
    assert "the one in the kitchen 5 m" in out[0]["text"] and "the one in the hall 5 m" in out[0]["text"]


def test_what_is_written_on_them_is_said(monkeypatch):
    session = here({**NEARER, "label": "North"}, {**FURTHER, "label": "South"})
    out, _ = says(monkeypatch, session, "remove the tower")
    assert '"North" 7 m ahead' in out[0]["text"] and gone(says(monkeypatch, session, "the south one")[0]) == ["tower_2"]


def test_something_else_in_its_place_is_asked_about_too(monkeypatch):
    session = here()
    out, calls = says(monkeypatch, session, "replace the tower with a fountain")
    assert not calls and out[0]["text"].startswith("Which tower")
    fountain = {"op": "spawn", "id": "fountain", "asset": "fountain", "at": [5, 0, -14]}
    says(monkeypatch, session, "the far one", [{"op": "remove", "id": "tower"}, fountain])
    assert set(session.world.things) == {"tower_1", "tower_door", "oak", "fountain"}


# ---------------------------------------------------------------------------- the place is another by then

def test_when_one_of_them_has_gone_they_are_asked_again(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    session.world.apply({"op": "remove", "id": "tower_1"})
    out, calls = says(monkeypatch, session, "the nearer one")
    assert not calls and "something has changed" in out[0]["text"] and "There is only the one 15 m behind you on the right now" in out[0]["text"] and towers(session) == {"tower_2"}
    assert gone(says(monkeypatch, session, "yes", WRONG[1:2])[0]) == ["tower_2"]


@pytest.mark.parametrize("change", [{"op": "spawn", "id": "tower_1", "asset": "tower", "at": [30, 0, 6]}, {"op": "spawn", "id": "tower_3", "asset": "tower", "at": [1, 0, 3]}, {"op": "modify", "id": "tower_2", "scale": 3}])
def test_so_they_are_when_one_was_moved_or_changed_or_there_is_another(monkeypatch, change):
    session = here()
    says(monkeypatch, session, "remove the tower")
    session.world.apply(change)
    before = towers(session)
    out, calls = says(monkeypatch, session, "the nearer one")
    assert not calls and "something has changed" in out[0]["text"] and towers(session) == before
    assert len(gone(says(monkeypatch, session, "the nearest one")[0])) == 1


def test_when_none_is_left_there_is_nothing_to_ask(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    for name in ("tower_1", "tower_2"):
        session.world.apply({"op": "remove", "id": name})
    out, calls = says(monkeypatch, session, "the nearer one")
    assert not calls and "no tower here any more" in out[0]["text"] and session.choice is None


def test_an_answer_that_comes_late_is_asked_for_again(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    session.choice = session.choice._replace(asked=time.monotonic() - which.SECONDS - 1)
    out, calls = says(monkeypatch, session, "the nearer one")
    assert not calls and out[0]["text"].startswith("That was a while ago") and towers(session) == {"tower_1", "tower_2"}


def test_a_place_told_again_by_the_headset_goes_on_with_the_question_and_another_place_does_not():
    session = here()
    session.choice = which.hear(None, "remove the tower", Checker(CATALOG, session.world, None, play=True)).choice
    body = b'{"op":"spawn","id":"tower_1","asset":"tower","at":[-3,0,6]}'
    other = Session("new")
    saves.restore(other, body, CATALOG, session)
    assert other.choice == session.choice, "what they answer is held against what is there now"
    saves.restore(session, body, CATALOG)
    assert session.choice is None


# ---------------------------------------------------------------------------- no answer

@pytest.mark.parametrize("text", ["never mind", "Cancel.", "no", "leave them both", "forget it", "neither of them", "don't"])
def test_never_mind_leaves_both(monkeypatch, text):
    session = here()
    says(monkeypatch, session, "remove the tower")
    out, calls = says(monkeypatch, session, text)
    assert not calls and out[0]["text"] == "All right, every tower stays." and towers(session) == {"tower_1", "tower_2"} and session.choice is None


@pytest.mark.parametrize("text", ["make it night", "a forest", "one second", "that's all", "close it", "remove the oak", "go left"])
def test_whatever_else_they_say_takes_neither_away(monkeypatch, text):
    session = here()
    says(monkeypatch, session, "remove the tower")
    out, calls = says(monkeypatch, session, text, [*WRONG[:-1], {"op": "sky", "preset": "night_stars"}, {"op": "say", "text": "Night."}])
    assert calls and "This is no answer to that" in calls[0]["content"] and not gone(out) and towers(session) == {"tower_1", "tower_2"} and "sky" in [s["op"] for s in out]
    assert session.world.things["tower_1"]["asset"] == "tower"
    out, calls = says(monkeypatch, session, "the nearer one")
    assert not calls and out[0]["text"].startswith("That was a while ago, or"), "and only an answer to the question put again will do"
    assert gone(says(monkeypatch, session, "the nearer one")[0]) == ["tower_1"]


def test_a_question_nobody_answers_is_forgotten(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    session.choice = session.choice._replace(asked=time.monotonic() - which.SECONDS - 1)
    says(monkeypatch, session, "make it night", [{"op": "sky", "preset": "night_stars"}])
    assert session.choice is None
    says(monkeypatch, session, "remove the tower")
    says(monkeypatch, session, "remove the tower on the left", WRONG[:1])
    assert session.choice is None and towers(session) == {"tower_2"}, "they have said which by themselves"


def test_it_waits_while_they_ask_something(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    assert says(monkeypatch, session, "how do I climb it?", [{"op": "say", "text": "With both hands."}])[1]
    assert gone(says(monkeypatch, session, "the far one")[0]) == ["tower_2"]


@pytest.mark.parametrize("text", ["the red one", "right", "yes", "not the left one", "the nearer one on the right", "the one by the house"])
def test_an_answer_that_does_not_settle_it_is_asked_for_again(monkeypatch, text):
    session = here()
    says(monkeypatch, session, "remove the tower")
    out, calls = says(monkeypatch, session, text)
    assert not calls and out[0]["text"].startswith("I can't tell from that which one.") and session.choice and towers(session) == {"tower_1", "tower_2"}


def test_what_a_story_does_by_itself_is_no_answer(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    run(monkeypatch, {"event": [{"op": "sky", "preset": "dusk"}]}, text="", event="the bell rang", session=session, capabilities=EXACT)
    assert gone(says(monkeypatch, session, "the nearer one")[0]) == ["tower_1"]


# ---------------------------------------------------------------------------- who is not asked

@pytest.mark.parametrize("text", [
    "remove both towers", "remove the towers", "remove all the towers", "remove a tower", "remove one of the towers", "remove tower_2", "remove the tower 2", "remove the red tower", "remove the tower on the left",
    "remove the tower near the oak", "remove the tower, the left one", "remove the last tower", "remove the tower I just made", "remove the oak", "remove the tower door", "remove the light from the tower", "take the tower",
    "don't remove the tower", "when I clap remove the tower", "make the dragon destroy the tower", "make the tower taller", "turn the tower around", 'a sign that says "remove the tower"', "how do I remove the tower", "remove it",
    "take the tower to the hill", "remove everything", "move the tower", "a game where I knock down the tower",
])
def test_who_says_which_or_means_them_all_or_something_else_is_not_asked(monkeypatch, text):
    session = here()
    _, calls = says(monkeypatch, session, text, [{"op": "say", "text": "Done."}])
    assert calls and session.choice is None and "WHICH ONE" not in calls[0]["content"]


def test_a_group_goes_as_it_always_did(monkeypatch):
    session = here()
    assert gone(says(monkeypatch, session, "remove both towers", WRONG[:2])[0]) == ["tower_1", "tower_2"] and not towers(session)
    session = here()
    says(monkeypatch, session, "remove the tower")
    assert gone(says(monkeypatch, session, "both of them", WRONG[:2])[0]) == ["tower_1", "tower_2"] and not towers(session)


def test_that_tower_is_the_one_before_them_when_there_is_only_one_there(monkeypatch):
    assert says(monkeypatch, here(), "remove that tower", frame=[0.0, 0.0, 160.0])[1]
    assert not says(monkeypatch, here(), "remove that tower", frame=[0.0, 0.0, 60.0])[1], "they look at neither"
    assert not says(monkeypatch, here(), "remove the tower", frame=[0.0, 0.0, 160.0])[1], "and nobody said that one"


def test_nor_where_nobody_knows_where_they_are_by_now(monkeypatch):
    sheep = [{"op": "spawn", "id": f"sheep_{n}", "asset": "sheep", "behavior": "wander"} for n in (1, 2)]
    guards = [{"op": "spawn", "id": f"guard_{n}", "asset": "knight", "persona": "A guard."} for n in (1, 2)]
    for things, text in ((sheep, "remove the sheep"), (guards, "remove the guard"), ([{**NEARER, "physics": True, "asset": "cube"}, FURTHER], "remove the tower")):
        assert says(monkeypatch, here(*things), text)[1], text


def test_the_name_of_a_world_is_not_taken_for_a_tower(monkeypatch):
    session = here()
    says(monkeypatch, session, "remove the tower")
    _, calls = says(monkeypatch, session, "the far one", [{"op": "say", "text": "Here."}], user_state=f"on foot; {saves.ASKED} to delete: far, near")
    assert calls and "WHICH ONE" not in calls[0]["content"]


def test_a_crowd_is_not_read_out(monkeypatch):
    session = here(*({"op": "spawn", "id": f"tower_{n}", "asset": "tower", "at": [n, 0, 10 * n]} for n in range(1, 9)))
    out, _ = says(monkeypatch, session, "remove the tower")
    assert "or one of 5 further off" in out[0]["text"] and '"the nearest one"' in out[0]["text"] and len(out[0]["text"]) <= 320
    assert gone(says(monkeypatch, session, "the nearest")[0]) == ["tower_1"]


def test_two_side_by_side_are_told_apart(monkeypatch):
    session = here({**NEARER, "at": [-1, 0, 10]}, {**FURTHER, "at": [1, 0, 10]})
    out, _ = says(monkeypatch, session, "remove the tower")
    assert "a little to your left" in out[0]["text"] and "a little to your right" in out[0]["text"] and 'Say "the left one"' in out[0]["text"]
    assert gone(says(monkeypatch, session, "the right one")[0]) == ["tower_2"]
