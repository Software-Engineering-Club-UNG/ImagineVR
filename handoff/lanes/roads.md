## #76
State: done, commit `fca8b3b` on `swarm4/roads`. One time round fires one `lap` event, which rules with no target, `player` and the road each match once. Gates are spaced by distance and must be passed in order; turning back or skipping gives no lap.
Proven: `RoadTests.TheServersRaceIsThreeLapsLongAndWonOnce` (server-repaired race: 3, 2, 1, 0, one win), `CuttingAcrossOrTurningBackIsNotALap`, `ACircuitTooSmallForItsCheckpointsMustStillBeGoneRound`. 1 of these 5 cases passed before the fix, 5 of 5 after.
Left: the full Unity suite has not been run on this branch. Next step: run it.
Trap: `race.ndjson` is unchanged on purpose.

## #73
State: partly. Commits `3f65542` (code, tests), `afbe8e4` (prompt text). 10 of 15 `RoadTests` pass, including the coaster (wheels within 0.22 m of the track).
Failing: car crossing and car under the bridge need 1 s to settle after boarding; the person test must compare with the drawn deck (it arches to 3.37 m); the lower ball needs more speed. `ABridgeIsLaidAgain...` is a real fault: a steep bank pokes through between cross-sections. In `Ribbon.Lay`, also sample ground between them and lift both ends.
Then: in `Relay`, re-place lamps on decks; full suite; coaster and bridge pictures; one build picture.
Trap: the bridge tests never failed for the right reason on old code (bad fixture). Recheck.

## lane
- `Rules.cs`: new `Subject.On`; `Names()` lets a player subject also match the road it lapped.
- New: `Ribbon.cs` (a road's heights), `Vehicle.Deck.cs`. `World` gains `Step`, `Footing`, `MaterialAt`, `RouteThrough`. `ObjectSystem.Park` takes an optional height, used by saves.
- `Vehicle.Apply`: one changed line (`RouteThrough`). `Resume`: one added line (`_footing`). `Dismount(park)` leaves a ride on its deck.
- `SurfaceHeight` and `FloorAt` are unchanged.
- Flat roads now give their own grip; before, they gave the ground's.
- #97, road triangles: race 2220 to 2900, coaster 1926 to 2568, city grid 8130 and runway 320 unchanged. Raised roads also get one mesh collider; largest tested 13256 triangles.
- Do not merge before the full Unity suite passes.
