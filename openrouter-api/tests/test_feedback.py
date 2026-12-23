"""What really stands on the headset is what the next call is told, and only as long as it is so (#81)."""

import asyncio
import json
from pathlib import Path
from types import SimpleNamespace

import pytest
from fastapi.testclient import TestClient

from imagine import config, feedback, focus, llm, main, saves
from imagine.language import Checker, WorldState
from imagine.playable import Playable
from imagine.session import Session, SessionStore
from imagine.turn import run_turn

from test_prompts import CATALOG, PROMPTS

PLAY = "structures-v2,play-v1"
# lines of the reply: 1 and 3 are `status`, so these are 2, 4, 5, 6, 7 and 8
HARBOUR = [{"op": "sky", "preset": "clear_noon"}, {"op": "spawn", "id": "light", "asset": "lighthouse", "at": [0, 0, 20]},
           {"op": "spawn", "id": "boat", "asset": "boat", "at": [-3, 0, -12]}, {"op": "spawn", "id": "keep", "asset": "castle", "place": "front"},
           {"op": "scatter", "id": "reeds", "asset": "fern", "count": 40}, {"op": "say", "text": "A harbour."}]


def header(turn, *of, played=(1, 99), **more):
    return json.dumps({"turn": turn, "played": list(played), "of": list(of), **more})


def came(key, line, did, turn=1, **more):
    return {"k": key, "by": [turn, line], "did": did, **more}


class Place:
    """A headset and its server, with a model that writes what it is told to. `asked` is what each call was told."""

    def __init__(self, monkeypatch):
        self.session, self.asked, self.writes, self.turn = Session("s"), [], [], 0
        monkeypatch.setattr(config, "OFFLINE", False)
        monkeypatch.setattr(config, "DEPTH", 0)

        async def model(_system, content, _model=None):
            self.asked.append(content)
            for stmt in self.writes:
                yield json.dumps(stmt)

        monkeypatch.setattr(llm, "stream_lines", model)

    def say(self, text, *of, writes=(), outcomes=None, until=None, frame=None, **kwargs):
        """One turn. `of` is what the headset says of the ones before; `until`, the line after which it is cut off."""
        self.turn += 1
        self.writes[:] = writes or [{"op": "say", "text": "Well."}]
        if outcomes is None:
            outcomes = header(self.turn, *of, played=(self.turn - 1, 99))

        async def play():
            out = []
            statements = run_turn(self.session, CATALOG, PROMPTS, text=text, capabilities=PLAY, frame=frame, outcomes=outcomes, **kwargs)
            async for stmt in statements:
                out.append(stmt)
                if len(out) == until:
                    break
            await statements.aclose()
            return out

        out = asyncio.run(play())
        self.told = self.asked[-1].split("RECENT CONVERSATION")[0].split("USER SAYS")[0] if self.asked else ""
        return out

    def line(self, name):
        """The line of the world that this thing has in what the model was last told."""
        found = [line for line in self.told.split("\n") if f'"id":"{name}"' in line]
        assert len(found) == 1, (name, self.told)
        return found[0]


@pytest.fixture
def place(monkeypatch):
    return Place(monkeypatch)


def build(place, **kwargs):
    out = place.say("a harbour with a lighthouse, a boat and a castle", writes=HARBOUR, **kwargs)
    return {stmt.get("id") or stmt["op"]: n for n, stmt in enumerate(out, 1)}


def test_each_outcome_is_told_apart_in_the_next_turn(place):
    line = build(place)
    place.say("I can't see the boat",
              came("thing:boat", line["boat"], "failed", why="NullReferenceException"),
              came("thing:light", line["light"], "instead", used="tower"),
              came("thing:reeds", line["reeds"], "skipped", why="the world is full"),
              came("thing:keep", line["keep"], "placed", at=[0, 0, 26.5]))
    assert "NOT THERE" in place.line("boat") and "failed on it: NullReferenceException" in place.line("boat")
    assert 'there, but as "tower"' in place.line("light") and "NOT THERE" not in place.line("light")
    assert "NOT THERE" in place.line("reeds") and "skipped it: the world is full" in place.line("reeds")
    assert place.line("keep").endswith('}') and '"at":[0.0,0.0,26.5]' in place.line("keep") and "distance" not in place.line("keep")
    assert feedback.ADVICE in place.told


def test_what_gave_way_to_the_user_is_told_where_it_went(place):
    """They stood where it was to be, so the headset put it beside them: in a room that is measured from the middle of the room."""
    out = place.say("a crate on me and a counter in the shop", writes=[
        {"op": "spawn", "id": "crate", "asset": "crate", "at": [0, 0, 0], "solid": True},
        {"op": "structure", "id": "home", "at": [40, 0, 40], "rot_y": 90, "rooms": [{"id": "shop"}]},
        {"op": "spawn", "id": "counter", "asset": "table", "room": "shop", "at": [0, 0, 0], "solid": True}])
    line = {stmt.get("id"): n for n, stmt in enumerate(out, 1)}
    place.say("and now?", came("thing:crate", line["crate"], "placed", at=[0, 0, 0.95]), came("thing:counter", line["counter"], "placed", at=[1.25, 0, -0.5]))
    assert '"at":[0.0,0.0,0.95]' in place.line("crate")
    assert '"at":[1.25,0.0,-0.5]' in place.line("counter") and '"room":"shop"' in place.line("counter")
    assert "NOT THERE" not in place.line("crate") + place.line("counter")


def test_what_is_there_is_told_from_what_failed_wherever_it_stands(place):
    """The boat is behind them. It was built, so nothing is said of it but where, as before."""
    line = build(place)
    place.say("I can't see the boat", came("thing:light", line["light"], "failed", why="x"))
    assert place.line("boat") == '{"op":"spawn","id":"boat","asset":"boat","at":[-3.0,0.0,-12.0]}'
    assert "it is behind them" in place.told


@pytest.mark.parametrize("outcomes", ["", None, "garbage"])
def test_with_nothing_wrong_the_world_is_told_as_it_always_was(place, monkeypatch, outcomes):
    build(place, outcomes="")
    place.say("make it night", outcomes="")
    before = place.asked[-1]
    other = Place(monkeypatch)
    build(other, outcomes=outcomes)
    other.say("make it night", outcomes=outcomes)
    assert other.asked[-1] == before


def test_a_block_that_stands_in_and_a_scatter_that_fell_short(place):
    line = build(place)
    place.say("hm", came("thing:boat", line["boat"], "instead", used="cube"), came("thing:reeds", line["reeds"], "placed", stand=9))
    assert "a plain block with its name on" in place.line("boat")
    assert "(9 of them stand: there was room for no more)" in place.line("reeds")


def test_said_twice_late_or_out_of_order_it_changes_nothing_newer(place):
    line = build(place)
    failed = came("thing:boat", line["boat"], "failed", why="x")
    out = place.say("try the boat again", failed, writes=[{"op": "spawn", "id": "boat", "asset": "boat", "at": [2, 0, 8]}, {"op": "say", "text": "Here."}])
    assert [s["id"] for s in out if s["op"] == "spawn"] == ["boat"]
    # it speaks of the first boat, and another stands under that name
    place.say("and now?", failed)
    assert "NOT THERE" not in place.told and feedback.ADVICE not in place.told
    # and of the second one
    place.say("and now?", came("thing:boat", 3, "failed", turn=2))
    assert "NOT THERE" in place.line("boat")
    # requests that come again, or after a later one, are no account of what is so now
    world = place.session.world.render()
    for old in (header(4), header(1, failed), header(3, came("thing:light", line["light"], "failed"))):
        place.say("still?", outcomes=old)
        assert place.session.world.render() == world
    assert list(place.session.world.things) == ["light", "boat", "keep", "reeds"], "there is one of each, whatever was said"
    # it is all that is so, and not news: what is no longer said is over
    place.turn = 9
    place.say("and now?")
    assert "NOT THERE" not in place.told


def test_what_never_reached_the_headset_is_known_not_to_stand(place):
    """The connection broke partway: the server remembers a harbour of which only the lighthouse is there."""
    line = build(place)
    place.say("more boats", writes=[{"op": "spawn", "id": f"dinghy_{n}", "asset": "boat", "at": [n, 0, 9]} for n in range(3)], until=3)
    place.say("where are they?", outcomes=header(3, played=(1, line["light"])))
    for name in ("boat", "keep", "reeds"):
        assert "NOT THERE: it never reached the headset" in place.line(name)
    assert "NOT THERE" not in place.line("light")
    assert "never reached" in place.line("dinghy_0"), "sent, and not played"
    # it stays so, however much is played after it, until it is written again
    place.say("and now?", outcomes=header(4, played=(3, 2)), writes=[{"op": "spawn", "id": "boat", "asset": "boat", "at": [1, 0, 9]}])
    assert "never reached" in place.line("boat")
    place.say("and now?", outcomes=header(5, played=(4, 9)))
    assert "NOT THERE" not in place.line("boat") and "never reached" in place.line("keep")


def test_what_was_written_and_not_sent_is_no_more_there(place):
    """The headset hung up while the reply was on its way, before the server had handed over all it remembers."""
    out = place.say("a harbour", writes=HARBOUR, until=4)
    assert out[-1]["id"] == "light"
    place.session.world.apply({"op": "spawn", "id": "ghost", "asset": "boat"})
    place.say("and?", outcomes=header(2, played=(1, 4)))
    assert "NOT THERE" in place.line("ghost") and "NOT THERE" not in place.line("light")


def test_a_change_that_found_nothing(place):
    line = build(place)
    out = place.say("paint them", writes=[{"op": "modify", "id": "boat", "tint": "#FF0000"}, {"op": "modify", "id": "gulls", "tint": "#FF0000"}])
    at = {s["id"]: n for n, s in enumerate(out, 1) if s["op"] == "modify"}
    said = [came(f"modify:{name}", n, "skipped", turn=2, why="nothing by that name is here") for name, n in at.items()]
    place.say("well?", *said)
    assert "NOT THERE any more" in place.line("boat")
    assert '(your last modify of "gulls" did nothing: nothing by that name is here)' in place.told
    place.say("and?", *said)
    assert "gulls" not in place.told, "once"
    assert "NOT THERE any more" in place.line("boat"), "as long as it is so"
    place.say("a new boat", *said, writes=[{"op": "spawn", "id": "boat", "asset": "boat", "at": [0, 0, 9]}])
    place.say("and?", *said)
    assert "NOT THERE" not in place.line("boat"), f"the change was before it, as was line {line['boat']}"


def test_an_older_headset_is_never_taken_for_one_that_failed(place):
    build(place, outcomes="")
    place.say("more", outcomes="", writes=[{"op": "spawn", "id": "gull", "asset": "seagull"}])
    place.say("and?", outcomes="")
    assert "NOT THERE" not in place.told
    # nor is what it was sent before it could tell (or while its account could not be read)
    place.say("and?", outcomes=header(9, played=(8, 2)))
    assert "NOT THERE" not in place.told


def test_where_something_stands_is_seen_from_wherever_the_user_is(place):
    build(place, frame=[10.0, 0.0, 90.0])      # facing along x: 4 m in front of them is x 14, and it was stood at x 36
    place.say("hm", came("thing:keep", 6, "placed", at=[36, 0, 0]), frame=[10.0, 0.0, 90.0])
    assert '"id":"keep"' in place.told and '"at":[0.0,0.0,26.0]' in place.line("keep")
    place.say("hm", came("thing:keep", 6, "placed", at=[36, 0, 0]), frame=None)
    assert '"at":[36.0,0.0,0.0]' in place.line("keep")
    assert place.session.world.things["keep"]["place"] == "front", "what was written is kept as it was"


def test_after_the_place_was_told_anew_no_line_from_before_counts(place):
    """A load, a stop or a server that had forgotten: the headset calls everything by line 0 of turn 0 from then on."""
    build(place)
    lines = "\n".join(json.dumps(s) for s in HARBOUR if s["op"] != "say")
    session = place.session = Session("t")
    saves.restore(session, lines.encode(), CATALOG)
    place.say("hm", came("thing:boat", 5, "failed", turn=1))
    assert "NOT THERE" not in place.told, "not played, and not failed: it is by the headset's own account that it is there"
    place.say("hm", came("thing:boat", 0, "failed", turn=0, why="x"), outcomes=None)
    assert "NOT THERE" in place.line("boat")
    place.say("the boat again", came("thing:boat", 0, "failed", turn=0), writes=[{"op": "spawn", "id": "boat", "asset": "boat"}])
    place.say("and?", came("thing:boat", 0, "failed", turn=0))
    assert "NOT THERE" not in place.told


def test_starting_over_leaves_nothing_to_say(place):
    line = build(place)
    failed = came("thing:boat", line["boat"], "failed")
    place.say("clear everything", failed, writes=[{"op": "clear", "everything": True}, {"op": "spawn", "id": "tree", "asset": "oak_tree"}])
    place.say("hm", failed)
    assert "NOT THERE" not in place.told and "tree" in place.told
    place.say("hm", outcomes=header(4, played=(2, 2)))
    assert "never reached" in place.line("tree"), "and what follows is still kept count of"


def test_not_all_of_it_could_be_said(place):
    line = build(place)
    place.say("hm", came("thing:boat", line["boat"], "failed"))
    place.say("hm", came("thing:light", line["light"], "failed"), outcomes=header(3, came("thing:light", line["light"], "failed"), more=1))
    assert "NOT THERE" in place.line("boat") and "NOT THERE" in place.line("light")


def test_what_the_headset_could_not_make_is_made_again_when_it_is_named(place):
    parts = [{"shape": "cube", "scale": [1, 1, 1]}]
    place.say("a skiff", writes=[{"op": "make", "name": "skiff_x", "parts": parts}, {"op": "spawn", "id": "a", "asset": "skiff_x"}])
    place.say("again", came("made:skiff_x", 3, "failed", why="x"), came("thing:a", 4, "instead", used="cube"),
              writes=[{"op": "spawn", "id": "b", "asset": "skiff_x"}])
    assert '(you made "skiff_x": thing, 1 parts) (NOT THERE: the headset failed on it: x)' in place.asked[1]
    assert "are not in the CATALOG and you have not made them" in place.asked[-1]
    place.asked.clear()
    place.say("again", writes=[{"op": "make", "name": "skiff_x", "parts": parts}, {"op": "spawn", "id": "c", "asset": "skiff_x"}])
    assert len(place.asked) == 1


def test_a_big_world_shows_what_did_not_turn_out(monkeypatch):
    """What failed is shown before what is merely near, and where it is summed up it is not summed up as being there."""
    world = WorldState(CATALOG)
    for n in range(300):
        world.apply({"op": "spawn", "id": f"tree_{n}", "asset": "oak_tree", "at": [n % 20, 0, n // 20]})
    whole = len(world.render())
    world.came = {"thing:tree_299": feedback.Came("failed", "x"), **{f"thing:tree_{n}": feedback.Came("lost") for n in range(100, 200)}}
    text = focus.view(world, whole // 4).text
    assert len(text) <= whole // 4
    assert "NOT THERE" in next(line for line in text.split("\n") if '"tree_299"' in line)
    summed = [line for line in text.split("\n") if line.startswith("(") and "oak_tree" in line]
    assert any("oak_tree NOT THERE" in line and "tree_1" in line for line in summed)
    for line in summed:
        if "NOT THERE" not in line:
            assert not any(f"tree_{n}," in line or f"tree_{n})" in line for n in range(100, 200)), line
    assert feedback.ADVICE in text


@pytest.mark.parametrize("header", [
    "{", "[]", "7", "null", '"x"', "[" * 3000, '{"turn":0}', '{"turn":-1}', '{"turn":true}', '{"turn":1e400}', '{"turn":"7"}', '{"turn":NaN}',
    '{"turn":' + "9" * 3000 + "}", '{"turn":7,"of":[' + "{}," * 3000])
def test_a_header_that_says_nothing(header):
    assert feedback.read(header) is None


@pytest.mark.parametrize("of", [
    [None, 7, "x", []], [{}], [{"k": 7, "by": [1, 5], "did": "failed"}], [{"k": "thing:boat", "by": "1,5", "did": "failed"}],
    [{"k": "thing:boat", "by": [1, 5, 9], "did": "failed"}], [{"k": "thing:boat", "by": [True, 5], "did": "failed"}],
    [{"k": "thing:boat", "by": [1, 5], "did": ["failed"]}], [{"k": "thing:boat", "by": [1, 5], "did": "exploded"}],
    [{"k": "thing:nobody", "by": [1, 5], "did": "failed"}], [{"k": "", "by": [1, 5], "did": "failed"}], [{"k": "thing:", "by": [1, 5], "did": "failed"}], 7, {"k": 1}])
def test_what_cannot_be_made_out_marks_nothing(place, of):
    line = build(place)
    assert line["boat"] == 5
    place.say("hm", outcomes=json.dumps({"turn": 2, "played": [1, 99], "of": of}))
    assert "NOT THERE" not in place.told


def test_odd_values_do_no_harm(place):
    line = build(place)
    place.say("hm", came("thing:keep", line["keep"], "placed", at=["x", None, 1e999], stand=-4, used={}, why=9),
              came("thing:boat", line["boat"], "failed", why="Сбой\n\n\"} " * 50))
    assert '"place":"front"' in place.line("keep")
    assert len(place.line("boat")) < 250
    assert [s["op"] for s in place.say("fine?")][-1] == "done"


GAME = [{"op": "var", "name": "score", "value": 0, "goal": 3}, {"op": "zone", "id": "goal", "at": [0, 0, 8], "radius": 2, "show": "ring"},
        {"op": "spawn", "id": "ball", "asset": "beach_ball", "at": [0, 0, 3]},
        {"op": "when", "id": "scored", "event": "enter", "target": "ball", "zone": "goal", "do": [{"act": "add", "var": "score", "by": 1}]},
        {"op": "when", "id": "won", "event": "becomes", "test": "score >= 3", "do": [{"act": "win"}]}]


def test_a_game_is_judged_by_what_was_written_and_not_by_what_became_of_it():
    """The check of a whole game (playable.py) asks if it could ever work. That a ball did not turn up today says nothing of that."""
    session = Session("s")
    checker = Checker(CATALOG, session.world, play=True)
    for raw in GAME:
        assert checker.check(raw), raw
    session.world.source = dict.fromkeys(session.world.source, (1, 1))
    before = Playable(checker).faults()
    feedback.take(session, feedback.read(header(2, *(came(key, 1, "failed") for key in session.world.source))))
    assert len(session.world.came) == len(GAME)
    game = Playable(checker)
    assert game.faults() == before == [] and not game.ask() and not game.mend()


def test_a_game_put_right_by_the_server_is_kept_count_of_like_the_rest(place):
    """A rule the server mends is sent a second time, and it is by that line that it stands."""
    wrong = [{**s, "test": "score > 3"} if s.get("id") == "won" else {**s, "max": 3} if s["op"] == "var" else s for s in GAME]
    out = place.say("a ball game", writes=wrong)
    sent = [n for n, s in enumerate(out, 1) if s.get("id") == "won"]
    assert len(sent) == 2, "the first as it was written, then put right"
    place.say("hm", came("when:won", sent[0], "failed"))
    assert "NOT THERE" not in place.told
    place.say("hm", came("when:won", sent[1], "failed"))
    assert "NOT THERE" in place.line("won")


# exactly what the headset sends for such a reply: OutcomesTests.cs holds it to this
FROM_UNITY = (Path(__file__).resolve().parents[2] / "client/Assets/ImagineVR/Tests/OutcomesSent.txt").read_text(encoding="utf-8").strip()


def test_the_line_the_headset_sends_goes_through_the_whole_server(monkeypatch):
    asked, writes = [], HARBOUR[:2] + [{"op": "spawn", "id": "odd", "asset": "boat"}, {"op": "spawn", "id": "keep", "asset": "castle", "place": "front"},
                                       {"op": "spawn", "id": "cursed", "asset": "boat"}, {"op": "spawn", "id": "last", "asset": "boat"},
                                       {"op": "modify", "id": "gulls", "tint": "#FF0000"}]

    async def model(_system, content, _model=None):
        asked.append(content)
        for stmt in writes:
            yield json.dumps(stmt)

    monkeypatch.setattr(config, "APP_TOKEN", "t")
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "DEPTH", 0)
    monkeypatch.setattr(llm, "stream_lines", model)
    monkeypatch.setattr(main.state, "sessions", SessionStore())
    main.load_files()
    client = TestClient(main.app)

    def say(outcomes):
        return client.post("/v1/turn", json={"text": "hm"}, headers={"X-App-Token": "t", "X-Session-Id": "s", "X-Client-Capabilities": PLAY, "X-Outcomes": outcomes})

    lines = [json.loads(line) for line in say('{"turn":1,"played":[0,0],"of":[]}').text.split("\n") if line.strip()]
    assert [s.get("id") for s in lines[4:9]] == ["odd", "keep", "cursed", "last", "gulls"], lines
    assert say(FROM_UNITY).status_code == 200
    told = {name: next(line for line in asked[1].split("\n") if f'"id":"{name}"' in line) for name in ("light", "odd", "keep", "cursed", "last")}
    assert "it 'cannot' be built" in told["cursed"] and "NOT THERE" in told["cursed"]
    assert "a plain block" in told["odd"] and '"at":[0.0,0.0,6.2]' in told["keep"]
    assert told["light"].endswith("}") and told["last"].endswith("}")
    assert 'modify of "gulls" did nothing' in asked[1]


def test_a_type_for_every_statement_that_stands():
    """Each statement the server remembers under a name is found again under the one the headset gives it."""
    session = SimpleNamespace(world=WorldState(CATALOG), heard=0)
    checker = Checker(CATALOG, session.world, play=True, structures=True)
    for raw in GAME + HARBOUR + [{"op": "make", "name": "skiff_x", "parts": [{"shape": "cube"}]}, {"op": "sfx", "name": "honk", "layers": [{"wave": "sine", "freq": 200}]},
                                 {"op": "road", "id": "main"}, {"op": "stage", "id": "one"}, {"op": "fx", "id": "fire", "kind": "fire", "at": [0, 0, 5]},
                                 {"op": "ride", "asset": "car"}, {"op": "give", "asset": "sword"}, {"op": "terrain", "type": "hills"},
                                 {"op": "music", "mood": "calm"}, {"op": "hud", "objective": "Win"}]:
        checker.check(raw)
    assert set(session.world.source) == feedback.standing(session.world)
    feedback.take(session, feedback.Report(2, (1, 1), [{"k": key, "by": [0, 0], "did": "failed", "why": "x"} for key in session.world.source]))
    assert not session.world.came, "of what was never sent nothing is known"
    session.world.source = dict.fromkeys(session.world.source, (0, 0))
    session.heard = 0
    feedback.take(session, feedback.Report(2, (1, 1), [{"k": key, "by": [0, 0], "did": "failed", "why": "x"} for key in session.world.source]))
    lines = session.world.render().split("\n")
    assert len([line for line in lines if "NOT THERE" in line or "did not do this" in line]) == len(session.world.source) + 1


# ---------------------------------------------------------------------------- what is gone, and what is not

HELD = [{"op": "sky", "preset": "dusk"}, {"op": "give", "id": "lamp", "asset": "lantern"}, {"op": "spawn", "id": "boat", "asset": "boat", "at": [0, 0, 9]}]


def test_what_outlasts_a_clear_keeps_what_became_of_it(place):
    place.say("a boat by night", writes=HELD)
    marks = [came("sky", 3, "failed", why="no shader"), came("thing:lamp", 4, "instead", used="cube"), came("thing:boat", 5, "failed", why="x")]
    place.say("again", *marks, writes=[{"op": "clear", "keep": ["sky"]}, {"op": "spawn", "id": "tree", "asset": "oak_tree"}])
    world = place.session.world
    assert world.came.keys() == {"sky", "thing:lamp"} and world.source["sky"] == (1, 3) and world.source["thing:lamp"] == (1, 4)
    assert world.source.keys() == feedback.standing(world) and world.edits.keys() == {"lamp", "tree"}
    place.say("and?", *marks)
    assert "no shader" in place.told and "a plain block" in place.line("lamp") and "boat" not in place.told


@pytest.mark.parametrize("gone", [{"op": "remove", "id": "boat"}, {"op": "clear"}, {"op": "clear", "everything": True}])
def test_a_name_that_is_used_again_starts_afresh(place, gone):
    """All in the turn that is told of it: what the calls after the director hear of the new one is not what became of the old."""
    place.say("a boat", writes=HELD)
    place.say("paint it", writes=[{"op": "modify", "id": "boat", "tint": "#FF0000"}])
    session = place.session
    feedback.take(session, feedback.read(header(3, came("thing:boat", 5, "skipped", why="full"), came("modify:boat", 3, "failed", turn=2, why="x"), played=(2, 9))))
    assert session.world.came.keys() == {"thing:boat"} and session.world.undone == [("modify", "boat", "failed", "x")]
    session.world.apply(gone)
    assert not session.world.came and not session.world.undone and "thing:boat" not in session.world.source and "boat" not in session.world.edits
    session.world.apply({"op": "spawn", "id": "boat", "asset": "boat"})
    assert "NOT THERE" not in session.world.render() and "your last" not in session.world.render() and feedback.ADVICE not in session.world.render()
    assert session.world.source["thing:boat"] == feedback.UNSENT


def test_a_change_that_failed_is_told_of_though_something_else_is_taken_away(place):
    place.say("a boat", writes=HELD)
    place.say("paint them", writes=[{"op": "modify", "id": name, "tint": "#FF0000"} for name in ("gulls", "lamp")])
    session = place.session
    feedback.take(session, feedback.read(header(3, came("modify:gulls", 3, "skipped", turn=2), came("modify:lamp", 4, "failed", turn=2), played=(2, 9))))
    session.world.apply({"op": "remove", "id": "boat"})
    assert [name for _, name, _, _ in session.world.undone] == ["gulls", "lamp"]
    session.world.apply({"op": "clear"})
    assert [name for _, name, _, _ in session.world.undone] == ["lamp"], "it is still in their hand"
