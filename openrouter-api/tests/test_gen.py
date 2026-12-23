"""Pictures made on the spot, with the image API replaced: nothing here goes to the network."""

import asyncio
import base64
import io

import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import config, gen
from imagine.catalog import Catalog
from imagine.turn import Caps

from test_turn import run

client = TestClient(app)
JPEG = b"\xff\xd8 a picture"


class FakeAPI:
    """Stands where httpx.AsyncClient stands and remembers what it was asked."""

    def __init__(self, status=200, raw=b"raw"):
        self.status, self.raw, self.posts = status, raw, []

    def __call__(self, **kwargs):
        return self

    async def __aenter__(self):
        return self

    async def __aexit__(self, *args):
        return False

    async def post(self, url, headers, json):
        self.posts.append((url, headers, json))
        api = self

        class Response:
            status_code = api.status
            text = "no"

            def json(self):
                return {"data": [{"b64_json": base64.b64encode(api.raw).decode()}]}

        return Response()


@pytest.fixture
def api(monkeypatch, tmp_path):
    fake = FakeAPI()
    monkeypatch.setattr(gen.httpx, "AsyncClient", fake)
    monkeypatch.setattr(gen, "finish", lambda kind, raw: JPEG)
    monkeypatch.setattr(gen, "_jobs", {})
    monkeypatch.setattr(config, "IMAGES", True)
    monkeypatch.setattr(config, "OFFLINE", False)
    monkeypatch.setattr(config, "GEN_CACHE", str(tmp_path))
    return fake


def test_the_same_words_are_made_once_and_kept(api):
    async def go():
        key = gen.start("sky", "Snow  Peaks")
        assert gen.start("sky", "snow peaks") == key
        assert key.isalnum() and len(key) <= 40
        assert await gen.fetch(key) == JPEG
        gen._jobs.clear()
        assert await gen.fetch(key) == JPEG      # from the folder
        return key

    asyncio.run(go())
    assert len(api.posts) == 1
    url, _, body = api.posts[0]
    assert url.endswith("/images")
    assert body["aspect_ratio"] == "2:1" and "Snow  Peaks" in body["prompt"]


def test_a_picture_still_being_made_is_pending_and_a_failed_one_is_nothing(api):
    async def go():
        key = gen.start("picture", "a circus poster")
        assert await gen.fetch(key, wait=0) is gen.PENDING
        assert await gen.fetch(key) == JPEG
        api.status = 500
        assert await gen.fetch(gen.start("picture", "another")) is None
        assert await gen.fetch("nothing") is None

    asyncio.run(go())


def test_the_route_answers_202_then_the_picture_and_404(api, monkeypatch):
    answers = {"waiting": gen.PENDING, "done": JPEG, "gone": None}

    async def fetch(key, wait=25.0):
        return answers[key]

    monkeypatch.setattr(gen, "fetch", fetch)
    pending = client.get("/v1/gen/waiting")
    assert pending.status_code == 202 and pending.headers["Retry-After"] == "2"
    done = client.get("/v1/gen/done")
    assert done.content == JPEG and done.headers["content-type"] == "image/jpeg"
    assert client.get("/v1/gen/gone").status_code == 404
    assert client.get("/v1/gen/no.such").status_code == 404
    assert client.get("/v1/gen/" + "a" * 41).status_code == 404


SCENE = [[
    {"op": "sky", "preset": "dusk", "image": "snow peaks", "image_url": "http://evil.example/v1/gen/x"},
    {"op": "spawn", "asset": "cube", "at": [0, 0, 4], "image": "a poster"},
    {"op": "spawn", "asset": "cube", "at": [2, 0, 4], "image_url": "http://evil.example/x.jpg"},
]]


def test_a_headset_that_shows_pictures_is_told_where_they_are(api, monkeypatch):
    out, _, _ = run(monkeypatch, SCENE, capabilities="play-v1,gen-v1", base_url="https://ours.example")
    urls = [s["image_url"] for s in out if "image_url" in s]
    assert len(urls) == 2
    assert all(u.startswith("https://ours.example/v1/gen/") and u.rsplit("/", 1)[1].isalnum() for u in urls)


@pytest.mark.parametrize("capabilities, images", [("play-v1", True), ("play-v1,gen-v1", False), ("", True)])
def test_otherwise_no_address_is_sent_not_even_one_the_model_wrote(api, monkeypatch, capabilities, images):
    monkeypatch.setattr(config, "IMAGES", images)
    out, _, _ = run(monkeypatch, SCENE, capabilities=capabilities, base_url="https://ours.example")
    assert not any("image_url" in s for s in out)
    assert not api.posts


def test_pictures_are_off_unless_asked_for():
    if not config._env("IMAGINE_IMAGES"):
        assert not gen.enabled()
    assert Caps("play-v1,gen-v1").gen and not Caps("gen-v1").gen


def test_the_ends_of_a_panorama_meet():
    image_module = pytest.importorskip("PIL.Image")
    image = image_module.new("RGB", (400, 200), (255, 0, 0))
    image.paste((0, 0, 255), (0, 0, 200, 200))
    joined = gen.join_ends(image)
    assert all(abs(a - b) <= 2 for a, b in zip(joined.getpixel((399, 100)), joined.getpixel((0, 100))))


def test_finish_sizes_each_kind_for_a_headset():
    image_module = pytest.importorskip("PIL.Image")
    raw = io.BytesIO()
    image_module.new("RGB", (3000, 1500), (10, 200, 30)).save(raw, "PNG")
    for kind, most in (("sky", (2048, 1024)), ("picture", (1024, 1024)), ("concept", (512, 512))):
        made = image_module.open(io.BytesIO(gen.finish(kind, raw.getvalue())))
        assert made.format == "JPEG" and made.width <= most[0] and made.height <= most[1]


ROBOT = {"op": "make", "name": "tin_robot", "kind": "thing", "parts": [{"shape": "cube", "scale": [1, 1, 1]}]}


@pytest.mark.parametrize("statement", [
    {"op": "spawn", "asset": "pine_tree", "at": [0, 0, 6], "image": "a poster"},
    {"op": "scatter", "asset": "pine_tree", "count": 5, "image": "a poster"},
    {"op": "spawn", "asset": "tin_robot", "at": [0, 0, 6], "image": "a poster"},
], ids=["a tree", "a wood of them", "a thing just made"])
def test_no_picture_is_paid_for_that_the_headset_would_throw_away(api, monkeypatch, statement):
    out, _, _ = run(monkeypatch, [[ROBOT, statement]], capabilities="play-v1,gen-v1", base_url="https://ours.example")
    assert any(s["op"] == statement["op"] for s in out), "the thing itself is still there"
    assert not any("image_url" in s for s in out)
    assert not gen._jobs and not api.posts


def test_a_picture_on_a_plain_shape_and_the_sky_is_made_once(api, monkeypatch):
    lines = [
        {"op": "sky", "preset": "dusk", "image": "snow peaks"},
        {"op": "spawn", "asset": "cube", "at": [0, 0, 4], "image": "a poster"},
        {"op": "scatter", "asset": "cube", "count": 3, "image": "a poster"},
        # a name nobody has is stood in for by a cube, which takes the picture
        {"op": "spawn", "asset": "zzqx", "at": [3, 0, 4], "image": "a poster"},
    ]
    out, _, _ = run(monkeypatch, [lines, []], capabilities="play-v1,gen-v1", base_url="https://ours.example")
    urls = [s["image_url"] for s in out if "image_url" in s]
    assert len(urls) == 4 and len(set(urls)) == 2 and len(gen._jobs) == 2


def test_what_takes_a_picture_is_what_the_catalog_calls_a_plain_shape():
    catalog = Catalog.load(config.CATALOG_PATH)
    assert catalog.primitives and all(gen.takes_a_picture(catalog, p, False) for p in catalog.primitives)
    assert not gen.takes_a_picture(catalog, "pine_tree", False)
    assert not gen.takes_a_picture(catalog, "tin_robot", True)
