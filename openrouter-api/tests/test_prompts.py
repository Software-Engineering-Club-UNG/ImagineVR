"""What the model is told: the sections, which of them a request gets, and the worked examples."""

import json
import re
from pathlib import Path

import pytest

from imagine import config, llm, structures
from imagine.catalog import Catalog
from imagine.language import Checker, WorldState, parse_line
from imagine.playbook import MOST_CHARACTERS, Example, Playbook
from imagine.prompts import MODULES, Prompts
from imagine.router import modules_for

ROOT = Path(__file__).resolve().parents[2]
CATALOG = Catalog.load(ROOT / "shared" / "catalog.json")
PROMPTS = Prompts.load(config.PROMPT_PATH, config.PROMPTS_DIR, CATALOG)
PLAYBOOK = Playbook.load(ROOT / "shared" / "playbook")
SECTIONS = sorted(path.stem for path in config.PROMPTS_DIR.glob("*.md"))


def checker():
    return Checker(CATALOG, WorldState(), structures=True, wide=True, play=True, gen=True)


# ---------------------------------------------------------------------------- the sections

def test_every_turn_pays_for_its_prompt():
    sizes = PROMPTS.sizes()
    assert sizes["legacy"] < 24_000, "what an older headset is sent has not grown"
    assert sizes["core"] < 24_000, "the part every call of the third version pays for"
    for name in MODULES + ("director", "detail_pass", "play_pass", "event", "npc"):
        assert sizes[name] < 5_000, name
    assert sizes["make"] < 12_000, "the modeller's whole prompt"
    everything = PROMPTS.director([*MODULES, "style"], structures.PROMPT, helped=True)
    assert len(everything) < 40_000, "the most a director call can be told"


def test_the_part_that_is_cached_is_the_same_for_every_call():
    core = PROMPTS.sections["core"]
    for prompt in (PROMPTS.director(["play"], structures.PROMPT, helped=True), PROMPTS.director(["ride", "story"]),
                   PROMPTS.for_pass("detail"), PROMPTS.for_pass("play", ["ride"]), PROMPTS.event()):
        stable, split, particular = prompt.partition(llm.SPLIT)
        assert stable == core and split and particular.strip()
    assert llm.SPLIT not in PROMPTS.director([]), "with no sections chosen there is nothing after the stable part"
    assert PROMPTS.director(["play"], "INTERIORS", play=False) == PROMPTS.legacy + "INTERIORS", "an older headset gets the prompt it always got"
    messages = llm.build_messages(PROMPTS.director(["play"]), "USER SAYS", "anthropic/claude-haiku-5.5")
    assert messages[0]["content"][0] == {"type": "text", "text": core, "cache_control": {"type": "ephemeral"}}
    assert "cache_control" not in messages[0]["content"][1] and "Making it a game" in messages[0]["content"][1]["text"]
    assert llm.SPLIT not in llm.build_messages(PROMPTS.director(["play"]), "x", "openai/gpt-5")[0]["content"]


def test_a_pass_is_told_what_it_is_for():
    assert "THE DETAIL PASS" in PROMPTS.for_pass("detail") and "Making it a game" not in PROMPTS.for_pass("detail")
    play = PROMPTS.for_pass("play", ["ride", "play"])
    assert play.index("Making it a game") < play.index("Driving, flying") < play.index("THE PLAY PASS")
    assert "You are the modeller" in PROMPTS.craft() and "CATALOG" not in PROMPTS.craft()
    assert "You speak for one character" in PROMPTS.npc()


@pytest.mark.parametrize("name", SECTIONS)
def test_nothing_in_a_section_is_left_unfilled_or_untrue(name):
    text = PROMPTS.sections[name]
    assert not re.findall(r"\{\{[A-Z_]+\}\}", text), "a list the code was meant to fill in"
    made = set(re.findall(r'"op":"make","name":"([a-z_]+)"', text))
    for asset in set(re.findall(r'"asset":"([a-z_]+)"', text)) - made - {"none"}:
        assert CATALOG.has("asset", asset), f"{name} names an asset that does not exist: {asset}"
    # every whole statement shown as an example is one the checker plays, losing nothing
    c = checker()
    c.check({"op": "structure", "id": "place", "rooms": [{"id": "front"}, {"id": "back"}]})
    for line in text.splitlines():
        line = line.strip().strip("`")
        if not line.startswith('{"op"') or not line.endswith("}") or "..." in line or "<" in line:
            continue     # a statement followed by words about it, or one with a gap left in it, is not a whole example
        raw = parse_line(line)
        assert raw is not None, line
        out = c.check(raw, strict=False)
        assert out is not None, line
        for key in ("do", "enter"):
            if isinstance(raw.get(key), list):
                assert [a.get("act") for a in raw[key]] == [a["act"] for a in out[key]], line


# ---------------------------------------------------------------------------- which sections

def test_a_request_gets_the_sections_it_needs():
    assert modules_for("take me bowling") == ["play"]
    assert modules_for("put me in a lamborghini on a mountain road") == ["ride"]
    assert "story" in modules_for("I'm a knight rescuing a princess from a dragon")
    assert modules_for("a murder mystery in a mansion, I'm the detective") == ["story"]
    assert set(modules_for("race my friends round a city in go karts")) == {"play", "ride"}
    assert modules_for("a quiet forest") == ["play"], "a new place with nothing asked of it still gets something to do"
    assert modules_for("surprise me") == ["play"]


def test_a_follow_up_is_about_what_is_there():
    world = WorldState()
    c = Checker(CATALOG, world, play=True)
    c.check({"op": "terrain", "type": "hills"})
    c.check({"op": "scatter", "asset": "pine_tree", "count": 20})
    assert modules_for("make it night", world) == [], "and pays for no more than the core"
    c.check({"op": "ride", "asset": "car"})
    assert modules_for("faster", world) == ["ride"]
    c.check({"op": "var", "name": "score"})
    c.check({"op": "spawn", "id": "bob", "asset": "person", "persona": "A baker."})
    assert modules_for("make it night", world) == ["play", "ride", "story"]


# ---------------------------------------------------------------------------- the worked examples

EXAMPLES = sorted((ROOT / "shared" / "playbook").glob("*.ndjson"))


def test_there_are_examples_and_each_can_be_found():
    assert len(PLAYBOOK.examples) == len(EXAMPLES) >= 15
    for example in PLAYBOOK.examples:
        assert PLAYBOOK.nearest(example.ask, 1) == [example], f'"{example.ask}" does not find its own example'


def test_an_example_is_shown_only_for_a_request_like_it():
    assert [e.title for e in PLAYBOOK.nearest("let's go bowling tonight")] [0] == "ten-pin bowling"
    assert PLAYBOOK.nearest("a forest with a river") == [], "no example is better than a wrong one"
    assert PLAYBOOK.nearest("put something on the table") == [], "nor is one shown for a word anyone might say"
    assert PLAYBOOK.nearest("make it night") == [] and PLAYBOOK.render("make the trees taller") == ""
    assert len(PLAYBOOK.nearest("a zombie shooting game in a city with cars", 2)) == 2
    assert PLAYBOOK.nearest("take me bowling", 0) == []
    shown = PLAYBOOK.render("take me bowling", 2)
    assert shown.startswith("WORKED EXAMPLES") and 'User says: "take me bowling"' in shown and '"playbook"' not in shown


@pytest.mark.parametrize("asked", [
    "save my world", "please save this place as base camp", "load my beach", "bring back my farm",
    "make the sky pink", "make it rain", "turn the lights off", "can you make the trees taller", "remove the zombies",
    "let me out of the car", "let me out", "a bit faster", "stop the car",
    "help", "what can you do", "how do I drive this",
    "the sky is too dark", "put me in a room",
    "make the dragon bigger", "make the car faster", "remove the pins", "load my game", "what can i do here", "faster",
])
def test_a_save_a_question_or_a_small_change_is_shown_no_example(asked):
    assert PLAYBOOK.nearest(asked) == [], [e.title for e in PLAYBOOK.nearest(asked)]


@pytest.mark.parametrize("asked, title", [
    ("save the climbers with a helicopter", "a helicopter rescue"),
    ("make it a race", "a race round a circuit"),
    ("turn this into a bowling alley", "ten-pin bowling"),
    ("make the beach into a bowling alley and let me play", "ten-pin bowling"),
    ("save my village from the dragon", "a story with stages"),
    ("take me bowling", "ten-pin bowling"),
    ("make the ultimate race track", "a race round a circuit"),
    ("make the solar system", "a place that teaches"),
    ("make the best bowling alley ever", "ten-pin bowling"),
    ("change this into a mini golf course", "mini golf"),
    ("make this place an escape room", "an escape room"),
    ("make the haunted mansion with puzzles", "an escape room"),
    ("save the princess from the dragon", "a story with stages"),
    ("save the stranded climbers with a helicopter", "a helicopter rescue"),
    ("load up a bowling alley", "ten-pin bowling"),
    ("race me round the park", "a race round a circuit"),
    ("make me a race track", "a race round a circuit"),
])
def test_a_new_thing_to_do_still_gets_its_example(asked, title):
    assert PLAYBOOK.nearest(asked, 1)[0].title == title, [e.title for e in PLAYBOOK.nearest(asked)]


def world_with(*assets):
    c = checker()
    for number, asset in enumerate(assets):
        c.check({"op": "spawn", "id": f"thing_{number}", "asset": asset})
    return c.world


@pytest.mark.parametrize("asked", ["make the dragon bigger", "make the dragon friendly", "change the dragon"])
def test_the_thing_named_is_changed_when_it_is_already_there(asked):
    assert PLAYBOOK.nearest(asked, world=world_with("dragon")) == []


def test_a_thing_not_there_yet_is_asked_for_unless_the_words_change_it():
    empty = world_with()
    assert PLAYBOOK.nearest("make the dragon bigger", world=empty) == []
    assert PLAYBOOK.nearest("change the dragon", world=empty)[0].title == "a story with stages"
    assert PLAYBOOK.nearest("make the solar system", world=world_with("dragon"))[0].title == "a place that teaches"
    for fixture in ("make the sky pink", "change the music", "turn off the lights", "make the ground snowy"):
        assert PLAYBOOK.nearest(fixture, world=empty) == [], fixture


@pytest.mark.parametrize("path", EXAMPLES, ids=[p.stem for p in EXAMPLES])
def test_every_line_of_an_example_is_played_as_written(path):
    """An example teaches by being right: if the checker would change or drop a line, the example is teaching something that does not work."""
    lines = [line for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]
    head = json.loads(lines[0])
    assert head["playbook"] and head["ask"] and len(head["tags"]) >= 4
    assert len("\n".join(lines[1:])) <= MOST_CHARACTERS, "longer and it is not shown whole"
    c = checker()
    ops = []
    for line in lines[1:]:
        raw = parse_line(line)
        assert raw is not None, line
        out = c.check(raw, strict=True)
        assert out is not None, f"dropped: {line}"
        ops.append(out["op"])
        for key in ("do", "enter"):
            if isinstance(raw.get(key), list):
                assert len(raw[key]) == len(out[key]), f"an action was dropped: {line}"
                for wrote, kept in zip(raw[key], out[key]):
                    assert set(wrote) <= set(kept), f"{set(wrote) - set(kept)} lost from {wrote}"
        if raw["op"] not in ("timer", "structure"):     # a timer becomes a counter that runs; an interior is laid out
            assert {k for k, v in raw.items() if v not in (None, False)} <= set(out), f"{set(raw) - set(out)} lost from {line}"
    assert not c.missing, f"assets that do not exist: {c.missing}"
    assert ops[0] == "think" and ops[-1] == "say", "an example is a whole answer"
    assert "when" in ops, "and every one of them gives the user something to do"


@pytest.mark.parametrize("path", EXAMPLES, ids=[p.stem for p in EXAMPLES])
def test_every_example_reaches_the_model_whole(path):
    written = [line.strip() for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]
    head = json.loads(written[0])
    example = next(e for e in PLAYBOOK.examples if e.title == head["playbook"])
    shown = example.render().splitlines()[1:]      # under the request it answers
    assert shown == written[1:]
    assert json.loads(shown[-1])["op"] == "say"


def test_an_example_too_long_for_the_budget_is_never_cut_short():
    think, say = '{"op":"think","text":"a long game"}', '{"op":"say","text":"Go."}'
    music = '{"op":"music","mood":"a long, slow swell of strings under the whole of it"}'
    rule = '{"op":"when","id":"end","event":"becomes","test":"score > 3","do":[{"act":"win","text":"Done"}]}'
    filler = '{"op":"spawn","id":"c%03d","asset":"cube","at":[0,0,9]}'
    body, size = [think], len(think) + len(rule) + len(say) + 2
    while size + len(filler) + 1 <= MOST_CHARACTERS:
        body.append(filler % len(body))
        size += len(body[-1]) + 1
    # over the budget by its ornament alone: the ornament goes, the rule and the ending stay
    fits = Example("long", "play it", ["longgame"], body + [music, rule, say])
    shown = fits.render().split("\n", 1)[1]
    assert shown.splitlines() == body + [rule, say] and len(shown) <= MOST_CHARACTERS
    # over it even so: better no example than one with no way to end
    never = Example("longer", "play it", ["longgame"], body + [filler % 998, filler % 999, rule, say])
    assert never.render() == ""
    assert Playbook([never, fits]).nearest("longgame", 2) == [fits]


# the examples for joints, teams and breaking, digging, weather and climbing, and herds under a running sun
NEWER = {
    "a playground of things that swing": ("joints", ["build me a playground", "give me swings and a seesaw",
        "I want a wrecking ball to knock things down", "a park with a swing and a roundabout", "a contraption with a pendulum"]),
    "a siege between two armies": ("play", ["a castle siege", "two armies fighting over a fortress",
        "let me fire a catapult at castle walls", "a medieval battle with knights and a trebuchet", "breach the walls with my army"]),
    "digging for treasure": ("ground", ["a treasure hunt where I dig", "bury some treasure for me to find",
        "let me dig for buried gold", "give me a shovel and a treasure map", "dig up a fossil"]),
    "a storm and a climb to shelter": ("weather", ["caught in a thunderstorm", "a storm on a cliff and I have to climb",
        "lightning and rain, find me shelter", "climb to safety in a hurricane", "a windy storm to survive"]),
    "a working day on a farm": ("play", ["a day on a farm", "a farm with sheep and cows",
        "let me be a farmer and feed the animals", "a ranch with a herd", "take me on safari with herds of animals"]),
}


@pytest.mark.parametrize("title", NEWER)
def test_the_newer_examples_are_picked_for_the_ways_people_ask(title):
    section, asks = NEWER[title]
    for ask in asks:
        assert PLAYBOOK.nearest(ask, 1)[0].title == title, ask
        assert section in modules_for(ask), ask


@pytest.mark.parametrize("ask, title", [
    ("a zombie siege, survive the waves", "waves of enemies"),
    ("zombie apocalypse in a castle", "waves of enemies"),
    ("helicopter rescue in a storm on the mountain", "a helicopter rescue"),
    ("a knight on a quest to rescue the princess from the castle", "a story with stages"),
    ("a peaceful beach at sunset", "a gentle place"),
    ("drive a tank into battle", "a vehicle that fights"),
    ("a jet battle in the sky", "a dogfight"),
    ("mini golf with a windmill", "mini golf"),
])
def test_the_newer_examples_do_not_take_requests_from_the_older(ask, title):
    assert PLAYBOOK.nearest(ask, 1)[0].title == title, [e.title for e in PLAYBOOK.nearest(ask)]
