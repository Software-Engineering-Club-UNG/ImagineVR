# Returning to a hosted world safely

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

For [Beta 1, #294](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), the player must be able to tell which world is safe to reopen, what might be missing and whether a request could already have incurred a charge. The [hosted simulation](hosted-simulation.md) owns current play on the Mac. The Quest 3S owns the player’s saved worlds and the return path to solo play.

## Decide what was lost

| Failure | Immediate behavior | Route back |
| --- | --- | --- |
| Headset loses focus, tracking or readiness | Stop affected inputs and cancel hold timers. On loss of readiness suspend the room and revoke Watch. Keep local head tracking responsive. | Require fresh tracking and input. Reconcile any outstanding action before accepting another. |
| Wi-Fi drops or the Mac sleeps | Freeze shared time on loss detection. Hide viewer frames. Show **Reconnecting**, a countdown and **Leave**. | Rejoin the same authority within the reservation or return to a confirmed local checkpoint. |
| A world revision is missing | Pause dependent actions. Keep the last consistent view with a syncing indicator. | Request missing revisions or install a bounded snapshot followed by contiguous changes. |
| Builder forgets its conversation | Keep gameplay and room membership intact. Explain that earlier conversation may be gone. | Rebuild model context from accepted state under the retry rule below. |
| Service restarts | Freeze new work while checking the live Unity authority, membership and action journal. | Resume only with proof of continuity. Otherwise follow host-loss recovery. |
| Authority exits, crashes or expires | Invalidate the old room. Reject returning packets and delayed provider output. | Offer the last verified Quest copy, previous solo world or pairing. Require a fresh session to host again. |

Never direct the wearer to reset as a way to reconnect. The hosted flow must have its own non-destructive exit. Keep held issue #54 and all other reserved headset work for the joint session.

## Recover a live session

Use #105, #106 and [#284](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/284) for the one-seat path. Compare deadlines against a monotonic host clock before advancing a tick, including on wake. When elapsed time cannot be established safely, require a fresh session.

1. Authenticate the returning wearer against the reserved identity, room and generation. Issue a fresh connection epoch. Reject messages from the old connection. Keep Watch off.
2. Exchange the last applied revision, pending action and turn IDs, and last durable checkpoint receipt. Resolve each pending request against the authority’s records. Never infer success from a missing response.
3. Send contiguous changes when available. Otherwise capture one snapshot at a simulation tick with a generation, base revision and content digest. Stage bounded chunks, validate completeness, then swap the entire state. Apply later revisions in order. Retry a broken transfer without replacing the visible world.
4. Reconcile held objects by instance ID and owning hand. Clear provisional grabs, stale velocity and trigger edges. Resolve any mismatch against current tracking without inventing a throw. Acknowledge the same revision on both peers before resuming the clock.

**Worked timeline.** The last valid heartbeat arrives at 12:00:00. Without an earlier disconnect signal, the room suspends at 12:00:05. A door timer has two simulation seconds left. The same wearer reconnects at 12:00:35 and finishes syncing at 12:00:37. The door opens at 12:00:39 if play continues. A replayed reward stays consumed. Without completed recovery by 12:01:05 the reservation expires. An arrival exactly at expiry must return to pairing. An explicit exit skips the countdown.

## Turns with an uncertain outcome

Keep one logical turn ID through dispatch, streaming and reconciliation (#282, #302). Atomically claim it for the authenticated wearer, room and generation. Reject reuse with different content. Record the last accepted placement revision and whether work was rejected before dispatch, started, stopped, completed or remains uncertain. Recheck readiness before every provider dispatch. Cancel outstanding work where possible when readiness ends. Apply [provider failure policy](ai-settings.md) separately (#296).

- A specific pre-work **unknown session** response permits one restore of accepted context and one retry with the same turn ID. [FastAPI’s session check][server] and [TurnClient.Again][again] illustrate that narrow contract. A second rejection ends the attempt.
- If a response disappears after dispatch, query the recorded outcome. Recover the accepted prefix without restarting generation. If still unknown, explain that the previous request may have incurred a charge. Another attempt requires a deliberate new request.
- A build interrupted by disconnection stays provisional until reconciled. Preserve the prior whole checkpoint. Let the wearer explicitly keep a stopped build as a separate copy.

## Commit a checkpoint on Quest

Follow [#283](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/283), #126 and [#295](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/295). Before joining, secure a separate solo return point. Transfer only the selected world. Never enumerate private slots on the Mac. If the return point cannot be preserved, leave solo play intact and offer storage recovery.

1. **Capture.** Choose a settled, accepted revision. Include schema and catalog versions, generation, tick, stable instance IDs, custom assets, terrain, doors, transforms, relevant velocities, held ownership, game progress, consumed events and remaining delays. Exclude private preferences, transcripts and viewer state. Keep incomplete builds separate.
2. **Validate.** Check declared size, digest, supported versions, unique IDs, object references and state ranges before any destructive operation. Reject damaged or oversized transfers clearly. Keep older saves readable. Require explicit confirmation to replace a named slot.
3. **Persist.** Serialize writes per slot. Stage beside the destination, flush, reread and validate, then atomically install while preserving a verified previous copy. On an unsupported filesystem preserve the old file and report failure. On startup verify the destination and fall back to the previous valid copy.
4. **Acknowledge.** Only Quest can report a durable save. Bind the receipt to host instance, room, opaque destination ID, transfer ID, generation, revision and digest (#300). Repeating the same transfer returns the existing receipt without another rotation. Reject mismatched reuse. Show the last confirmed time separately from live connection status.
5. **Exit.** If possible offer a final checkpoint before planned shutdown. If the Mac vanishes after revision 93 while revision 89 is the last durable copy, offer 89 and explain that later changes may be lost. Release temporary host data on exit and clean abandoned copies on startup.

Load, reset and history replacement advance generation while preserving room membership. Invalidate old transfers, actions and grants. Restore pending events with their remaining simulation time. Reconstructing a scene must never fire startup rewards again.

## Regression investigations

Compare [pause and quit][leave] with [periodic progress checks][progress] and [Autosave][auto]. In the referenced code, leaving forces a dirty write while the periodic path checks for an unsettled turn. Extend [SavesProgressTests][tests] to combine interruption and shutdown. Compare [saved state][state] with live replication. Creature home positions and grouped rows alone cannot reconstruct a moving actor’s identity and location.

| Inject in disposable profiles | Required result |
| --- | --- |
| Replace a castle, pause after the first placement, pause again and quit | Prior castle reopens intact. Repeated callbacks cannot rotate a partial copy over it. |
| Pause after ordinary play with a moved ball and changed score | Latest settled progress survives restart. No duplicate write for unchanged state. |
| Kill the host mid-transfer or Quest at each write boundary. Inject disk-full and truncated chunks (#304). | Reopen a complete old or new copy. Name the affected device. No false success or damaged named slot. |
| Lose the receipt after successful install. Retry, then load another world and deliver old chunks. | One durable write and one backup rotation. No old-generation effects. |
| Delay receipt A, load and save B, deliver receipt A twice, restart. | B keeps its timestamp, recovery pointer and dirty state. A remains in its own slot. |
| Rejoin holding one of two identical balls with a delayed door and a consumed reward | One owner, correct position, one door transition, unchanged reward count. |
| Disconnect before dispatch, after placement and after completion | Count scripted provider starts, accepted revisions and charges separately. No automatic repeat of uncertain work. |

Use fake clocks and providers. Compare normalized state after restart, including the prior solo profile and an unrelated slot. Retain only redacted evidence under #171 and #291.

[server]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/main.py#L247-L254
[again]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/Net/TurnClient.Forgotten.cs#L19-L39
[leave]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/App/Saves.cs#L517-L528
[progress]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/App/Saves.Progress.cs#L30-L54
[auto]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/App/Saves.cs#L770-L785
[tests]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Tests/SavesProgressTests.cs#L77-L87
[state]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/App/Saves.State.cs#L78-L119
