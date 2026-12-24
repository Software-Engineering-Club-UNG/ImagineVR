# One wearer, one simulation

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

For [Beta 1, #294](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), a standalone Quest 3S wearer can build a hoop, throw a ball, score and save while the Apple silicon Mac is minimized. Opening a camera halfway through the throw must leave the ball’s path, score and provider calls unchanged. This is the single-seat portion of [#273](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/273).

## Choose the role before creating a player

| Role | Owns | Must never do |
| --- | --- | --- |
| Mac service | Pairing, membership, presence deadline, permissions, ordered publication of accepted changes, local transcription and OpenRouter dispatch | Infer a placement from a model response or accept desktop input as a wearer |
| Mac Unity host | One simulation clock, authoritative transforms, collisions, ownership, rules, NPCs, score and accepted placements | Create a playable desktop rig or advance while suspended |
| Quest | Tracking, immediate hand feedback, stereo view, comfort, personal preferences and durable saves | Confirm hits or run a second copy of gameplay rules |
| Mac viewer | Optional read-only camera and local presentation | Occupy a seat, own objects, send gameplay actions or make provider calls |

Keep standalone play, developer desktop controls and automated snapshots as explicit separate launch paths. In hosted mode create a remote player proxy only for a ready wearer. Invalid tracking means no target. Never substitute the spectator or the world origin.

### Code to inspect before changing roles

These source examples identify risks to reproduce, without establishing a test result.

- [ImagineApp.Awake][app] constructs a rig, vehicle, voice client and save owner together. Select the role before those side effects. [Rig.Build and Update][rig] combine XR and desktop bindings and fall back to desktop look when XR is inactive. Loss of tracking must leave the chosen role intact.
- [Zones.Tick][zones] substitutes zero when the head is missing. Exercise an origin trigger during startup, loss and rejoin (#301). Preserve prior occupancy while suspended to avoid synthetic exit and enter events. A tracked player at zero remains valid.
- [World.Update][world] and [the background execution setting][background] are both relevant when minimizing. Separate simulation time from rendering. Keep the active host running while minimizing disables spectator draws. Never apply elapsed sleep time as catch-up physics.

## Session and message contract

Extend #101, #103–#106 and #109 for one occupant through #274, #278, #279 and #285. [Nearby discovery and QR](first-run.md) converge on the same authenticated handshake. Negotiate protocol version, capabilities and catalog compatibility before admission. Use a bounded, authenticated transport. Keep service administration local.

| State | Allowed transition and effect |
| --- | --- |
| Waiting → Pairing → Connected | Approve one identity. Duplicate requests return its existing seat. Reject another wearer as occupied. No simulation, Watch or model work. |
| Connected → Active | Wearer chooses Enter. Verify readiness, newest pose and initial state acknowledgment. Begin at the agreed simulation tick. |
| Active → Suspended | Explicit presence loss or expiry freezes the clock, invalidates pending work and clears Watch. |
| Suspended → Recovering → Active | Authenticate the same identity within the reservation. Replace the connection and reconcile state before resuming once. |
| Any live state → Ending → Waiting | Explicit exit, termination or expiry stops activity immediately. Release the room after [checkpoint handling](recovery.md). |

Send authenticated heartbeats every second independent of speech. Suspend on explicit loss or at five seconds without a fresh heartbeat, whichever comes first. Reserve the seat for 60 seconds from suspension. Use the host’s monotonic clock. Duplicate or older heartbeats cannot extend a deadline. Gate every simulation step, dispatch and commit on membership and readiness. A missing service lease fails closed.

### Ordering and flow control

The Unity and service lanes should agree on wire fields, units, limits and shared fixtures for #280–#281 before integration. These behaviors must survive changes in encoding.

1. Bind each message to protocol version, host instance, room, participant, connection epoch, world generation and message type. Keep the builder session separate. Rotate the epoch on rejoin and advance generation on world replacement. Reject old messages before interpreting payloads.
2. Send the latest head and controller poses at approximately 30 Hz with sample sequence, tracking validity and reference frame. Map recentering, seated offsets and vehicle motion to a common world frame. Drop stale samples. Interpolate replaceable motion updates at 20–30 Hz. Keep XR rendering independent.
3. Send grab, release, use and interaction edges reliably with action ID, sequence, referenced pose, target instance and expected owner. Validate reach, tracking and ownership at execution. Cache each outcome by participant, generation and action ID across reconnects. Return the original outcome on retry. Reject conflicting reuse. Keep a sequence watermark after eviction.
4. Mac Unity validates and applies each accepted change once. The service publishes its generation, previous revision, new revision, tick and changed instances in order. Use distinct stable IDs even for identical props. Apply only contiguous revisions. Ignore duplicates and request repair on a gap. A replica applies results without firing rules.
5. Bound message sizes, queue depth and retained history in the negotiated contract. Coalesce motion first. Preserve reliable actions and consent changes. If reliable delivery falls behind its bound, stop accepting actions and resynchronize from a snapshot. Never guess a missing release.

## What the wearer experiences

Teach **hold grip to take, release to drop, trigger to use** (#298). Show provisional contact locally. On rejection restore the authoritative item position and explain why. Tracking or focus loss cancels pending holds and requires fresh input on return. Never steer the tracked camera to correct a predicted hand.

For #282 route push-to-talk to local Whisper on the Mac. Derive “next to me” from the wearer’s pose. Show private progress on Quest. One logical turn may use multiple model calls. Publish each accepted placement as it lands. Stop retains the accepted prefix, cancels outstanding work where possible and discards late lines. See [ambiguous turn outcomes](recovery.md#turns-with-an-uncertain-outcome).

**Host only** is the default. Explain that the host processes the world and speech even with viewing off. Only the wearer can enable Watch. Check the grant version at the service and renderer. Display a persistent indicator and offer one-action revocation. Clear frames, previews and pending draws on revocation, replacement or disconnect. Exclude transcripts, raw audio, passthrough and private overlays. Follow, free flight and tabletop views share this rule (#286–#287). Desktop play-along controls remain outside Beta 1.

Follow keeps a level horizon and moves clear of walls. Free flight supports keyboard, mouse and trackpad with speed controls. Tabletop frames the play area with orbit and zoom. Provide reset framing, a controls legend and a fallback when the subject disappears. Clean View hides controls. Developer View adds aggregate timing, cost and connection data subject to [privacy controls](feedback.md).

## Worked trace and regression matrix

At revision 40, the wearer grips ball B beside identical ball A. Action 12 acquires B at 41. Its acknowledgment goes missing. Retrying 12 returns 41. Action 13 releases B at 42. A goal fires at 43. If Quest receives 43 first, it requests 42 and applies both in order. The score increases once. Moving the viewer through the hoop creates zero events.

| Fixture | Acceptance check |
| --- | --- |
| Empty room, sleeping device, 31 minutes without speech | Only an active wearer sustains simulation. Empty and suspended states start zero paid work. |
| Minimize for ten minutes with a timed door and rolling ball | Compare ticks, score and provider counts with Watch off. No camera draws or catch-up burst. |
| Remove proxy at origin, switch focus and press desktop controls | No trigger, reset, grab or turn. Restore tracking and cross the zone once. |
| Revoke while a frame is queued, then re-enable | No stale frame, grant or keyboard action survives. |
| Repeat trace with 20 ms jittered delay, 75 ms and 2% loss, 150 ms and 5% loss | Compare normalized state and action counts. Measure local response separately from confirmation. Target healthy LAN confirmation below 100 ms p95. |

Use isolated peers, a controlled clock and counted fake providers (#108, #291, #299). Reserve physical comfort and headset sign-off for the joint session. Leave all held issues untouched.

[app]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/App/ImagineApp.cs#L55-L146
[rig]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/App/Rig.cs#L146-L267
[zones]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/Play/Zones.cs#L234-L255
[world]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/World/World.cs#L496-L551
[background]: https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/ProjectSettings/ProjectSettings.asset#L89
