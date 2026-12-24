"""A name is looked up as a statement's would be, and what is only like it is never given for it."""

import json

import pytest
from fastapi.testclient import TestClient

from app.main import app
from imagine import assets, config, main
from imagine.catalog import Catalog
from imagine.fix import name_of
from imagine.language import WorldState
from imagine.turn import Caps

CATALOG = Catalog.load(config.CATALOG_PATH)
ALL, OLD = ",".join(Caps.KNOWN), "structures-v1,structures-v2"
ENTRIES = {entry["id"]: entry for entry in CATALOG.data["assets"]}
NEW = [name for name, entry in ENTRIES.items() if entry.get("since", 0) >= 3]


def search(asked="", header=ALL, catalog=CATALOG, **more):
    return assets.search(catalog, header, asked, **more)


def pages(asked="", header=ALL, catalog=CATALOG, **more):
    """All there is of it, page by page."""
    found, page = [], ""
    while page is not None:
        answer = search(asked, header, catalog, page=page, **more)
        found.append([asset["id"] for asset in answer["suggestions" if asked else "assets"]])
        page = answer["next"]
    return found


# ---- what a name means

@pytest.mark.parametrize("header", [ALL, OLD, ""])
def test_every_name_in_the_library_means_what_it_does_in_a_statement(header):
    caps, mine = assets._player(CATALOG, header)
    names = [name for entry in ENTRIES.values() for name in (entry["id"], *entry.get("aliases", []))] + CATALOG.primitives
    for name in names:
        assert assets._exact(mine, name_of(name))[0] == caps.checker(mine, WorldState(mine)).asset(name, strict=True), name
    for name in names[::60] + ["club", "Pine Tree", "mars", "rowboat"]:
        exact = search(name, header)["exact"]
        assert (exact and exact["id"]) == caps.checker(mine, WorldState(mine)).asset(name, strict=True)


def test_an_alias_finds_its_asset_with_all_that_is_known_of_it():
    found = search("Hand Torch")
    assert found["exact"] == {
        "id": "flashlight", "match": "alias", "about": ENTRIES["flashlight"]["desc"], "category": "tools", "aliases": ["torch", "hand torch"], "tags": ENTRIES["flashlight"]["tags"],
        "size_m": {"height": 0.2, "width": None, "depth": None}, "plain_shape": False,
        "does": {"held": True, "loose": True, "action": "light", "effect": None, "use": ENTRIES["flashlight"]["use"], "light": True, "boarded": False, "shows_picture": False}}
    assert "why" not in found and "flashlight" not in sum(pages("hand torch"), [])
    does = {name: assets.lookup(CATALOG, ALL, name)["exact"]["does"] for name in ("car", "horse", "street_lamp", "hot_air_balloon", "cube", "frag_grenade")}
    assert [does[name]["boarded"] for name in ("car", "horse", "street_lamp", "hot_air_balloon")] == [True, True, False, None]
    assert does["street_lamp"]["light"] is None and does["cube"]["shows_picture"] and does["frag_grenade"]["effect"] == "explosion"
    assert not assets.lookup(CATALOG, ALL.replace(",gen-v1", ""), "cube")["exact"]["does"]["shows_picture"]


def test_a_name_that_several_have_means_none_of_them():
    found = search("club")
    assert (found["exact"], found["why"]) == (None, "several")
    assert [(asset["id"], asset["match"]) for asset in found["suggestions"]][:2] == [("golf_club", "shared_alias"), ("baseball_bat", "shared_alias")]
    assert [asset["match"] for asset in found["suggestions"]][2:] == ["words"] * (found["total"] - 2)


def test_what_there_is_not_is_not_found_and_what_is_like_it_says_that_it_is_only_that():
    nothing = search("glorbnax")
    assert (nothing["exact"], nothing["why"], nothing["total"], nothing["suggestions"], nothing["next"]) == (None, "unknown", 0, [], None)
    lamp = search("desk lamp")
    assert (lamp["exact"], lamp["why"]) == (None, "unknown") and {"floor_lamp": "kind", "table": "words"}.items() <= {asset["id"]: asset["match"] for asset in lamp["suggestions"]}.items()
    assert [(asset["id"], asset["match"]) for asset in search("flashligt")["suggestions"]] == [("flashlight", "spelling")] and search("flashligt")["exact"] is None
    assert [asset["id"] for asset in search("mars")["suggestions"]] == ["planet"]       # and not the horse, that is a mare


@pytest.mark.parametrize("asked, first", [("pine trees", "pine_tree"), ("bookshelves", "bookshelf"), ("factories", "factory"), ("a well", "well"), ("the picnic tables", "picnic_table"), ("torches", "torch")])
def test_more_than_one_of_a_thing_is_that_thing_first(asked, first):
    found = search(asked)
    assert found["exact"] is None and (found["suggestions"][0]["id"], found["suggestions"][0]["match"]) == (first, "plural")


def test_an_id_is_looked_up_to_the_letter():
    assert assets.lookup(CATALOG, ALL, "well")["exact"]["id"] == "well"
    for asked, why in (("wells", {"why": "unknown"}), ("Well", {"why": "alias", "of": "well"}), ("automobile", {"why": "alias", "of": "car"}), ("club", {"why": "several"}), ("", {"why": "unknown"})):
        found = assets.lookup(CATALOG, ALL, asked)
        assert found["exact"] is None and {key: found[key] for key in ("why", "of") if key in found} == why


# ---- what the catalog does not tell

def test_what_is_not_known_is_said_to_be_and_not_guessed():
    bare = Catalog({**CATALOG.data, "assets": [{"id": "thing"}, {"id": "odd", "size_m": "tall", "category": "props"}]})
    thing, odd, cube = (assets.lookup(bare, ALL, name)["exact"] for name in ("thing", "odd", "cube"))
    for asset in (thing, odd, cube):
        assert asset["size_m"] == {"height": None, "width": None, "depth": None}
    assert (thing["about"], thing["category"], thing["aliases"], thing["does"]["boarded"], thing["does"]["light"], thing["does"]["use"]) == (None, None, [], None, None, None)
    assert cube["plain_shape"] and not odd["plain_shape"]
    known = search(limit="50")["assets"]
    assert [asset["size_m"]["height"] for asset in known] == [ENTRIES[asset["id"]]["size_m"] for asset in known]


# ---- for an older player

def test_an_older_player_is_not_offered_what_it_has_no_recipe_for():
    assert len(NEW) > 50
    offered = set(sum(pages(header=OLD, limit="50"), []))
    assert offered == set(CATALOG.before(3).ids("asset")) and not offered & set(NEW)
    for name in NEW[::7]:
        assert name not in sum(pages(name, OLD), []) and search(name, ALL)["exact"]["id"] == name
        found = assets.lookup(CATALOG, OLD, name)
        assert found["exact"] is None and ((found["why"], found.get("needs")) == ("not_for_this_player", ["play-v1"]) or found["why"] in ("alias", "several"))
    assert search("mars", ALL)["exact"]["id"] == "red_planet" and search("mars", OLD)["exact"]["id"] == "planet"


def test_without_word_of_a_player_it_says_what_each_needs():
    found = [asset for name in (*NEW[:9], "car") for asset in [assets.lookup(CATALOG, None, name)["exact"]]]
    assert [asset.get("needs") for asset in found] == [["play-v1"]] * 9 + [None]
    assert not search(NEW[0])["exact"].get("needs") and (search(header=None)["negotiated"], search(header="")["negotiated"]) == (False, True)


# ---- pages

@pytest.mark.parametrize("asked, more", [("", {}), ("car", {}), ("light", {}), ("", {"category": "city"}), ("glorbnax", {})])
def test_the_pages_are_one_list_however_they_are_cut(asked, more):
    whole = sum(pages(asked, limit="50", **more), [])
    assert len(set(whole)) == len(whole) == search(asked, **more)["total"]
    for limit in ("1", "7", ""):
        if limit == "1" and len(whole) > 50:
            continue
        cut = pages(asked, limit=limit, **more)
        assert sum(cut, []) == whole and {len(page) for page in cut[:-1]} <= {int(limit or 20)}
    if not asked and not more:
        assert whole == CATALOG.ids("asset")
    if more:
        assert {ENTRIES[name]["category"] for name in whole} == {"city"}


def test_a_page_of_another_library_or_another_search_is_refused_and_says_which():
    page = search("car", limit="2")["next"]
    assert [asset["id"] for asset in search("car", limit="2", page=page)["suggestions"]] == pages("car", limit="2")[1]

    def refused(asked="car", header=ALL, catalog=CATALOG, page=page, **more):
        with pytest.raises(assets.Refused) as refusal:
            search(asked, header, catalog, page=page, **more)
        return refusal.value.status, str(refusal.value)

    # another version, and the same version with something else in it
    newer = Catalog({**CATALOG.data, "catalog_version": "9.9"})
    edited = Catalog({**CATALOG.data, "assets": CATALOG.data["assets"][1:]})
    for changed in (newer, edited):
        assert refused(catalog=changed) == (409, "the library has changed since that page was given: search again from the start")
    assert refused("bus")[0] == refused(category="city")[0] == refused(header=OLD)[0] == refused(header=None)[0] == 400
    for nonsense in ("2", "x" * 5000, page + "0", "-1" + page[1:], page.upper() + "\n", "9" * 400 + page[1:]):
        assert refused(page=nonsense)[0] == 400
    assert search("car", page="999999" + page[1:])["suggestions"] == []


# ---- over the wire

@pytest.fixture
def client(monkeypatch, nothing_paid):
    monkeypatch.setattr(config, "APP_TOKEN", "the-token")
    monkeypatch.setattr(main.state, "files", main.Files(CATALOG, *main._read()[1:]), raising=False)
    monkeypatch.setattr(main.state, "seen", main._fingerprint())
    before = dict(main.state.sessions._sessions)
    data = json.dumps(CATALOG.data)
    yield TestClient(app)
    assert main.state.sessions._sessions == before and json.dumps(CATALOG.data) == data


def get(client, path="", capabilities=ALL, **asked):
    headers = {"X-App-Token": "the-token", **({} if capabilities is None else {"X-Client-Capabilities": capabilities})}
    return client.get("/v1/agent/assets" + path, params=asked, headers=headers)


def test_it_only_answers_and_only_whoever_has_the_token(client):
    assert client.get("/v1/agent/assets").status_code == client.get("/v1/agent/assets/well").status_code == 401
    assert get(client, q="rowboat").json() == json.loads(json.dumps(search("rowboat")))
    assert get(client, "/well").json()["exact"]["id"] == "well"
    assert get(client, q="mars", capabilities=OLD).json()["exact"]["id"] == "planet" and get(client, capabilities=None).json()["negotiated"] is False
    missing = get(client, "/glorbnax")
    assert missing.status_code == 404 and (missing.json()["message"], missing.json()["exact"], missing.json()["why"]) == ("no asset has that id", None, "unknown")


@pytest.mark.parametrize("asked", [{"q": "x" * 81}, {"q": "?!"}, {"category": "nonsense"}, {"category": "x" * 81}, {"limit": "0"}, {"limit": "51"}, {"limit": "-1"}, {"limit": "many"}, {"limit": "²"},
                                   {"limit": "9" * 5000}, {"page": "nonsense"}])
def test_what_cannot_be_answered_is_refused_in_words(client, asked):
    refused = get(client, **asked)
    assert refused.status_code == 400 and refused.json()["message"] and len(refused.text) < 600
    assert get(client, "/" + "x" * 81).status_code == 400


def test_a_page_of_a_library_that_has_changed_is_a_conflict(client, monkeypatch):
    page = get(client, limit="5").json()["next"]
    assert get(client, limit="5", page=page).status_code == 200
    monkeypatch.setattr(main.state, "files", main.state.files._replace(catalog=Catalog({**CATALOG.data, "catalog_version": "9.9"})))
    assert get(client, limit="5", page=page).status_code == 409
