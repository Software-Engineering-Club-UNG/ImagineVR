## #59
**Done**, commit `90e01e5` on `swarm4/saves`. Not merged. The full Unity suite has not been run on this branch.

Proven by `SavesWriteTests` (failures injected at create, write, flush and replace), run together with `SavesTests` and `SavesStateTests`: 32 of 32 at `fd171b1`. The false "saved as" was seen failing before the fix.

Changed existing test: `SaveListAndDeleteTouchOnlyTheNameGiven` now flushes before listing, because it relied on the blocking refresh.

Left: full suite, then merge.

Trap, not fixed: `Saves.Current` survives a plain `clear`, so "save it" after clearing and building something new overwrites the earlier named save.

## #60
**Done**, commit `fd171b1` on `swarm4/saves`. Not merged. The full Unity suite has not been run on this branch.

Proven: the 32 of 32 above, and 255 server tests. Covers 600/601 entries; one byte under, at and over 512 KiB with multi-byte names; partial copies across a restart; loading over a place too big to keep. Both overwrites were seen failing before the fix.

Changed existing test: the overfull half of `AnOldSaveLoadsAndAnOverfullOneStillSaves` encoded the bug. It is now `...IsNotCutDownToASave`.

Left: full suite, then merge.

Trap: the server silently drops restored statements past 800, and the ledger can now exceed 600.

## #62
**Partly**: WIP commit `77c4789` on `swarm4/saves`. Compiles.

`TerrainSystem.Complete` writes the resolved seed, size, height, roughness, features, material and patches into the statement. The ledger merges a repeat of the same terrain type.

Proven, seen failing before and passing after: `HillsWithNoSeed...`, `TheGroundLoadedDoesNotDepend...` (since extended, not rerun).

Unproven: `ASeedThatWasSaid...` and `AnOldSaveWithNoSeed...` still failed with the fix in. I believe the tests sampled heights mid-transition, and changed them to wait on `Terrain.Busy`; that has not been run, so the cause is not confirmed.

Next: compile, run `SavesPlaceTests`. If those two still fail, suspect the fix, not the test.

## #63
**Partly**: WIP commit `8115876` on `swarm4/saves`. **Never compiled, never run.**

Damage rows gain height above ground and, for travellers, a row number (`Mover.Member`). Each record claims one nearest member; old four-column rows still load. Zero health restores as dead. Destroyed travellers are listed in a new `m` field.

Seen failing before the fix: `OnlyTheBlockOfAStack...`, `WhatWasBeaten...`, `TargetsOnATrack...`. The other four #63 tests in `SavesPlaceTests` have never been run, with or without the fix.

Next: compile, run `SavesPlaceTests`. To see the new tests fail, run them against `77c4789`'s scripts.

Trap: unsolid stacks give only the lowest block a body; the `objects` lane fixes that (#71).

## #61
**Not started** in code. Design:

- `TurnClient` gets a state (in step / telling / behind), a changed event and `RetryRestore()`.
- `Saves` supplies the place's current statements for each attempt.
- Each attempt uses a fresh session id, adopted only when the latest attempt is acknowledged, so stale answers touch nothing (restore clears history anyway).
- Turns wait and read `SessionId` when sent; a user's turn triggers a retry; back off 3 s to 30 s; do not auto-retry other 4xx.
- `NewSession()` cancels it.

Next: write failing tests (500, 401, timeout, late answer, second load, start over while behind) with `FakeServer` from the `client-small` lane.

Leave the hold-X text and handler alone (#54).

## lane
Branch `swarm4/saves`: two finished commits (#59, #60), then two WIP commits (#62, #63). The finished two can be merged alone, after a full suite.

**Write results (for #84)**
- `Saves.Save` returning true means "being written", not saved.
- `Saves.Written` (event, main thread) gives a `SaveWrite`: `Name`, `Named`, `Settled`, `Kept`, `Error`, `Omitted`.
- `Saves.Step` is a test hook called on the worker thread. `Flush()` blocks: only for pause, quit, load, delete.
- `Ledger` no longer drops entries above `MaxEntries`; the limit applies when saving.
- `Load` may refuse once if the current place cannot be kept; asking again goes ahead.

**Files**: `_auto_part` and `_last_part` hold partial copies, with `partial` and `omitted` in the header. "last whole" loads the whole one; the saves prompt says so.

**Restore outcome (for #85)**: does not exist yet; see #61.

**Merging**
- `objects` also edits `Saves.State.cs`, `Health.cs` and `ObjectSystem.cs`, close to the #63 changes.
- `client-small` can set the terminal to Ready when its server check passes, which would hide a #61 warning. Its check turning Ready is a good moment to call `RetryRestore()`.
