## #65
Done, on branch swarm4/rules, commit 2083952. A zone's `on` is looked up among things only (`Rules.NearestThing`); with no anchor the zone is inactive (nothing inside, marker hidden, `ZoneCentre` false) until one turns up. Tests: `ZoneTests` (4 of its cases). They walk the compiled call graph from `Zones.CentreOf` before building any cycle, so the old code fails with the path CentreOf > Nearest > ZoneCentre > Centre > CentreOf and never overflows the stack. Seen failing before, passing after. Left: full Unity suite. Trap: a zone fixed to another zone used to work and is now inactive, by design. If `CentreOf` is renamed, tell the test.

## #67
Done, commit 829b104. `Install` sends `start` rules through `Ready`, then marks them spent. Test: `RulesTests.AStartRuleRunsOnceAndOnlyWhenItsConditionAndItsStageAllow` (raw and server-normalised forms), seen failing before and passing after. `SavesStateTests.TheGameIsWhereItWasAndNothingFiresForComingBack` has one more rule for silent replay and passes. Left: full Unity suite. Trap: a rule scoped to a stage that is defined later in the same script does not fire; it is judged once, when installed.

## #68
Done, commit b726f9e. Pending actions are kept by due time, then by order put off, and share the 200-a-frame limit. Work put off during a pass waits for the next frame. `Rules.Clear` during dispatch also drops the rest of the running rule. Tests, all seen failing before and passing after: `RulesTests.ActionsWithTheSameDelayRunInTheOrderWritten`, `AfterALongFrame...`, `ABurstOfDelayedActions...`, `ClearingWhileActionsRun...`. Left: full Unity suite.

## #66
Done, commit d2677e3. Health ticks once a second on its own clock; push is scaled by the time since the last push. Tests at 72 and 90 Hz, seen failing before (360 damage where 50 was due) and passing after: `ZoneTests.AZoneHurtsAndHealsByTheSecondWhetherOrNotItPushes`, `WindMovesLooseThingsAlikeAtAnyFrameRate`. Left: full Unity suite. Note: wind on loose things is somewhat stronger at 72 Hz than before, because it now matches the written rate.

## #77
Partly: code complete, commit 7ed3021 (WIP). Exact id wins in `Rules.NearestThing`/`Nearest`; `PlaySystem.Take` also consumes held things; quest wall is two sections with a gap; dragon has `"team":"red"`. Tests: `RulesTests.AnActionOnOneThing...` and `ExamplesTests.TheQuestsGateOpens...` failed on the old code; both classes passed 14 of 14, twice. 255 server tests passed. Next: play the quest from server-normalised lines (a run was queued but never executed), run the full Unity suite, then drop "WIP". Trap: a creature with no team is pulled to within 24 m of the world origin, not of the user, which put the dragon on top of the player at the gate. That general fault in `Creature.Create` is not fixed.

## #80
Not started; no code. Plan: add an optional placement position to `Rules.Subject`, set only for `near` events. In `Act`, an unqualified `remove` with it finds that item in the group and calls `ObjectSystem.Take(group, index)`; an action with `target` clears it, so whole-group removal stays. In `Tick`, `near` must consider everything the name matches, not exact id first, and must re-arm when the thing it last fired for no longer exists, or the next coin in range never fires. `Take` already marks the group so a save lists what is left. Test all 16 coins of `surprise.ndjson`, adjacent coins, repeated checks, and a save midway. Trap: since #77 `near` uses exact-id-first through `Nearest`; undo that for `near` here.

## lane
Branch swarm4/rules, five commits on 6725fea. The full Unity suite has NOT been run on any of them; only the classes named above, plus LooseEndsTests, MovementTests and SavesStateTests up to #66.
Target matching: `Rules.Names` is unchanged. Only the single-thing lookup changed: things whose id equals the target win, nearest first; failing that, the nearest of all matches and the zone of that name, as before. A thing with the exact id also beats a zone with the same id. This reaches action `target`, `who`, `to`, `dist()`, `health()`, speakers, `fx` `on`, lightning and zone anchors.
New: `Rules.NearestThing`. `ZoneCentre` can now return false for a zone that exists. No new wire or save fields; no prompt text changed.
Conflicts to expect: `quest.ndjson` lines for `wall` and stage `dragon` (keep the gap and the team), `Rules.cs` with the lap-event work.
