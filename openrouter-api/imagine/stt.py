"""Speech to text using local CPU faster-whisper only. Audio never goes to a provider."""

from __future__ import annotations

import asyncio
import logging
import struct
import threading
import time
import io
import wave
from pathlib import Path
from typing import Callable

from . import config

log = logging.getLogger("imagine.stt")

_model = None
_model_lock = threading.Lock()
unready = ""        # why nothing that is said can be made out, for the player, or "" when it can (service.py)

# Whisper tends to invent these when given silence or noise.
_HALLUCINATIONS = {
    "", "you", "thank you", "thanks", "thank you.", "thanks for watching", "thanks for watching!",
    "bye", "bye.", ".", "uh", "um", "so", "okay", "ok",
}
# Of those, what people do say to somebody who has just spoken to them. It is an answer only when it was surely speech:
# these are still the first words Whisper finds in a noise.
_REPLIES = {"thank you", "thanks", "bye", "okay", "ok"}
# A few seconds of a speech that everybody may use (Kennedy's inaugural address, 1961, a work of the US government), as the 16 kHz
# samples and nothing else, and what is said in it. Not a .wav: those are in Git LFS here, and a checkout without that would have none.
_KNOWN, _KNOWN_WORDS = Path(__file__).with_name("known.pcm"), "your country can do for you"
_SURELY = 0.4       # the most a reply's no_speech_prob may be; 0.7 for anything else
# Below this the recogniser is unsure of a part of what it made out (its own mean log probability of the words of that part), and whoever can
# show it asks once (#185). Measured with base.en on 160 recordings that this Mac's `say` spoke, clean, in noise, faint and cut short: of 47 with
# a word wrong 8 were below it, of 113 right ones 2. It is a weak sign: "fifteen" for "fifty" is made out as surely as anything.
UNSURE = -0.5

# Bias the decoder towards the words people actually say here.
_PROMPT = ("ImagineVR voice commands: put me in a city at night. Give me a new gun. Put a ray gun in front of my face. "
           "Make the sheep massive. Put seventeen pigs in front of me. Let me ride a dragon. Fill it with zombies.")


def wav_seconds(data: bytes) -> float:
    """Duration of a PCM WAV from its header. Returns 0 for anything unreadable."""
    try:
        with wave.open(io.BytesIO(data)) as wav:
            if (wav.getnchannels(), wav.getframerate(), wav.getsampwidth()) != (1, 16000, 2):
                return 0.0
            frames = wav.getnframes()
            if len(wav.readframes(frames)) != frames * 2:
                return 0.0
            return frames / 16000
    except (wave.Error, EOFError, ValueError):
        return 0.0


def _samples(pcm: bytes):
    import numpy as np

    return np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0


def wav_to_samples(data: bytes):
    """Decode a PCM WAV to 16 kHz mono float32, the format Whisper expects.

    Done by hand so transcription does not depend on an audio-decoding library.
    """
    import numpy as np

    if data[:4] != b"RIFF" or data[8:12] != b"WAVE":
        raise ValueError("not a WAV file")
    pos, fmt, pcm = 12, None, None
    while pos + 8 <= len(data):
        chunk_id, size = data[pos:pos + 4], struct.unpack("<I", data[pos + 4:pos + 8])[0]
        body = data[pos + 8:pos + 8 + size]
        if chunk_id == b"fmt ":
            fmt = struct.unpack("<HHIIHH", body[:16])
        elif chunk_id == b"data":
            pcm = body
            break
        pos += 8 + size + (size & 1)
    if fmt is None or pcm is None:
        raise ValueError("WAV is missing its format or data")
    audio_format, channels, rate, _byte_rate, _align, bits = fmt
    if audio_format == 1 and bits == 16:
        samples = np.frombuffer(pcm[: len(pcm) // 2 * 2], dtype="<i2").astype(np.float32) / 32768.0
    elif audio_format == 1 and bits == 8:
        samples = (np.frombuffer(pcm, dtype=np.uint8).astype(np.float32) - 128.0) / 128.0
    elif audio_format == 3 and bits == 32:
        samples = np.frombuffer(pcm[: len(pcm) // 4 * 4], dtype="<f4").astype(np.float32)
    else:
        raise ValueError(f"unsupported WAV encoding (format {audio_format}, {bits} bits)")
    if channels > 1:
        samples = samples[: len(samples) // channels * channels].reshape(-1, channels).mean(axis=1)
    if rate != 16000 and len(samples) > 1:
        target = int(round(len(samples) * 16000 / rate))
        samples = np.interp(
            np.linspace(0.0, len(samples) - 1, target), np.arange(len(samples)), samples
        ).astype(np.float32)
    return samples


def _open(folder: str | None):
    from faster_whisper import WhisperModel

    started = time.perf_counter()
    model = WhisperModel(
        folder or config.STT_MODEL,
        device="cpu", compute_type="int8", cpu_threads=4, num_workers=1,
        download_root=config.STT_CACHE, local_files_only=bool(folder),
    )
    log.info("whisper %s loaded in %.1fs", config.STT_MODEL, time.perf_counter() - started)
    return model


def _load_model():
    global _model
    with _model_lock:
        if _model is None:
            _model = _open(config.STT_MODEL_PATH)
    return _model


class Deaf(RuntimeError):
    """It opens, and does not make out what everybody can."""


def take(folder: Path, settle: Callable[[], Path] | None = None) -> None:
    """
    Puts the weights in that folder to use, once the recogniser has opened with them and made out the recording that comes with
    the server. If it does not, this raises, and what was in use stays. `settle` moves them to where they are to stay before they
    are used. It asks nobody, and whoever speaks meanwhile is heard when it is done.
    """
    global _model
    with _model_lock:
        model = _open(str(folder))
        if _KNOWN_WORDS not in _bare(_hear(model, _samples(_KNOWN.read_bytes()))):
            raise Deaf("it did not make out the recording that it was given")
        config.STT_MODEL_PATH, _model = str(settle() if settle else folder), model


def warm_up() -> None:
    """Load the model at startup so the first request is not slow."""
    if config.STT == "local":
        _load_model()


def _bare(text: str) -> str:
    return text.lower().strip(" .!?")


def _transcribe_local(wav: bytes, hint: str = "", replying: bool = False, doubt: list[float] | None = None) -> str:
    return _hear(_load_model(), wav_to_samples(wav), hint, replying, doubt)


def _hear(model, samples, hint: str = "", replying: bool = False, doubt: list[float] | None = None) -> str:
    segments, _info = model.transcribe(
        samples,
        language="en",
        beam_size=config.STT_BEAM,
        vad_filter=True,
        vad_parameters={"min_silence_duration_ms": 400},
        initial_prompt=(_PROMPT + " " + hint).strip(),
        condition_on_previous_text=False,
        without_timestamps=True,
    )
    kept = [s for s in segments if s.no_speech_prob < (_SURELY if replying and _bare(s.text) in _REPLIES else 0.7)]
    if doubt is not None:
        doubt.extend(s.avg_logprob for s in kept)
    parts = [s.text.strip() for s in kept]
    return " ".join(p for p in parts if p).strip()


async def transcribe(wav: bytes, hint: str = "", replying: bool = False, doubt: list[float] | None = None) -> str:
    """Return what was said, or an empty string when nothing intelligible was heard.

    `hint` is a sentence naming what the user is likely to talk about (what is in their world):
    Whisper leans towards words it has just read, so "the cheap" comes out as "the sheep".
    `replying`: it is said to a character, who is told an "OK" or a "thanks" that the builder is spared.
    `doubt`: is given how sure the recogniser was of each part (see UNSURE).
    """
    started = time.perf_counter()
    if config.STT != "local":
        raise RuntimeError("Only local Whisper transcription is supported")
    text = await asyncio.to_thread(_transcribe_local, wav, hint, replying, *(() if doubt is None else (doubt,)))
    log.info("transcribed %.1fs of audio in %.2fs", wav_seconds(wav), time.perf_counter() - started)
    if _bare(text) in _HALLUCINATIONS and not (replying and _bare(text) in _REPLIES):
        return ""
    return text
