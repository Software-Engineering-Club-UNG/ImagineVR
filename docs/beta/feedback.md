# Turn a moment in VR into evidence a developer can use

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

For [Beta 1 qualification](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), a tester should be able to say “The door looked finished but wouldn't open” and later find **which door, which attempt, what the Mac accepted and what the headset displayed**. The same flow should capture a moment worth keeping. Use the [playtest workbook](playtest.md) for the tester's side of this contract.

## What the wearer agrees to

Ask separately for research recording, desktop viewing and transfer of headset diagnostics. Granting one permission never grants another. Explain on the headset that the Mac processes speech locally, the selected provider receives text and world context for generation, and research recording creates a readable local history on the paired devices. Hosting a session on another person's computer requires trusting that computer.

| Choice | Stored information | Default |
|---|---|---|
| Routine diagnostics | Timings, event types, counts, reason codes, anonymous object references, build and model metadata | On |
| Beta Research Mode | Recognized and corrected requests, generated text, bounded statements, accepted outcomes and interaction history | Off until the wearer opts in for this session |
| Explicit feedback | Marker, category and optional rating. Save a written or transcribed note only after review and confirmation | Per submission |
| Headset transfer | Preview selected session, categories, destination and estimated size before transferring to the paired Mac | Ask first |
| Archive export | Redacted by default. Include research content or personal notes only by explicit selection | Local file only |

Show a visible recording indicator on both screens. Declining research must preserve play, model choices, viewing controls and marker submission. When the wearer turns recording off, stop capturing content immediately, invalidate pending content writes and clear uncommitted text from buffers. Retain previously agreed records until deleted or expired. Offer **Delete this session's research** on both devices. A disconnected peer must show deletion pending until it acknowledges. Explain that separately exported copies remain under the tester's control.

Never persist microphone audio, camera frames, API keys, authorization headers, pairing invitations, persistent device identifiers or full local paths. Apply the rule before writing to any sink, including Unity warnings, provider exceptions, temporary files and crash summaries. Use allowed fields per event. Unknown payloads are dropped with a reason counter. Redacting the finished archive alone would leave private material in source logs.

## Event dictionary

One event per line of UTF-8 NDJSON. Reuse the logical request and attempt identifiers from [#272](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/272) across the headset, desktop application and Python service. Keep legacy log readers useful by mapping earlier field names when reading. Never invent a missing stage.

| Field | Meaning and constraints |
|---|---|
| `schema_version`, `build_id`, `commit` | Format and exact producer version. Preserve unknown future versions as unreadable counts. |
| `session_id`, `device_role` | Random session reference shared by the three producers. Roles are headset, host and service. Never use an access token or builder conversation ID. |
| `event_id`, `process_id`, `sequence` | Stable opaque event ID for deduplication, fresh process-run ID after restart, increasing source sequence to detect gaps. |
| `timestamp_utc`, `monotonic_ms` | Approximate wall time for display and elapsed time within one process for durations. |
| `request_id`, `attempt` | One logical request across retries, with attempts numbered from one. Omit outside request work. |
| `world_generation`, `revision`, `object_id` | Identify the accepted scene and instance. A replaced world starts a new generation even if revisions repeat. |
| `marker_id`, `related_event_id` | Join feedback, acknowledgments and causal events across producers. Use a new marker for each intentional submission. |
| `category`, `event`, `severity`, `details` | Stable event name and bounded typed fields. Separate human prose from machine-readable reason codes. |

Collect connection transitions, transcription start and end, provider dispatch, first token, first accepted placement, first displayed object, first usable interaction, stop, final outcome, actual costs and save acknowledgment. Sample frame and network counters once per second. Include sample counts, dropped records and unobserved intervals. Coalesce samples before discarding critical events. Storage faults must never stall gameplay.

## Marker to archive

1. **Mark now** on either device records the nearest accepted revision and logical turn instantly. Pin 60 seconds of prior diagnostics and collect the following 15 seconds. Preserve overlapping markers separately with shared evidence. Label truncated windows when the app exits early.
2. Offer bug, performance, incorrect generation, voice recognition, difficult interaction, confusing instructions, comfort, idea, something I liked or other. Let the player leave only a marker. A dictated note uses local transcription with a separate feedback destination. Verify zero builder calls and zero world changes.
3. Persist a pending marker through offline use and restart. Transfer only to its approved host and session. Acknowledge durable receipt before clearing the pending copy. Retrying after a lost acknowledgment must produce one visible marker.
4. In **Session Review**, select the marker to see related events by source, relevant outcomes and missing evidence. Attribute durations only to one continuous source clock. Use causal references to join devices with skewed clocks.
5. Preview included files and excluded categories. Offer a local-only export if the Quest is unavailable and mark the archive partial. Permit later re-export with the same event IDs. Preserve a documented USB recovery route for the beta profile with the tester's consent.

Name the archive `ImagineVR-Feedback-<session>-<date>.zip`. Include a readable summary, manifest, combined timeline, feedback, performance samples, usage summary and per-source diagnostics. Separate optional content under `research/`. Include source coverage, missing intervals, consent boundaries, build IDs, export mode and a checksum for each payload in the manifest. Write to a temporary destination and verify before announcing success.

Keep at most 20 sessions or 250 MB per device, whichever limit is reached first. Prune oldest completed sessions first. Warn before pending feedback expires. If still full, pause collection visibly and protect saves. Never prune user-exported archives.

## Read the evidence

**Illustrative door report.** The headset displays the door at 1.2 seconds, the interaction becomes available at 4.8 seconds, and three use attempts occur between those events on the same headset clock. The host records no accepted use until the fourth attempt. Investigate why a usable-looking door appeared 3.6 seconds early. A follow-up test should compare the visual affordance against actual readiness. The sequence alone cannot establish what the player felt.

**Illustrative release comparison.** Of ten requested builds, eight reached a verified usable action, one was canceled and one had no observation. Report all four counts. If six successful builds have provider-confirmed costs, publish the mean for those six and label the other two unknown. Count retries once for success and include every charge for cost. Separate automated fixtures from human observations.

## Privacy and failure checks

Use synthetic marker strings and disposable profiles. Inspect source logs, previews, extracted files, filenames and temporary artifacts.

| Exercise | Required evidence |
|---|---|
| Research declined, provider error quotes request | No player text or save names in routine records. Error category and timing survive. |
| Recording on, then off during a stream | Subsequent content absent from every sink. Earlier approved text appears only in an authorized export. |
| Dummy credentials embedded in a warning, transcript and feedback note | No credential in either export or local logs. |
| Two wearers share one Mac | Session choices, transfers and archives remain isolated. Changing accounts clears the previous review. |
| Disconnect after transfer before acknowledgment | One marker after retry, matching source IDs and no second generation. |
| Full disk, interrupted write, missing Quest | No false export success. Existing archives and saves survive. Missing sources are visible. |

Record outcomes against the exact candidate. Link sanitized findings to [#171](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/171) and [#291](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/291). Keep personal archives out of Git and public issues.
