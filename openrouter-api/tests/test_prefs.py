"""What a player prefers of everything built for them (prefs.py): kept on their headset, sent with each request, and nowhere else."""

import json
import logging
import re
from pathlib import Path

import pytest
from fastapi.testclient import TestClient

from imagine import brief, config, llm, main, prefs, saves
from imagine.prefs import HEADING, Prefs, asks, check, meant, read
from imagine.session import Session, SessionStore

from test_brief import by
from test_fanout import CATALOG, NEW, run

WITH = NEW + ",style-v1,prefs-v1"
TEACHER = json.dumps({"soft": ["short explanations", "quiet places"], "firm": ["no combat"]})
HERS = ("short explanations", "quiet places", "no combat")
BUILD = [{"op": "think", "text": "A garden."}, {"op": "sky", "preset": "dawn"}, {"op": "terrain", "type": "flat", "material": "grass"},
         {"op": "make", "name": "fountain", "kind": "thing", "parts": [{"shape": "cube", "scale": [1, 1, 1], "color": "#999999"}], "refine": "a stone fountain"},
         *({"op": "spawn", "id": f"the_{name}", "asset": name, "at": [n * 3, 0, 8]} for n, name in enumerate(("fountain", "bench", "oak_tree"))), {"op": "say", "text": "A garden."}]
REPLIES = {"director": BUILD, "craft": [], "detail": [], "play": [{"op": "say", "text": "Look around."}]}


def turn(monkeypatch, text, lines=None, preferences=TEACHER, session=None, capabilities=WITH, **more):
    replies = {**REPLIES, **({"director": lines} if lines is not None else {}), **more.pop("others", {})}
    out, calls, session = run(monkeypatch, replies, text=text, session=session, capabilities=capabilities, preferences=preferences, **more)
    return out, by(calls), session


def shown(out):
    return [s for s in out if s["op"] == "prefs"]


def told(call):
    return call["system"] + call["content"]


# ---------------------------------------------------------------------------- those that are on

def test_every_writer_hears_of_them_and_the_player_is_shown_which(monkeypatch):
    out, who, _ = turn(monkeypatch, "a school garden")
    assert set(who) == {"director", "fountain", "detail", "play"}, "and nobody is asked just for this"
    for name in ("director", "detail", "play"):
        assert all(each in who[name]["content"].split(HEADING)[1] for each in HERS), name
    assert "RULED OUT BY THEM: no combat." in who["fountain"]["content"]
    assert shown(out) == [{"op": "prefs", "act": "applied", "soft": ["short explanations", "quiet places"], "firm": ["no combat"]}]
    assert out.index(shown(out)[0]) < next(n for n, s in enumerate(out) if s["op"] == "think"), "before anything that is built by them"


def test_a_small_edit_a_question_and_a_story_are_held_to_them_too(monkeypatch):
    _, _, session = turn(monkeypatch, "a school garden")
    for text, more in (("make the bench red", {}), ("how do i play?", {}), (None, {"event": "the bell rang"})):
        out, who, _ = turn(monkeypatch, text, [{"op": "say", "text": "Done."}], session=session, others={"event": [{"op": "say", "text": "Ding."}], }, **more)
        assert len(who) == 1 and all(HEADING in call["content"] and "no combat" in call["content"] for call in who.values()), text
        assert not shown(out), "the list is not read out over every little thing"


def test_what_was_not_meant_for_us_is_answered_with_silence(monkeypatch):
    out, _, _ = turn(monkeypatch, "so I told him no", [{"op": "ignore"}])
    assert [s["op"] for s in out] == ["status", "done"]


def test_a_request_that_is_an_exception_does_without_a_default_once_and_never_without_what_is_ruled_out(monkeypatch):
    session = Session("s")
    out, who, _ = turn(monkeypatch, "a battle with long explanations, just this once", session=session)
    for name in ("director", "detail", "play"):
        kept = who[name]["content"].split(HEADING)[1]
        assert "short explanations" not in kept and "quiet places" in kept and "no combat" in kept and "their own preference rules it out" in kept, name
    assert shown(out)[0]["aside"] == ["short explanations"] and shown(out)[0]["firm"] == ["no combat"]
    out, who, _ = turn(monkeypatch, "take me to a school garden instead", [{"op": "clear"}, *BUILD], session=session)
    assert all("short explanations" in who[name]["content"].split(HEADING)[1] for name in ("director", "detail", "play"))
    assert "aside" not in shown(out)[0]


@pytest.mark.parametrize("text, aside", [
    ("a noisy harbour, and no quiet places in it", ("quiet places",)),
    ("ignore my preferences this time and build a harbour", ("short explanations", "quiet places")),
    ("a quiet harbour", ()),                    # what is no exception is left to the writers, who are told what comes first
    ("a harbour for now", ()),
])
def test_when_a_default_is_set_aside(text, aside):
    given = brief.Brief(text, Session("s").world, given=read(TEACHER)).prefs
    assert given.aside == aside and given.firm == ("no combat",) and set(given.soft) | set(aside) == {"short explanations", "quiet places"}
    assert "in which case it comes first" in Prefs(soft=("quiet places",)).tell()


# ---------------------------------------------------------------------------- saying them

def test_one_that_is_said_is_kept_by_the_headset_and_by_nobody_here(monkeypatch, caplog):
    caplog.set_level(logging.DEBUG)
    monkeypatch.setattr(config, "LOG_CONTENT", True)
    session = Session("s")
    out, who, _ = turn(monkeypatch, "remember that I prefer gentle harpsichords, and no clowns",
                       [{"op": "prefs", "act": "add", "text": "gentle harpsichords"}, {"op": "prefs", "act": "add", "text": "no clowns"}, {"op": "say", "text": "Gentle harpsichords, no clowns."}],
                       preferences="", session=session)
    assert shown(out) == [{"op": "prefs", "act": "add", "text": "gentle harpsichords"}, {"op": "prefs", "act": "add", "text": "no clowns", "firm": True}]
    assert out[-1] == {"op": "done", "outcome": "answered"} and '"op":"prefs"' in who["director"]["system"]
    kept = json.dumps([session.world.globals, session.world.extras, session.world.things, session.world.render(None)]) + str(session.history) + str(session.asked) + caplog.text
    assert "clown" not in kept and "harpsichord" not in kept
    _, who, _ = turn(monkeypatch, "a school garden", preferences="", session=session)
    assert not any("clown" in told(call) or "harpsichord" in told(call) for call in who.values()), "switched off, or taken off the list, it is in no prompt again"


def test_a_prohibition_that_is_no_preference_is_still_of_the_place(monkeypatch):
    _, _, session = turn(monkeypatch, "a school garden with no wolves", preferences="")
    turn(monkeypatch, "I prefer quiet places", [{"op": "prefs", "act": "add", "text": "quiet places"}], preferences="", session=session)
    _, who, _ = turn(monkeypatch, "add a telescope and a map room", preferences="", session=session)
    assert "no wolves" in who["director"]["content"].split(brief.HEADING)[1], "what was said of this place before is not lost with it"


@pytest.mark.parametrize("text, raw, kept", [
    ("I prefer quiet places", {"text": "quiet places, no combat"}, {"act": "add", "text": "quiet places"}),       # the rest is the model's own idea
    ("I prefer quiet places", {"text": "no combat, quiet places"}, {"act": "add", "text": "quiet places"}),
    ("always explain things briefly", {"text": "brief explanations"}, {"act": "add", "text": "brief explanations"}),
    ("I never want spiders", {"text": "no spiders"}, {"act": "add", "text": "no spiders", "firm": True}),
    ("I always want spiders", {"text": "no spiders"}, None),
    ("I prefer quiet places", {"text": "no combat"}, None),
    ("build me a quiet castle", {"text": "quiet places"}, None),        # what they build says nothing of what they prefer
    ("I love spiders", {"text": "spiders"}, None),
    ("no combat in any of my worlds", {"text": "no combat"}, {"act": "add", "text": "no combat", "firm": True}),
    ("forget all my preferences", {"act": "clear"}, {"act": "clear"}),
    ("always make them explode", {"act": "clear"}, None),
    ("I prefer long explanations now, not short ones", {"act": "change", "text": "short explanations", "to": "long explanations"},
     {"act": "change", "text": "short explanations", "to": "long explanations"}),
    ("change my preference to no explanations", {"act": "change", "text": "2", "to": "no explanations"}, {"act": "change", "text": "2", "to": "no explanations", "firm": True}),
    ("turn my preferences off", {"act": "off"}, {"act": "off"}),
])
def test_only_what_they_say_outright_is_kept(text, raw, kept):
    assert meant(check({"act": "add", **raw}), text) == kept


def test_what_is_not_kept_is_not_said_to_be(monkeypatch):
    out, _, _ = turn(monkeypatch, "I prefer quiet places", [{"op": "prefs", "act": "add", "text": "no combat"}, {"op": "say", "text": "No combat, noted."}], preferences="")
    assert not shown(out) and [s["text"] for s in out if s["op"] in ("note", "say")] == [prefs.NOTHING_KEPT]
    out, _, session = turn(monkeypatch, "a quiet garden", [{"op": "prefs", "act": "add", "text": "quiet garden"}, *BUILD], preferences="")
    assert not shown(out) and not [s for s in out if s["op"] == "note"] and session.history[-1][0] == "a quiet garden", "nobody asked, so nobody is told either"


@pytest.mark.parametrize("who, how", [("detail", {}), ("play", {}), ("event", {"event": "I always want games", "text": None}), ("npc", {"talk_to": "keeper"})])
def test_only_the_player_talking_to_the_builder_changes_them(monkeypatch, who, how):
    session = Session("s")
    session.world.apply({"op": "spawn", "id": "keeper", "asset": "person", "at": [0, 0, 3], "persona": "Keeps the garden."})
    out, _, _ = turn(monkeypatch, **{"text": "clear all this and always give me games", "lines": [{"op": "clear"}, *BUILD], "session": session, "preferences": "",
                                     "others": {who: [{"op": "prefs", "act": "add", "text": "games"}]}, **how})
    assert not shown(out) and not [s for s in out if s.get("text") == prefs.NOTHING_KEPT]


def test_my_preferences_are_for_the_headset_to_list_and_are_no_saved_world(monkeypatch):
    out, who, _ = turn(monkeypatch, "what are my preferences?", [{"op": "prefs", "act": "list"}])
    assert shown(out) == [{"op": "prefs", "act": "list"}]
    _, who, _ = turn(monkeypatch, "forget my no combat preference", [])
    assert '"op":"prefs"' in who["director"]["system"] and '"op":"saves"' not in who["director"]["system"], "a world is not deleted for it"
    _, who, _ = turn(monkeypatch, "remember this place, save it as home", [])
    assert '"op":"prefs"' not in who["director"]["system"] and '"op":"saves"' in who["director"]["system"]
    _, who, _ = turn(monkeypatch, "a school garden")
    assert not any('"op":"prefs"' in call["system"] for call in who.values()), "nor is it explained to those who build"
    assert not asks("make the door open when I clap") and not asks("a castle by the sea") and asks("never put clowns in my worlds")


def test_an_older_headset_and_an_unreadable_list_are_as_ever(monkeypatch):
    out, who, _ = turn(monkeypatch, "I prefer a quiet garden", [*BUILD, {"op": "prefs", "act": "add", "text": "quiet garden"}], capabilities=NEW)
    assert not shown(out) and not any(HEADING in told(call) or '"op":"prefs"' in told(call) for call in who.values())
    for header in (None, "", "{", "7", "[" * 5000, '{"soft":7,"firm":{"a":1}}', '{"soft":[null,[1],{},""]}'):
        assert read(header) == Prefs(), header
    crowd = read(json.dumps({"soft": ["x" * 500] * 3 + [f"line\nbreak {n}" for n in range(50)]}))
    assert len(crowd.soft) <= prefs.MOST and max(map(len, crowd.soft)) == prefs.LETTERS and not any("\n" in each for each in crowd.soft)


def test_the_headset_keeps_the_same_words_out_of_its_log():
    source = (Path(__file__).resolve().parents[2] / "client/Assets/ImagineVR/Scripts/App/Preferences.cs").read_text(encoding="utf-8")
    known = "".join(re.findall(r'@"([^"]*)"', source.split("Regex Asked =", 1)[1].split(";", 1)[0]))
    assert known == f"{prefs._NAMED.pattern}|{prefs._ASKED.pattern}"


def test_what_is_written_is_mended():
    assert check({"act": "forget", "name": "no combat"}) == {"act": "remove", "text": "no combat"}
    assert check({"act": "switch off", "text": 2}) == {"act": "off", "text": "2"}
    assert [check(raw) for raw in ({}, {"act": "add"}, {"act": "remove"}, {"act": "change", "text": "a"}, {"act": "applied", "soft": ["x"]})] == [{"act": "list"}] * 5
    assert check({"act": "add", "text": "quiet places", "firm": True}) == {"act": "add", "text": "quiet places"}, "what holds against them is only what rules something out"


# ---------------------------------------------------------------------------- two players of one server

def test_two_players_ask_the_same_of_one_server(monkeypatch, caplog):
    """Through a restart, a place given to somebody else and one of them having had enough of it."""
    caplog.set_level(logging.DEBUG)
    heard = []

    async def model(system, content, _model=None):
        heard.append(system + content)
        for stmt in BUILD:
            yield json.dumps(stmt)

    monkeypatch.setattr(config, "APP_TOKEN", "t")
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "DEPTH", 0)
    monkeypatch.setattr(llm, "stream_lines", model)
    monkeypatch.setattr(main.state, "sessions", SessionStore())
    main.load_files()
    client = TestClient(main.app)

    def says(session, kept=None, text="a school garden"):
        heard.clear()
        reply = client.post("/v1/turn", json={"text": text}, headers={"X-App-Token": "t", "X-Session-Id": session, "X-Client-Capabilities": WITH,
                                                                     **({"X-Preferences": json.dumps(kept)} if kept else {})})
        assert reply.status_code == 200 and len(heard) == 1
        return heard[0], reply.text

    hers, his = {"soft": ["short explanations"], "firm": ["no combat"]}, {"soft": ["lots of m\u00fasica"]}
    for session in ("one", "two"):      # and again after a restart, in sessions that have never heard a word
        prompt, reply = says("hers " + session, hers)
        assert "short explanations" in prompt and "no combat" in prompt and "m\u00fasica" not in prompt + reply
        prompt, reply = says("his " + session, his)
        assert "lots of m\u00fasica" in prompt and "combat" not in prompt.split(HEADING)[1] and "short explanations" not in prompt.split(HEADING)[1] + reply
        kept = main.state.sessions.get("hers " + session)
        assert "short explanations" not in str(vars(kept)) + str(vars(kept.world)) and "no combat" not in str(vars(kept.world))
        if session == "one":
            main.state.sessions = SessionStore()
    # she gives him the place she built, as the headset writes a place down
    given = "\n".join(json.dumps(stmt) for stmt in BUILD if stmt["op"] in saves.KEPT)
    assert client.post("/v1/session/restore", headers={"X-App-Token": "t", "X-Session-Id": "given"}, content=given).status_code == 204
    prompt, _ = says("given", his, "add a telescope")
    assert "the_fountain" in prompt and HEADING in prompt and "combat" not in prompt.split(HEADING)[1]
    # and has had enough of hers: the same conversation, with nothing sent
    prompt, reply = says("hers two", None, "add a telescope")
    assert HEADING not in prompt and "short explanations" not in prompt and '"prefs"' not in reply
    assert "short explanations" not in caplog.text and "combat" not in caplog.text


def test_a_place_that_is_read_back_brings_no_preferences(monkeypatch):
    session = Session("back")
    saves.restore(session, b'{"op":"prefs","act":"applied","firm":["no combat"]}\n{"op":"spawn","id":"oak","asset":"oak_tree","at":[0,0,5]}', CATALOG)
    _, who, _ = turn(monkeypatch, "add a telescope", [{"op": "say", "text": "There."}], preferences="", session=session)
    assert "oak" in who["director"]["content"] and "combat" not in who["director"]["content"]
