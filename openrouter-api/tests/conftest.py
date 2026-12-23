"""A test that reads a file the backend workflow does not watch fails, or a change to that file alone would go untested.

This sees what the tests' own process opens. What a script they run opens is listed in test_workflow_paths.py.
"""

import os
import subprocess
import sys

from workflow_paths import ROOT, WORKFLOW, filters, watched

# only what is committed: a virtual environment or a cache may well lie inside the repository
TRACKED = set(subprocess.run(["git", "-C", str(ROOT), "ls-files"], capture_output=True, text=True).stdout.splitlines())
PATTERNS = filters()["push"]
PREFIX = str(ROOT) + os.sep


def _opened(event: str, args: tuple) -> None:
    if event != "open" or not isinstance(args[0], (str, bytes, os.PathLike)) or set(args[1] or "") & set("wax"):
        return
    path = os.path.abspath(os.fsdecode(args[0]))
    if path.startswith(PREFIX):
        name = path[len(PREFIX):].replace(os.sep, "/")
        if name in TRACKED and not watched(name, PATTERNS):
            raise AssertionError(f"a server test reads {name}, which {WORKFLOW} does not watch: add it to both `paths` lists")


sys.addaudithook(_opened)
