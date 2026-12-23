"""Models that write faster than the headset reads wait for it, and nobody is left waiting when there is no more to wait for.

Time is scripted (test_writers.Clock): `settled` is over when nothing is left that could still happen without the reader.
"""

import asyncio
import json

import pytest

from imagine import config, llm, turn
from imagine.budget import Ledger
from imagine.deadline import Deadline
from imagine.session import Session
from test_budget import provider
from test_fanout import CATALOG, NEW, PROMPTS, ops
from test_writers import Clock, matches_what_was_sent, only

ROOM = 3
ASK = turn.Ask("", "", core=True)


@pytest.fixture(autouse=True)
def tiny(monkeypatch):
    monkeypatch.setattr(config, "TURN_SECONDS", 70)
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(turn, "MOST_UNREAD", ROOM, raising=False)


async def settled():
    await asyncio.sleep(1)


class Desk:
    """Several writers and whoever reads them. `wrote` is what each has handed over or is waiting to, `ended` whose model has been hung up on."""

    def __init__(self):
        self.lines = turn._Lines(Deadline(config.TURN_SECONDS), Ledger(asyncio.get_running_loop().time))
        self.wrote: dict[str, int] = {}
        self.ended: list[str] = []

    def write(self, name, lines, then=None, stubborn=False):
        """`then`: raised after the last line. `stubborn`: goes on as if nobody had hung up."""
        async def writes(_ask, _request):
            self.wrote[name] = 0
            try:
                for n in range(lines):
                    self.wrote[name] = n + 1
                    yield {"op": name, "n": n}
                    if stubborn:
                        try:
                            await asyncio.sleep(0.01)
                        except asyncio.CancelledError:
                            pass
                if then:
                    raise then
            finally:
                self.ended.append(name)
        assert self.lines.start((name,), ASK, writes)

    @property
    def unread(self):
        """Lines that have been taken from their writers and not yet read."""
        return sum(item[1] is not None for item in self.lines.queue._queue)

    async def rest(self):
        out = []
        while (item := await self.lines.next()) is not None:
            out.append(item)
        return out

    def at_work(self):
        return [task for task in self.lines.tasks if not task.done()]


def told(items, name):
    """What one of them wrote, as it was read: the number of each line, and "end"."""
    return [raw["n"] if raw else "end" for source, raw, _ in items if source == (name,)]


def at_a_desk(play):
    async def begin():
        desk = Desk()
        try:
            await play(desk)
        finally:
            await desk.lines.stop()
    asyncio.run(begin(), loop_factory=Clock)


def test_writers_wait_for_whoever_reads_and_go_on_as_he_does():
    async def play(desk):
        for name in "abc":
            desk.write(name, 20)
        await settled()
        assert desk.unread == ROOM and sum(desk.wrote.values()) == ROOM + 3, "and each of them holds the line it is waiting to hand over"
        items = []
        while desk.at_work():
            items.append(await desk.lines.next())
            await settled()
            assert desk.unread <= ROOM
            assert desk.unread == ROOM or not desk.at_work(), "and there is always something to read"
        items += await desk.rest()
        for name in "abc":
            assert told(items, name) == [*range(20), "end"], "in the order it was written, and one end"
        assert len(items) == 63 and all(failure is None for _, _, failure in items) and not desk.lines.writing
    at_a_desk(play)


def test_lines_are_read_in_the_order_they_were_taken():
    async def play(desk):
        desk.write("a", 2)
        desk.write("b", 9)
        assert [(source[0], raw and raw["n"]) for source, raw, _ in await desk.rest()] == [
            ("a", 0), ("a", 1), ("a", None), ("b", 0), *(("b", n) for n in range(1, 9)), ("b", None)]
    at_a_desk(play)


@pytest.mark.parametrize("failure", [None, llm.LLMError("cut")])
def test_the_end_of_a_call_needs_no_room(failure):
    async def play(desk):
        desk.write("a", ROOM, then=failure)
        await settled()
        desk.write("b", 5)
        await settled()
        assert desk.unread == ROOM and desk.ended == ["a"] and len(desk.at_work()) == 1, "it is over, though not a line of it has been read"
        items = await desk.rest()
        assert told(items, "a") == [0, 1, 2, "end"] and told(items, "b") == [0, 1, 2, 3, 4, "end"]
        assert [why for source, raw, why in items if raw is None] == [failure, None]
    at_a_desk(play)


def test_one_that_is_dropped_while_it_waits_is_over_and_the_others_go_on():
    async def play(desk):
        desk.write("a", 20)
        await settled()
        desk.write("b", 6)
        await settled()
        assert desk.wrote == {"a": ROOM + 1, "b": 1} and len(desk.at_work()) == 2
        desk.lines.drop("a")
        await settled()
        assert desk.ended == ["a"] and len(desk.at_work()) == 1, "hung up on at once, though what it wrote has not been read past yet"
        items = await desk.rest()
        assert told(items, "a") == [] and told(items, "b") == [*range(6), "end"]
        desk.write("c", 9)
        await settled()
        assert desk.unread == ROOM, "and what it had taken up is there for the next"
        assert told(await desk.rest(), "c") == [*range(9), "end"]
    at_a_desk(play)


def test_the_end_of_the_turn_waits_for_nobody_who_waits_for_room():
    async def play(desk):
        for name in "abc":
            desk.write(name, 20)
        await settled()
        now = asyncio.get_running_loop().time
        before = now()
        await desk.lines.stop()
        assert now() == before and not desk.at_work() and sorted(desk.ended) == ["a", "b", "c"]
    at_a_desk(play)


def test_when_time_is_up_nobody_goes_on_waiting_though_nobody_reads():
    async def play(desk):
        for name in "ab":
            desk.write(name, 20)
        await asyncio.sleep(config.TURN_SECONDS + 1)
        assert not desk.at_work() and sorted(desk.ended) == ["a", "b"], "with the reader still busy with the line before"
        items = await desk.rest()
        assert len(items) == ROOM and all(raw is not None for _, raw, _ in items), "what was taken in time is handed over, and no line more"
        assert desk.lines.writing.keys() == {("a",), ("b",)}, "and they are known to have been cut off"
    at_a_desk(play)


@pytest.mark.parametrize("over", ["dropped", "stopped"])
def test_one_that_will_not_hang_up_does_not_come_to_wait_for_room(over):
    """There is nobody to make any."""
    async def play(desk):
        desk.write("a", 2000, stubborn=True)
        await asyncio.sleep(0.005)
        if over == "dropped":
            desk.lines.drop("a")
        else:
            await desk.lines.stop()
        await settled()
        assert not desk.at_work() and desk.ended == ["a"] and desk.wrote["a"] < 5
    at_a_desk(play)


# ---------------------------------------------------------------------------- a whole turn

LAMPS = [{"op": "spawn", "id": f"lamp_{i}", "asset": "street_lamp", "at": [i % 20, 0, 9 + i // 20]} for i in range(60)]


def streamed(monkeypatch, lines, reads, pause=0.0):
    """One turn, with a reader who takes `reads` statements, `pause` seconds over each. What was sent, the session, how far the model got, and what still runs."""
    wrote, hung_up = [], []

    async def model(*_):
        try:
            for line in lines:
                wrote.append(line)
                yield json.dumps(line)
        finally:
            hung_up.append(True)

    monkeypatch.setattr(llm, "stream_lines", model)

    async def read():
        session, out = Session("t"), []
        statements = turn.run_turn(session, CATALOG, PROMPTS, text="lamps", capabilities=NEW)
        async for stmt in statements:
            out.append(stmt)
            assert len(wrote) <= len(out) + ROOM + 1, "it is never far ahead of what has been sent"
            if len(out) == reads:
                break
            await asyncio.sleep(pause)
        await statements.aclose()
        assert hung_up == [True] and not session.lock.locked()
        return out, session, len(wrote), len(asyncio.all_tasks())

    return asyncio.run(read(), loop_factory=Clock)


def test_a_headset_that_reads_slowly_is_sent_the_same(monkeypatch):
    lines = [*LAMPS, {"op": "say", "text": "Lamps."}]
    slow, session, _, _ = streamed(monkeypatch, lines, None, pause=0.5)
    assert [s["id"] for s in only(slow, "spawn")] == [s["id"] for s in LAMPS] and slow[-1]["outcome"] == "world_changed" and ops(slow).count("done") == 1
    assert slow == streamed(monkeypatch, lines, None)[0]
    assert matches_what_was_sent(slow, session)


@pytest.mark.parametrize("reads", [2, 3, 30])
def test_a_headset_that_goes_away_with_much_unread_leaves_nothing_behind(monkeypatch, reads):
    out, session, wrote, tasks = streamed(monkeypatch, LAMPS, reads, pause=0.5)
    assert tasks == 1 and wrote < len(LAMPS), "only the reader is left"
    sent = [s["id"] for s in only(out, "spawn")]
    assert [*session.world.things][:len(sent)] == sent and len(session.world.things) <= len(sent) + 1, "and nothing is built after the one that was on its way"


def test_a_headset_that_reads_slowly_to_the_end_of_the_time_is_told_so_once(monkeypatch):
    out, session, wrote, tasks = streamed(monkeypatch, LAMPS, None, pause=3)
    assert ops(out)[-2:] == ["error", "done"] and ops(out).count("done") == 1 and out[-1]["outcome"] == "failed" and tasks == 1
    assert wrote < len(LAMPS) and matches_what_was_sent(out, session)


def test_the_provider_is_not_taken_for_silent_while_it_is_not_listened_to(monkeypatch):
    """With the real client. The line after the one that had to wait comes a second after it is asked for, as it might have at any time."""
    monkeypatch.setattr(config, "TURN_SECONDS", 1000)
    monkeypatch.setattr(turn, "MOST_UNREAD", 1)
    provider(monkeypatch, {"director": [*LAMPS[:3], 1, *LAMPS[3:6], {"op": "say", "text": "Lamps."}]})

    async def read():
        out = []
        async for stmt in turn.run_turn(Session("t"), CATALOG, PROMPTS, text="lamps", capabilities=NEW):
            out.append(stmt)
            await asyncio.sleep(config.STALL_SECONDS + 5)
        return out

    out = asyncio.run(read(), loop_factory=Clock)
    assert ops(out) == ["status", "status", *["spawn"] * 6, "say", "done"] and out[-1]["outcome"] == "world_changed"
