## #33
**State:** code done, full Unity run not clean (see lane). Commit b65f6a2.
**Cause:** the headset sends the user home on every kind of `clear`; the server went on stamping the old pose.
**Proven:** `test_frames.py` (ordinary and full clear, a clear half way, no clear, deferred placements, rooms, pass prompts), seen failing before the fix. Unity `FrameTests.AfterAClearThingsStandRoundTheUserWhoIsHome` plays the sent lines: passes, and with the old server's lines puts the cube at [104,0,30].
**Next step:** the merge described under lane.
**Trap:** `shared/frame-cases.json` holds the exact lines sent. After a deliberate change, run `python tests/test_frames.py` from `openrouter-api` with `PYTHONPATH=.:tests` to rewrite it.

## #34
**State:** code done, same caveat. Commit 9a71f25.
**Proven:** round trips from moved and turned poses in `test_frames.py`, seen failing before. Unity `FrameTests.APlaceWrittenBackFromElsewhereIsTheSamePlace` compares rows, boards, roads, a pushing zone and a room: passes, and fails with the old server's lines.
**Left, not fixed:** a very large thing spawned without `at` is moved back by the headset by its footprint, which the server does not know; a `ring` seen from another heading starts at another angle; a scatter's `area` turns only to the nearest quarter; the headset's save ledger can keep an old `frame` on merged `hud` or `terrain` (by reading, not tested).
**Next step:** decide whether those need tickets.

## #43
**State:** code done, same caveat. Commit 440ce1b.
**Proven:** `shared/target-cases.json` (25 cases, 30 names) passes in `test_targets.py` and Unity `TargetTests`. The group tint test was seen failing before on the server.
**Client change:** `climb` in a `modify` now reaches the whole family, like every other field.
**Left, not fixed:** `remove` on the headset also takes "id.part" pieces; the server forgets only the exact id.
**Next step:** rerun TargetTests after merging any change to `Rules.cs`, `ObjectSystem.Modify.cs` or the catalog.
**Trap:** things given survive an ordinary clear, on both sides.

## #44
**State:** code done, same caveat. Commits 1b4acad, 33f3619.
**Proven:** `test_dialogue.py` reads the generated NPC prompts across full and ordinary clears, removal, replacement, tint, a respawn of the same character, and one who leaves while speaking. The leak cases were seen failing before.
**Rule chosen:** the same name or persona on a respawn is the same person; a `modify` ends the dialogue only if it changes the persona and does not keep the name.
**Next step:** the merge described under lane.

## lane
Branch `swarm4/server-memory`, tree clean. Server tests: 349 passed. Prompts unchanged.

**Unity, unproven:** first half of the full run 136 of 137; `MovementTests.LightThingsFloatHeavyThingsSinkAndTheUserSwims` failed with "no prop iron". Cause unknown: run it alone, then after FrameTests and TargetTests in case they leave something behind. The second half never ran.

**Merging with `swarm4/server-turn`** (dry merge) conflicts in two places:
- `language.py`, `check` is split into `repair` and `commit`: the `wind_dir` line goes in `repair`; `self.frame = None` for a `clear` goes in `commit`, after `world.apply`.
- `v3.py`, `_modify_v3`: keep their `name = self.called(...)` and my `travels = any(... self.world.targets(name))`.

Dry merges with rules, server-edges and saves were clean (as of that check).

**Changed:** new `targets.py`; `WorldState(catalog=None)`, `.targets(name)`, `.talk`; `Session.talk` is now a read-only property of the world; `saves.restore(session, body, catalog=None)`; `joints.axis_of`; `reframe` rounds points to 2 decimals. `ObjectSystem.Targets` is internal.
**On the wire:** `wind_dir` is sent as a world heading; a zone fixed to a thing carries `frame` when it pushes; rules carry it when an action has `face`.

**`turn.py`, all edits:**
1. talk branch: `dialogue = session.spoken_with(talk_to)` added.
2. enrichment passes: `build_user_content(session, text, checker.frame, ...)` instead of `frame`.
3. end of a talk turn: `dialogue.append(...)` instead of `session.spoken_with(talk_to).append(...)`.
