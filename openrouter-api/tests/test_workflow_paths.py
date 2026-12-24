"""A change to anything the server tests read runs them on GitHub, and a change to the documentation does not."""

import runpy

import pytest

from workflow_paths import ROOT, filters, watched

CLIENT = "client/Assets/ImagineVR/"
# every file outside openrouter-api and shared that the tests, or a script they run, read
READ = [CLIENT + name for name in (
    "Tests/GameChecked.txt", "Tests/OutcomesSent.txt", "Tests/PlaybooksSent.txt", "Tests/Refined.txt", "Tests/RoomsSent.txt",
    "Resources/CatalogVersion.txt", "Resources/ImagineSettings.asset", "Resources/LibraryV3.json",
    "Scripts/App/Conductor.cs", "Scripts/Core/Statement.cs", "Scripts/Library/Assets.HeldExpansion.cs", "Scripts/Net/ImagineSettings.cs",
    "Scripts/Net/TurnClient.cs", "Scripts/World/Rules.cs", "Scripts/World/StructureSystem.cs", "Scripts/World/TerrainSystem.cs", "Scripts/World/World.cs",
)] + ["scripts/catalog.py", "scripts/catalog_additions.json", "scripts/library_v3.py"]
UNREAD = ["README.md", "AGENTS.md", "HELD_ITEMS.md", "docs/index.md", CLIENT + "Scripts/World/Maker.cs",
          "client/ProjectSettings/ProjectVersion.txt", "scripts/check.sh", ".github/workflows/test-unity-client.yml"]


def test_both_events_watch_the_same_paths():
    assert filters()["push"] == filters()["pull_request"]


@pytest.mark.parametrize("event", ["push", "pull_request"])
def test_what_the_tests_read_is_watched_and_documentation_is_not(event):
    patterns = filters()[event]
    assert [name for name in READ if not (ROOT / name).is_file()] == []
    assert [name for name in READ if not watched(name, patterns)] == []
    assert [name for name in UNREAD if watched(name, patterns)] == []


def test_what_the_catalog_check_reads_is_watched():
    # it runs in a process of its own, where conftest.py cannot see what it opens
    script = runpy.run_path(str(ROOT / "scripts" / "catalog.py"), run_name="listed")
    for path in (script["CATALOG"], script["VERSION_FILE"], script["ADDITIONS"]):
        assert watched(path.relative_to(ROOT).as_posix(), filters()["push"]), path
