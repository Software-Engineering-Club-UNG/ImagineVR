"""
Playing along from the Mac (#288): the cases of shared/hosted-play-along.json by the service, and the same things over the real
connections, by whichever carrier the tests go (IMAGINE_TEST_SPARE).
"""

import asyncio
import json
from pathlib import Path

import pytest

from building import built
from hosting import Moved, in_the_world, plays, settles
from imagine import effects, hosted, identity
from imagine.devices import Devices
from imagine.pairing import About, Shown
from test_hosted_turns import like, names

SHARED = Path(__file__).resolve().parents[2] / "shared"
SAID = json.loads((SHARED / "hosted-play-along.json").read_text(encoding="utf-8"))
ABOUT_EFFECTS = ("effect", "effect_no", "effect_over")


# ---------------------------------------------------------------------------- the fixture

class Played:
    """One case: the service, with an end for the headset and one for the world whose lines are read and not sent."""

    about = ABOUT_EFFECTS

    def __init__(self, data: Path):
        self.clock = Moved()
        who = identity.own(data)
        self.service = hosted.Hosting("s" * 32, "1" * 16, who, Devices(data, who.new), About("1", "c", 3, "a"), data, self.clock)
        self.room, self.begun = self.service.room, self.clock.at
        self.room.open()
        self.world = hosted.End(None, ("world", 1), headset=False)
        self.room.world("w" * 16, 1, 0)
        self.service.world = self.world
        self.headset, self.wn, self.worn, self.version, self.shows, self.client = None, 0, True, 0, set(), 0
        self.comes_in()
        self.allows(True, True, True)
        self.heard()

    def lets_in(self):
        self.client += 1
        self.headset, self.hn, self.beats = hosted.End(None, ("headset", self.client), headset=True), 0, 0
        self.service.admit(self.headset, Shown("A", "Quest", "qr", {}, ()))

    def says(self, k: str, /, **said):
        self.hn += 1
        self.service._said_headset(self.headset, {"k": k, "e": self.room.epoch, "n": self.hn, **said})
        self.service.flush()

    def world_says(self, k: str, /, **said):
        self.wn += 1
        self.service._said_world(self.world, {"k": k, "n": self.wn, **said})
        self.service.flush()

    def beat(self):
        self.beats += 1
        self.room.beat(self.headset, self.beats, self.worn)
        self.room.pose(self.headset, True)

    def comes_in(self):
        if self.headset is None:
            self.lets_in()
        self.worn = True
        self.beat()
        self.room.enter(self.headset, 0, 0, {})
        self.room.ready(self.room.g, self.room.rev, 1)
        self.room.applied(self.headset, self.room.g, self.room.rev)
        self.service.flush()
        assert self.room.state == "active"

    def allows(self, watch: bool, help: bool, mischief: bool):
        self.says("watch", watch=watch, help=help, mischief=mischief)

    def heard(self) -> tuple[list, list]:
        """What is said to each since the last time, of what this is about."""
        got = []
        for end in (self.world, self.headset):
            all = []
            while end is not None and (line := end.line.next()) is not None:
                all.append(json.loads(line))
                if end.line.over:
                    break
            self.version = next((each["version"] for each in reversed(all) if each["k"] == "watch_state"), self.version)
            got.append([each for each in all if each["k"] in self.about])
        return got[0], got[1]

    def until(self, at: float):
        for tenth in range(round((self.clock.at - self.begun) * 10) + 1, round(at * 10) + 1):
            self.clock.at, self.clock.up = self.begun + tenth / 10, self.clock.up + 0.1
            if tenth % 10 == 0 and self.headset is not None:
                self.beat()
            self.service.look()

    def step(self, step):
        self.until(step["at"])
        do, room = step.get("do"), self.room
        if do == "ask":
            what = {**SAID["asks"][step["kind"]], **{key: step[key] for key in ("points", "i", "ms", "seed") if key in step}}
            self.world_says("effect", e=room.epoch, g=room.g, v=self.version - (step.get("v") == "old"), id=step["id"] * 16, kind=step["kind"], **what)
        elif do == "allow":
            self.allows(step["watch"], step["help"], step["mischief"])
        elif do == "end":
            self.world_says("effect_end", id=step["id"] * 16, why=step["why_end"])
        else:
            self.does(do, step)
        self.service.flush()
        to_w, to_h = self.heard()
        for key, got in (("to_w", to_w), ("to_h", to_h)):
            want = [{**each, "id": each["id"] * 16} for each in step[key]]
            like(want, got, key)
        for each in to_w + to_h:
            if each["k"] == "effect":
                assert each["start"] == round(self.clock.now() * 1000) and set(each) - {"e", "n"} == {"k", "id", "g", "kind", "seed", "ms", "start", "i" if each["kind"] == "hat" else "points"}
        self.shows = {each[0] for each in self.service.effects.on}
        assert sorted(self.shows) == step["shows"]

    def does(self, do: str | None, step):
        """What happens to the two of them, whatever is on show."""
        room = self.room
        if do == "dismiss":
            self.says("dismiss")
        elif do == "world":
            self.world_says("world", e=room.e, g=room.g + 1, why=step["why_world"])
        elif do == "lost":
            room.lost(self.headset)
            self.headset = None
        elif do == "back":
            self.comes_in()
        elif do == "off":
            self.worn = False
            self.beat()
        elif do == "leave":
            self.says("leave")
            self.headset = None
        else:
            assert do is None, do


@pytest.mark.parametrize("case", **names(SAID["cases"]))
def test_the_cases(tmp_path, case):
    played = Played(tmp_path)
    for step in case["steps"]:
        try:
            played.step(step)
        except AssertionError as exc:
            raise AssertionError(f"{step}\n{exc}") from exc
    played.service.traces.close()


def test_the_traces_have_the_kind_and_no_more(tmp_path):
    played = Played(tmp_path)
    played.step(SAID["cases"][0]["steps"][0])
    played.service.traces.close()
    written = [json.loads(line) for file in (tmp_path / "trace").glob("*.ndjson") for line in file.read_text().splitlines()]
    assert [each["details"] for each in written if each["event"] == "effect"] == [{"what": "fireflies"}]
    assert "81321" not in "".join(json.dumps(each["details"]) for each in written)


@pytest.mark.parametrize("given, taken", [({}, True), ({"ms": 1}, True), ({"ms": 0}, False), ({"ms": 1.5}, False), ({"seed": -1}, False), ({"seed": 2 ** 32}, False), ({"kind": ["ducks"]}, False),
    ({"kind": "rover"}, False), ({"points": [[0, 0, 0], [0, 0]]}, False), ({"points": [[0, 0, 0], [0, 0, 20_000]]}, False), ({"points": [[0, 0, 0], [0, True, 0]]}, False), ({"points": [[0, 0, 0]] * 3}, False)])
def test_what_may_be_asked_for(given, taken):
    assert (effects.what_of({**SAID["asks"]["ducks"], "kind": "ducks", **given}) is not None) == taken


# ---------------------------------------------------------------------------- over the connections

async def allowed(app, wearer) -> dict:
    await wearer.say("watch", watch=True, help=True, mischief=True)
    return await app.hears("watch_state")


def asked(app, wearer, grant: dict, id: str, kind: str = "ducks", **more) -> dict:
    return {"k": "effect", "id": id * 16, "g": app.world.g, "v": grant["version"], "kind": kind, **SAID["asks"][kind], **more}


def test_both_ends_are_told_the_same_and_the_wearer_can_send_it_away(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        grant = await allowed(app, wearer)
        await app.say(asked(app, wearer, grant, "a"))
        here, there = await app.hears("effect"), await wearer.hears("effect")
        same = ("id", "g", "kind", "points", "seed", "start", "ms")
        assert {key: here[key] for key in same} == {key: there[key] for key in same}
        await app.say(asked(app, wearer, grant, "b"))
        assert (await app.hears("effect_no"))["code"] == "cooldown"
        await wearer.say("dismiss")
        assert (await app.hears("effect_over"))["why"] == "dismissed" and (await wearer.hears("effect_over"))["why"] == "dismissed"
        assert not mac.hosting.effects.on
    plays(tmp_path, test)


def test_play_goes_on_as_ever_and_nothing_of_it_is_saved_or_committed(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        grant = await allowed(app, wearer)
        rev = mac.room.rev
        await app.say(asked(app, wearer, grant, "a", "hat"))
        await wearer.hears("effect")
        app.world.goal()                        # what counts goes by while it is on show
        await app.say(app.world.commits[-1])
        assert (await wearer.hears("commit"))["rev"] == rev + 1 == mac.room.rev
        await wearer.pose()
        assert await app.hears("pose")
        assert "effect" not in "".join(mac.room.history.after(rev, mac.room.rev))
    plays(tmp_path, test)


def test_one_who_comes_back_is_told_nothing_of_what_was(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        grant = await allowed(app, wearer)
        await app.say(asked(app, wearer, grant, "a"))
        await wearer.hears("effect")
        wearer.line.transport.abort()
        assert (await app.hears("effect_over"))["why"] == "not_playing"
        back = await mac.wearer(before=wearer)
        await asyncio.gather(app.stands(), back.enters())
        await back.say("dismiss")
        await app.say(asked(app, back, grant, "b"))
        assert (await app.hears("effect_no"))["code"] in ("watch_off", "not_playing")
        assert not [each for each in back.told if each["k"].startswith("effect")]
    plays(tmp_path, test)


def test_nobody_is_asked_anything_for_it(tmp_path, monkeypatch):
    """With the whole builder behind the doors, and what a provider is asked counted."""
    async def test(it):
        app, wearer = it.site.app, it.player.wearer
        await wearer.say("watch", watch=True, help=True, mischief=True)
        await settles(lambda: it.mac.hosting.watch.active)
        for kind, id in (("fireflies", "a"), ("hat", "b")):
            await app.say(asked(app, wearer, it.mac.hosting.watch.state, id, kind))
            await settles(lambda: id * 16 in it.mac.hosting.effects.on, f"{kind} did not begin")
            for _ in range(3):              # the wait between two, with a headset that goes on beating
                it.mac.passes(2)
                before = it.mac.room._beat_n
                await wearer.beat()
                await wearer.pose()
                await settles(lambda: it.mac.room._beat_n > before)
        await wearer.say("dismiss")
        await settles(lambda: not it.mac.hosting.effects.on)
        assert (it.paid, it.recogniser.asked) == (0, 0)
    built(tmp_path, monkeypatch, test)
