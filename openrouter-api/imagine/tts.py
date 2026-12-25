"""Spoken replies, narration, and the voices of characters.

A statement that is spoken gets an audio URL straight away; the speech is synthesised in the
background and the headset's request for that URL waits for it. World statements are never
delayed by speech.

Four ways to speak, chosen by IMAGINE_TTS (see config.py):
  openrouter   OpenRouter's speech API, with the key everything else uses. Each of the language's
               voices ("gruff", "child", "narrator"...) is a provider voice plus a line of direction.
  elevenlabs   ElevenLabs directly, as before the third version. Needs ELEVENLABS_API_KEY.
  local        Kokoro on this machine's own processor, when `kokoro-onnx` and its model files are
               installed. Nothing leaves the machine and nothing is paid per line. It is loaded once,
               and makes no more lines at a time than IMAGINE_TTS_LOCAL_WORKERS says.
  mac          The voices that come with macOS, by its own `say`. Free, with no key, and nothing leaves the Mac. The Mac app uses
               them as long as "Character voices" is on (settings.py), also while Claude is the builder.
"""

from __future__ import annotations

import asyncio
import io
import json
import logging
import os
import re
import subprocess
import tempfile
import threading
import time
import uuid
import wave
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from typing import Callable

import httpx

from . import config, leave, llm, private, provider, spending

log = logging.getLogger("imagine.tts")

_KEEP_SECONDS = 5 * 60
_SPEAK_SECONDS = 25.0       # for asking OpenRouter a second time too, where that may be done (provider.py)
_clips: dict[str, tuple[float, asyncio.Task]] = {}
_said: dict[tuple[str, str | None, str], str] = {}      # (how, voice, text) -> its clip, so that a line said again is not made again

# the language's voices as (voice of an OpenAI-style speech model, how to deliver the line)
OPENROUTER_VOICES = {
    "narrator": ("sage", "A calm storyteller reading aloud, unhurried."),
    "warm": ("coral", "Warm and friendly."),
    "bright": ("nova", "Bright and upbeat."),
    "deep": ("onyx", "Deep and steady."),
    "gruff": ("ash", "Gruff and rough-edged, a little impatient."),
    "old": ("fable", "An old person: slow, creaky and kindly."),
    "young": ("alloy", "Young and quick."),
    "child": ("shimmer", "A small child, high-pitched and excited."),
    "robot": ("echo", "A machine: flat, clipped, every word evenly spaced."),
    "monster": ("onyx", "A huge monster: very low, growling, slow."),
    "whisper": ("sage", "Whispering, close and secretive."),
    "villain": ("ash", "Cold, slow and menacing."),
    "hero": ("verse", "Bold and confident."),
    "cheerful": ("ballad", "Cheerful, almost singing."),
}
LOCAL_VOICES = {
    "narrator": "bm_george", "warm": "af_heart", "bright": "af_bella", "deep": "am_onyx", "gruff": "am_fenrir", "old": "bm_lewis",
    "young": "am_puck", "child": "af_nicole", "robot": "am_echo", "monster": "am_onyx", "whisper": "af_sky", "villain": "bm_daniel",
    "hero": "am_michael", "cheerful": "af_nova",
}
# The same as voices of macOS: whichever of these is there first, how many words a minute (None: as it comes), and how high it is played.
# Those that have been in it for longest (Ralph, Junior, Zarvox, Whisper) only know their own pace, and get slower by being played lower.
MAC_VOICES = {
    "narrator": (("Daniel",), 165, 1.0),
    "warm": (("Moira", "Samantha"), None, 1.0),
    "bright": (("Karen", "Samantha"), 190, 1.04),
    "deep": (("Daniel", "Reed"), 170, 0.86),
    "gruff": (("Rocko", "Ralph"), 165, 0.95),
    "old": (("Grandpa", "Grandma"), 150, 1.0),
    "young": (("Eddy", "Tessa"), 195, 1.05),
    "child": (("Junior", "Superstar"), None, 1.08),
    "robot": (("Zarvox", "Trinoids", "Fred"), None, 1.0),
    "monster": (("Ralph", "Rocko"), None, 0.74),
    "whisper": (("Whisper",), None, 1.0),
    "villain": (("Reed", "Daniel"), 135, 0.92),
    "hero": (("Rishi", "Reed"), 180, 0.97),
    "cheerful": (("Shelley", "Flo", "Samantha"), 200, 1.05),
}
MAC_PLAIN = ("Samantha", "Daniel", "Alex", "Fred")          # for whom none of theirs is there
SAY = "/usr/bin/say"
_MAC_SECONDS = 20.0         # for one line. Its process is ended with it
_MAC_AT_ONCE = 2
_MAC_RATE = 22050
_MAC_COOLS = 10 * 60.0      # so long after a line the next one may be slow again
_mac_voices: dict[str, str] | None = None       # what is installed for English: the short name -> what `say` calls it
_mac_lane: tuple[asyncio.AbstractEventLoop, asyncio.Semaphore] | None = None
_mac_spoke = float("-inf")
_warming: set[asyncio.Task] = set()
_kokoro = None
_kokoro_failed = False
_kokoro_lock = threading.Lock()
_lane: ThreadPoolExecutor | None = None


class _NoLocalSpeech(RuntimeError):
    """The local model did not load, and why has been logged, once, by the one who tried. Or there is nothing in the line that can be said."""


def _local_ready() -> bool:
    if _kokoro is not None:
        return True
    if _kokoro_failed or not (config.TTS_LOCAL_MODEL and config.TTS_LOCAL_VOICES):
        return False
    try:
        import kokoro_onnx  # noqa: F401
    except ImportError:
        return False
    return True


def _mac_ready() -> bool:
    return os.access(SAY, os.X_OK)


def _mode() -> str:
    wanted = config.TTS_MODE
    if wanted == "elevenlabs":
        return "elevenlabs" if config.ELEVENLABS_API_KEY else "off"
    if wanted == "openrouter":
        return "openrouter" if config.OPENROUTER_API_KEY else "off"
    if wanted == "local":
        return "local" if _local_ready() else "off"
    if wanted == "mac":
        return "mac" if _mac_ready() else "off"
    if wanted == "on" or config.TTS:
        # whichever there is: the key that was asked for by name first, as before
        return "elevenlabs" if config.ELEVENLABS_API_KEY else "local" if _local_ready() else "openrouter" if config.OPENROUTER_API_KEY else "off"
    return "off"


def mode() -> str:
    """While Claude builds, a voice that costs money is not used: the one of this computer if there is one. The Mac app's own are for when there is no other."""
    found = _mode()
    if config.BY_CLAUDE and found in ("openrouter", "elevenlabs"):
        found = "local" if _local_ready() else "off"
    return "mac" if found == "off" and config.MAC_VOICES and _mac_ready() else found


def enabled() -> bool:
    return mode() != "off"


def paid() -> bool:
    """Whether each line is made somewhere else and paid for."""
    return mode() in ("openrouter", "elevenlabs")


def _voices() -> dict:
    """The table of voices, with whatever IMAGINE_TTS_VOICES says laid over it."""
    table = {name: {"voice": voice, "instructions": how} for name, (voice, how) in OPENROUTER_VOICES.items()}
    if config.TTS_VOICES:
        try:
            for name, entry in json.loads(config.TTS_VOICES).items():
                if isinstance(entry, dict) and entry.get("voice"):
                    table[name] = {"voice": str(entry["voice"]), "instructions": str(entry.get("instructions", ""))}
        except (ValueError, AttributeError):
            log.warning("IMAGINE_TTS_VOICES is not a JSON object of voices; the built-in table is used")
    return table


async def _openrouter(text: str, voice: str | None) -> bytes:
    chosen = _voices().get(voice or "narrator") or _voices()["narrator"]
    body = {"model": config.TTS_MODEL, "input": text, "voice": chosen["voice"], "response_format": "mp3"}
    if chosen.get("instructions"):
        body["instructions"] = chosen["instructions"]

    async def once() -> bytes:
        response = None
        async with httpx.AsyncClient(timeout=_SPEAK_SECONDS) as client:
            while True:
                try:
                    async with leave.to_ask("voice") as asked:
                        if not config.OPENROUTER_API_KEY:       # it was taken away while this one waited
                            raise llm.LLMError("there is no key", provider.NO_KEY, taken=False)
                        headers = {"Authorization": f"Bearer {config.OPENROUTER_API_KEY}", "Content-Type": "application/json", "X-Title": "ImagineVR"}
                        response = await client.post(config.OPENROUTER_BASE + "/audio/speech", headers=headers, json=body)
                        if response.status_code != 200:
                            raise provider.turned_away(response.status_code, response.headers, response.text, f"speech API HTTP {response.status_code}: {llm.error_detail(response.text)}")
                        asked.heard()
                        return response.content
                except llm.LLMError:
                    if response is None or response.status_code != 400 or "instructions" not in body:
                        raise
                    body.pop("instructions")        # a speech model that takes no direction still has the voice

    return await spending.beside(once, config.TTS_MODEL, _SPEAK_SECONDS)


async def _elevenlabs(text: str, voice: str | None) -> bytes:
    custom = _voices().get(voice or "") if config.TTS_VOICES else None
    voice_id = custom["voice"] if custom and len(custom["voice"]) > 12 else config.TTS_VOICE
    url = f"https://api.elevenlabs.io/v1/text-to-speech/{voice_id}?output_format=mp3_44100_64"
    async with leave.to_ask("voice") as asked, httpx.AsyncClient(timeout=20.0) as client:
        response = await client.post(
            url,
            headers={"xi-api-key": config.ELEVENLABS_API_KEY, "Content-Type": "application/json"},
            json={"text": text, "model_id": "eleven_flash_v2_5"},
        )
        response.raise_for_status()
        asked.heard()
        spending.purse.beside(None)
        return response.content


def _local_model():
    """The one local model, loaded by whoever wants it first while the others wait, and not tried again if that fails."""
    global _kokoro, _kokoro_failed
    with _kokoro_lock:
        if _kokoro is None and not _kokoro_failed:
            try:
                from kokoro_onnx import Kokoro
                _kokoro = Kokoro(config.TTS_LOCAL_MODEL, config.TTS_LOCAL_VOICES)
            except Exception:  # noqa: BLE001 - whatever is wrong with it, those waiting are told the same
                _kokoro_failed = True
                log.exception("the local speech model could not be loaded from %s and %s, and is not tried again until a restart",
                              config.TTS_LOCAL_MODEL, config.TTS_LOCAL_VOICES)
        if _kokoro is None:
            raise _NoLocalSpeech("the local speech model did not load")
        return _kokoro


def _local_lane() -> ThreadPoolExecutor:
    """
    Where local speech is made: as many threads as lines may be made at once. A line has its place until
    its thread has really done with it, whoever stops waiting, as a thread cannot be stopped.
    """
    global _lane
    if _lane is None:
        _lane = ThreadPoolExecutor(config.TTS_LOCAL_WORKERS, thread_name_prefix="kokoro")
    return _lane


def _speak_locally(text: str, voice: str | None) -> bytes:
    samples, rate = _local_model().create(text, voice=LOCAL_VOICES.get(voice or "narrator", "bm_george"), speed=1.0, lang="en-us")
    import numpy as np
    pcm = (np.clip(samples, -1.0, 1.0) * 32767).astype("<i2").tobytes()
    out = io.BytesIO()
    with wave.open(out, "wb") as clip:
        clip.setnchannels(1)
        clip.setsampwidth(2)
        clip.setframerate(int(rate))
        clip.writeframes(pcm)
    return out.getvalue()


# ---------------------------------------------------------------------------- the voices of this Mac

def _sayable(text: str) -> str:
    """An AI wrote it, and `say` takes [[...]] in it for orders. Those are left out, and whatever else could be taken for one."""
    text = re.sub(r"\[\[.*?\]\]", " ", re.sub(r"[\x00-\x1f\x7f]", " ", text))
    text = " ".join(re.sub(r"\[{2,}|\]{2,}", " ", text).split())
    return text if any(letter.isalnum() for letter in text) else ""


def _runs(process: subprocess.Popen, text: str) -> tuple[int, bytes]:
    """In a thread: until it is over, or its time is. It is gone after that, and its pipes too."""
    with process:
        try:
            out, _ = process.communicate(text.encode(), timeout=_MAC_SECONDS)
        except BaseException:
            process.kill()
            raise
    return process.returncode, out


async def _say(*how: str, text: str = "") -> bytes:
    """
    What `say` writes to its output. The words go in by its input, where nobody who lists the processes sees them. It does not outlive whoever
    waits for it. (Not by asyncio's own processes: called off while one is only just being started, along with all else, they are waited for without end.)
    """
    about = {name: os.environ[name] for name in ("HOME", "USER", "TMPDIR") if name in os.environ}
    process = subprocess.Popen([SAY, *how], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                               env={**about, "PATH": "/usr/bin:/bin", "LANG": "en_US.UTF-8"})
    said = asyncio.get_running_loop().run_in_executor(None, _runs, process, text)
    try:
        await asyncio.wait({said})
    finally:
        if not said.done():
            process.kill()
            await asyncio.wait({said})
    code, out = said.result()
    if code:
        raise RuntimeError(f"say ended with {code}")
    return out


def _installed(listed: str) -> dict[str, str]:
    """Of a line like `Rocko (English (US)) en_US    # Hello!` the short name and the whole one, English only: that of the US before that of the UK before any other."""
    found: dict[str, tuple[int, str]] = {}
    for line in listed.splitlines():
        if (said := re.match(r"(.+?)\s+(en[_-]\w+)\s+#", line)) is None:
            continue
        name, short = said[1], said[1].split(" (")[0]
        rank = {"US": 0, "GB": 1}.get(said[2][3:], 2)
        if short not in found or rank < found[short][0]:
            found[short] = rank, name
    return {short: name for short, (_, name) in found.items()}


async def _by_mac(voice: str | None) -> tuple[list[str], float]:
    """How `say` is told to speak as that one, by what is installed here, and how high it is played."""
    global _mac_voices
    if _mac_voices is None:
        _mac_voices = _installed((await _say("-v", "?")).decode("utf-8", "replace"))
    names, pace, height = MAC_VOICES.get(voice or "narrator") or MAC_VOICES["narrator"]
    name = next((_mac_voices[each] for each in (*names, *MAC_PLAIN) if each in _mac_voices), None)      # None: the one that the Mac is set to
    return [*(("-v", name) if name else ()), *(("-r", str(pace)) if pace else ())], height


def _mac_slots() -> asyncio.Semaphore:
    global _mac_lane
    loop = asyncio.get_running_loop()
    if _mac_lane is None or _mac_lane[0] is not loop:
        _mac_lane = loop, asyncio.Semaphore(_MAC_AT_ONCE)
    return _mac_lane[1]


def _played(path: Path, height: float) -> bytes:
    """What `say` wrote as a plain sound file: it leaves gaps in the head of its own that not everybody reads past."""
    with wave.open(str(path), "rb") as made:
        about, frames = made.getparams(), made.readframes(made.getnframes())
    if not frames:
        raise RuntimeError("say made no sound")
    out = io.BytesIO()
    with wave.open(out, "wb") as clip:
        clip.setparams(about._replace(framerate=int(about.framerate * height)))
        clip.writeframes(frames)
    return out.getvalue()


async def _speak_by_mac(text: str, voice: str | None) -> bytes:
    global _mac_spoke
    text = _sayable(text)
    if not text:
        raise _NoLocalSpeech("nothing in that line can be said")
    async with _mac_slots():
        how, height = await _by_mac(voice)
        with tempfile.TemporaryDirectory(prefix="imaginevr-voice-") as folder:
            path = Path(folder) / "line.wav"
            await _say(*how, "-o", str(path), "--file-format=WAVE", f"--data-format=LEI16@{_MAC_RATE}", "-f", "-", text=text)
            _mac_spoke = time.monotonic()
            return _played(path, height)


def warm() -> None:
    """
    The first line of all takes a Mac some seconds, and later ones about one. So a word that nobody hears is made of each kind of voice
    it has, one after the other. To be said as often as one likes while somebody is here to listen.
    """
    global _mac_spoke
    if mode() != "mac" or time.monotonic() - _mac_spoke < _MAC_COOLS:
        return
    _mac_spoke = time.monotonic()

    async def speaks() -> None:
        for voice in ("narrator", "gruff", "child"):
            try:
                await _speak_by_mac("Hello.", voice)
            except Exception as exc:  # noqa: BLE001 - nobody waits for it
                log.warning("the voices of this Mac are not ready: %s", private.failure(exc))
                return

    task = asyncio.create_task(speaks())
    _warming.add(task)
    task.add_done_callback(_warming.discard)


async def _synthesise(text: str, voice: str | None, how: str) -> bytes:
    """`how` is what `mode()` said when the clip was asked for, and named: it may say otherwise by now."""
    if how == "openrouter":
        return await _openrouter(text, voice)
    if how == "local":
        return await asyncio.get_running_loop().run_in_executor(_local_lane(), _speak_locally, text, voice)
    if how == "mac":
        return await _speak_by_mac(text, voice)
    return await _elevenlabs(text, voice)


def start(text: str, voice: str | None = None, admit: Callable[[], bool] | None = None) -> str | None:
    """
    Begin synthesising and return the clip id. Its ending says what kind of sound file it will be.

    A line that already has a clip, kept or still being made, is given that one. `admit` is asked before
    anything new is made, and only then: on a no, nothing is begun and there is no id. Whether the line
    is new is decided here, once, so that what is let through for nothing is never made again.
    """
    _sweep()
    how = mode()
    line = (how, voice, text)
    clip_id = _said.get(line)
    entry = _clips.get(clip_id)
    if entry is not None and not _came_to_nothing(entry[1]):
        task = entry[1]
    else:
        if admit is not None and not admit():
            return None
        clip_id = uuid.uuid4().hex + (".wav" if how in ("local", "mac") else ".mp3")
        task = asyncio.create_task(_synthesise(text, voice, how))
        task.add_done_callback(_over)
        _said[line] = clip_id
    _clips[clip_id] = (time.monotonic(), task)
    return clip_id


def _came_to_nothing(task: asyncio.Task) -> bool:
    return task.done() and (task.cancelled() or task.exception() is not None)


def _over(task: asyncio.Task) -> None:
    """Says once why a line could not be spoken, whether or not anyone ever asks to hear it."""
    if not task.cancelled() and task.exception() is not None and not isinstance(task.exception(), (_NoLocalSpeech, leave.NotWanted)):
        log.error("speech synthesis failed: %s", private.failure(task.exception()))


def media_type(clip_id: str) -> str:
    return "audio/wav" if clip_id.endswith(".wav") else "audio/mpeg"


async def fetch(clip_id: str) -> bytes | None:
    entry = _clips.get(clip_id)
    if entry is None:
        return None
    task = entry[1]
    # shared by everyone waiting for this line: one of them hanging up leaves it be for the rest
    await asyncio.wait({task})
    return None if _came_to_nothing(task) else task.result()      # a failed clip is just silence


def forget() -> None:
    """All that was said. What is still being made is called off."""
    for _made, task in _clips.values():
        task.cancel()
    _clips.clear()
    _said.clear()


def _sweep() -> None:
    cutoff = time.monotonic() - _KEEP_SECONDS
    # one still being made stays however long it takes, or the next to say the line would have it made twice over
    for clip_id in [c for c, (made, task) in _clips.items() if made < cutoff and task.done()]:
        _clips.pop(clip_id, None)
    for line in [k for k, clip_id in _said.items() if clip_id not in _clips]:
        _said.pop(line, None)
