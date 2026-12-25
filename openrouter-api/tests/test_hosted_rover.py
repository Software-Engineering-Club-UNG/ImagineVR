"""
The rover (#289): the cases of shared/hosted-rover.json by the service, and that what the headset and the Mac say of it goes the ordinary
ways, over the real connections, by whichever carrier the tests go (IMAGINE_TEST_SPARE).
"""

import json
from pathlib import Path

import pytest

from hosting import in_the_world, plays
from test_hosted_play_along import Played
from test_hosted_turns import like, names

SAID = json.loads((Path(__file__).resolve().parents[2] / "shared" / "hosted-rover.json").read_text(encoding="utf-8"))


class Driven(Played):
    about = ("rover", "rover_no", "rover_over")

    def allows(self, watch: bool, help: bool, mischief: bool, rover: bool | None = True):
        self.says("watch", watch=watch, help=help, mischief=mischief, **({} if rover is None else {"rover": rover}))

    def step(self, step):
        self.until(step["at"])
        do, room = step.get("do"), self.room
        if do == "ask":
            self.world_says("rover", e=room.epoch, g=room.g, v=self.version - (step.get("v") == "old"), id=step["id"] * 16, **{**SAID["asks"], "at": step.get("place", SAID["asks"]["at"])})
        elif do == "allow":
            self.allows(step["watch"], step["help"], step["mischief"], step["rover"])
        elif do == "end":
            self.world_says("rover_end", id=step["id"] * 16, why=step["why_end"])
        else:
            self.does(do, step)
        self.service.flush()
        for key, got in zip(("to_w", "to_h"), self.heard()):
            like([{**each, "id": each["id"] * 16} for each in step[key]], got, key)
        out = self.service.rover.on
        assert (out and out.id[0]) == step["out"]


@pytest.mark.parametrize("case", **names(SAID["cases"]))
def test_the_cases(tmp_path, case):
    played = Driven(tmp_path)
    for step in case["steps"]:
        try:
            played.step(step)
        except AssertionError as exc:
            raise AssertionError(f"{step}\n{exc}") from exc
    played.service.traces.close()


def test_the_leave_is_off_until_it_is_given_and_must_be_a_yes_or_a_no(tmp_path):
    played = Driven(tmp_path)
    played.says("watch", watch=True, help=True, mischief=True)
    assert played.service.watch.state["rover"] is False
    with pytest.raises(Exception):
        played.says("watch", watch=True, help=True, mischief=True, rover="yes")
    played.service.traces.close()


def test_both_are_told_of_it_and_nothing_of_it_is_committed(tmp_path):
    async def test(mac):
        app, wearer = await in_the_world(mac)
        await wearer.say("watch", watch=True, help=False, mischief=False, rover=True)
        grant = await app.hears("watch_state")
        assert grant["rover"] is True and (await wearer.hears("watch_state"))["rover"] is True
        rev = mac.room.rev
        await app.say({"k": "rover", "id": "a" * 16, "g": app.world.g, "v": grant["version"], **SAID["asks"]})
        here, there = await app.hears("rover"), await wearer.hears("rover")
        assert all(here[key] == there[key] for key in ("id", "g", "at", "yaw", "seed"))
        await wearer.say("watch", watch=True, help=False, mischief=False, rover=False)
        assert (await app.hears("rover_over"))["why"] == (await wearer.hears("rover_over"))["why"] == "revoked"
        assert mac.room.rev == rev and "rover" not in json.dumps(mac.room.history.after(0, rev) or [])
    plays(tmp_path, test)
