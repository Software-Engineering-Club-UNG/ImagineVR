"""What becomes of a wish (#282 #302): the cases of shared/hosted-turns.json, by the service's own state machine and by the stand-ins for the two Unity sides."""

import json
from pathlib import Path

import pytest

from headset import Asked
from hosting import Moved
from imagine import wishes
from imagine.room import WORLD, Refused, Room
from imagine.wishes import Wishes, Words
from macworld import Builds

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-turns.json").read_text(encoding="utf-8"))
OF_THE_ROOM = ("room", "prepare", "resync", "world", "bye", "no")


class Played:
    """One case: a wearer who is in the world, and what comes to the service."""

    def __init__(self):
        self.clock, self.cut, self.lefts = Moved(), [], 0
        self.room = Room(self.clock)
        self.wishes = Wishes(self.room, self.clock, self._left)
        self.begun, self.conn, self.beats, self.worn = self.clock.at, None, 0, False
        self.room.world("w", 1, 40)
        self.room.open()
        self.back()
        self.said()

    def _left(self, _participant):
        self.lefts += 1

    def said(self) -> tuple[list, list]:
        out, self.room.out = [(to, what) for to, what in self.room.out if what["k"] not in OF_THE_ROOM], []
        return [what for to, what in out if to is not WORLD], [what for to, what in out if to is WORLD]

    def heard(self):
        self.beats += 1
        self.room.beat(self.conn, self.beats, self.worn)
        self.room.pose(self.conn, True)

    def back(self):
        """All the way in."""
        if self.conn is None:
            self.conn, self.beats, before = object(), 0, self.room.participant
            self.room.admit(self.conn, "A")
            if self.room.participant != before:         # the Mac's app has emptied its world of who was here
                self.room.new_world(self.room.g + 1, "reset")
        self.worn = True
        self.heard()
        self.room.enter(self.conn, 0, 0, {})
        self.room.ready(self.room.g, self.room.rev, 1)
        self.room.applied(self.conn, self.room.g, self.room.rev)
        assert self.room.state == "active"

    def until(self, at):
        for tenth in range(round((self.clock.at - self.begun) * 10) + 1, round(at * 10) + 1):
            self.clock.at, self.clock.up = self.begun + tenth / 10, self.clock.up + 0.1
            if tenth % 10 == 0 and self.conn is not None:
                self.heard()
            self.wishes.look()

    def do(self, step) -> dict:
        what, a, w = step.get("do"), step.get("request"), self.wishes
        if what == "wish":
            kind, data = ("audio/wav", step["sound"].encode()) if "sound" in step else ("application/json", json.dumps({"text": step["text"]}).encode())
            w.comes(a)
            try:
                return {"answer": w.claim(a, Words(kind, data, step.get("to", ""), "", step.get("check", ""), step.get("checked", "")))}
            finally:
                w.went(a)
        elif what in ("comes", "went", "goes", "stop"):
            getattr(w, what)(a)
        elif what == "ask":
            w.ask(a, step["had"])
        elif what == "lost":
            self.room.lost(self.conn)
            self.conn = None
        elif what == "off":
            self.worn = False
            self.heard()
        elif what == "back":
            self.back()
        elif what == "leaves":
            self.room.leave(self.conn)
            self.conn = None
        elif what == "turn":
            words = w.begins(a, lambda *_why: self.cut.append(a), step.get("event", False))
            return {"answer": {"text": words.text} if words else None}
        elif what == "down":
            w.turned_down(a, step["status"])
        elif what == "line":
            return {"gets": w.wrote(a, step["s"])}
        elif what == "end":
            w.written(a)
        elif what == "asks":
            return {"leave": w.asks(a, self.room.participant, step["who"])}
        elif what == "away":
            w.turned_away(a)
        elif what == "played":
            w.played(a, step["line"], step.get("landed", 0), step.get("usable", False), step.get("over"), step.get("code"), 1, 40 + step.get("landed", 0))
        elif what == "world":
            self.room.new_world(self.room.g + 1, "history")
            w.new_world(a)
        elif what == "world_lost":
            self.room.world_lost()
        elif what == "world_back":
            self.room.world("w", 1, 40)
            w.here()
        else:
            assert what is None, what
        return {}

    def step(self, step):
        self.until(step["at"])
        try:
            found = self.do(step)
        except Refused as exc:
            found = {"refused": exc.code}
        self.wishes.look()
        (to_h, to_w), want = self.said() if "want" in step or step.get("do") else ([], []), dict(step.get("want", {}))
        assert ("refused" in found) == ("refused" in want), found
        for key, got in (("to_h", to_h), ("to_w", to_w)):
            if key in want:
                like(want.pop(key), got, key)
        if "asked" in want:
            assert self.wishes._all[step["request"]].asked == want.pop("asked")
        if "cut" in want:
            assert self.cut == want.pop("cut")
        if "left" in want:
            assert self.lefts == want.pop("left")
        for key, value in want.items():
            if key == "answer" and isinstance(value, dict):
                like([value], [found["answer"]], key)
            else:
                assert found[key] == value, key


def like(want, got, which):
    assert len(want) == len(got), (which, got)
    for one, other in zip(want, got):
        for key, value in one.items():
            if isinstance(value, dict) and key == "s":
                assert {name: other[key].get(name) for name in value} == value, (which, other)
            else:
                assert other[key] == value, (which, key, other)


def plays(steps, step):
    for each in steps:
        try:
            step(each)
        except AssertionError as exc:
            raise AssertionError(f"{each}\n{exc}") from exc


def names(cases):
    return {"argvalues": cases, "ids": [case["why"][:70] for case in cases]}


@pytest.mark.parametrize("case", **names(SAID["service"]))
def test_what_becomes_of_a_wish(case):
    plays(case["steps"], Played().step)


@pytest.mark.parametrize("case", **names(SAID["world"]["cases"]))
def test_what_the_world_does(case):
    world = Builds()

    def step(each):
        if "wish" in each:
            world.wish(each["wish"]["request"])
        elif "event" in each:
            world.story(each["event"], "the bell rang")
        elif "stop" in each:
            world.stop(each["stop"]["request"])
        elif "lease" in each:
            world.leased(each["lease"])
        elif "answer" in each:
            world.answered(each["answer"], each.get("code"))
        elif "line" in each:
            for turn in world.turns:
                if turn.state == "begun":
                    turn.lines.append(each["line"])
        elif "end" in each:
            world.closed(next((turn.request for turn in world.turns if turn.state == "begun"), "none"))
        elif "play" in each:
            world.play()
        elif "told" in each:
            world.told()
        elif "again" in each:
            world.again()
        elif "gone" in each:
            world.gone()
        elif "seconds" in each:
            world.passes(each["seconds"])
        did, world.does = world.does, []
        if "does" in each:
            like(each["does"], did, "does")
    plays(case["steps"], step)


@pytest.mark.parametrize("case", **names(SAID["headset"]["cases"]))
def test_what_the_headset_does(case):
    it = Asked()

    def step(each):
        if "says" in each:
            it.says(each["says"])
        elif "answer" in each:
            it.answered(**(each["answer"] or {}))
        elif "room" in each:
            it.room(each["room"])
        elif "turn" in each:
            it.turn(each["turn"])
        elif "told" in each:
            it.tells(each["told"])
        elif "pass" in each:
            it.passed()
        elif "stranger" in each:
            it.stranger()
        elif "second" in each:
            it.second()
        did, shown, it.does, it.shows = it.does, it.shows, [], []
        assert did == each.get("does", did) and shown == each.get("shows", shown), (did, shown)
    plays(case["steps"], step)


def test_every_code_of_a_wish_has_words_and_is_on_the_page():
    page = (Path(__file__).resolve().parents[2] / "docs" / "hosted-play.md").read_text(encoding="utf-8")
    assert [code for code, words in wishes.WORDS.items() if f"`{code}`" not in page or not words] == []


def test_too_many_in_a_minute():
    """And the rest of the bounds that no step by step tells: those that count far."""
    it = Played()
    for i in range(21):
        a = f"{i:016x}"
        it.do({"do": "wish", "request": a, "text": "x"})
        if i < 20:
            it.do({"do": "turn", "request": a})
            if i == 19:             # the builder has forgotten the place, and it is asked once more: that is no other
                it.do({"do": "down", "request": a, "status": 409})
                it.do({"do": "turn", "request": a})
            it.do({"do": "played", "request": a, "line": 0, "over": "done"})
    it.said()
    with pytest.raises(Refused, match="too_often"):
        it.do({"do": "turn", "request": a})
    assert [(said["state"], said["code"], said["asked"]) for said in it.said()[0]] == [("failed", "too_often", 0)]
    it.until(61)
    it.do({"do": "wish", "request": "f" * 16, "text": "x"})
    it.do({"do": "turn", "request": "f" * 16})


def test_what_is_kept_of_wishes_that_are_over():
    it = Played()
    for i in range(40):
        a = f"{i:016x}"
        it.until(i * 5)
        it.do({"do": "wish", "request": a, "text": "x"})
        it.do({"do": "turn", "request": a})
        it.do({"do": "goes", "request": a})
        for n in range(200 if i == 39 else 2):
            it.wishes.wrote(a, {"op": "note", "text": str(n)})
        it.do({"do": "played", "request": a, "line": 200, "over": "done"})
    it.said()

    def told(i):
        """All that it is told when it asks until there is no more."""
        had = [0]
        while True:
            it.do({"do": "ask", "request": f"{i:016x}", "had": had[-1]})
            said = it.said()[0]
            assert said[-1]["state"] == "done" and len(said) <= 17
            if len(said) == 1:
                return had[1:]
            had += [each["i"] for each in said[:-1]]
    assert told(7) == [] and told(8) == [1, 2] and told(39) == list(range(73, 201))
    assert all(wish.words is None for wish in it.wishes._all.values())


def test_a_line_of_a_rule_is_asked_for_as_long_as_they_are_here():
    """It belongs to no wish."""
    it = Played()
    them = it.room.participant
    assert it.wishes.asks(None, them, "voice") == 1
    it.do({"do": "lost"})
    assert it.wishes.asks(None, them, "voice") == 0
    it.until(61)
    it.back()
    assert it.wishes.asks(None, them, "voice") is None and it.wishes.asks(None, it.room.participant, "voice") == 1
