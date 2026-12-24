"""Where the weights of the speech recogniser are on this machine. Nothing here fetches them, and those of others are only read."""

from __future__ import annotations

import os
from pathlib import Path

REPOSITORY, REVISION = "Systran/faster-whisper-base.en", "3d3d5dee26484f91867d81cb899cfcf72b96be6c"
# each file of it and how many bytes it has
FILES = {"config.json": 2227, "model.bin": 145_216_508, "tokenizer.json": 2_128_466, "vocabulary.txt": 422_309}


def own(data: Path) -> Path:
    """Where the app's own are."""
    return data / "speech" / f"base.en-{REVISION[:12]}"


def shared() -> Path:
    """Where the tools of Hugging Face keep them, if anything on this machine has used them."""
    home = Path(os.environ.get("HF_HOME") or Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache") / "huggingface")
    return Path(os.environ.get("HF_HUB_CACHE") or home / "hub") / ("models--" + REPOSITORY.replace("/", "--")) / "snapshots" / REVISION


def whole(folder: Path) -> bool:
    """Whether every file is there and as long as it should be."""
    try:
        return all((folder / name).stat().st_size == size for name, size in FILES.items())
    except OSError:
        return False


def find(data: Path) -> Path | None:
    return next((folder for folder in (own(data), shared()) if whole(folder)), None)
