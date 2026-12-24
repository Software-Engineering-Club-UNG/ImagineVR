"""desktop_service.py as it is, with only the speech library, its weights and the addresses outside replaced: what test_desktop_service.py starts
where the real one would need the network or 145 MB. The stand-ins are put in here, by this file being run, and nothing in the product knows of them.

    python tests/desktop_stand_in.py '{"speech": "ready", "provider": "http://127.0.0.1:1234", ...}' [path of desktop_service.py]
"""

import json
import os
import runpy
import sys
import time
import types
from pathlib import Path


def library(how: str):
    """faster_whisper, as far as stt.py uses it: `ready`, `slow` (it never gets there), `broken`, or a number of seconds that it takes."""
    class WhisperModel:
        def __init__(self, folder, **_):
            if how == "broken":
                raise RuntimeError("cannot open the marker-of-what-was-said file")
            time.sleep(600 if how == "slow" else 0 if how == "ready" else float(how))
            self.folder = Path(folder)
            if (self.folder / "model.bin").read_bytes()[:4] == b"bad!":
                raise RuntimeError("this is no model")

        def transcribe(self, _samples, **_):
            return iter([types.SimpleNamespace(text=" put a red ball in front of me", no_speech_prob=0.0)]), None

    module = types.ModuleType("faster_whisper")
    module.WhisperModel = WhisperModel
    return module


def main() -> None:
    how = json.loads(sys.argv[1])
    launcher = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parent.parent / "desktop_service.py"
    sys.dont_write_bytecode = True
    os.environ["PYTHON_DOTENV_DISABLED"] = "1"
    sys.path.insert(0, str(launcher.parent))
    sys.modules["faster_whisper"] = library(how.get("speech", "ready"))
    from imagine import config, weights

    base = how.get("provider", "http://127.0.0.1:9")      # where nobody answers
    config.OPENROUTER_URL, config.OPENROUTER_BASE = base + "/chat/completions", base
    config.use_key(how.get("key", ""))
    weights.FILES = {name: tuple(entry) if isinstance(entry, list) else entry for name, entry in how["files"].items()} if "files" in how else weights.FILES
    sys.argv = [str(launcher)]
    runpy.run_path(str(launcher), run_name="__main__")


if __name__ == "__main__":
    main()
