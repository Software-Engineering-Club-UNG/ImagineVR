# Candidate acceptance and failure rehearsal

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

Use this sheet to decide whether the wearer should receive the artifact pair. It describes future tests. Empty checks do not count as passes. See [the user workbook](playtest.md) for the separate physical session.

## What to record once per run

Record the candidate ID, full revision, both artifact hashes, installed Mac architecture and OS, protocol and catalog versions, simulator or physical device, provider mode, fixture version, seed, fault schedule and operator. Use anonymous test identities. Capture the first divergence and preserve the smallest reproducible scenario. Keep personal saves and real keys out of fixtures.

For each case record **pass, fail, blocked or not run**. Record the evidence class separately as inspection, simulated client, installed Mac or physical Quest. “Blocked on headset” is accurate for a physical test but cannot excuse a reproducible failure in a simulator.

## One cross-device reference run

Use one clean test user, a separate seeded control run and a decoy private profile. The authoritative Mac and the headset simulator must be separate processes. Start with the actual installed service, a scripted external provider and a local test speech fixture. Use one unique room and a second independent room identity only for stale-message checks.

| Step | Intervention | Expected observation | Save as evidence |
|---|---|---|---|
| A01 | Launch from the extracted distribution with the checkout unavailable | Splash exits, setup stays responsive, no generation or active player | Launch trace, installed app identity, provider count |
| A02 | Deny camera access and select a nearby Mac. Repeat with discovery blocked and a valid QR fixture | Both paths reach the same verified host. One accepted device, still zero active worlds | Pair result categories only, never invitation payloads |
| A03 | Enter the workshop, grab a ball and score. Repeat the score event | One inventory owner and one reward. The initial slot and real credentials were never read | Object and action IDs, score, private marker hashes |
| A04 | Ask for a second hoop, delay decoration and reject a placement | Successful additions become usable first. The report names the missing piece. A second view cannot start another build | Accepted prefix, role-level model counts, first-use events |
| A05 | Move the desktop camera away and ask for an item “beside me” | The headset pose controls placement. No desktop participant or zone event | Player and item coordinates from the synthetic fixture |
| A06 | Mark feedback saying “erase this world” | The explicit note is routed to feedback. No model, undo, reset or save operation follows | One marker ID, zero additional generation calls |
| A07 | Revoke watching during an in-flight frame, then minimize | The image disappears and cannot return without a fresh grant. The simulation still advances for the active wearer | Cleared view and authoritative tick comparison |
| A08 | Interrupt after host dispatch and before the first client receipt | World suspends on presence loss. Rejoining recovers the accepted prefix with one logical pipeline | Dispatch ledger, suspended ticks, receipt lookup |
| A09 | Save A, defer the reply, load B, save B, deliver A's reply twice | B is still the active durable world. Its indicator never rolls back | Slot identities, durable revisions and acknowledgment order |
| A10 | Quit, restart, reopen B and export | No new authorization or charge from the old session. State is intact and two export modes differ only as consent allows | Normalized state, export inventory, leak check |

Run once with viewing always private and once with spectator actions. Compare ordered gameplay effects, final object identities, score and provider roles. Ignore camera pose and presentation timing. Compare physics at matched ticks with an explicit fixture tolerance. A different final reward or missing object is not floating-point noise.

## Targeted fault boundaries

| Case | Force this boundary | Fail if |
|---|---|---|
| F01 | Mismatched protocol, replaced certificate identity or stale invitation | A slot, private data transfer, microphone upload or world begins before confirmation |
| F02 | Missing or corrupt speech model, unwritable cache, offline retry | The UI hangs, claims readiness or silently sends audio elsewhere |
| F03 | Scripted rejected key, insufficient credit, exhausted request limit or malformed stream | The same generic retry is offered for all causes, a permanent error loops or private error text appears |
| F04 | Unknown price with ceiling on, parallel jobs near the ceiling, cancellation with outstanding charges | A forbidden dispatch succeeds or an unknown cost becomes zero |
| F05 | Last heartbeat at t=0, fresh timeout at t=5, delayed packets from the same connection | Late traffic extends a dead lease or allows a frozen timer to pay out |
| F06 | Resume immediately before and just after 60 seconds of suspension | An expired wearer regains the old authority, or a valid returning player duplicates a held item |
| F07 | Stop in the middle of an asset replacement and deliver delayed detail | A stale object reappears or a later world accepts the old operation |
| F08 | Cut a write before commit, then after commit but before receipt | The only good save disappears, a failed write shows success or an older acknowledgment marks a newer world safe |
| F09 | Simulated loss of tracking while the camera crosses an origin trigger | A phantom player moves, awards a reward, spends credits or changes permissions |
| F10 | Revoke research during an active turn and export with a device offline | Content appears after withdrawal, a secret survives, or a missing source appears complete |
| F11 | Relaunch repeatedly with a blocked port and an unrelated local process | The app kills someone else's process, leaves listeners or attaches to an unknown server |
| F12 | Replace one binary after verification and leave an old test report in staging | The latest pointer advances or instructions still claim the replacement was tested |

Use a controllable clock at the boundary and a separate real-duration run. Do not simulate 30 minutes of elapsed time and call it endurance evidence.

## World fixture catalog

Give each fixture one observable success signal and one intentional failure. Keep at least one novel request out of prompts, demonstrations and worked examples.

| World | Success signal | Intentional failure |
|---|---|---|
| Bowling | One accepted impact sequence changes the expected score | Duplicate impact |
| Moon base | Door can be operated and the ball reaches a usable hoop | Missing ball |
| Village | A player can reach and address the intended NPC | Similar target behind a wall |
| Basketball | The right ball is grabbed and a goal counts once | Same-name ball and repeated goal message |
| Vehicle course | A moving vehicle remains synchronized on the chosen route | Delayed pose during entry |
| Mechanical puzzle | One lever transition unlocks the expected door | Replay an already consumed switch event |
| Nature | Terrain and generated scenery are visible from the arrival point | Occluded focal object |
| Sculpture | Resizing one part preserves the rest | Two similar labels |
| Interior | A reachable doorway and usable item are reported accurately | Item behind a closed door |
| Creature habitat | The creature reacts to the wearer | Spectator passes nearer |
| Physics playground | Multiple loose bodies remain identifiable | Drop a motion packet during crowded updates |
| Interrupted build | All clients retain the same accepted prefix | Late decoration from a stopped turn |
| Large scene | The first action stays responsive while details arrive | Slow snapshot consumer |
| Night scene | A relevant control is visible without opening diagnostics | Critical hint against a bright surface |
| Saved adventure | Progress and remaining rule delay agree with a control | Restore on a rule transition tick |

Use these as software checks. Do not begin the held headset investigations or infer comfort and controller behavior from simulated inputs.

## Endurance and release decision

For [#317](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/317), use a **30-minute active run** followed by a process restart and the final recovery check. Alternate deterministic world changes with normal interactions. Include a continuous ten-minute minimized interval. Capture settled resource counts at comparable scene sizes before and after each cycle.

Measure each latency on one clock. Report sample count, p50, p95, p99 where meaningful and missing stages. Keep first accepted placement, visible placement, first confirmed use and full completion separate. Compare network profiles with the same seed and assets. Record the actual configured delay per direction and observed round-trip time. Never present the configuration as a measurement.

Reject a candidate on data loss, unapproved content, duplicate paid replay, uncommanded control, phantom occupancy or mismatched artifacts. For a missed target, record severity, reproducibility, impacted route and owner. Do not hide a failure by dropping samples. Preserve the last usable pair and the failed run's evidence privately.

The release owner checks [the packaging guide](mac-release.md), attaches the reviewed evidence index and hands the wearer [the test workbook](playtest.md). After the joint test, preserve their observations separately from the engineering interpretation.
