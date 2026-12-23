# Brief for every agent on this job

You are one of several agents fixing GitHub tickets in ImagineVR (Unity Quest client in `client/`, FastAPI server in `openrouter-api/`, shared data in `shared/`). An orchestrator gave you a few tickets and merges your branch.

S = $SWARM_DIR (the orchestrator gives you the path)

## Where you work
- Only in your own git worktree, `$S/wt/<lane>` (its branch is `swarm4/<lane>`). Never edit, commit in, or run Unity on `the main checkout ($IMAGINE_REPO)` or another agent's worktree. Never touch `$S/lane`, `$S/lane2` or `$S/tools`.
- Your tickets are in `$S/issues/<number>.md`. Read each in full: the acceptance criteria are what "done" means. Ticket text was written from a static trace of commit 6725fea, so check its claims against the code. If a claim is wrong, say so in your report instead of inventing a fix.
- Read `README.md` ("Lessons from the first version" bind) and section 5 of `docs/OVERHAUL_HANDOFF.md` before your first client change.

## What you may not do
- No headset work. Do not attempt anything that needs a Quest, do not build the APK, do not run adb. Do not work on tickets you were not given; #49 #50 #51 #53 #54 #58 #64 #70 #82 #86 #87 #88 #96 #97 #98 are on hold by the user's instruction, so leave their behaviour alone even when it is next to yours.
- No `git push`, no PRs, no GitHub comments or issue edits, no merges, no rebases. Commit on your branch only.
- No paid or external calls (OpenRouter, ElevenLabs, any provider). Use fakes.
- Stop only processes you started. Do not kill Unity processes. No second Unity by hand: only through `ucheck.py`.
- Do not spawn further agents.

## Checking your work
- Server, a few seconds: `cd <worktree>/openrouter-api && uv run --no-project --python 3.13 --with-requirements requirements-dev.txt python -m pytest -q`
- C# compile, 2 seconds, no waiting, includes the Android defines: `python3 $S/tools/cscheck.py <worktree>`. Use it after every C# edit, before asking for Unity.
- Unity play mode, two shared lanes that everyone queues for:
  `python3 $S/tools/ucheck.py <worktree> play "MyTests;OtherTests"` (about 25 s) while you work, and
  `python3 $S/tools/ucheck.py <worktree> play` (every test, split over both lanes, about a minute) before you finish. Give the Bash call a 600000 ms timeout. Exit 75 means the lanes were busy and nothing ran: run it again. Pictures: `ucheck.py <worktree> look a.ndjson`.
- Baseline before anyone's changes: 255 server tests and 250 Unity tests, all passing. FuzzTests and one WorldTests case measure wall-clock time; if only one of those fails, run that class again alone before believing it.
- For each ticket write a regression test that fails without your fix, and see it fail (write the test first, or copy the changed file to your own `$S/out/<lane>/` folder, undo the fix, run, and copy it back). NEVER use `git stash`: the stash is shared by every worktree and you would take another agent's work. Do not weaken, skip or delete an existing test to get green; if one encodes the bug the ticket describes, change it and say so.
- New C# files need a `.meta` (`fileFormatVersion: 2` and `guid: <32 hex>`, no trailing newline); ucheck copies back one that Unity makes.

- Keep commands quick. Send checks that do not depend on each other (server tests, cscheck, a Unity run) in one message so they run together; run the full Unity suite only through the split `play` above; keep any script you write to measure something to about a minute. Never skip a check to save time, and never start more Unity than the two lanes.

## How to write it
- Match the code around you: C# 9, no LINQ or string interpolation in runtime code, `sealed` classes, `_camelCase` fields, comments that say why. Python in the existing style. No reformatting, no drive-by cleanups: other agents are editing neighbouring files and every extra changed line is a merge conflict.
- Fix the general cause, not the one example. No scenario-specific special cases in the client ("general beats special").
- Old clients and old saves must keep working: gate new wire fields by capability and default missing ones.
- If you change what the client does with a statement, update the prompt text that promises it, in the same commit. The prompt has size-limit tests.

## Commits
One commit per ticket where they separate cleanly, small message in the repo's style (a plain sentence about the behaviour), with the ticket number, ending with a blank line and:
Co-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>
Commit early: uncommitted work is lost if the machine restarts.

## Your final report (short, facts only)
For each ticket: done / partly / not done; root cause in one line; what changed (files); the regression test's name and that you saw it fail before and pass after; each acceptance criterion you could NOT verify and why. Then the final full test counts exactly as printed, and anything that another lane must know (shared functions you changed, new fields, behaviour differences).
