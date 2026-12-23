"""A server that has lost a session says so before it runs a turn about the place that session was in (#85)."""

import asyncio
import json
from types import SimpleNamespace

import pytest
from fastapi.testclient import TestClient

from imagine import config, llm, main, session as sessions, stt, tts
from imagine.session import SessionStore

HEADSET = {"X-App-Token": "t", "X-Session-Id": "town", "X-Client-Capabilities": "structures-v2,play-v1"}
STANDS = {**HEADSET, "X-Session-Expected": "yes"}
# what the headset has written down of the place, a thing of the user's own doing (the red) included
LEDGER = [{"op": "sky", "preset": "clear_noon"}, {"op": "var", "name": "gems", "value": 7},
          {"op": "spawn", "id": "bell_tower", "asset": "tower", "at": [0, 0, 12]}, {"op": "modify", "id": "bell_tower", "tint": "#FF0000"}]


@pytest.fixture
def server(monkeypatch):
    """A server with nothing in its memory, a clock that is moved by hand and a model that writes what it is told to."""
    clock, asked, writes = [1000.0], [], [{"op": "say", "text": "Done."}]

    async def model(_system, content, _model=None):
        asked.append(content)
        for stmt in writes:
            yield json.dumps(stmt)

    monkeypatch.setattr(config, "APP_TOKEN", "t")
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "DEPTH", 0)
    monkeypatch.setattr(llm, "stream_lines", model)
    monkeypatch.setattr(sessions, "time", SimpleNamespace(monotonic=lambda: clock[0]))
    monkeypatch.setattr(main.state, "sessions", SessionStore())
    main.load_files()

    def restart():
        main.state.sessions = SessionStore()

    def idle():
        clock[0] += config.SESSION_IDLE_SECONDS + 1

    client = TestClient(main.app)

    def say(text, headers=HEADSET):
        return client.post("/v1/turn", headers=headers, json={"text": text})

    def told(lines=LEDGER, as_session="town"):
        return client.post("/v1/session/restore", headers={**HEADSET, "X-Session-Id": as_session}, content="\n".join(map(json.dumps, lines)))

    return SimpleNamespace(client=client, asked=asked, writes=writes, restart=restart, idle=idle, say=say, told=told)


def build(server):
    server.writes[:] = LEDGER + [{"op": "say", "text": "A town."}]
    assert server.say("a town with a bell tower").status_code == 200
    server.writes[:] = [{"op": "modify", "id": "bell_tower", "tint": "#00FF00"}, {"op": "say", "text": "Green."}]
    server.asked.clear()


@pytest.mark.parametrize("lost", ["restart", "idle"])
def test_a_turn_about_a_place_that_is_forgotten_is_not_run_until_it_is_known_again(server, lost):
    build(server)
    getattr(server, lost)()
    refused = server.say("paint the tower green", STANDS)
    assert refused.status_code == 409 and refused.json()["message"]
    assert not server.asked, "a model was asked about a place nobody has told it of"
    assert not len(main.state.sessions), "being asked is not the same as knowing"
    assert server.say("paint the tower green", STANDS).status_code == 409, "however often it is asked"

    assert server.told(as_session="again").status_code == 204
    reply = server.say("paint the tower green", {**STANDS, "X-Session-Id": "again"})
    assert reply.status_code == 200 and len(server.asked) == 1
    assert '"id":"bell_tower"' in server.asked[0] and "#FF0000" in server.asked[0] and '"value":7' in server.asked[0]
    assert "RECENT CONVERSATION" not in server.asked[0], "what was said before is lost with the session"
    assert reply.text.count('"op":"modify"') == 1
    assert main.state.sessions.get("again").world.things["bell_tower"]["tint"] == "#00FF00"


def test_a_place_that_is_known_is_asked_about_as_ever(server):
    build(server)
    assert server.say("paint the tower green", STANDS).status_code == 200
    assert "RECENT CONVERSATION" in server.asked[0] and "bell_tower" in server.asked[0]


@pytest.mark.parametrize("lost", ["restart", "idle"])
def test_an_older_headset_is_served_as_it_was(server, lost):
    build(server)
    getattr(server, lost)()
    assert server.say("paint the tower green").status_code == 200
    assert "(empty: the dark room)" in server.asked[0]


def test_a_new_place_and_one_that_was_started_over_are_nothing_to_restore(server):
    assert server.say("a beach").status_code == 200 and "(empty: the dark room)" in server.asked[0]
    build(server)
    assert server.client.post("/v1/session/reset", headers=HEADSET).status_code == 204
    assert server.say("a beach").status_code == 200
    assert "bell_tower" not in server.asked[-1]
    # the place it had is known to be empty, which is not the same as not being known
    assert server.say("add a palm", STANDS).status_code == 200


def test_a_voice_asked_for_after_a_restart_does_not_make_the_place_known(server, monkeypatch):
    """A rule speaks whenever it likes, and may be the first thing a server hears of once it is up again."""
    monkeypatch.setattr(tts, "enabled", lambda: True)
    monkeypatch.setattr(tts, "start", lambda _line, _voice, admit: "clip" if admit() else None)
    build(server)
    server.restart()
    speak = lambda: server.client.post("/v1/speak", headers=HEADSET, json={"text": "Halt!"})      # noqa: E731
    assert speak().json()["audio"].endswith("clip")
    assert server.say("paint the tower green", STANDS).status_code == 409
    said = [speak().status_code for _ in range(config.TURNS_PER_MINUTE)]
    assert said[-1] == 429 and set(said[:-1]) == {200}, "and is still limited"


def test_a_recording_is_not_listened_to_for_nothing(server, monkeypatch):
    heard = []

    async def listen(audio, _hint="", _replying=False):
        heard.append(audio)
        return "paint the tower green"

    monkeypatch.setattr(stt, "wav_seconds", lambda _: 2.0)
    monkeypatch.setattr(stt, "transcribe", listen)
    main.reset_stt_slots()

    def speak(name):
        return server.client.post("/v1/turn", headers={**STANDS, "X-Session-Id": name, "Content-Type": "audio/wav"}, content=b"RIFF")

    assert speak("town").status_code == 409 and not heard
    server.told(as_session="again")
    assert speak("again").status_code == 200 and heard == [b"RIFF"]


def test_a_restore_that_is_cut_off_leaves_the_place_unknown(server):
    """Half a place taken for the whole one would be asked about as if it were all there is."""
    parts = [{"type": "http.request", "body": json.dumps(LEDGER[0]).encode() + b"\n", "more_body": True}, {"type": "http.disconnect"}]
    scope = {"type": "http", "asgi": {"version": "3.0"}, "http_version": "1.1", "method": "POST", "path": "/v1/session/restore",
             "raw_path": b"/v1/session/restore", "query_string": b"", "scheme": "http", "root_path": "", "client": ("127.0.0.1", 1), "server": ("127.0.0.1", 80),
             "headers": [(k.lower().encode(), v.encode()) for k, v in HEADSET.items()]}

    async def receive():
        return parts.pop(0) if parts else {"type": "http.disconnect"}

    async def send(_message):
        pass

    try:
        asyncio.run(main.app(scope, receive, send))
    except Exception:  # noqa: BLE001 - whatever comes of it, nobody is there to be told
        pass
    assert not len(main.state.sessions)
    assert server.say("paint the tower green", STANDS).status_code == 409
    assert server.told().status_code == 204
    assert server.told().status_code == 204, "told twice is told once"
    assert server.say("paint the tower green", STANDS).status_code == 200
    assert server.asked[0].count('"op":"spawn"') == 1


class Counting(dict):
    """A map that counts what is taken from it: every entry walked over, and every one asked for by name."""

    walked = looked = 0

    def _walk(self, what):
        for item in what:
            self.walked += 1
            yield item

    def __iter__(self):
        return self._walk(super().__iter__())

    def keys(self):
        return self._walk(super().keys())

    def values(self):
        return self._walk(super().values())

    def items(self):
        return self._walk(super().items())

    def get(self, key, default=None):
        self.looked += 1
        return super().get(key, default)


@pytest.fixture
def crowd(monkeypatch):
    """Ten thousand sessions, a clock that is moved by hand, and a store that has had its look over them."""
    clock = [1000.0]
    monkeypatch.setattr(sessions, "time", SimpleNamespace(monotonic=lambda: clock[0]))
    store = SessionStore()
    held = store._sessions = Counting()
    for n in range(10_000):
        store.get(f"s{n}")
    held.walked = held.looked = 0

    def later(seconds):
        clock[0] += seconds

    return SimpleNamespace(store=store, held=held, later=later)


def test_asking_for_a_session_does_not_look_over_all_of_them(crowd):
    for _ in range(100):
        assert crowd.store.find("s5") is not None
        assert crowd.store.get("s5") is not None
        assert crowd.store.find("nobody") is None
    assert crowd.held.walked == 0

    crowd.held.looked = 0
    made = crowd.store.get("new")
    assert crowd.held.looked == 1 and crowd.held.walked == 0 and crowd.store.find("new") is made


def test_however_much_it_is_asked_all_are_looked_over_only_now_and_then(crowd):
    for _ in range(600):
        crowd.later(1)
        crowd.store.find("s5")
    assert crowd.held.walked <= 10_000 * (600 / config.SESSION_SWEEP_SECONDS)


def test_an_idle_session_is_gone_when_asked_for_though_it_has_not_been_cleared_away(crowd):
    store = crowd.store
    crowd.later(config.SESSION_IDLE_SECONDS - 1)
    assert store.find("s2") is not None       # refreshed; and this is when all are looked over
    crowd.later(2)                            # the others are past keeping, between one look and the next
    held = crowd.held.walked

    async def with_a_turn_in_hand():
        async with store._sessions["s1"].lock:
            assert store.find("s0") is None
            assert store.find("s1") is not None
            assert store.get("s3").world.things == {} and len(store) == 9999
            assert crowd.held.walked == held, "and none of that needed a look over them all"

            crowd.later(config.SESSION_SWEEP_SECONDS)
            assert store.find("s2") is not None
            assert set(dict.keys(crowd.held)) == {"s1", "s2", "s3"}, "the rest are cleared away"

    asyncio.run(with_a_turn_in_hand())


def test_a_reset_does_not_bring_back_a_session_that_is_past_keeping(crowd):
    crowd.later(config.SESSION_IDLE_SECONDS - 0.5)
    crowd.store.find("s2")      # all are looked over now, while s9 is still in time
    crowd.later(1)
    asyncio.run(crowd.store.reset("s9"))
    assert crowd.store.find("s9") is None
