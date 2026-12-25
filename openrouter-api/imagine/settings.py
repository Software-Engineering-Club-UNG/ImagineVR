"""What can be chosen while the server runs: the preset, the models and a limit on spending.

`now()` is all of it as it is at this moment, checked and never changed after: a turn takes one as it begins (turn.run_turn) and keeps
it to its end, for every call it makes and makes again, whatever is chosen meanwhile. The next turn takes the next. What has not been
chosen is what the environment says (config.py), so a server that nobody chooses anything for does what it did before there was a
choice. Each change is another revision, checked as a whole: with one thing wrong in it, nothing of it is done.

The key is not among them. It is in no revision and no file, and one that is taken away is gone at once, for a turn under way too
(config.use_key).
"""

from __future__ import annotations

import contextlib
import json
import logging
import math
import os
import re
from dataclasses import dataclass, replace
from pathlib import Path
from types import MappingProxyType
from typing import Mapping

from . import budget, config, gen, offered, private, tts

log = logging.getLogger("imagine.settings")

FAST, BALANCED, QUALITY = "fast", "balanced", "quality"
PRESETS = {
    FAST: "Quick, plain worlds. One request to the AI for most things you ask; say \"add detail\" where you want more.",
    BALANCED: "Detailed things, a dressed place and something to do in it.",
    QUALITY: "As Balanced, with more things modelled in detail. It takes longer and costs more.",
}
FINE = 6                    # how many things Quality has modelled in detail, at most
# what they are called to whoever chooses -> what the environment calls them. All but the first are as the first unless they are chosen
ROLES = {"builder": "MODEL", "modelling": "CRAFT_MODEL", "detail": "PASS_MODEL", "characters": "NPC_MODEL"}
BUILDERS = ("openrouter", "claude")       # who writes what is built (#325, claude.py)
MOST_CEILING = 10_000.0
FILE = "settings.json"
_ID = re.compile(r"~?[A-Za-z0-9][\w.-]*/[\w.-]+(:[\w.-]+)?")


@dataclass(frozen=True)
class Settings:
    revision: int
    preset: str
    model: str              # builds
    craft_model: str        # models assets
    pass_model: str         # dresses places, writes their games and puts those right
    npc_model: str          # speaks for characters
    depth: int
    crafts: int
    examples: int
    turn_tokens: int
    turn_cost: float
    ceiling: float          # US dollars for all since the server started, 0 for no limit
    prices: Mapping[str, budget.Price]
    by: str = "openrouter"
    notes: bool = False     # whether somebody is asked for the notes of a session that has ended (#324)
    notes_model: str = ""

    @property
    def fast(self) -> bool:
        return self.preset == FAST

    def models(self) -> dict[str, str]:
        return dict(zip(ROLES, (self.model, self.craft_model, self.pass_model, self.npc_model)))


@dataclass(frozen=True)
class Chosen:
    """What somebody has chosen, and nothing of what they have not."""
    revision: int = 0
    preset: str = BALANCED
    models: tuple[tuple[str, str], ...] = ()        # (role, model)
    ceiling: float = 0.0
    by: str = "openrouter"
    notes: bool = False
    voices: bool = True     # characters speak with the Mac's own voices, which cost nothing


class Refused(ValueError):
    """Nothing was changed. `problems` says why, each with the field it is about, a code and a sentence."""

    def __init__(self, problems: list[dict]):
        super().__init__("; ".join(problem["code"] for problem in problems))
        self.problems = problems


_chosen = Chosen()
_folder: Path | None = None
_saved = True


def _made(chosen: Chosen) -> Settings:
    picked = dict(chosen.models)
    model = picked.get("builder") or config.MODEL
    others = [picked.get(role) or (getattr(config, name) if getattr(config, name) != config.MODEL else model) for role, name in list(ROLES.items())[1:]]
    of_notes = picked.get("notes") or config.NOTES_MODEL
    more = max(FINE - config.CRAFTS, 0) if chosen.preset == QUALITY else 0
    room = config.CRAFT_TOKENS * more if config.TURN_TOKENS and not config.TURN_TOKENS_SET else 0
    return Settings(chosen.revision, chosen.preset, model, *others, config.DEPTH, config.CRAFTS + more, config.EXAMPLES, config.TURN_TOKENS + room, config.TURN_COST,
                    chosen.ceiling, MappingProxyType({**offered.prices(), **budget.PRICES}), chosen.by, chosen.notes, of_notes)


def now() -> Settings:
    return _made(_chosen)


def keep_in(folder: Path) -> None:
    """Keeps what is chosen there from now on, and begins with what is."""
    global _folder, _chosen, _saved
    _folder, _chosen, _saved = folder, Chosen(), True
    config.BY_CLAUDE, config.MAC_VOICES = False, True
    try:
        kept = json.loads((folder / FILE).read_text(encoding="utf-8"))
        _chosen = _checked(kept, Chosen(revision=int(kept["revision"])), listed=False)
        config.BY_CLAUDE, config.MAC_VOICES = _chosen.by == "claude", _chosen.voices
    except FileNotFoundError:
        return
    except Exception as exc:  # noqa: BLE001 - whatever is wrong with it, they can choose again
        log.warning("the settings that were kept cannot be read, so everything is as it comes: %s", private.failure(exc))
        _saved = False


def forget() -> None:
    global _folder, _chosen, _saved
    _folder, _chosen, _saved = None, Chosen(), True
    config.BY_CLAUDE = config.MAC_VOICES = False


def _checked(wanted: dict, was: Chosen, listed: bool = True) -> Chosen:
    """
    `was` with that changed, or Refused. What is not in it stays, and null is what comes by itself. `revision`, when it is there, is the one they were
    looking at. `listed`: a model that is newly chosen must be one that
    can be used, as far as there is a list to go by. One that was chosen before and has gone since stays until they choose another, and `described` says so.
    """
    problems = []

    def wrong(field: str, code: str, message: str) -> None:
        problems.append({"field": field, "code": code, "message": message})

    if not isinstance(wanted, dict):
        raise Refused([{"field": "", "code": "not_settings", "message": "These are not settings."}])
    for field in wanted.keys() - {"preset", "models", "ceiling", "revision", "by", "notes", "voices"}:
        wrong(private.without_keys(str(field))[:40], "unknown_field", "There is no such setting.")
    preset = wanted.get("preset", was.preset) or BALANCED
    if not isinstance(preset, str) or preset not in PRESETS:
        wrong("preset", "unknown_preset", "The presets are " + ", ".join(PRESETS) + ".")
        preset = was.preset
    ceiling = wanted.get("ceiling", was.ceiling) or 0.0
    if isinstance(ceiling, bool) or not isinstance(ceiling, (int, float)) or not math.isfinite(ceiling) or not 0 <= ceiling <= MOST_CEILING:
        wrong("ceiling", "not_an_amount", f"The limit is an amount in US dollars, at most {MOST_CEILING:.0f}, or none.")
        ceiling = was.ceiling
    by = wanted.get("by", was.by) or "openrouter"
    if not isinstance(by, str) or by not in BUILDERS:
        wrong("by", "unknown_builder", "The builders are " + " and ".join(BUILDERS) + ".")
        by = was.by
    notes = wanted.get("notes", was.notes)
    notes = False if notes is None else notes
    if type(notes) is not bool:
        wrong("notes", "not_a_switch", "Notes are on or off.")
        notes = was.notes
    voices = wanted.get("voices", was.voices)
    voices = True if voices is None else voices
    if type(voices) is not bool:
        wrong("voices", "not_a_switch", "Character voices are on or off.")
        voices = was.voices
    picked, asked = dict(was.models), wanted.get("models") or {}
    if not isinstance(asked, dict):
        wrong("models", "not_models", "The models are given by what each is for.")
        asked = {}
    for role, model in asked.items():
        if role not in (*ROLES, "notes"):
            wrong(f"models.{private.without_keys(str(role))[:40]}", "unknown_role", "A model can be chosen for " + ", ".join(ROLES) + ".")
        elif model is None:
            picked.pop(role, None)
        elif not isinstance(model, str) or len(model) > 120 or not _ID.fullmatch(model):
            wrong(f"models.{role}", "not_a_model", "That is no name of a model. They look like anthropic/claude-haiku-5.5.")
        else:
            picked[role] = model
    chosen = Chosen(was.revision, preset, tuple(sorted(picked.items())), float(ceiling), by, notes, voices)
    before, after = _made(was).models(), _made(chosen).models()
    for role, model in after.items() if listed else ():
        why = offered.why_not(model, role) if model != before[role] else ""
        if why:
            wrong(f"models.{role}", why, offered.WHY[why])
    of_notes = _made(chosen).notes_model
    if listed and of_notes != _made(was).notes_model and (why := offered.why_not(of_notes, "characters")):      # as little to write as a character
        wrong("models.notes", why, offered.WHY[why])
    if problems:
        raise Refused(problems)
    return chosen


def change(wanted: dict) -> Settings:
    """Puts it to use from the next turn on, and keeps it. What is chosen already makes no other revision."""
    global _chosen, _saved
    if isinstance(wanted, dict) and wanted.get("revision", _chosen.revision) != _chosen.revision:
        raise Refused([{"field": "revision", "code": "changed_since", "message": "The settings have been changed since these were read. Read them again."}])
    chosen = _checked(wanted, _chosen)
    if chosen != _chosen or not _saved:
        _chosen = replace(chosen, revision=_chosen.revision + 1)
        config.BY_CLAUDE, config.MAC_VOICES = _chosen.by == "claude", _chosen.voices and _folder is not None
        _saved = _save()
        log.info("settings are revision %d: %s, %s", _chosen.revision, _chosen.preset, ", ".join(now().models().values()))
    return now()


def _save() -> bool:
    if _folder is None:
        return True
    made = _folder / (FILE + ".new")
    try:
        with made.open("w", encoding="utf-8") as file:
            json.dump({"revision": _chosen.revision, "preset": _chosen.preset, "models": dict(_chosen.models), "ceiling": _chosen.ceiling or None, "by": _chosen.by, "notes": _chosen.notes, "voices": _chosen.voices}, file, indent=1)
            file.flush()
            os.fsync(file.fileno())
        made.replace(_folder / FILE)
        return True
    except OSError as exc:
        with contextlib.suppress(OSError):
            made.unlink()
        log.warning("the settings are in use and could not be kept: %s", type(exc).__name__)
        return False


# ---------------------------------------------------------------------------- for whoever shows them

def described() -> dict:
    """All there is to show: what is chosen, what each model is and costs, and what is wrong with any of it."""
    at = now()
    picked = dict(_chosen.models)
    models, problems = {}, []
    for role, model in at.models().items():
        offer, why = offered.find(model), offered.why_not(model, role)
        price = at.prices.get(model)
        models[role] = {"id": model, "name": offer.name if offer else None, "chosen": role in picked, "price": offered.shown(price), "context": offer.context if offer else None,
                        "state": "unchecked" if why is None else "unusable" if why else "offered", "why": why or None, "instead": offered.instead(model, role) if why else None}
        if why:
            problems.append({"field": f"models.{role}", "code": why, "message": offered.WHY[why]})
        if at.ceiling and price is None:
            problems.append({"field": f"models.{role}", "code": "price_unknown", "message": "Nobody has said what this model costs, so with a spending limit it is not asked."})
    if at.ceiling and (gen.enabled() or tts.paid()):
        problems.append({"field": "ceiling", "code": "media_off", "message": "What pictures and voices cost is not known beforehand, so with a spending limit none are made."})
    if not _saved:
        problems.append({"field": "", "code": "not_saved", "message": "These settings could not be saved and last until ImagineVR is closed."})
    of_notes = at.prices.get(at.notes_model)
    if at.notes and at.ceiling and of_notes is None and at.by != "claude":
        problems.append({"field": "models.notes", "code": "price_unknown", "message": "Nobody has said what this model costs, so with a spending limit it is not asked."})
    from . import notes
    return {"revision": at.revision, "by": at.by, "preset": at.preset, "voices": _chosen.voices, "models": models,
            "notes": {"on": at.notes, "model": at.notes_model, "chosen": "notes" in picked, "price": offered.shown(of_notes), "at_most": notes.at_most(at)}, "ceiling": at.ceiling or None, "problems": problems,
            "presets": [{"id": name, "about": about, "modelled_in_detail": _made(Chosen(preset=name)).crafts} for name, about in PRESETS.items()],
            "optional": {"pictures": gen.enabled(), "paid_voices": tts.paid(), "thinks_first": config.REASONING != "off"}, "catalogue": offered.state()}
