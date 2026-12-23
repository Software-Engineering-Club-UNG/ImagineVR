"""The quest and the coin trail are played through in Unity (ExamplesTests, SavesStateTests) as the headset gets
them: the repaired lines, not the written ones. Unity cannot run the checker, so they are kept beside its tests,
and held here to what the checker says today. To write them again: python tests/test_adventures.py
"""

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))      # run by hand, the package is not on it

from test_prompts import ROOT, checker, parse_line

PLAYED = ("quest", "surprise")
KEPT = ROOT / "client" / "Assets" / "ImagineVR" / "Tests" / "AdventuresRepaired.txt"


def repaired() -> str:
    out = []
    for name in PLAYED:
        lines = [line for line in (ROOT / "shared" / "playbook" / f"{name}.ndjson").read_text(encoding="utf-8").splitlines() if line.strip()]
        check = checker()
        out.append(f"# {name}")
        out += [json.dumps(check.check(parse_line(line), strict=True), separators=(",", ":")) for line in lines[1:]]
    return "\n".join(out) + "\n"


def test_unity_plays_the_adventures_as_the_server_sends_them():
    assert KEPT.read_text(encoding="utf-8") == repaired(), "run: python tests/test_adventures.py"


if __name__ == "__main__":
    KEPT.write_text(repaired(), encoding="utf-8")
