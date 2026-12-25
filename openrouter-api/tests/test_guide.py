"""The guide says what a player can be sent, and nothing else: whatever it promises, the checker and the headset keep."""

import itertools
import json
import re

import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import config, described, fields, gen, guide, language, main, policy, prefs, v3
from imagine.catalog import Catalog
from imagine.fields import ELSEWHERE, SAID, Fields, sample
from imagine.language import WorldState
from imagine.turn import Caps
from test_statements import LEAD, lines
from workflow_paths import ROOT

CATALOG = Catalog.load(config.CATALOG_PATH)
ALL, ROOMS, OLDEST = ",".join(Caps.KNOWN), "structures-v1,structures-v2", ""
PLAYERS = [ALL, ALL.replace(",gen-v1", ""), "structures-v2,play-v1", "play-v1", ROOMS, "structures-v1", OLDEST]
SCRIPTS = ROOT / "client/Assets/ImagineVR/Scripts"
_made = {}


def told(header):
    """The guide for that player, made once for all of these tests."""
    if header not in _made:
        _made[header] = guide.build(CATALOG, header)
    return _made[header]


def each_field(what, path=""):
    """Every field in it with its path, those inside others too."""
    for name, field in what.get("fields", {}).items():
        yield f"{path}.{name}", field
        for inner in (field, field.get("items", {}), *field.get("anyOf", [])):
            yield from each_field(inner, f"{path}.{name}")


def of_all(guided):
    for kind in ("operations", "actions"):
        for name, what in guided[kind].items():
            yield from each_field(what, name if kind == "operations" else f"do.{name}")


# ---- nothing is missing

def test_every_field_was_understood_and_has_words_and_no_words_are_left_over():
    asked = Fields(Caps(ALL), CATALOG)
    assert ({op: asked.of(op) for op in SAID}, asked.acts()) == guide._found(CATALOG, Caps(ALL).names, True)[:2] and asked.unknown == []
    assert SAID.keys() == described.OPERATIONS.keys() == guide.EXAMPLES.keys() == language.OPS | set(v3.OPS)
    assert {described.key_of(path) for path, _ in of_all(told(ALL))} == described.FIELDS.keys()


def test_whatever_the_checker_looks_for_is_told_of_or_is_another_word_for_what_is(monkeypatch):
    left, whole_object = {}, Fields._object

    def watched(self, whole, into, said, where):
        out = whole_object(self, whole, into, said, where)
        for also in ({}, *said[1:]):
            base = {**said[0], **also}
            for key in set(self._sought(whole, into, base)) - out["fields"].keys() - {"op", "act"}:
                left[f"{where}.{key}"] = left.get(f"{where}.{key}") or any(means(self, whole, into, base, key, where, name, field) for name, field in out["fields"].items())
        return out

    def means(self, whole, into, base, key, where, name, field):
        """Whether what is said under that key comes to what it does under the name of the field, and to something."""
        def made(more):
            raw = self._put(whole, into, {**{k: v for k, v in base.items() if k != name}, **more})
            return {k: v for k, v in (self.checkers["normal"].repair(raw) or {}).items() if k != "id" or "id" in raw}
        values = [value for _, value in ELSEWHERE.get(f"{where}.{name}", ())] or field.get("enum") or [sample(field)]
        return any(made({name: value}) == made({key: value}) != made({}) for value in values[:3])

    monkeypatch.setattr(Fields, "_object", watched)
    asked = Fields(Caps(ALL), CATALOG)
    for op in SAID:
        asked.of(op)
    asked.acts()
    # `t` is read of every statement, and kept only where a change can take its time; the others are what else an id is called
    assert {path for path, known in left.items() if not known and not path.endswith(".t")} == {"modify.target", "speak.who", "speak.npc", "stage.name"}
    assert sum(left.values()) > 100         # the spellings there are, so it was looked for


@pytest.mark.parametrize("where, of_a_player", [(where, ALL) for where in ELSEWHERE] + [("structure.entry", "structures-v1"), ("structure.enter", "structures-v1")])
def test_what_the_checker_answers_elsewhere_is_what_it_is_said_to_be(where, of_a_player):
    op, *inside = where.split(".")
    paths = dict(of_all(told(of_a_player)))
    assert where in paths or op == "do" and any(path.startswith("do.") and path.endswith("." + inside[-1]) for path in paths)


# ---- what is told is so

def test_the_numbers_are_the_checkers_own():
    at = dict(of_all(told(ALL)))
    reach = {size: v3.REACH[size] + 100 for size in v3.REACH}
    assert at["spawn.at"]["items"] == {"type": "number", "minimum": -reach["normal"], "maximum": reach["normal"], "maximum_on": reach}
    assert (at["spawn.at"]["unit"], at["spawn.at"]["minItems"], at["spawn.at"]["maxItems"]) == ("m", 3, 3)
    assert at["make.parts"]["maxItems"] == v3.MAX_PARTS and dict(of_all(told(ROOMS)))["make.parts"]["maxItems"] == language.MAX_PARTS
    assert at["structure.rooms.size"]["items"]["maximum"] == 30 and at["structure.rooms"]["maxItems"] == 8
    assert at["when.do"] == {"about": described.FIELDS["do"][1], "type": "array", "items": {"see": "actions"}, "maxItems": 12}
    assert at["spawn.speed"]["maximum"] == 40 and at["spawn.speed"]["with"].keys() == {"path"}
    assert [(other["with"], other["maximum"]) for other in at["spawn.speed"]["otherwise"]] == [({"behavior": "chase"}, 6)]
    assert set(at["spawn.behavior"]["enum"]) == set(v3.BEHAVIORS)
    needed = {op: (what.get("required"), what.get("one_of")) for op, what in told(ALL)["operations"].items()}
    assert (needed["when"], needed["stage"], needed["sfx"], needed["sky"]) == ((["do"], ["event", "test"]), (None, ["id", "go"]), (["layers", "name"], None), (None, None))
    assert needed["modify"][0] == ["id"] and {"tint", "health", "move"} <= set(needed["modify"][1])


@pytest.mark.parametrize("header", [ALL, ROOMS, OLDEST])
def test_the_checker_takes_the_most_and_the_least_and_every_word_of_each_plain_field(header):
    """Asked again from outside, of statements put together from the guide alone."""
    caps, seen = Caps(header), 0
    for op, what in told(header)["operations"].items():
        *before, last = what["example"]
        checker = caps.checker(caps.library(CATALOG), WorldState(CATALOG))
        for stmt in before:
            checker.check(stmt)
        for name, field in what["fields"].items():
            if "with" in field or "unavailable" in field or f"{op}.{name}" in ELSEWHERE or (op, name) == ("prefs", "act"):       # (`change` is nothing without what to)
                continue
            asked = {key: value for key, value in last.items() if key != "at" or name not in ("place", "distance", "height")}
            for value in field.get("enum", []) + [field[end] for end in ("minimum", "maximum") if end in field]:
                made = checker.repair({**asked, name: value})
                assert made is not None and (made.get(name) == value or made.get(name) is None and value == field.get("default", value)), (op, name, value, made)
                seen += 1
    assert seen > 60


@pytest.mark.parametrize("header", PLAYERS)
def test_every_example_is_played_as_it_is_written(header):
    caps = Caps(header)
    for op in filter(caps.plays, SAID):
        checker = caps.checker(caps.library(CATALOG), WorldState(CATALOG))
        for stmt in guide.example(op):
            made = checker.check(stmt)
            if stmt["op"] == "structure":       # which is worked out: where each room is, and how high
                assert [(room["id"], room["size"][0], room["size"][-1]) for room in made["rooms"]] == [(room["id"], *room["size"]) for room in stmt["rooms"]]
                made = {**made, "rooms": stmt["rooms"]}
            assert made is not None and {key: made.get(key) for key in stmt} == stmt, (op, made)
            assert checker.problem is None and checker.remark is None
        assert made["op"] == op
        if header in (ALL, ROOMS, OLDEST):
            assert told(header)["operations"][op]["example"][-1] == stmt and stmt.keys() - {"op"} <= told(header)["operations"][op]["fields"].keys()


# ---- and only what that player plays

def test_what_is_advertised_is_what_is_sent_whatever_the_player_can_do(monkeypatch):
    monkeypatch.setattr(prefs, "asks", lambda text: True)
    monkeypatch.setattr(prefs, "meant", lambda stmt, text: {"act": "add", "text": "no spiders"})
    matter = [name for name in Caps.KNOWN if name not in ("ready-v1", "locks-v1", "gen-v1")]
    for these in itertools.chain.from_iterable(itertools.combinations(matter, n) for n in range(len(matter) + 1)):
        caps = Caps(",".join(these))
        for op in SAID:
            of = lines(capabilities=",".join(these), depth=0)
            of.checker = caps.checker(caps.library(CATALOG), of.session.world)
            *before, last = guide.example(op)
            for stmt in before:
                of.play(stmt, False, LEAD)
            sent = [stmt for stmt in of.play(last, False, LEAD) if stmt["op"] not in ("status", "note")]
            assert caps.plays(op) == (bool(sent) and sent[0]["op"] == op), (op, these, sent)


def test_an_older_player_is_told_of_nothing_it_would_not_know():
    for header in (ROOMS, OLDEST):
        guided = told(header)
        assert guided["operations"].keys() <= language.OPS and guided["actions"].keys() == set(v3.LEGACY_ACTIONS)
        assert guided["events"].keys() == set(language.EVENTS)
        assert set(guided["operations"]["spawn"]["fields"]["behavior"]["enum"]) == set(language.BEHAVIORS)
        assert not {"health", "light", "image", "persona", "on"} & guided["operations"]["spawn"]["fields"].keys()
        assert guided["assets"]["count"] == len(CATALOG.before(3).ids("asset")) < told(ALL)["assets"]["count"]
        assert guided["pictures"] == "player_cannot_show" and "reach_m" not in guided["limits"]
        assert '"needs"' not in json.dumps({key: guided[key] for key in ("operations", "actions", "events")})
    assert {"structure", "door"} <= told(ROOMS)["operations"].keys() and not {"structure", "door"} & told(OLDEST)["operations"].keys()
    assert "room" in told(ROOMS)["operations"]["spawn"]["fields"] and "room" not in told(OLDEST)["operations"]["spawn"]["fields"]


def test_an_answer_for_nobody_says_what_everything_needs():
    whole, newest = told(None), told(ALL)
    assert (whole["negotiated"], newest["negotiated"]) == (False, True) and whole["operations"].keys() == newest["operations"].keys()
    assert whole["about"] != newest["about"] and '"needs"' not in json.dumps(newest["operations"])
    needs = {op: what.get("needs", []) for op, what in whole["operations"].items()}
    assert (needs["road"], needs["arrange"], needs["structure"], needs["spawn"]) == (["play-v1"], ["play-v1", "edits-v1"], ["structures-v1"], [])
    at = {path: field.get("needs", []) for path, field in of_all(whole)}
    assert (at["spawn.health"], at["spawn.image"], at["spawn.on"], at["spawn.solid"]) == (["play-v1"], ["play-v1", "gen-v1"], ["play-v1", "edits-v1"], [])
    assert at["road.width"] == [] and at["when.event"] == [] and whole["actions"]["set"]["needs"] == whole["events"]["die"]["needs"] == ["play-v1"]
    # and it is so: without what it needs, an operation or a field is not told of, and with it, it is
    for name, lacking in (("play-v1", told(ROOMS)), ("edits-v1", told(ALL.replace("edits-v1,", "")))):
        assert {op for op, wants in needs.items() if name in wants} == whole["operations"].keys() - lacking["operations"].keys()
        there = dict(of_all(lacking))
        assert [path for path, wants in at.items() if path.split(".")[0] != "do" and path.split(".")[0] in lacking["operations"] and (name in wants) == (path in there)] == []


@pytest.mark.parametrize("player, server, state", [(True, True, "available"), (True, False, "generation_off"), (False, True, "player_cannot_show"), (False, False, "player_cannot_show")])
def test_no_pictures_made_and_none_to_be_shown_are_two_answers(monkeypatch, player, server, state):
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "IMAGES", server)
    guided = guide.build(CATALOG, ALL if player else ROOMS)
    images = [guided["operations"][op]["fields"].get("image") for op in ("sky", "spawn", "scatter")]
    assert guided["pictures"] == state and guided["server"]["pictures"] == server == gen.enabled()
    assert [image is not None for image in images] == [player] * 3
    assert {image.get("unavailable") for image in images if image} == ({None if server else "generation_off"} if player else set())


def test_without_a_model_there_is_nobody_to_refine_what_is_made(monkeypatch):
    for offline in (True, False):
        monkeypatch.setattr(config, "OFFLINE", offline)
        guided = guide.build(CATALOG, ALL)
        assert guided["server"]["model"] == ("offline" if offline else "connected")
        assert guided["operations"]["make"]["fields"]["refine"].get("unavailable") == ("model_offline" if offline else None)


def test_what_is_the_players_own_to_ask_for_is_said_to_be():
    operations = told(ALL)["operations"]
    assert {op for op, what in operations.items() if not what["for_agents"]} == policy.FORBIDDEN["agent"] == {"saves", "prefs"}


# ---- and what the headset does with it

def cases(script: str, start: str, end: str) -> set[str]:
    """The words a `switch` in that stretch of a script knows, those directly in it alone."""
    text = (SCRIPTS / script).read_text(encoding="utf-8").split(start, 1)[1].split(end, 1)[0]
    found = [(len(line) - len(line.lstrip()), re.findall(r'case "(\w+)":', line)) for line in text.splitlines() if line.lstrip().startswith('case "')]
    return {word for indent, words in found if indent == found[0][0] for word in words}


def test_the_headset_has_somewhere_to_send_every_operation_that_is_advertised():
    statement = (SCRIPTS / "Core/Statement.cs").read_text(encoding="utf-8")
    stream, world = (set(re.findall(r'"(\w+)"', statement.split(f"HashSet<string> {name} =", 1)[1].split("};", 1)[0])) for name in ("StreamOps", "WorldOps"))
    conductor = (SCRIPTS / "App/Conductor.cs").read_text(encoding="utf-8")
    apart = set(re.findall(r's\.Op == "(\w+)"', conductor)) | set(re.findall(r'case "(\w+)":', conductor))
    dispatched = cases("World/World.cs", "void ApplyOne(Statement s)", "void Make(Statement s)") | apart & (stream | world)
    advertised = told(ALL)["operations"].keys()
    assert advertised <= stream | world
    assert advertised - dispatched == {"style"}         # kept in the headset's ledger for whoever builds next: there is nothing to do with it
    assert world - advertised == {"history"}            # the server's own, for undo


def test_the_headset_does_every_action_that_is_advertised():
    text = (SCRIPTS / "World/Rules.cs").read_text(encoding="utf-8")
    start = next(line for line in text.splitlines() if line.strip().startswith("void Act("))
    assert cases("World/Rules.cs", start, "\n        }\n") == told(ALL)["actions"].keys()


def test_a_player_can_say_all_that_the_server_knows_of():
    client = (SCRIPTS / "Net/TurnClient.cs").read_text(encoding="utf-8")
    # goal-v1 is last until the headset shows the mark (#262): the app that does says it, and this line then asks for all of them again
    assert re.search(r'Capabilities => [^"]*"([^"]+)"', client)[1] in (ALL, ALL.removesuffix(",goal-v1"))


# ---- over the wire

@pytest.fixture
def client(monkeypatch, nothing_paid):
    monkeypatch.setattr(config, "APP_TOKEN", "the-token")
    monkeypatch.setattr(guide, "_kept", {})
    monkeypatch.setattr(main.state, "files", main.Files(CATALOG, *main._read()[1:]), raising=False)
    monkeypatch.setattr(main.state, "seen", main._fingerprint())
    return TestClient(app)


def get(client, capabilities=None, **headers):
    return client.get("/v1/agent/guide", headers={"X-App-Token": "the-token", **({} if capabilities is None else {"X-Client-Capabilities": capabilities}), **headers})


def test_it_is_for_whoever_has_the_token_and_tells_no_secret(client, monkeypatch):
    monkeypatch.setattr(config, "OPENROUTER_API_KEY", "sk-secret")
    assert client.get("/v1/agent/guide").status_code == client.get("/v1/agent/guide", headers={"X-App-Token": "no"}).status_code == 401
    answer = get(client, ROOMS)
    assert answer.status_code == 200 and answer.json() == json.loads(json.dumps(told(ROOMS) | {"server": answer.json()["server"]}))
    assert not [secret for secret in ("the-token", "sk-secret", str(ROOT), config.MODEL) if secret in answer.text]


def test_no_word_of_a_player_is_not_a_player_that_can_do_nothing(client):
    nobody, oldest = get(client).json(), get(client, "").json()
    assert (nobody["negotiated"], oldest["negotiated"]) == (False, True) and len(nobody["operations"]) > len(oldest["operations"])
    assert get(client, "future-v9, structures-v1").json()["capabilities"] == ["structures-v1"]


def test_it_is_made_once_and_asks_and_changes_nothing(client, monkeypatch):
    before = dict(main.state.sessions._sessions)
    first = get(client, OLDEST)
    monkeypatch.setattr(guide, "build", None)
    again = get(client, "made-up-v1")
    assert (again.status_code, again.content, again.headers["etag"]) == (200, first.content, first.headers["etag"])
    assert main.state.sessions._sessions == before


def test_who_has_it_already_is_not_sent_it_again_until_something_in_it_is_new(client, monkeypatch):
    tag = get(client, OLDEST).headers["etag"]
    same = get(client, OLDEST, **{"If-None-Match": f'"other", W/{tag}'})
    assert (same.status_code, same.content, same.headers["etag"]) == (304, b"", tag) and "X-Client-Capabilities" in same.headers["vary"]
    assert get(client, "structures-v1", **{"If-None-Match": tag}).status_code == 200
    # the library, the language and what the server can do
    files = main.state.files
    newer = Catalog({**files.catalog.data, "catalog_version": "9.9.9"})
    monkeypatch.setattr(main.state, "files", main.Files(newer, files.prompts, files.playbook))
    changed = get(client, OLDEST, **{"If-None-Match": tag})
    assert changed.status_code == 200 and changed.json()["catalog_version"] == "9.9.9" and changed.headers["etag"] != tag
    assert [key[0] for key in guide._kept] == [newer]       # and what was made for the last one is not kept for ever
    monkeypatch.setattr(guide, "LANGUAGE_VERSION", 4)
    monkeypatch.setattr(guide, "_kept", {})                 # a new language is a new server
    assert get(client, OLDEST).headers["etag"] not in (tag, changed.headers["etag"])
    monkeypatch.setattr(config, "OFFLINE", not config.OFFLINE)
    assert get(client, OLDEST, **{"If-None-Match": tag}).json()["server"]["model"] == ("offline" if config.OFFLINE else "connected")


def test_only_so_many_are_kept(client, monkeypatch):
    monkeypatch.setattr(guide, "build", lambda catalog, header: {"for": header})
    for these in itertools.combinations(Caps.KNOWN, 2):
        assert get(client, ",".join(these)).status_code == 200
    assert len(guide._kept) == guide.MOST_KEPT < len(list(itertools.combinations(Caps.KNOWN, 2)))
