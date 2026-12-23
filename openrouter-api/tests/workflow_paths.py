"""Which files of the repository the backend workflow watches, read from the workflow itself."""

import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WORKFLOW = ".github/workflows/test-openrouter-api.yml"


def filters() -> dict[str, list[str]]:
    """The `paths` of each event that has them. Only the little of YAML that a list of quoted paths needs."""
    found: dict[str, list[str]] = {}
    event, listing = "", False
    for line in (ROOT / WORKFLOW).read_text(encoding="utf-8").splitlines():
        if key := re.fullmatch(r"  (\w+):", line):
            event, listing = key[1], False
        elif line == "    paths:":
            listing = True
        elif listing and (item := re.fullmatch(r"      - '(.+)'", line)):
            found.setdefault(event, []).append(item[1])
        else:
            listing = False
    return found


def watched(path: str, patterns: list[str]) -> bool:
    """As GitHub matches them: `**` is anything at all, `*` stops at a slash."""
    return any(re.fullmatch(re.escape(pattern).replace(r"\*\*", ".*").replace(r"\*", "[^/]*"), path) for pattern in patterns)
