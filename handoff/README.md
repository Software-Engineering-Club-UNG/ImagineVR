# Handoff: 68 tickets (#33 to #100), stopped part way on 2026-12-22

TEMPORARY. Whoever picks this up deletes this folder and every issue comment marked `swarm4-handoff` once they have read them, so that nothing here goes stale (commands at the end).

## Where things stand
- `swarm4/integration` is the branch to build on: `main` at 6725fea plus the finished, reviewed lanes. Merged so far: #45 #46 #47 #48 #93 (lane server-edges) and #52 #55 #56 #57 #99 (lane client-small).
- Eight lanes stopped part way, each on its own branch and NOT yet reviewed or merged. `handoff/lanes/<lane>.md` says what is done, what is unproven and the next step, per ticket; the same text is a comment on each issue.

| Branch | Tickets | Model used |
|---|---|---|
| swarm4/server-turn | #35 #36 #37 #38 #39 #41 #42 | Opus |
| swarm4/server-memory | #33 #34 #43 #44 | Opus |
| swarm4/saves | #59 #60 #61 #62 #63 | Opus |
| swarm4/rules | #65 #66 #67 #68 #77 #80 | Opus |
| swarm4/objects | #40 #69 #71 #72 #75 | Opus |
| swarm4/roads | #73 #76 | Opus |
| swarm4/snapshots | #94 #95 #100 | Sonnet |
| swarm4/games (already contains server-edges) | #74 #78 #79 | Sonnet |

- Not started, no headset needed: #81 #83 #84 #85 #89 #90 #91 #92. They build on the lanes above, so merge those first. Suggested: #83 then #84 then #85 (stop, undo, recovery; needs saves #59 #61 and #57); #81 and #89 to #91 on server-turn's structure; #92 last. All are Opus work.
- On hold by the user ("anything that requires a headset do NOT touch"): #49 #50 #51 #53 #54 #58 #64 #70 #82 #86 #87 #88 #96 #97 #98. Each asks for a Quest check in its own text. #96 cannot be done without one. #54 is a P0: holding X, as the offline message says to, clears the world.

## Picking it up
1. Make a work folder outside the repo, export `SWARM_DIR` (that folder) and `IMAGINE_REPO` (the main checkout). Copy `BRIEF.md` and `tools/` there, fetch the issues to `$SWARM_DIR/issues/<n>.md`, and add a worktree per lane at `$SWARM_DIR/wt/<lane>`.
2. Unity lanes: mirror a worktree into `$SWARM_DIR/lane` and `$SWARM_DIR/lane2`, then `cp -cR $IMAGINE_REPO/client/Library` into each `client/` (copy-on-write, almost no disk).
3. `ucheck.py <worktree> play` runs every Unity test split over both lanes in about a minute; `cscheck.py <worktree>` compiles in 2 seconds without Unity.
4. Finish each lane from its note, review its diff, merge to integration one at a time, and run both suites after each merge.

## Traps
- NEVER `git stash` with several worktrees: the stash is shared and agents took each other's work.
- 8 GB of memory: two Unity instances at the very most.
- Expect merge conflicts: `turn.py`, `language.py`, `v3.py`, `joints.py` (server-turn with server-memory); `ObjectSystem.cs`, `PropSystem.cs`, `Things.cs`, `World.cs`, `Saves.State.cs` (objects with roads and saves); `Rules.cs` (rules with roads); `PlaySystem.cs` (rules with objects); `quest.ndjson` (rules with server-edges); `ImagineApp.cs` (snapshots with client-small).
- `swarm4/integration` itself: 348 server tests pass; Unity: ALL: 260 of 260 passed over 34 classes.
- No unfinished lane has a full green Unity run. server-memory saw `MovementTests.LightThingsFloatHeavyThingsSinkAndTheUserSwims` fail ("no prop iron"); roads has a real failure in #73; games has one failing bowling test; objects fails 2 of 5 `OpeningTests` (#75).
- `ServerStateTests` (client-small, already merged) builds a whole ImagineApp: when snapshots is merged, set `ImagineApp.DataFolder` in it, or it rotates the real autosaves.
- Baselines: `main` has 255 server and 250 Unity tests, all passing.
- #93's smoke suite has never run against a real model, and #100's workflow needs a licensed Unity runner; neither exists here.

## Clean up when picked up
```
R=Software-Engineering-Club-UNG/ImagineVR
gh api --paginate "repos/$R/issues/comments?per_page=100" --jq '.[] | select(.body | contains("<!-- swarm4-handoff -->")) | .id' | while read id; do gh api -X DELETE "repos/$R/issues/comments/$id"; done
git rm -r handoff && git commit -m "Handoff picked up"
```
