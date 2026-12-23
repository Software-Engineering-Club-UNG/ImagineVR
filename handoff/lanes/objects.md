## #69
State: done on branch `swarm4/objects`, commit 1412240. Not merged.
Proven: `OneThingTests` (6 tests: spawn, scatter, modify/remove, save round trip, old saves) failed without the fix and pass with it; the save, change, joint and play tests passed too.
Left: the full Unity suite has not been run on this branch.
Next step: run the full suite, then merge.
Trap: rules match an asset whose name contains the target, so test ids like "c" also match "cube".

## #71
State: done, commit 4994008. Not merged.
Proven: `NewGroundTests` (3 tests: repeated raising and lowering, elevated and stacked things, floating things, label, light, press) failed without the fix and pass with it. World, structure, sculpt, change and play tests passed just before a last small simplification, after which only `NewGroundTests` was repeated.
Left: full Unity suite.
Next step: run it, then merge.
Trap: the water height is unknown at the moment new ground is announced, so holders are settled again whenever a group is redrawn.

## #72
State: done, commit 58c1825. Not merged.
Proven: `StructureTests` 14 of 14. The two new tests (`AFewAgainstTheWallsAreAllThere`, `WallsThatCannotHoldThemAllHoldWhatFitsAndSaySo`) failed without the fix.
Left: full Unity suite.
Known limits: two separate wall scatters in one room can still choose the same places. Rooms that used to come out short now have a new layout, so an old save of such a room with some pieces already destroyed may lose the rest of them.
Next step: run the suite, then merge.

## #75
State: partly done, commit c393754 (WIP). Last run of `OpeningTests`: 3 of 5 passed.
Works: `Openings.cs` gives a made asset with a way through it at most 12 boxes; anything else keeps one. Centre putts at 14 to 18 m/s pass the mill and most go in; generic arch, plain-thing and budget tests pass.
Failing:
- A 14 m/s shot at a support (0.8 m left) got to z 9.2, past the mill. Cause unknown: this acceptance criterion is NOT met.
- Hoop case: a box is slightly outside the asset's bounds, probably a too strict test.
Next step: trace that shot (through, over or round the post?), fix, see the tests fail without the fix, run the full suite.
Trap: `Surfaces.At` makes a golf ball hit itself and take grass drag, so gentle putts stop short. Not fixed.

## #40
State: not started; code read only.
Plan: when `Library.Register` replaces a made asset, tell the live world and rebind in place:
- scenery: `Placement.Mesh`, "Solid", "Turning_", "Look_"; keep `Health`, `Hittable`
- loose and held props: mesh, collider, `Def`, mass, `Length`; keep grip, joints, tint
- `Creature`: mesh, capsule, heights; keep pose, state, health
- `Mover`: `Articulated` pieces, box, size, `Gunner`
- ridden vehicle: split drawing out of `Vehicle.Mount`, so drive, speed, route and magazine survive
Next step: write a two-recipe PlayMode test and see it fail. Finish with one Mac build check of the swap and occupied cockpit.
Traps: parked rides are groups named `parked_<asset>`; dressed copies keep the old mesh; NUnit compares Transforms as collections, so use `==`. Old meshes stay cached (#98).

## lane
Branch `swarm4/objects`, four commits on 6725fea, tree clean. Full Unity suite, server tests and Mac build were not run. No stashed work was lost or mixed with another branch.
Shared code changed:
- `ObjectSystem.Supersede(id)` / `PropSystem.Supersede(id)`: exact id only, so replacing "robot" keeps loose "robot.head". `Remove` still takes both.
- `PlaySystem.Outdate(id)`, `Ledger.Makes(id, statement)`.
- Saves: a thing's `src` is now also written when a rule replaced what a statement had made. No new field.
- `ObjectSystem.Foot`, `Stand` and the `Footing` component (`Above`, `OnWater`, `Boxes`) on "Solid", "Look_", "Turning_" and stand-in "Label" holders. A holder belongs to a placement by x, z and `Above` (`Footing.For`); `Hittable.Remove` uses the same. Saved placement identity is unchanged.
- `ObjectSystem.InRoom` is no longer static and takes the smallest and largest scale.
- #75: a "Solid" may have several `BoxCollider`s, so do not read only the first. New: `AssetDef.Shapes`, `MeshBuilder.Piece`, `PartDef.Restless`, `ObjectSystem.MaxBoxes`.
Likely merge conflicts: `Saves.State.cs` (#63) and `Health.cs`.
