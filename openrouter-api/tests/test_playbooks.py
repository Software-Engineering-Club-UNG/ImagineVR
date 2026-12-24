"""Every worked example through a whole turn, as a headset asks for it: its written lines are what the model answers, and
what comes out of /v1/turn is what is judged. Then the next thing the user says, once the game has been played.

Unity cannot run the server, so the streams are kept beside its tests (PlaybooksSent.txt) and held here to what the server
sends today; PlaybookTests.cs plays them to their end. To write them again: python tests/test_playbooks.py

Nothing is listed here. An example is whatever is in shared/playbook, and what it must come to is in shared/playbook-cases.json:
one with no case, or that the server would never show, fails by name. A failure says which of these it lies in: the AUTHORED
LINE, the STREAMED OPERATION or the NEXT-TURN CONTEXT (Unity adds the runtime outcome). The stream and the first failure of
each are left in $CHECK_OUT/playbooks/server.
"""

import json
import os
import sys
import tempfile
import uuid
from contextlib import contextmanager
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))      # run by hand, the package is not on it

import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import config, gen, llm, main, tts, workshop
from imagine.language import canonical, parse_line
from imagine.playbook import MOST_CHARACTERS, Playbook
from imagine.turn import Caps
from test_fanout import NEW, ROOT, who_is_asked

FOLDER = ROOT / "shared" / "playbook"
CASES = json.loads((ROOT / "shared" / "playbook-cases.json").read_text(encoding="utf-8"))["cases"]
CATALOG = {asset["id"] for asset in json.loads((ROOT / "shared" / "catalog.json").read_text(encoding="utf-8"))["assets"]}
KEPT = ROOT / "client" / "Assets" / "ImagineVR" / "Tests" / "PlaybooksSent.txt"
WORKSHOP_KEPT = KEPT.with_name("WorkshopSent.txt")
LEFT = Path(os.environ.get("CHECK_OUT") or Path(tempfile.gettempdir()) / "imaginevr-check") / "playbooks" / "server"
NAMES = sorted(path.stem for path in FOLDER.glob("*.ndjson"))
AUTHORED, STREAMED, CONTEXT = "AUTHORED LINE", "STREAMED OPERATION", "NEXT-TURN CONTEXT"
# where the user has got to when they ask for the next thing: what is said again must still stand where it stood
WALKED = "12.5,-30,75"


class Broken(AssertionError):
    """What went wrong with an example, and at which of its steps."""

    def __init__(self, where: str, what: str):
        super().__init__(f"{where}: {what}")
        self.where = where


# ---------------------------------------------------------------------------- the model, scripted

class Model:
    """Answers each call of a turn from a script, and remembers what it was asked."""

    def __init__(self):
        self.asked: list[tuple[str, str]] = []
        self.director: list[str] = []
        self.missing: list[str] = []

    async def __call__(self, system_prompt, content, model=None):
        who = "missing" if "not in the CATALOG" in content else who_is_asked(content)
        self.asked.append((who, content))
        for line in {"director": self.director, "missing": self.missing, "craft": self.finer(content) if who == "craft" else []}.get(who, []):
            yield line

    @staticmethod
    def finer(content: str) -> list[str]:
        """A modeller who changes nothing that matters: the rough shape it was shown, and one thing more on top of it."""
        name = content.split('MODEL THIS: "', 1)[1].split('"', 1)[0]
        parts = json.loads(next(line for line in content.splitlines() if line.startswith("[{")))
        parts.append({**{k: v for k, v in parts[0].items() if k not in ("role", "mirror", "anim", "pivot")}, "shape": "sphere", "scale": [0.05, 0.05, 0.05]})
        return [json.dumps({"op": "make", "name": name, "kind": "thing", "parts": parts})]

    def told(self) -> str:
        """What the director was told in the last turn."""
        return next(content for who, content in reversed(self.asked) if who == "director")


@contextmanager
def server():
    """The app as it is served, but for the model. No key, no network and nothing that costs money."""
    with pytest.MonkeyPatch.context() as patch:
        model = Model()
        patch.setattr(llm, "stream_lines", model)
        patch.setattr(config, "OFFLINE", False)
        patch.setattr(config, "APP_TOKEN", "t")
        patch.setattr(config, "DEPTH", 2)
        for paid in (tts, gen):
            patch.setattr(paid, "enabled", lambda: False)
        main.load_files(force=True)
        yield TestClient(app), model


def ask(client, session: str, text: str, pose: str = "home", user: str = "", play: str = "") -> list[dict]:
    headers = {"X-App-Token": "t", "X-Session-Id": session, "X-Client-Capabilities": NEW, "X-User-Pose": pose, "X-User-State": user, "X-Play-State": play}
    answer = client.post("/v1/turn", headers={k: v for k, v in headers.items() if v}, json={"text": text})
    assert answer.status_code == 200, answer.text
    return [json.loads(line) for line in answer.text.splitlines() if line.strip()]


def workshop_sent() -> str:
    """What the headset is sent when the workshop is asked for, which Unity plays by shared/workshop-play.json: no model is asked for it."""
    with server() as (client, model):
        world = main.state.sessions.create(uuid.uuid4().hex).world
        caps = Caps(NEW)
        checker = caps.checker(caps.library(main.state.files.catalog), world)
        lines = [checker.check(raw) for raw in workshop.lines()] + [{"op": "done", "outcome": "world_changed"}]
        assert not model.asked
    return "".join(json.dumps(stmt, separators=(",", ":"), ensure_ascii=False) + "\n" for stmt in lines)


# ---------------------------------------------------------------------------- one example, step by step

def named(stmt: dict) -> str:
    return str(stmt.get("id") or stmt.get("name") or stmt.get("asset") or "")


def written(name: str) -> tuple[str, list[str]]:
    """What the user asks for in an example, and its lines as they are written."""
    lines = [line.strip() for line in (FOLDER / f"{name}.ndjson").read_text(encoding="utf-8").splitlines() if line.strip()]
    try:
        head = json.loads(lines[0])
        return head["ask"], lines[1:]
    except (IndexError, KeyError, TypeError, ValueError) as exc:
        raise Broken(AUTHORED, f"line 1 is not a header, so the server skips this example: {exc!r}") from exc


def altered(raw, got, at: str = "") -> str | None:
    """The first number or name that went out as another than was written: a limit, or a word the headset has not got. An example
    that writes one teaches the model a thing that never happens. What has another form on the way out (a light, an expression,
    a room) or is left out of it is not compared, nor where a thing stands: the server may move it out of a wall."""
    if isinstance(raw, dict) and isinstance(got, dict):
        return next((found for key in raw if key in got and key != "at" for found in [altered(raw[key], got[key], f"{at}.{key}" if at else key)] if found), None)
    if isinstance(raw, list) and isinstance(got, list) and len(raw) == len(got):
        return next((found for i, (a, b) in enumerate(zip(raw, got)) for found in [altered(a, b, f"{at}[{i}]")] if found), None)
    number = all(isinstance(v, (int, float)) and not isinstance(v, bool) for v in (raw, got))
    word = all(isinstance(v, str) and v.isidentifier() for v in (raw, got))
    if (number and abs(raw - got) > 0.001 + abs(raw) * 0.001) or (word and raw != got):
        return f"{at} is written as {raw} and sent as {got}"
    return None


def follow_lines(lines: list[str], sent: list[dict]) -> None:
    """Each written line came out as the same statement about the same thing, in the order they were written, and nothing else did but a finer model."""
    left = [s for s in sent if s["op"] not in ("status", "done")]
    for number, line in enumerate(lines, 2):       # the header is line 1
        raw = parse_line(line)
        if raw is None or canonical(raw.get("op"), True) is None:
            raise Broken(AUTHORED, f"line {number} is not a statement: {line}")
        op = canonical(raw["op"], True)
        # a closing `say` waits until everything else is written, a finer model comes whenever it is done
        at = next((i for i, s in enumerate(left) if s["op"] == op and (not named(raw) or named(raw) in (s.get("id"), s.get("name"), s.get("asset")))), None)
        if at is None:
            raise Broken(STREAMED, f"line {number} never reached the headset: {line}")
        before = [s for s in left[:at] if s["op"] != "make"]
        if before:
            raise Broken(STREAMED, f"before line {number} ({line}) the headset was sent {json.dumps(before[0])}")
        got = left.pop(at)
        other = altered({k: v for k, v in raw.items() if k != "op"}, got)
        if other:
            raise Broken(AUTHORED, f"line {number}: {other}: {line}")
        if raw["op"] == "timer" and (got["op"], got.get("rate"), got.get("as"), got.get("value")) != ("var", -1, "time", raw["seconds"]):
            raise Broken(STREAMED, f"line {number} is a timer and was not made a clock that runs down: {json.dumps(got)}")
        if op == "structure":
            rooms = {room["id"] for room in raw.get("rooms", [])}
            laid = {zone["id"]: zone for zone in got.get("zones", [])}
            if not rooms <= set(laid) or any(len(zone["center"]) != 3 or len(zone["size"]) != 3 for zone in laid.values()):
                raise Broken(STREAMED, f"line {number}: rooms {sorted(rooms)} were laid out as {sorted(laid)}")
    finer = [s for s in left if s["op"] != "make"]
    if finer:
        raise Broken(STREAMED, f"nobody wrote this: {json.dumps(finer[0])}")


def shown(content: str) -> dict[str, dict]:
    """The statements the model is shown of the world, by what they are called."""
    world = content.split("CURRENT WORLD:", 1)[1].split("RECENT CONVERSATION", 1)[0]
    found = {}
    for line in world.splitlines():
        stmt = parse_line(line)
        if stmt:
            found[stmt["op"] if stmt["op"] in ("ride", "weather", "sky") else named(stmt)] = stmt
    return found


class Run:
    """What came of an example: what the headset was sent for it, and for what was said next."""

    def __init__(self, title: str, lines: list[str] | None = None, missing: list[str] = (), case: dict | None = None):
        """`title` may be an example's name with something after a colon: the same one with other `lines`."""
        self.title = title
        self.name = title.split(":")[0]
        self.lines, self.missing, self.case = lines, list(missing), case
        self.first: list[dict] = []
        self.next: list[dict] = []
        self.broken: Broken | None = None

    def go(self, client, model) -> "Run":
        try:
            self._go(client, model)
        except Broken as broken:
            self.broken = broken
        return self

    def _go(self, client, model) -> None:
        text, lines = written(self.name)
        self.lines = lines = self.lines or lines
        case = self.case or CASES.get(self.title) or CASES.get(self.name)
        if case is None:
            raise Broken(AUTHORED, "nothing says what this example must come to: it needs a case in shared/playbook-cases.json, and to be played in PlaybookTests.Plays.cs")
        model.director, model.missing = lines, self.missing
        session = uuid.uuid4().hex
        self.first = ask(client, session, text)
        trouble = next((s for s in self.first if s["op"] in ("error", "note")), None)
        if trouble and not (self.missing or ":" in self.title):
            raise Broken(STREAMED, f"the server says of it: {json.dumps(trouble)}")
        if [s["op"] for s in self.first].count("done") != 1 or self.first[-1] != {"op": "done", "outcome": "world_changed"}:
            raise Broken(STREAMED, f"it ends with {json.dumps(self.first[-1])}")
        if self.first[-2]["op"] != "say":
            raise Broken(STREAMED, "it does not end by saying what there is to do")
        if ":" not in self.title:
            follow_lines(lines, self.first)
        self._ask_again(client, model, session, text, case)

    def _ask_again(self, client, model, session: str, text: str, case: dict) -> None:
        """The game is over. What the user says next is about what it has become, and that is what the model must be told."""
        model.director = []
        user, play = "; ".join(case.get("user", ["hands empty", "on foot"])), "; ".join(case["then"])
        # what the model writes is read from what it is told, so it is asked twice: once to see, once to answer
        look = _Peek(client, session, case["asks"], user, play, model)
        for item, line in [(user, "USER RIGHT NOW: "), (play, "PLAY RIGHT NOW: ")]:
            if line + item not in look.told:
                raise Broken(CONTEXT, f"the model is not told {line}{item}")
        if f"user: {text}" not in look.told or f"you: {self.first[-2]['text']}" not in look.told:
            raise Broken(CONTEXT, "the model is not told what was asked for, or what was answered")
        there = shown(look.told)
        about = case["main"]
        if about not in there and not any(key.startswith(about + "_") for key in there) and f'"{about}"' not in look.told.split("RECENT CONVERSATION")[0]:
            raise Broken(CONTEXT, f'"{case["asks"]}" is about {about}, which the model is not shown')
        lines = []
        for stmt in case["writes"]:
            if isinstance(stmt, str):
                if stmt not in there:
                    raise Broken(CONTEXT, f"to answer \"{case['asks']}\" {stmt} has to be said again, and the model is not shown it")
                stmt = there[stmt]
            lines.append(json.dumps(stmt))
        model.director = [*lines, '{"op":"say","text":"There you go."}']
        self.next = ask(client, session, case["asks"], WALKED, user, play)
        try:
            follow_lines(model.director, self.next)
        except Broken as broken:
            raise Broken(CONTEXT, f"the answer to \"{case['asks']}\" does not get through: {broken}") from broken
        if self.next[-1] != {"op": "done", "outcome": "world_changed"} or any(s["op"] in ("error", "note") for s in self.next):
            raise Broken(CONTEXT, f"\"{case['asks']}\" ends with {json.dumps(self.next[-3:])}")

    def leave(self) -> None:
        """What was sent and what was wrong with it, for whoever has to find out why."""
        LEFT.mkdir(parents=True, exist_ok=True)
        head = "ok" if self.broken is None else f"FAILED {self.broken}"
        (LEFT / (self.title.replace(":", ",").replace(" ", "_") + ".txt")).write_text(f"{head}\n{self.kept()}", encoding="utf-8")

    def kept(self) -> str:
        out = [f"# {self.title}", *(json.dumps(s, separators=(",", ":"), ensure_ascii=False) for s in self.first)]
        if self.next:
            out += ["> " + (self.case or CASES[self.name])["asks"], *(json.dumps(s, separators=(",", ":"), ensure_ascii=False) for s in self.next)]
        return "\n".join(out) + "\n"


class _Peek:
    """What the model would be told if the user said this now. Nobody hears of it: the session is as it was."""

    def __init__(self, client, session: str, text: str, user: str, play: str, model: Model):
        here = main.state.sessions.get(session)
        history = list(here.history)
        ask(client, session, text, WALKED, user, play)
        here.history.clear()
        here.history.extend(history)
        self.told = model.told()


def run(title: str, *args, **kwargs) -> Run:
    with server() as (client, model):
        done = Run(title, *args, **kwargs).go(client, model)
    done.leave()
    return done


# ---------------------------------------------------------------------------- the same ones with something the matter

def changed(name: str, old: str, new: str) -> list[str]:
    """An example's lines with something else in them. It has to have been there."""
    _, lines = written(name)
    text = "\n".join(lines)
    assert old in text, f"{name} has no {old}"
    return text.replace(old, new).split("\n")


GOLEM = {"op": "make", "name": "ice_golem", "kind": "thing", "parts": [{"shape": "cube", "position": [0, 0.9, 0], "scale": [0.7, 1.8, 0.5], "color": "#A0D0F0"}]}


def variants() -> dict[str, tuple[list[str], list[str]]]:
    """Title -> its lines, and what the model makes when it is told that something is missing. PlaybookTests.cs plays these as well."""
    faulty = (Path(__file__).with_name("faulty") / "mini_golf.ndjson").read_text(encoding="utf-8").splitlines()[1:]
    robot, golem = '"asset":"robot"', '"asset":"ice_golem"'
    return {
        # nobody has a recipe for the goalie. The model is asked for one, and writes it; or does not
        "hockey: a goalie made for it": (changed("hockey", robot, golem), [json.dumps(GOLEM)]),
        "hockey: a goalie nobody makes": (changed("hockey", robot, golem), []),
        # as the example was before #74: it waits for a fourth hole on a counter that stops at three
        "mini_golf: its goal past what it counts to": (faulty, []),
        # broken in a way that nothing written shows: the net is not where the hoop is. Unity has to find that out
        "hoops: the net beside the hoop": (changed("hoops", '"at":[0,2.85,5.92]', '"at":[2,2.85,5.92]'), []),
    }


def everything() -> list[Run]:
    with server() as (client, model):
        return [Run(name).go(client, model) for name in NAMES] + \
               [Run(title, lines, missing).go(client, model) for title, (lines, missing) in variants().items()]


# ---------------------------------------------------------------------------- the tests

def test_every_example_is_shown_to_the_model_and_none_is_forgotten():
    loaded = {example.title for example in Playbook.load(FOLDER).examples}
    skipped = []
    for name in NAMES:
        try:
            title = json.loads((FOLDER / f"{name}.ndjson").read_text(encoding="utf-8").splitlines()[0])["playbook"]
        except (IndexError, KeyError, TypeError, ValueError):
            title = None
        if title not in loaded:
            skipped.append(name)
    assert not skipped, f"never shown to the model: no header line, or over {MOST_CHARACTERS} characters"
    assert not set(NAMES) - set(CASES), "examples that nothing says the outcome of: add them to shared/playbook-cases.json"
    assert not set(CASES) - set(NAMES) - set(variants()), "cases of examples that are not there"
    assert len(NAMES) == len(loaded) >= 24


@pytest.mark.parametrize("name", NAMES)
def test_an_example_goes_through_a_whole_turn_and_the_next(name):
    done = run(name)
    if done.broken:
        pytest.fail(f"{name}: {done.broken}", pytrace=False)


@pytest.mark.parametrize("title", variants())
def test_an_example_with_something_missing_or_wrong_is_still_a_whole_turn(title):
    lines, missing = variants()[title]
    done = run(title, lines, missing)
    assert done.broken is None, done.broken
    notes = [s["text"] for s in done.first if s["op"] == "note"]
    goalie = [(i, s) for i, s in enumerate(done.first) if s["op"] == "spawn" and s.get("id") == "goalie"]
    if "goalie" in title:
        assert notes == ["no ice golem in the library, making it"] and len(goalie) == 1, "said once, and there is a goalie either way"
        [(at, stmt)] = goalie
        made = [i for i, s in enumerate(done.first) if s["op"] == "make" and s["name"] == "ice_golem"]
        if missing:
            assert made and made[0] < at and stmt["asset"] == "ice_golem", "made before it is stood there"
        else:
            assert not made and stmt["asset"] in CATALOG, f"the nearest thing in the library stands in for it: {stmt['asset']}"
    elif title.startswith("mini_golf"):
        assert {"op": "var", "name": "hole", "value": 1.0, "label": "Hole"} in done.first or \
            [s for s in done.first if s["op"] == "var" and s["name"] == "hole" and "max" not in s], "the counter is let past its own limit"
    else:
        assert not notes, "there is nothing to be seen of it here"


def test_unity_plays_what_the_server_sends():
    sent = everything()
    assert [(r.title, str(r.broken)) for r in sent if r.broken] == []
    assert KEPT.read_text(encoding="utf-8") == "".join(r.kept() for r in sent), "run: python tests/test_playbooks.py"


def test_unity_plays_the_workshop_that_the_server_sends():
    assert WORKSHOP_KEPT.read_text(encoding="utf-8") == workshop_sent(), "run: python tests/test_playbooks.py"


def test_nothing_is_asked_that_costs_money():
    with server() as (client, model):
        Run("siege").go(client, model)
    assert {who for who, _ in model.asked} == {"director", "craft", "detail", "play"}, "the turn is the whole of it: director, modeller and both passes"


# each step broken on purpose: what this file is for is to say so, and where
@pytest.mark.parametrize("lines,where,what", [
    (["{\"op\":\"spwan\",\"id\":\"lane\",\"asset\":\"cube\"}"], AUTHORED, "spwan"),
    (["{\"op\":\"spawn\",\"id\":\"lane\",\"asset\":\"cube\""], AUTHORED, "lane"),
    (["{\"op\":\"when\",\"id\":\"smash\",\"event\":\"exploded\",\"do\":[]}"], STREAMED, "smash"),
])
def test_a_line_that_does_not_get_through_is_found_and_named(lines, where, what):
    _, good = written("bowling")
    with server() as (client, model):
        model.director = [*good[:-1], *lines, good[-1]]
        first = ask(client, uuid.uuid4().hex, "take me bowling")
    with pytest.raises(Broken) as found:
        follow_lines(model.director, first)
    assert found.value.where == where and what in str(found.value) and f"line {len(good) + 1} " in str(found.value)


@pytest.mark.parametrize("change,what", [
    ({"main": "windmill"}, "windmill, which the model is not shown"),
    ({"writes": ["ball_9"]}, "ball_9 has to be said again"),
    ({"writes": [{"op": "door", "id": "nowhere", "state": "open"}]}, "does not get through"),
])
def test_a_follow_up_about_what_is_not_there_is_found(change, what):
    done = run("bowling", case={**CASES["bowling"], **change})
    assert done.broken and done.broken.where == CONTEXT and what in str(done.broken), done.broken


def test_an_example_nobody_says_the_outcome_of_is_not_passed_over(monkeypatch):
    monkeypatch.delitem(CASES, "bowling")
    done = run("bowling")
    assert done.broken and "playbook-cases.json" in str(done.broken)


if __name__ == "__main__":
    runs = everything()
    for each in runs:
        each.leave()
        print(f"{'ok    ' if each.broken is None else 'FAILED'} {each.title}{'' if each.broken is None else ': ' + str(each.broken)}")
    KEPT.write_text("".join(each.kept() for each in runs), encoding="utf-8")
    WORKSHOP_KEPT.write_text(workshop_sent(), encoding="utf-8")
    sys.exit(any(each.broken for each in runs))
