"""Server settings, read once from the environment (and openrouter-api/.env). What can be chosen while it runs is laid over them in settings.py."""

from __future__ import annotations

import os
from pathlib import Path

from dotenv import load_dotenv

SERVER_DIR = Path(__file__).resolve().parent.parent
REPO_DIR = SERVER_DIR.parent

load_dotenv(SERVER_DIR / ".env")
# The library under the speech recogniser (and Kokoro) counts its use for Microsoft unless it is told not to: a number for this
# machine and a database in the user's Library, and an address to send it to. It reads this as it is imported, which is after this.
os.environ.setdefault("ORT_DISABLE_TELEMETRY", "1")


def _env(name: str, default: str = "") -> str:
    return os.environ.get(name, default).strip()


OPENROUTER_API_KEY = _env("OPENROUTER_API_KEY")
OPENROUTER_URL = _env("OPENROUTER_URL") or "https://openrouter.ai/api/v1/chat/completions"
MODEL = _env("IMAGINE_MODEL", "anthropic/claude-haiku-5.5")
# Whether the model thinks to itself before it writes. "off" by default: left to itself it spent
# 18 seconds in silence before the first line of a Batman, and over 30 on a helicopter, which the
# server took for a dead connection. The user is standing in a headset watching a terminal, and
# what they are waiting for is the first line. "low", "medium", "high" ask for thought; "auto"
# leaves it to the provider.
REASONING = _env("IMAGINE_REASONING", "off").lower()

STT = _env("IMAGINE_STT", "local").lower()
STT_MODEL = _env("IMAGINE_STT_MODEL", "base.en")
# How many readings of the audio Whisper keeps in play. 5 hears a noisy room about as well as
# the next model up does at 1, for a fraction of the time that model costs; 1 is the fastest.
STT_BEAM = max(1, min(8, int(_env("IMAGINE_STT_BEAM", "5") or 5)))

# Spoken replies, narration and the voices of characters. "off" (default); "openrouter" speaks through the
# same key as everything else; "elevenlabs" needs ELEVENLABS_API_KEY; "local" runs Kokoro on this machine's CPU
# when kokoro-onnx and its model files are installed; "on" is the one of those that is available. "mac" is macOS's own voices.
TTS_MODE = _env("IMAGINE_TTS", "off").lower()
TTS = TTS_MODE == "on"      # kept for callers from before there was a choice of voice
ELEVENLABS_API_KEY = _env("ELEVENLABS_API_KEY")
TTS_VOICE = _env("IMAGINE_TTS_VOICE", "21m00Tcm4TlvDq8ikWAM")
TTS_MODEL = _env("IMAGINE_TTS_MODEL", "openai/gpt-4o-mini-tts")
TTS_VOICES = _env("IMAGINE_TTS_VOICES")          # JSON: {"gruff": {"voice": "onyx", "instructions": "..."}, ...} over the built-in table
TTS_LOCAL_MODEL = _env("IMAGINE_TTS_LOCAL_MODEL")    # kokoro .onnx file
TTS_LOCAL_VOICES = _env("IMAGINE_TTS_LOCAL_VOICES")  # kokoro voices .bin file

APP_TOKEN = _env("IMAGINE_APP_TOKEN", "dev-token")
# Whether the log may quote what players say and what is written for them (private.py). Only "on" is yes.
LOG_CONTENT = _env("IMAGINE_LOG_CONTENT").lower() == "on"
PUBLIC_URL = _env("IMAGINE_PUBLIC_URL").rstrip("/")

def catalog_path(server_dir: Path = SERVER_DIR) -> Path:
    """Resolve an explicit override, bundled release catalog, or repository catalog."""
    override = _env("IMAGINE_CATALOG")
    if override:
        return Path(override)
    bundled = server_dir / "shared" / "catalog.json"
    return bundled if bundled.is_file() else server_dir.parent / "shared" / "catalog.json"


CATALOG_PATH = catalog_path()
PROMPT_PATH = Path(__file__).resolve().parent / "prompt.md"
PROMPTS_DIR = Path(__file__).resolve().parent / "prompts"


def playbook_path() -> Path:
    """Worked examples live beside the catalog, so they are deployed and overridden with it."""
    override = _env("IMAGINE_PLAYBOOK")
    return Path(override) if override else catalog_path().parent / "playbook"


def _int(name: str, default: int, lo: int, hi: int) -> int:
    try:
        return max(lo, min(hi, int(_env(name, str(default)) or default)))
    except ValueError:
        return default


TTS_LOCAL_WORKERS = _int("IMAGINE_TTS_LOCAL_WORKERS", 1, 1, 4)     # lines the local model makes at once; the rest wait their turn

# How much one request to build a place is worth. 0: one model call, as before the third version.
# 1: custom assets are modelled in detail by calls of their own while the place is built.
# 2 (default): and two more calls run beside them, one dressing the place and one making it something to play.
# 3: and each custom asset is modelled from a picture drawn of it first (needs IMAGINE_IMAGES=on).
DEPTH = _int("IMAGINE_DEPTH", 2, 0, 3)
CRAFTS = _int("IMAGINE_CRAFTS", 4, 0, 8)                 # custom assets modelled in detail per turn, at most
CRAFT_TOKENS = 9000                                      # the most that modelling one of them may write
EXAMPLES = _int("IMAGINE_EXAMPLES", 2, 0, 3)             # worked examples shown to the model for a request like them
CRAFT_MODEL = _env("IMAGINE_CRAFT_MODEL") or MODEL       # who models assets
PASS_MODEL = _env("IMAGINE_PASS_MODEL") or MODEL         # who dresses places and writes their games
NPC_MODEL = _env("IMAGINE_NPC_MODEL") or MODEL           # who speaks for characters
NOTES_MODEL = _env("IMAGINE_NOTES_MODEL") or MODEL       # who writes the notes of a session (notes.py)
TURN_SECONDS = float(_env("IMAGINE_TURN_SECONDS", "70")) # all of that must be done by then; what is not is left out
OPTIONAL_SHARE = 0.07       # with less of it left than this (5 seconds of 70) only the answer itself is begun: the rest would be paid for and cut off

# How many letters one call may be told: its instructions, the world, the talk so far, the examples and the request; 0 for
# no limit. (What it writes is limited on its own.) Everything but the world has a size of its own, up to about 56,000 for
# a request that needs every section and more like 35,000 for most; the world has the rest, and one that does not fit is
# shown by what bears on the request (focus.py). A place full to the headset's limit takes about 20,000, so most never do.
PROMPT_LETTERS = _int("IMAGINE_PROMPT_LETTERS", 80_000, 0, 10_000_000)

# What one turn may ask of models (budget.py). First, how many tokens all its calls together may write, 0 for no limit:
# writing is what costs the most and takes the time, and each call says beforehand how much it will do at most. The default
# is the most that everything a turn does can write when no call has to be made again: the director (7,000), a call for what
# the library lacks and another for what the others name (7,000 each), the two passes (4,500 each), a modeller (9,000)
# for each of CRAFTS, and putting right a game that cannot be played (2,000). So it changes nothing until calls have failed
# after writing, and then stops them adding up.
TURN_TOKENS = _int("IMAGINE_TURN_TOKENS", 32_000 + CRAFT_TOKENS * CRAFTS, 0, 10_000_000)
TURN_TOKENS_SET = bool(_env("IMAGINE_TURN_TOKENS"))      # somebody has said so, and it does not grow with what a turn may do (settings.py)
# And US dollars, 0 (the default) for no limit. It needs IMAGINE_PRICES: a call whose price is not known cannot be shown to
# fit, so with a limit set only the answer itself is asked for.
TURN_COST = max(0.0, float(_env("IMAGINE_TURN_COST", "0") or 0))
# {"model": [in, out]} or [in, out, in from the provider's cache], in US dollars for a million tokens. Used where the
# provider does not say what a call cost, and to know beforehand what one could. No price is assumed for a model not in it.
PRICES = _env("IMAGINE_PRICES")

# Pictures made on the spot (a panorama for the sky, a painting, a poster), through OpenRouter's image API.
IMAGES = _env("IMAGINE_IMAGES", "off").lower() == "on"
IMAGE_MODEL = _env("IMAGINE_IMAGE_MODEL", "google/gemini-2.5-flash-image")
OPENROUTER_BASE = OPENROUTER_URL.split("/chat/completions")[0].rstrip("/")
GEN_CACHE = _env("IMAGINE_GEN_CACHE")                    # a folder to keep what was generated; memory only when unset

MAX_AUDIO_SECONDS = 30
# How long the model may stay silent before the request is given up on and tried again:
# before its first word, and between words once it has started.
FIRST_TOKEN_SECONDS = float(_env("IMAGINE_FIRST_TOKEN_SECONDS", "30"))
STALL_SECONDS = float(_env("IMAGINE_STALL_SECONDS", "15"))
SESSION_IDLE_SECONDS = 30 * 60
SESSION_SWEEP_SECONDS = 60      # how often the sessions nobody asks after are looked over for ones to let go
TURNS_PER_MINUTE = 20
EVENTS_PER_MINUTE = 6       # times a minute a world may ask the director what happens next
EVENT_GAP_SECONDS = 4.0

# True when there is no key: turns answer that no model is connected. There is no offline director.
OFFLINE = not OPENROUTER_API_KEY or MODEL.lower() in ("offline", "fallback", "none")


def use_key(key: str) -> None:
    """
    Another key from now on, or none (""). It is held here and nowhere else, and every request looks here as it is sent: one that is
    taken away stops what has not been sent yet, whatever turn it is of.
    """
    global OPENROUTER_API_KEY, OFFLINE
    OPENROUTER_API_KEY, OFFLINE = key, not key or MODEL.lower() in ("offline", "fallback", "none")


PRODUCTION = _env("IMAGINE_ENV") == "production"
STT_CACHE = _env("IMAGINE_STT_CACHE") or None


def stt_model_path(cache: str | None = STT_CACHE, model: str = STT_MODEL) -> str | None:
    """Weights already on disk for the chosen model, so that changing IMAGINE_STT_MODEL is the whole switch."""
    explicit = _env("IMAGINE_STT_MODEL_PATH")
    if explicit:
        return explicit
    prepared = Path(cache) / f"whisper-{model}" if cache else None
    return str(prepared) if prepared and (prepared / "model.bin").is_file() else None


STT_MODEL_PATH = stt_model_path()

# Who builds (#325): set from the settings. While it is Claude, no model, no picture and no paid voice is asked for.
BY_CLAUDE = False
# "Character voices" in the Mac app: whether the Mac's own voices speak where no other does. Set from the settings too, and off without the app.
MAC_VOICES = False
