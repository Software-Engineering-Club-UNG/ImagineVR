"""A change they want to be told of before it is made (preview.py)."""

import asyncio
import copy
import json
from collections import deque

import pytest

from imagine import config, gen, llm, preview, saves, tts, turn
from imagine.language import Checker
from imagine.session import Session

from test_fanout import CATALOG, NEW, PLAYBOOK, PROMPTS, run

NOW = NEW + ",edits-v1,locks-v1,style-v1,prefs-v1,ready-v1"
PLACE = [
    {"op": "sky", "preset": "day"},
    {"op": "terrain", "type": "hills", "material": "grass"},
    {"op": "spawn", "id": "clock_tower", "asset": "tower", "at": [-10, 0, 20]},
    {"op": "spawn", "id": "hut_1", "asset": "house", "at": [10, 0, 20]},
    {"op": "spawn", "id": "hut_2", "asset": "house", "at": [20, 0, 20]},
    {"op": "scatter", "id": "wood", "asset": "pine_tree", "count": 30, "area": "around"},
    {"op": "var", "name": "coins", "value": 3},
    {"op": "when", "id": "rich", "event": "grab", "target": "hut_1", "do": [{"act": "add", "var": "coins"}]},
]
ANEW = [
    {"op": "think", "text": "A beach."},
    {"op": "clear"},
    {"op": "sky", "preset": "dusk"},
    {"op": "terrain", "type": "dunes", "material": "sand"},
    {"op": "spawn", "id": "boat", "asset": "rowboat", "at": [0, 0, 12]},
    {"op": "scatter", "id": "palms", "asset": "palm_tree", "count": 12, "area": "around"},
    {"op": "say", "text": "A beach with a boat."},
]
WISH = "clear everything and build a beach with a boat and exactly 12 palm trees, no people"
APPLY, WAITS = "apply it", 'Nothing is changed yet. Say "apply it", or "cancel".'


def place(*more):
    session = Session("t")
    checker = Checker(CATALOG, session.world, None, structures=True, wide=True, play=True, gen=True, exactly=True)
    for each in (*PLACE, *more):
        assert checker.check(copy.deepcopy(each)), each
    session.history.append(("a village", "Here it is."))
    return session


def says(monkeypatch, session, text, lines=None, **kwargs):
    kwargs.setdefault("capabilities", NOW)
    replies = lines if isinstance(lines, dict) else {"director": ANEW if lines is None else list(lines)}
    out, calls, _ = run(monkeypatch, copy.deepcopy(replies), text=text, session=session, **kwargs)
    return out, calls


def flat(what):
    """Whatever it is, in a form that is equal when it is."""
    if isinstance(what, dict):
        return {str(key): flat(value) for key, value in what.items()}
    if isinstance(what, (list, tuple, deque)):
        return [flat(value) for value in what]
    if isinstance(what, (set, frozenset)):
        return sorted(map(repr, what))
    return flat({key: value for key, value in vars(what).items() if key not in ("catalog", "made_at")}) if hasattr(what, "__dict__") else repr(what) if not isinstance(what, float) else "a time"


def known(session):
    """All that a server remembers of a place and what was said there."""
    return flat({"world": session.world, "history": session.history, "asked": session.asked, "wanted": session.wanted.items, "builds": [build for build in session.wanted.builds if not build.over], "offered": session.wanted.offered, "choice": session.choice})


def built(out):
    return [s for s in out if s["op"] not in ("say", "note", "think", "status", "done", "ready", "error")]


def heard(out, *ops):
    return " | ".join(s["text"] for s in out if s["op"] in (ops or ("note", "say")))


# ---------------------------------------------------------------------------- what is told, and what it leaves alone

def test_it_says_what_goes_and_what_comes_and_changes_nothing(monkeypatch):
    session = place()
    before = known(session)
    out, calls = says(monkeypatch, session, "preview: " + WISH)
    assert calls and f'"{WISH}"' in calls[0]["content"], "the words that ask for a preview are no part of the request"
    assert not built(out) and out[-1] == {"op": "done", "outcome": "answered"}
    told = heard(out)
    assert "CLEARS THE PLACE: everything here goes, clock tower, hut ×2, wood ×30" in told
    assert "REPLACES THE GROUND: hills grass, for dunes sand" in told
    assert "adds boat, palms ×12" in told and "sets sky" in told and "the game: 2 of its 2 parts go or change" in told
    assert "That would clear the place and take away 33 things, replace the ground and add 13 things. " + WAITS in told
    assert "A beach with a boat." not in told, "it is not there yet"
    assert known(session) == before


def test_what_is_only_changed_or_taken_is_told_as_that(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, "preview painting the tower red", [
        {"op": "modify", "id": "clock_tower", "tint": "#FF0000"}, {"op": "remove", "id": "hut_2"}, {"op": "spawn", "id": "hut_1", "asset": "barrel", "at": [0, 0, 9]}, {"op": "terrain", "material": "snow"}])
    told = heard(out)
    assert "TAKES AWAY hut ×2" in told and "adds hut" in told and "changes clock tower" in told and "CHANGES THE GROUND: hills snow" in told and "CLEARS" not in told


def test_saying_yes_plays_what_was_shown_as_if_it_had_been_asked_for_then(monkeypatch):
    twin, session = place(), place()
    live, _ = says(monkeypatch, twin, WISH)
    says(monkeypatch, session, "preview: " + WISH)
    out, calls = says(monkeypatch, session, APPLY)
    assert not calls, "nobody is asked again"
    assert built(out) == built(live) and heard(out, "say") == heard(live, "say") and out[-1] == live[-1] == {"op": "done", "outcome": "world_changed"}
    was, now = known(twin), known(session)
    for each in (was["world"], now["world"]):
        each["edits"] = sorted(each["edits"], key=each["edits"].get)       # in the same order, by one clock
    assert now == was and session.history[-1][0] == WISH


@pytest.mark.parametrize("words", [("apply it", "apply it"), ("yes", "yes"), ("go ahead", "apply the preview"), ("Yes, apply it please.", "ok")])
def test_twice_is_once(monkeypatch, words):
    session = place()
    says(monkeypatch, session, "preview: " + WISH)
    first, _ = says(monkeypatch, session, words[0])
    before = known(session)
    again, calls = says(monkeypatch, session, words[1])
    assert built(first) and not built(again) and not calls and heard(again) == preview.APPLIED and known(session) == before


# ---------------------------------------------------------------------------- what ends one

@pytest.mark.parametrize("words", ["cancel", "no", "never mind", "No thanks", "discard the preview", "cancel that"])
def test_dropping_it_leaves_everything_as_it_was(monkeypatch, words):
    session = place()
    before = known(session)
    says(monkeypatch, session, "preview: " + WISH)
    out, calls = says(monkeypatch, session, words)
    assert not calls and not built(out) and "Nothing was changed" in heard(out) and known(session) == before
    out, calls = says(monkeypatch, session, APPLY)
    assert not calls and not built(out) and heard(out) == preview.DROPPED and known(session) == before


def test_after_ten_minutes_it_has_gone(monkeypatch):
    session = place()
    before = known(session)
    says(monkeypatch, session, "preview: " + WISH)
    session.proposal.made -= preview.SECONDS + 1
    out, calls = says(monkeypatch, session, APPLY)
    assert not calls and not built(out) and heard(out) == preview.LATE and known(session) == before and not session.proposal.lines


@pytest.mark.parametrize("lines", [[*ANEW[:4], llm.LLMError("gone")], [llm.LLMError("gone")], [*ANEW[:5], "hang"]])
def test_one_that_fails_has_done_nothing(monkeypatch, lines):
    session = place()
    before = known(session)

    async def fake(system_prompt, content, model=None):
        for line in lines:
            if isinstance(line, Exception):
                raise line
            if line == "hang":
                await asyncio.sleep(3600)
            yield json.dumps(line)

    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "TURN_SECONDS", 0.5)
    monkeypatch.setattr(llm, "stream_lines", fake)

    async def collect():
        return [s async for s in turn.run_turn(session, CATALOG, PROMPTS, text="preview: " + WISH, capabilities=NOW, playbook=PLAYBOOK)]

    out = asyncio.run(collect())
    assert not built(out) and out[-1]["outcome"] == "failed" and any(s["op"] == "error" for s in out)
    assert known(session) == before and session.proposal is None


def test_one_that_nobody_waits_for_has_done_nothing(monkeypatch):
    session = place()
    before = known(session)
    monkeypatch.setattr(config, "OFFLINE", False)

    async def fake(system_prompt, content, model=None):
        for line in ANEW:
            await asyncio.sleep(0)
            yield json.dumps(line)

    monkeypatch.setattr(llm, "stream_lines", fake)

    async def left():
        statements = turn.run_turn(session, CATALOG, PROMPTS, text="preview: " + WISH, capabilities=NOW, playbook=PLAYBOOK)
        async for stmt in statements:
            if stmt["op"] == "think":
                break
        await statements.aclose()

    asyncio.run(left())
    assert known(session) == before and session.proposal is None and not session.lock.locked()


@pytest.mark.parametrize("what, lines, named", [
    ({"text": "paint the clock tower"}, [{"op": "modify", "id": "clock_tower", "tint": "#FF0000"}], "(clock tower)"),
    ({"text": "make it night"}, [{"op": "sky", "preset": "night_stars"}], "(sky)"),
    ({"text": None, "event": "the bell rang"}, {"event": [{"op": "spawn", "id": "ghost", "asset": "barrel", "at": [0, 0, 3]}]}, "(ghost)"),
    ({"text": "lock the clock tower"}, [], "(clock tower)"),
])
def test_a_place_that_has_changed_since_is_not_built_over(monkeypatch, what, lines, named):
    session = place()
    says(monkeypatch, session, "preview: " + WISH)
    says(monkeypatch, session, what["text"], lines, event=what.get("event", ""))
    before = known(session)
    out, calls = says(monkeypatch, session, APPLY)
    assert not calls and not built(out) and known(session) == before
    assert f"The place has changed since that preview {named}" in heard(out) and "Ask for a new one" in heard(out)
    out, calls = says(monkeypatch, session, APPLY)
    assert not calls and "The place has changed since" in heard(out)


def retold(session, *more):
    other = Session("again")
    lines = [stmt for stmt in (*session.world.globals.values(), *session.world.things.values(), *session.world.extras.values(), *session.world.rules.values(), *more)]
    return other, "\n".join(map(json.dumps, lines)).encode()


def test_it_goes_on_with_the_conversation_and_not_without_it(monkeypatch):
    session = place()
    says(monkeypatch, session, "preview: " + WISH)
    other, lines = retold(session)
    saves.restore(other, lines, CATALOG, session)
    out, calls = says(monkeypatch, other, APPLY)
    assert built(out) and not calls, "a turn was stopped, and it is the same place"

    # undone, or another place: that is a new conversation, and nothing in it says what a yes is about
    session = place()
    says(monkeypatch, session, "preview: " + WISH)
    other, lines = retold(session, {"op": "spawn", "id": "well", "asset": "well", "at": [0, 0, 5]})
    saves.restore(other, lines, CATALOG)
    out, calls = says(monkeypatch, other, APPLY)
    assert not calls and not built(out) and heard(out) == preview.NONE


def test_talk_does_not_end_it_but_a_bare_yes_is_then_of_something_else(monkeypatch):
    session = place()
    says(monkeypatch, session, "preview: " + WISH)
    says(monkeypatch, session, "how many huts are there?", [{"op": "say", "text": "Two."}])
    for text in ("yes", "accept", "no"):
        _, calls = says(monkeypatch, session, text, [{"op": "say", "text": "What?"}])
        assert calls, text
    out, calls = says(monkeypatch, session, "apply the preview")
    assert built(out) and not calls


def test_yes_and_something_more_is_not_built_without_that(monkeypatch):
    session = place()
    before = known(session)
    says(monkeypatch, session, "preview: " + WISH)
    out, calls = says(monkeypatch, session, "yes, but make it night")
    assert not calls and not built(out) and heard(out) == preview.AS_IT_IS and known(session) == before
    out, _ = says(monkeypatch, session, APPLY)
    assert built(out)


def test_one_that_is_cut_off_while_it_is_built_is_not_begun_again(monkeypatch):
    session = place()
    says(monkeypatch, session, "preview: " + WISH)

    async def some():
        statements = turn.run_turn(session, CATALOG, PROMPTS, text=APPLY, capabilities=NOW, playbook=PLAYBOOK)
        async for stmt in statements:
            if stmt["op"] == "terrain":
                break
        await statements.aclose()

    asyncio.run(some())
    assert "clock_tower" not in session.world.things and "boat" not in session.world.things
    out, calls = says(monkeypatch, session, APPLY)
    assert not calls and not built(out) and heard(out) == preview.CUT


@pytest.mark.parametrize("text", ["build it bigger", "do it again", "apply the paint to the tower", "cancel the music", "drop the boat", "accept the quest", "yes the tower is nice", "confirm that the door is open"])
def test_what_only_begins_like_an_answer_is_none(text):
    session = place()
    waiting = preview.Proposal([], preview.world_of(session.world), (), None, ("", ""))
    assert preview.answers(text, waiting, session.world) is False and not waiting.over


# ---------------------------------------------------------------------------- what is worked out on the copy

def test_what_is_asked_or_turned_down_is_told_and_nothing_waits(monkeypatch):
    session = place()
    before = known(session)
    for text in ("preview removing the hut", "remove the hut, but show me first"):
        out, calls = says(monkeypatch, session, text)
        assert not calls and "?" in heard(out, "say") and "say which in a new preview" in heard(out) and known(session) == before and session.proposal is None
    out, _ = says(monkeypatch, session, "preview a dance", [{"op": "say", "text": "I can't dance."}])
    assert heard(out, "say") == "I can't dance." and session.proposal is None


def test_what_is_still_missing_of_another_build_is_as_missing_as_it_was(monkeypatch):
    session = place()

    def cut(_):
        yield {"op": "spawn", "id": "well", "asset": "well", "at": [0, 0, 9]}
        raise llm.LLMError("gone")

    async def fake(system_prompt, content, model=None):
        for line in cut(content):
            yield json.dumps(line)

    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(llm, "stream_lines", fake)

    async def collect():
        return [s async for s in turn.run_turn(session, CATALOG, PROMPTS, text="build a farm with a well, a barn, a mill and a stable", capabilities=NOW, playbook=PLAYBOOK)]

    asyncio.run(collect())
    session.wanted.begins(session.world, CATALOG)       # as every turn does, whatever it is about
    before = known(session)
    assert before["builds"], "precondition: there is something to go on with"
    says(monkeypatch, session, "preview a farm without a barn, no mill either, and clear the rest", [{"op": "clear"}, {"op": "spawn", "id": "mill", "asset": "windmill", "at": [9, 0, 9]}])
    assert session.proposal and known(session) == before


def test_saved_places_and_the_like_are_not_previewed(monkeypatch):
    session = place()
    before = known(session)
    out, _ = says(monkeypatch, session, "preview the ice castle I saved", [{"op": "saves", "act": "load", "name": "ice castle"}])
    assert not built(out) and heard(out, "say") == preview.NOT_THIS and known(session) == before and session.proposal is None
    for text in ("undo the last change, but show me first", "forget all my preferences, but show me first"):
        out, calls = says(monkeypatch, session, text)
        assert not calls and heard(out, "say") == preview.NOT_THIS, text


def test_locks_hold_in_a_preview(monkeypatch):
    session = place()
    session.world.apply({"op": "modify", "id": "clock_tower", "locked": True})
    out, _ = says(monkeypatch, session, "preview: paint everything", [{"op": "modify", "id": "clock_tower", "tint": "#FF0000"}, {"op": "modify", "id": "hut_1", "tint": "#FF0000"}])
    assert "The clock tower is locked" in heard(out) and "changes hut |" in heard(out)
    out, _ = says(monkeypatch, session, APPLY)
    assert [s["id"] for s in built(out)] == ["hut_1"]


def test_a_door_is_as_it_was_while_it_is_opened_in_the_copy(monkeypatch):
    house = {"op": "structure", "id": "cabin", "rooms": [{"id": "hall", "size": [6, 6]}, {"id": "den", "size": [6, 6]}]}
    session = place(house)
    door = session.world.structure["doors"][0]["id"]
    before = known(session)
    says(monkeypatch, session, "preview opening the door", [{"op": "door", "id": door, "state": "open"}])
    assert known(session) == before
    out, _ = says(monkeypatch, session, APPLY)
    assert [s["op"] for s in built(out)] == ["door"] and known(session)["world"]["structure"] != before["world"]["structure"]
    # and one that is built and opened in the same go is sent as it was built
    says(monkeypatch, session, "preview a new house", [{**house, "id": "lodge"}, {"op": "door", "id": "lodge_exit", "state": "open"}])
    lodge = next(stmt for stmt in map(json.loads, session.proposal.lines) if stmt["op"] == "structure")
    assert {each["state"] for each in lodge["doors"]} == {"closed"}


def test_nobody_speaks_and_nothing_is_painted_before_it_is_wanted(monkeypatch):
    begun = []
    monkeypatch.setattr(tts, "enabled", lambda: True)
    monkeypatch.setattr(tts, "start", lambda text, voice=None, admit=None: begun.append(text) or f"clip{len(begun)}")
    monkeypatch.setattr(gen, "enabled", lambda: True)
    monkeypatch.setattr(gen, "start", lambda kind, prompt: begun.append(prompt) or f"pic{len(begun)}")
    session = place()
    lines = [{"op": "sky", "image": "a stormy sea at dusk"}, {"op": "spawn", "id": "boat", "asset": "rowboat", "at": [0, 0, 12]}, {"op": "narrate", "text": "The tide comes in."}, {"op": "say", "text": "There is a storm."}]
    out, _ = says(monkeypatch, session, "preview a storm", lines, base_url="http://here")
    assert begun == [s["text"] for s in out if s["op"] == "say"] and "later:" not in json.dumps(out)
    out, _ = says(monkeypatch, session, APPLY, base_url="http://here")
    assert begun[1:] == ["a stormy sea at dusk", "The tide comes in.", "There is a storm."] and "later:" not in json.dumps(out) and "later:" not in json.dumps(flat(session.world))
    assert next(s for s in out if s["op"] == "sky")["image_url"] == "http://here/v1/gen/pic2" and [s for s in out if s["op"] == "say"][0]["audio"] == "http://here/v1/audio/clip4"


def test_it_is_no_bigger_than_can_be_held(monkeypatch):
    monkeypatch.setattr(preview, "MOST_LETTERS", 300)
    session = place()
    before = known(session)
    out, _ = says(monkeypatch, session, "preview: " + WISH)
    assert not built(out) and heard(out, "say") == preview.TOO_BIG and known(session) == before and session.proposal is None


# ---------------------------------------------------------------------------- what is taken for it

@pytest.mark.parametrize("text, wish", [
    ("Preview turning the village into a harbour", "turn the village into a harbour"), ("can you preview the castle with a moat?", "the castle with a moat"),
    ("show me a preview of a medieval town here", "a medieval town here"), ("show me what would change if you turned the village into a city", "turn the village into a city"),
    ("turn the village into a city, but show me first", "turn the village into a city"), ("clear everything. Show me what would change before you do it", "clear everything"),
    ("build a moon base and preview it first", "build a moon base"), ("preview how it would look with snow", "make it look with snow"),
    ("when I ring the bell the castle falls, but show me a preview first", "when I ring the bell the castle falls"),
])
def test_what_asks_for_a_preview(text, wish):
    assert preview.read(text) == wish


@pytest.mark.parametrize("text", [
    "build a cinema with a movie preview", "put up a preview screen in the cinema", "show me the castle", "show me first the way to the castle", "have the butler show me first", "preview the movie",
    "build a museum and let the guide show me first", "when I ring the bell, show me a preview", "make a preview of the castle", 'a sign that says "preview the castle"', "show me a preview", "preview",
    "make the dragon show me what it can do first", "show me what would happen if a meteor hit the town", "add a tower, then show me around", "make a shop where I can preview the hats", "preview room with three screens",
])
def test_what_sounds_like_it_and_is_built_as_ever(text):
    assert preview.read(text) == ""


def test_an_ordinary_request_is_sent_as_it_is_written(monkeypatch):
    session = place()
    out, _ = says(monkeypatch, session, WISH)
    assert [s["op"] for s in built(out)][:3] == ["clear", "sky", "terrain"] and session.proposal is None
    _, calls = says(monkeypatch, session, "apply it to the boat", [])
    assert calls
    _, calls = says(monkeypatch, session, APPLY, [])
    assert calls, "nothing was previewed, and something was said here: it may be about that"
