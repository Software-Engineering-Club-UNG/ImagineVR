"""Which sections of the prompt a request needs.

Decided from the words of the request and from what the world already holds, with no model call:
it has to cost nothing and take no time. Being wrong is cheap in one direction only, so it errs
towards including a section: a section too many is a few hundred tokens, a section too few is a
car that cannot be steered.
"""

from __future__ import annotations

import re

from .catalog import _stem, words
from .language import WorldState

_WORDS = {
    "ride": """drive driving drove car cars truck van bus taxi race racing racer rally drift lap circuit road roads highway
        street streets city town downtown traffic fly flying flight plane airplane aeroplane jet pilot cockpit helicopter chopper
        airport runway boat ship sail sailing speedboat jetski submarine train railway locomotive tram tank bike bicycle
        motorcycle motorbike scooter kart gokart ride riding vehicle rocket spaceship starship ufo balloon glider wingsuit dragon
        horse mech tractor sled sleigh snowmobile skateboard rollercoaster coaster chase garage parking derby land takeoff""",
    "play": """game games play playing score scores points win winning lose losing beat bowl bowling pins strike golf putt putting
        minigolf hole tee shoot shooting shooter target targets gallery range basketball hoop hoops archery bow darts soccer
        football goal penalty tennis baseball bat pitch cricket hockey pool billiards snooker fishing fish boxing fight fighting
        battle war combat enemy enemies zombie zombies monster monsters alien aliens robot robots wave waves boss health damage
        die survive survival defend defense attack sport sports ball throw catch challenge level levels timer countdown puzzle
        maze escape lock key code hunt collect coins race lap tournament match duel arena dodge tag laser turret gun guns weapon
        weapons sword swords knockdown knock stack tower obstacle course parkour climb jump trampoline skiing slalom curling
        army armies siege catapult trebuchet fortress carnival fair arcade pinball whack darts quiz swim swimming dive diving underwater ladder gravity weightless""",
    "story": """story stories tale adventure quest mission mystery murder detective clue clues investigate rescue save heist
        robbery treasure talk talking speak conversation ask tell shopkeeper barkeep bartender customer customers interview
        courtroom lawyer judge host guide teacher wizard knight princess king queen villain hero captain crew pirate pirates
        narrator narrate chapter act scene plot haunted ghost survive explore expedition journey legend prophecy dungeon
        tavern inn merchant trader villager villagers companion character characters npc people
        roleplay pretend scary horror spooky creepy secret spy agent""",
}
# its own section, on top of the others: changing the ground is rarely asked and costs nothing when it is not
_GROUND = frozenset(_stem(w) for w in """dig digging dug hole holes pit crater craters trench ditch moat mound excavate excavation
    raise flatten smooth sculpt shovel bulldozer earthworks bury buried terraform""".split())
# asked for on top of whatever else the request is, so it does not take another section's place
_JOINTS = """swing swings rope ropes hinge hinged weld spring springs slider chain chains drawbridge seesaw teeter pendulum catapult
    trebuchet wrecking tie tied hang hanging dangle joint joints piston elevator lift windmill pulley trapdoor lever contraption
    machine motor bungee slingshot playground"""
_AIR = frozenset(_stem(w) for w in """weather wind windy breeze gust gusty gale storm stormy thunder thunderstorm lightning
    hurricane tornado dawn dusk sunrise sunset nightfall daytime cycle timelapse clock hour""".split())
# keeping a place and coming back to it (prompts/saves.md): asked for by name, and on top of the others
_SAVES = frozenset(_stem(w) for w in "save saved saves saving load reload restore autosave delete deleted undelete erase forget rename".split())
_RETURN = ("bring back", "go back to", "back to my", "take me back")
# exact changes to what stands (prompts/exact.md), for a headset that can make them
_EXACT = frozenset(_stem(w) for w in "label sign light lamp glow unlit bare plain off without "
                   "move shift slide nudge line lined row align space spaced apart evenly even straighten gap turn rotate swivel left right closer nearer further farther".split())
# ...and what things are put on, there already or asked for with them
_TOPS = frozenset(_stem(w) for w in "table desk shelf bookshelf counter countertop bench worktop workbench plinth pedestal dresser".split())
_INDEX = {name: frozenset(_stem(w) for w in text.split()) for name, text in _WORDS.items()}
# said alone, these ask for somewhere to be and something to do there, whatever it turns out to be
_LINKED = frozenset(_stem(w) for w in _JOINTS.split())
_OPEN = frozenset(_stem(w) for w in "surprise bored boring fun cool awesome something anything whatever random idea exciting".split())


# in so many words: a place that stands is to become something to play
_A_GAME = frozenset(_stem(w) for w in "game games minigame play playable score scoring win winnable challenge quest mission tournament".split())
# "add a road race", and not "widen the race track"
_A_CONTEST = re.compile(r"\b(?:a|an|another|into) (?:\w+ ){0,3}(?:race|match|duel|battle|hunt|siege|derby)\b")


def asks_for_a_game(text: str) -> bool:
    said = words(text or "")
    return bool({_stem(w) for w in said} & _A_GAME or _A_CONTEST.search(" ".join(said)))


_STYLED = re.compile(r"\b(?:styles?|palette|theme|colou?r scheme|colou?rs|materials?|from now on)\b", re.I)


def styles(text: str, small: bool) -> bool:
    """Whether this may be the time to say what a place is built in: when something may be built that is not there yet, or they speak of it."""
    return not small or bool(_STYLED.search(text or ""))


def modules_for(text: str, world: WorldState | None = None, most: int = 3) -> list[str]:
    said = {_stem(w) for w in words(text or "")}
    scores = {name: len(said & index) for name, index in _INDEX.items()}
    if world is not None:
        # what the place already is decides what a follow-up is about: "faster" in a car is about the car
        extras = world.extras
        if "ride" in world.globals or any(k.startswith("road:") for k in extras):
            scores["ride"] += 2
        if world.rules or any(k.startswith(("var:", "zone:")) for k in extras):
            scores["play"] += 2
        if world.story or world.cast() or any(k.startswith("stage:") for k in extras):
            scores["story"] += 2
    chosen = [name for name, score in sorted(scores.items(), key=lambda item: -item[1]) if score > 0][:most]
    empty = world is None or (not world.things and not world.globals.get("terrain") and not world.structure)
    keeping = bool(said & _SAVES) or any(phrase in (text or "").lower() for phrase in _RETURN)
    if "play" not in chosen and (said & _OPEN or (empty and not chosen and not keeping)):
        chosen.append("play")     # a new place with nothing asked of it still gets something to do
    names = [name for name in ("play", "ride", "story") if name in chosen]
    if said & _GROUND:
        names.append("ground")
    if said & _LINKED or (world is not None and any(k.startswith("joint:") for k in world.extras)):
        names.append("joints")
    if said & _AIR:
        names.append("weather")
    if said & _TOPS or said & _EXACT and world is not None and world.things:
        names.append("exact")
    if keeping:
        names.append("saves")
    return names
