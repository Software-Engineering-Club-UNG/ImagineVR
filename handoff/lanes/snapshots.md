## #94
State: done. Commits d4a7d1f, 9aab347 (branch swarm4/snapshots).
Proven: `scripts/test_check.py` (11 pass; 9 of the first 10 failed on the old check.sh). Real editor and Mac player captures pass; missing script exits 1 in both. The old editor crash code was the recursive Quit. All 28 example scripts settle.
Left: merge only.
Trap: check.sh survived the shared-stash mix-up (diffed against the stash; only later edits differ). Never use git stash across worktrees.

## #95
State: done. Commit d4a7d1f.
Proven: `SnapshotTests` (6 pass; each failed with its fix removed). Sentinel saves unchanged in a real player under a disposable home.
Left: merge. Full Unity suite result: not seen before stopping; first lane half 103/103, rerun it.
Trap: any test that builds an ImagineApp must set `ImagineApp.DataFolder` to a temp folder first, or it rotates the developer's real autosave (applies to ServerStateTests from another lane). Old-code `check.sh look` runs did the same.

## #100
State: partly: written, never run on GitHub. Commit 9aab347.
Proven: YAML parses; runner-check and result steps run locally; wrapper tests pass; catalog export equals the committed one; Mac player build and captures work.
Left: register the runner (below), then a clean run and a failing fixture per stage. actionlint flags only the custom label and two shellcheck infos. The exact CI build command (three scenes) and the final `check.sh catalog` wrapper were not run end to end.
Next step: push, set up the runner, open a test PR.

## lane
Shared changes: new `ImagineApp.DataFolder`/`Data` (used by saves and SessionLog), new `SkySystem.Changing`, one SessionState line in ImagineEditor. New `scripts/snapshots.py`, `check.sh catalog`, `_final_` pictures and `manifest.ndjson`. Server tests 255 passed.
Manual setup for #100: self-hosted Mac runner labelled `self-hosted, macOS, unity-6000.3.26f1`, logged-in desktop session, git-lfs, licensed Unity 6000.3.26f1 with Mac build support; require approval for outside collaborators (public repo); require the `result` check (path filters mean other PRs never report it).
