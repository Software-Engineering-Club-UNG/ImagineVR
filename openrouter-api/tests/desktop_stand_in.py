"""desktop_service.py as it is, with only the speech library, its weights and the addresses outside replaced: what test_desktop_service.py starts
where the real one would need the network or 145 MB. The stand-ins are put in here, by this file being run, and nothing in the product knows of them.

    python tests/desktop_stand_in.py '{"speech": "ready", "provider": "http://127.0.0.1:1234", ...}' [path of desktop_service.py]
"""

import hashlib
import io
import json
import os
import runpy
import sys
import time
import types
import wave
from pathlib import Path


def library(how: str, words: str):
    """faster_whisper, as far as stt.py uses it: `ready`, `slow` (it never gets there), `broken`, `deaf`, or a number of seconds that it takes."""
    known = Path(__file__).resolve().parent.parent / "imagine" / "known.pcm"

    class WhisperModel:
        def __init__(self, folder, **_):
            if how == "broken":
                raise RuntimeError("cannot open the marker-of-what-was-said file")
            time.sleep(600 if how == "slow" else 0 if how in ("ready", "deaf") else float(how))
            (Path(folder) / "model.bin").read_bytes()

        def transcribe(self, samples, **_):
            said = "Ask not what your country can do for you." if len(samples) * 2 == known.stat().st_size and how != "deaf" else words
            return iter([types.SimpleNamespace(text=" " + said, no_speech_prob=0.0, avg_logprob=-0.1)]), None

    module = types.ModuleType("faster_whisper")
    module.WhisperModel = WhisperModel
    return module


def main() -> None:
    how = json.loads(sys.argv[1])
    launcher = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parent.parent / "desktop_service.py"
    sys.dont_write_bytecode = True
    os.environ["PYTHON_DOTENV_DISABLED"] = "1"
    sys.path.insert(0, str(launcher.parent))
    sys.modules["faster_whisper"] = None if how.get("speech") == "gone" else library(how.get("speech", "ready"), how.get("spoken", "put a red ball in front of me"))      # None: it cannot be imported
    from imagine import config, weights

    base = how.get("provider", "http://127.0.0.1:9")      # where nobody answers
    config.OPENROUTER_URL, config.OPENROUTER_BASE = base + "/chat/completions", base
    config.use_key(how.get("key", ""))
    weights.SOURCE, weights.PAUSES = base + "/weights/", (0.05, 0.05)
    weights.FILES = {name: tuple(entry) for name, entry in how["files"].items()} if "files" in how else weights.FILES
    if "speech_data" in how:
        # A copy private to this test. It exercises normal speech startup without real weights.
        pretend = b"scripted speech"
        folder = weights.own(Path(how["speech_data"]))
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "model.bin").write_bytes(pretend)
        weights.FILES = {"model.bin": (len(pretend), hashlib.sha256(pretend).hexdigest())}
    if how.get("voice_sample"):
        from imagine import tts

        def voice_sample(_text, _voice):
            out = io.BytesIO()
            with wave.open(out, "wb") as clip:
                clip.setparams((1, 2, 8000, 0, "NONE", "not compressed"))
                clip.writeframes((b"\x80\x00" * 10 + b"\x80\xff" * 10) * 440)
            return out.getvalue()

        config.TTS_MODE = "local"
        tts._local_ready = lambda: True
        tts._speak_locally = voice_sample
    if "free" in how:
        weights.free = lambda _folder: how["free"]
    if "claude" in how:             # its limits, so that a test need not wait three minutes
        from imagine import claude
        for name, value in how["claude"].items():
            setattr(claude, name, value)
    if "hosting" in how:            # so many seconds, and then its thread falls over
        from imagine import hosted
        looks, begun = hosted.Hosting.look, time.monotonic()

        def look(self):
            if time.monotonic() - begun > how["hosting"]:
                raise RuntimeError("the marker of what was being said")
            looks(self)
        hosted.Hosting.look = look
    sys.argv = [str(launcher)]
    runpy.run_path(str(launcher), run_name="__main__")


if __name__ == "__main__":
    main()
