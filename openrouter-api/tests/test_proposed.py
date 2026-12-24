"""A script is told what would come of it: by the same checker, policy and game check a turn has, and with nobody the wiser."""

import asyncio
import copy
import json
import random
import threading

import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import config, main, proposed
from imagine.language import Checker, WorldState, parse_line
from imagine.session import Session
from imagine.turn import Caps
from test_fanout import CATALOG, ROOT
from test_fuzz import corpus, mutate

ALL = ",".join(Caps.KNOWN)
EXAMPLES = sorted((ROOT / "shared").rglob("*.ndjson")) + sorted((ROOT / "openrouter-api" / "tests" / "faulty").glob("*.ndjson"))


def written(lines) -> str:
    return "\n".join(line if isinstance(line, str) else json.dumps(line) for line in lines)


def check(*lines, scene=(), header=ALL):
    return proposed.check(CATALOG, header, written(lines), written(scene))


def script(answer) -> list[dict]:
    return [json.loads(line) for line in answer["script"].split("\n") if line]


def told(answer) -> list[tuple]:
    return [(line["line"], line["status"], [problem["code"] for problem in line["problems"]]) for line in answer["lines"]]


def problem(answer, number: int, code: str) -> dict:
    line = next(line for line in answer["lines"] if line["line"] == number)
    return next(problem for problem in line["problems"] if problem["code"] == code)


def changes(answer, number: int = 1) -> list[dict]:
    """What is not as it was written; what was left open is not among it."""
    return [change for change in next(line for line in answer["lines"] if line["line"] == number)["changes"] if "from" in change]


def spawn(id, asset="cube", **more):
    return {"op": "spawn", "id": id, "asset": asset, "at": [0, 0, 3], **more}


def when(id, event="start", *do, **more):
    return {"op": "when", "id": id, "event": event, "do": list(do) or [{"act": "win"}], **more}


ROBOT = {"op": "make", "name": "glorbnax", "kind": "thing", "parts": [{"shape": "cube", "position": [0, 0.5, 0], "scale": [1, 1, 1], "color": "#808080"}]}


# ---- accepted, adjusted, skipped and unresolved

def test_a_small_scene_that_is_right_is_accepted_as_it_is():
    lines = [{"op": "sky", "preset": "golden_hour"}, {"op": "terrain", "type": "flat"}, spawn("lamp", "street_lamp"), {"op": "say", "text": "A lamp."}]
    answer = check(*lines)
    assert answer["ok"] and answer["counts"] == {"accepted": 4, "adjusted": 0, "skipped": 0, "unresolved": 0} and answer["added"] == []
    assert [line["becomes"] for line in answer["lines"]] == [[1], [2], [3], [4]]
    assert all(sent.items() >= was.items() for sent, was in zip(script(answer), lines))


def test_a_line_is_told_field_by_field_what_was_changed_in_it():
    answer = check(spawn("big", scale=5000, color="#FF0000", wibble=3, rot_y="90"), {"op": "timer", "name": "left", "seconds": 30}, spawn("small"))
    assert [status for _, status, _ in told(answer)] == ["adjusted", "adjusted", "accepted"] and answer["ok"]
    assert changes(answer) == [{"field": "scale", "from": 5000, "to": 60}, {"field": "color", "from": "#FF0000", "as": ["tint"]}, {"field": "wibble", "from": 3, "ignored": True},
                               {"field": "rot_y", "from": "90", "to": 90}]
    assert changes(answer, 2) == [{"field": "op", "from": "timer", "to": "var"}, {"field": "seconds", "from": 30, "as": ["value"]}]
    nested = check(when("r", "start", {"act": "score", "add": 5000}))
    assert changes(nested) == [{"field": "do[0].add", "from": 5000, "to": 100}]
    assert changes(check({"op": "spawn", "asset": "cube", "wibble": 3})) == [{"field": "wibble", "from": 3, "ignored": True}]        # (it has no id of its own)
    # read under another name and with another value: only the checker can tell
    assert {"field": "color", "from": "f00", "as": ["tint"]} in changes(check(spawn("red", color="f00")))


def test_a_line_that_is_not_played_says_why_not():
    answer = check("a red ball", "[1]", '{"asset":"cube"}', {"op": "fly"}, {"op": "saves", "act": "save", "name": "home"}, {"op": "prefs", "add": "no music"}, {"op": "say", "text": " "},
                   "", {"op": "modify", "id": "ball", "wibble": 1}, '{"op":"spawn","x":' + "[" * 40 + "]" * 40 + "}")
    assert told(answer) == [(1, "skipped", ["not_a_statement"]), (2, "skipped", ["not_a_statement"]), (3, "skipped", ["not_a_statement"]), (4, "skipped", ["unknown_op"]),
                            (5, "skipped", ["not_allowed"]), (6, "skipped", ["not_allowed"]), (7, "skipped", ["nothing_usable"]), (9, "skipped", ["refused"]), (10, "skipped", ["not_a_statement"])]
    assert answer["script"] == "" and not answer["ok"] and set(answer["about"]["codes"]) == {"not_a_statement", "unknown_op", "not_allowed", "nothing_usable", "refused"}


def test_what_the_player_has_not_got_is_told_apart_from_what_nobody_has():
    lines = [{"op": "var", "name": "score"}, {"op": "structure", "id": "home", "rooms": [{"id": "hall"}]}, {"op": "style", "look": "toy"}, {"op": "fly"}, spawn("a")]
    old = check(*lines, header="")
    assert told(old) == [(1, "skipped", ["not_for_this_player"]), (2, "skipped", ["not_for_this_player"]), (3, "skipped", ["not_for_this_player"]), (4, "skipped", ["unknown_op"]), (5, "accepted", [])]
    assert [problem(old, number, "not_for_this_player")["needs"] for number in (1, 3)] == [["play-v1"], ["play-v1", "style-v1"]]
    assert told(check(*lines, header="play-v1"))[2] == (3, "skipped", ["not_for_this_player"])
    assert check(*lines, header=None)["negotiated"] is False and told(check(*lines, header=None))[2][1] != "skipped"


# ---- what is spoken of before it is there, and what never is

def test_an_asset_made_further_down_is_waited_for():
    answer = check(spawn("bot", "glorbnax"), {"op": "modify", "id": "bot", "tint": "#00FF00"}, spawn("other"), ROBOT)
    assert answer["ok"] and told(answer) == [(1, "accepted", ["waited"]), (2, "accepted", ["waited"]), (3, "accepted", []), (4, "accepted", [])]
    assert [(stmt["op"], stmt.get("id") or stmt["name"]) for stmt in script(answer)] == [("spawn", "other"), ("make", "glorbnax"), ("spawn", "bot"), ("modify", "bot")]
    assert [line["becomes"] for line in answer["lines"]] == [[3], [4], [1], [2]] and problem(answer, 1, "waited")["asset"] == "glorbnax"


def test_an_unknown_asset_and_a_game_that_cannot_be_won_are_two_things():
    answer = check(spawn("beast", "glorbnax"), {"op": "var", "name": "frame", "value": 0, "max": 10}, when("over", "becomes", test="frame > 50"), when("on", "grab", {"act": "add", "var": "frame"}, target="beast"))
    assert not answer["ok"] and [(status, codes) for _, status, codes in told(answer)] == [("unresolved", ["unknown_asset"]), ("accepted", []), ("unresolved", ["impossible"]), ("accepted", [])]
    unknown, never = problem(answer, 1, "unknown_asset"), problem(answer, 3, "impossible")
    assert (unknown["asset"], unknown["stands_in"]) == ("glorbnax", None)
    assert (never["kind"], never["target"], never["of"]) == ("counter", "frame", "rule:over") and "frame > 50" in never["message"]


def test_the_nearest_thing_is_named_and_is_not_put_in_its_place():
    name, near = "lantern_of_doom", CATALOG.nearest("asset", "lantern_of_doom")
    assert near and near != name
    answer = check(spawn("light", name), when("r", "start", {"act": "spawn", "asset": name}))
    for number in (1, 2):
        found = problem(answer, number, "unknown_asset")
        assert (found["asset"], found["stands_in"]) == (name, near) and near in found["suggestions"]
    assert next(stmt for stmt in script(answer) if stmt["op"] == "spawn")["asset"] == name


def test_an_asset_named_in_a_rule_before_it_is_made_is_told_to_come_too_late():
    name = "lantern_of_doom"
    late = check(when("r", "start", {"act": "spawn", "asset": name}), {**ROBOT, "name": name})
    assert told(late) == [(1, "unresolved", ["asset_comes_later"]), (2, "accepted", [])]
    assert check({**ROBOT, "name": name}, when("r", "start", {"act": "spawn", "asset": name}))["ok"]
    # nothing is like this one, so the headset is sent its name, and by the time the rule runs it has it
    assert check(when("r", "start", {"act": "spawn", "asset": "glorbnax"}), ROBOT)["ok"]


def test_a_thing_that_is_not_there_is_named_with_what_is_like_it():
    answer = check(spawn("red_ball"), {"op": "modify", "id": "red_bal", "tint": "#FF0000"}, {"op": "remove", "id": "tower"}, {"op": "modify", "id": "gate", "tint": "#FF0000"}, spawn("gate"),
                   {"op": "joint", "id": "tie", "kind": "rope", "a": "red_ball", "to": "kite"}, {"op": "zone", "id": "z", "on": "gate"}, {"op": "remove", "id": "z"})
    assert [(number, codes) for number, status, codes in told(answer) if status == "unresolved"] == [(2, ["unknown_target"]), (3, ["unknown_target"]), (4, ["target_comes_later"]), (6, ["unknown_target"])]
    assert problem(answer, 2, "unknown_target") == {"code": "unknown_target", "target": "red_bal", "suggestions": ["red_ball"], "message": proposed.CODES["unknown_target"]}
    assert problem(answer, 6, "unknown_target")["target"] == "kite"
    on = check(spawn("cup", on="table_1"))
    assert told(on) == [(1, "unresolved", ["refused", "unknown_target"])] and on["script"] == ""


def test_a_stage_that_is_not_there_is_a_fault_of_the_line_that_leads_to_it():
    answer = check({"op": "stage", "id": "start", "first": True}, {"op": "stage", "id": "finish"}, when("go", "grab", {"act": "stage", "go": "zzz"}), {"op": "stage", "id": "third"})
    assert ("no_stage", "zzz") in [(each["kind"], each["target"]) for each in answer["lines"][2]["problems"]] and answer["lines"][2]["status"] == "unresolved"
    assert answer["lines"][0]["status"] == "accepted"


def test_what_can_only_be_put_right_one_way_is_and_the_line_that_was_added_is_told_apart():
    answer = check({"op": "say", "text": "Ten frames!"}, "", {"op": "var", "name": "frame", "value": 1, "max": 10}, when("throw", "grab", {"act": "add", "var": "frame"}), when("over", "becomes", test="frame > 10"))
    assert answer["ok"] and problem(answer, 5, "mended")["target"] == "frame"
    [added] = answer["added"]
    assert added["line"] in range(1, 6) and "frame" in added["why"] and set(added["of"]) <= {3, 5}
    assert script(answer)[added["line"] - 1]["op"] in ("var", "when")
    for number in added["of"]:
        assert added["line"] in next(line for line in answer["lines"] if line["line"] == number)["becomes"]
    assert check(*answer["script"].split("\n"))["added"] == []


def test_what_is_said_too_soon_of_a_game_that_does_not_work_comes_last():
    answer = check(when("over", "enter", zone="nowhere"), {"op": "say", "text": "Get to the zone."}, {"op": "say", "text": "Be quick."}, spawn("a"))
    assert [stmt["op"] for stmt in script(answer)] == ["when", "spawn", "say"] and script(answer)[-1]["text"] == "Get to the zone. Be quick."
    assert [line["becomes"] for line in answer["lines"]] == [[1], [3], [3], [2]]


# ---- a line that becomes several, or none, because of others

def test_a_locked_thing_stays_as_it_is_and_a_line_about_all_of_them_becomes_one_for_each_of_the_others():
    scene = [spawn("oak_1", "pine_tree", locked=True), spawn("oak_2", "pine_tree"), spawn("oak_3", "pine_tree")]
    answer = check({"op": "sky", "preset": "night_stars"}, {"op": "modify", "id": "pine_tree", "tint": "#FF0000"}, {"op": "remove", "id": "oak_1"}, scene=scene)
    assert answer["scene"] == {"statements": 3, "left_out": 0}
    assert told(answer) == [(1, "accepted", []), (2, "adjusted", ["locked"]), (3, "skipped", ["locked"])] and problem(answer, 3, "locked")["target"] == "oak_1"
    assert answer["lines"][1]["becomes"] == [2, 3] and [stmt["id"] for stmt in script(answer)[1:]] == ["oak_2", "oak_3"]
    assert told(check({"op": "clear"}, spawn("new"), scene=scene)) == [(1, "skipped", ["locked"]), (2, "skipped", ["locked"])]
    assert told(check({"op": "clear"}, spawn("new"), scene=scene, header="play-v1")) == [(1, "accepted", []), (2, "accepted", [])]


def test_what_a_later_line_took_the_place_of_while_it_waited_is_told():
    answer = check(spawn("bot", "glorbnax"), spawn("bot", "cube"), ROBOT)
    assert told(answer) == [(1, "skipped", ["overtaken"]), (2, "accepted", []), (3, "accepted", [])]


def test_a_style_is_said_again_after_a_clear_and_once_only():
    lines = [{"op": "style", "look": "toy"}, {"op": "clear"}, spawn("a")]
    answer = check(*lines)
    assert [stmt["op"] for stmt in script(answer)] == ["style", "clear", "style", "spawn"] and answer["lines"][0]["becomes"] == [1, 3]
    assert check(*answer["script"].split("\n"))["script"] == answer["script"]


def test_an_interior_is_as_it_was_built_and_not_as_a_later_door_left_it():
    lines = [{"op": "structure", "id": "home", "rooms": [{"id": "hall"}, {"id": "attic"}]}, {"op": "door", "id": "home_door_1_attic", "state": "lock"}]
    built, door = script(check(*lines))
    assert door["state"] == "lock" and not any(each.get("locked") for each in built["doors"])


def test_that_a_thing_is_wanted_in_detail_is_not_lost():
    answer = check({**ROBOT, "refine": "a brass robot"})
    assert script(answer)[0]["refine"] == "a brass robot" and answer["lines"][0]["status"] == "accepted"


# ---- the same again

@pytest.mark.parametrize("path", EXAMPLES, ids=lambda path: f"{path.parent.name}-{path.stem}")
@pytest.mark.parametrize("header", [ALL, "play-v1", "structures-v1", ""])
def test_a_worked_example_comes_to_itself_when_it_is_checked_again(path, header):
    text = "\n".join(line for line in path.read_text(encoding="utf-8").splitlines() if '"playbook":' not in line)
    first = proposed.check(CATALOG, header, text)
    again = proposed.check(CATALOG, header, first["script"])
    assert again["script"] == first["script"] and again["added"] == [] and again["counts"]["skipped"] == again["counts"]["adjusted"] == 0
    if header == ALL and path.parent.name != "faulty":
        assert first["ok"] and first["added"] == [], [line for line in first["lines"] if line["problems"]]
        # and it is what a turn's own checker would have sent
        checker = Checker(CATALOG, WorldState(), structures=True, wide=True, play=True, gen=True, exactly=True)
        plain = [json.loads(proposed._json(checker.check(raw, strict=False))) for raw in map(parse_line, text.split("\n")) if raw]
        assert sorted(map(json.dumps, script(first))) == sorted(map(json.dumps, plain))


def test_nothing_that_can_be_written_breaks_it_and_what_comes_of_it_comes_to_itself():
    lines, unlike = corpus(), []
    for seed in range(150):
        rng = random.Random(seed)
        some = [mutate(rng, stmt) if rng.random() < 0.6 else stmt for stmt in rng.sample(lines, 12)]
        text = written(line for line in map(json.dumps, some) if len(line) < proposed.LONGEST)
        header = rng.choice((ALL, None, "play-v1", "structures-v1", ""))
        first = proposed.check(CATALOG, header, text)
        json.dumps(first, allow_nan=False, ensure_ascii=False).encode()
        assert all(line["status"] in proposed.STATUS and (line["status"] not in ("skipped", "unresolved") or line["problems"]) for line in first["lines"])
        if script(proposed.check(CATALOG, header, first["script"])) != script(first):
            unlike.append(seed)
    assert unlike == []


@pytest.mark.parametrize("name, short", [("a" * 23 + "_bcd", "a" * 23), ("score", "score")])
def test_a_counter_with_a_name_that_is_cut_is_still_one_counter(name, short):
    lines = [{"op": "var", "name": name, "value": 0}, when("up", "grab", {"act": "add", "var": name})]
    answer = check(*lines)
    assert [script(answer)[0]["name"], script(answer)[1]["do"][0]["var"]] == [short, short] and check(*answer["script"].split("\n"))["script"] == answer["script"]


@pytest.mark.parametrize("line, field", [
    ({"op": "say", "text": "a" * 319 + " bcd"}, "text"), ({"op": "narrate", "text": "a" * 299 + " bcd"}, "text"), ({"op": "var", "name": "x", "label": "a" * 19 + " bcd"}, "label"),
    ({"op": "var", "name": "a" * 19 + "_bcd", "show": True}, "label"), ({"op": "spawn", "asset": "x" * 40}, "id"),
])
def test_what_is_cut_short_is_not_cut_again(line, field):
    first = check(line)
    assert check(first["script"])["script"] == first["script"] and script(first)[0][field] == script(first)[0][field].strip()
    assert len(script(first)[0].get("id", "")) <= 40


# ---- over the wire

@pytest.fixture
def client(monkeypatch, nothing_paid):
    monkeypatch.setattr(config, "APP_TOKEN", "the-token")
    monkeypatch.setattr(main.state, "files", main.Files(CATALOG, *main._read()[1:]), raising=False)
    monkeypatch.setattr(main.state, "seen", main._fingerprint())
    return TestClient(app, raise_server_exceptions=False)


def post(client, body, headers=None):
    return client.post("/v1/agent/check", content=body if isinstance(body, (bytes, str)) else json.dumps(body), headers={"X-App-Token": "the-token", "X-Client-Capabilities": ALL, **(headers or {})})


def known(session: Session) -> str:
    """All there is to a session."""
    world = {key: value for key, value in vars(session.world).items() if key != "catalog"}
    return repr((world, {key: value for key, value in vars(session).items() if key not in ("world", "lock")}))


def test_nobody_is_the_wiser(client):
    """The whole of it with a session of the same name in the middle of a game: nothing of that is touched, nor any count of what may be asked for."""
    sessions = main.state.sessions
    session = sessions.create("somebody")
    sessions.create("another")
    try:
        checker = Checker(CATALOG, session.world, structures=True, wide=True, play=True)
        for raw in (spawn("tower"), {"op": "structure", "id": "home", "rooms": [{"id": "hall"}, {"id": "attic"}]}, {"op": "var", "name": "score"}, when("over", "becomes", test="score > 3")):
            assert checker.check(raw)
        session.history.append(("a tower", "There."))
        before, held, everything = known(session), dict(sessions._sessions), copy.deepcopy(CATALOG.data)
        lines = [{"op": "clear", "everything": True}, spawn("tower", "glorbnax", image="a face"), {**ROBOT, "refine": "a brass robot"}, {"op": "sky", "preset": "day", "image": "a red sky"},
                 {"op": "say", "text": "Hello."}, {"op": "narrate", "text": "Once."}, {"op": "speak", "id": "tower", "text": "Hi."}, when("over", "becomes", test="score > 900"), {"op": "saves", "act": "delete", "name": "x"}]
        answer = post(client, {"script": written(lines)}, {"X-Session-Id": "somebody"})
        assert answer.status_code == 200 and answer.headers["cache-control"] == "no-store" and "audio" not in answer.text and "image_url" not in answer.text
        assert answer.json() == json.loads(json.dumps(check(*lines)))
        assert known(session) == before and sessions._sessions == held and CATALOG.data == everything
    finally:
        for name in ("somebody", "another"):
            sessions._sessions.pop(name, None)


def test_only_whoever_has_the_token_is_answered(client):
    assert post(client, {"script": ""}, {"X-App-Token": "another"}).status_code == 401
    assert client.post("/v1/agent/check", content="{}").status_code == 401
    assert post(client, {"script": ""}).json()["lines"] == []
    where = client.get("/v1/agent/guide", headers={"X-App-Token": "the-token"}).json()["check"]
    assert client.post(where["url"], headers={"X-App-Token": "the-token"}, json={"script": "\n" * (where["most_lines"] - 1)}).status_code == 200


@pytest.mark.parametrize("body, status", [
    (b"", 400), (b"[]", 400), (b"{}", 400), (b"\xff\xfe\x00", 400), ('{"script":1}', 400), ('{"script":"","scene":[]}', 400), ("[" * 100_000, 400), ('{"script":"","x":' + "[" * 50_000 + "]" * 50_000 + "}", 400),
    ({"script": "\n" * proposed.MOST_LINES}, 413), ({"script": "x" * (proposed.LONGEST + 1)}, 413), ({"script": "\n".join(["x" * 19_000] * 11)}, 413),
    ({"script": "", "scene": '{"op":"fog"}\n' * 801}, 413), ({"script": "", "scene": "x" * 600_001}, 413), (b" " * (proposed.MOST_BYTES + 1), 413),
    ({"script": written(spawn(f"s{i}", f"glorb{i}nax") for i in range(proposed.MOST_STRANGE + 1))}, 413),
    ({"script": written([{"op": "modify", "id": "crate", "tint": "#FF0000"}] * 30), "scene": written([spawn("one", "crate", locked=True), *(spawn(f"c{i}", "crate") for i in range(150))])}, 413),
    ({"script": '{"op":"door","id":"x"}', "scene": '{"op":"structure","id":"home"}'}, 400),
    ({"script": '{"op":"spawn","room":"hall"}', "scene": '{"op":"structure","id":"home","entry":"hall","doors":[],"rooms":[{"id":"hall","size":[]}]}'}, 400),
])
def test_what_is_too_much_or_makes_no_sense_is_refused_in_words(client, body, status):
    answer = post(client, body)
    assert answer.status_code == status and answer.json()["message"] and len(answer.text) < 400
    assert "Traceback" not in answer.text and str(ROOT) not in answer.text


def test_it_does_not_look_for_ever_nor_at_everybody_at_once(monkeypatch):
    monkeypatch.setattr(proposed, "SECONDS", -1.0)
    with pytest.raises(proposed.Refused) as late:
        check(spawn("a"))
    assert late.value.status == 413
    go = threading.Event()
    monkeypatch.setattr(proposed, "answer", lambda *_: go.wait(10) and b"{}")

    async def many():
        asked = [asyncio.create_task(proposed.answered(CATALOG, ALL, b"")) for _ in range(proposed.MOST_WAITING + 1)]
        await asyncio.sleep(0.05)
        go.set()
        return await asyncio.gather(*asked, return_exceptions=True)
    *answered, refused = asyncio.run(many())
    assert answered == [b"{}"] * proposed.MOST_WAITING and refused.status == 503 and proposed._in_hand == set()
