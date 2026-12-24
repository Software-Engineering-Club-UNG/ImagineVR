# Documentation review and expiry

**Start every handoff here.** Read the [agent handbook](../BETA.md) and the user’s latest instructions. The guides describe intended behavior. A guide cannot certify itself, and a passing test on an older binary does not certify a new binary.

## Which source answers which question?

| Question | Authoritative source | When it expires |
|---|---|---|
| What may we do? | User directions, then repository instructions, including explicit holds | Immediately on a newer direction |
| What is someone doing right now? | Primary checkout's `AGENTS.md` status rows after the mandatory check, active worktrees and live GitHub issues | On branch movement, changed evidence or after 24 hours, whichever comes first |
| What should ship? | [#294](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), accepted design decisions and the user's current scope | On changed scope or a superseding decision |
| Who owns this problem? | The linked issue, then the [issue map](ISSUES.md) | Recheck state and ownership before claiming work. Never infer completion from a number in the map |
| What does the current implementation do? | Exact source revision, agreed transport contract and matching tests | Immediately when the relevant source, dependency, setting or contract changes |
| What can I tell a tester? | The paired build manifest, release-specific instructions and dated evidence from those artifacts | On any changed artifact, test setup or capability affecting the claim |

Use the repository status checker exactly as documented. It covers the status table only. The guide review below is a separate **manual release gate**. No background job is implied. Never restamp an unchecked item.

## Ownership and invalidation register

Each row assigns a reviewer and the minimum proof for a claim. Until evidence is recorded, treat the row as a design target only. Pinned source links are historical examples. Retrieve the current branch before relying on them.

| Guide | Responsible reviewer | Reopen immediately if these change | Minimum proof before calling it implemented |
|---|---|---|---|
| [Handbook](../BETA.md) and [issue map](ISSUES.md) | Integration owner | Issue split, new hold, changed release gate or handoff path | Live issue titles, scope and parent relations checked, all plan IDs accounted for |
| [First run](first-run.md) | Unity lane and service reviewer | Entry point, control labels, Mac permissions, tracker SDK or pairing identity | Clean profile walkthrough, recovery screenshots, two independent pairing trials with physical results explicitly separated |
| [AI and spending](ai-settings.md) | Service lane | Provider model availability, prices, retry classifier, preset defaults, service startup or auth changes | Fake catalog and counted-provider matrix, no-spend setup trace, verified local model load |
| [Hosted simulation](hosted-simulation.md) | Both lanes | Message meaning, coordinate frame, lifecycle, authority, ownership, viewer or clock change | Agreed protocol version, two-process state comparison, impaired transport trace and spectator invariance |
| [Recovery](recovery.md) | Unity persistence owner and service reviewer | Checkpoint format, commit acknowledgment, turn receipts, schema or retry changes | Restart from each fault boundary with slot hashes and terminal outcomes |
| [Feedback](feedback.md) | Service diagnostics owner and Unity reviewer | Consent, field, retention, export, sanitization or metric change | Anonymous and consented synthetic archives, secrets scan and replayed event counts |
| [Acceptance](acceptance.md) | Integration owner | Changed support matrix, thresholds, scenario or fixture | Named scenarios, seed, counters, fixture identity and a deliberately detected failure |
| [Playtest](playtest.md) | Product reviewer with wearer | UI text, control, hardware, firmware, comfort or consent change | Walkthrough on the exact pair, observation notes and separate untested tasks |
| [Release](mac-release.md) | Release owner | OS, signing, toolchain, paths, package identities or bundled assets | Re-extracted app launch, APK inspection, matched manifest and recorded rollback exercise |

## Required review events

1. **Before a batch.** Run the timestamp check from the primary checkout. Compare the working branch to the last reviewed revision, then inspect the live issue. If there is no record, treat the guide as unverified. Resolve the first changed dependency before using it as an assumption.
2. **In the same change.** The owner updates the affected guide and its examples. If no document changes, name the guide, the affected behavior and the evidence showing it still holds. A blanket “docs unaffected” is insufficient.
3. **At integration.** Review the combined diff, including Markdown in nested directories, and compare the two sides of every shared contract. Confirm the next agent can locate these docs from the primary checkout. Do not copy untracked documents to every worktree.
4. **Each candidate.** Reopen every release-facing row for the new artifact pair. Regenerate the tester-facing guide from observed screens. Check links, headings, issue numbers, actual filenames, named actions and permission descriptions against the build. A copied old report is historical evidence only.
5. **After user feedback.** Correct inaccurate instructions immediately. Link each confirmed product defect to a ticket. Keep the record of what that tester actually used. Never rewrite an old release report to imply a later fix was present.

Even without a code change, recheck active design assumptions every seven days while work continues. Recheck external documentation and live provider compatibility before a dependent release decision. A model listing or price is a point-in-time observation. Do not treat it as a permanent default. Hardware evidence is scoped to the tested setup.

## Use one evidence record per affected guide

The implementing session keeps live entries in the shared handover. The release owner includes a frozen copy under the candidate's verification folder. Use this template for each review. Dates use local time with numeric UTC offset, matching the repository rules.

| Required field | Record |
|---|---|
| Identity | Guide and section, ticket, responsible lane and reviewer |
| Basis | Full source SHA, component or protocol version, candidate ID and both artifact hashes where applicable |
| Change | What changed, including the previous claim that could now be wrong |
| Check | Test name or manual task, input, expected result, actual result, and platform |
| Evidence | Sanitized local report path or permanent source link, no personal content |
| Verdict | Design only, simulated, installed Mac, physical Quest, failed or blocked. A missing verdict means unverified |
| Review clock | Verified timestamp and next expiry, or “never verified” for an open gap |
| Next | Earliest blocker, issue number and owner, or a specific event that reopens review |

**Example, not a result.** The model selector changes while a generation is active. Reopen AI settings, telemetry and the setup walkthrough. Record which selection the active turn used and when the next turn adopted the new one. A passing catalog parser alone leaves the user-facing statement unverified.

## Close the loop

- [ ] Each changed behavior has an owner, a document decision and evidence for this revision.
- [ ] All nested links resolve. Permanent docs do not depend on the temporary plan surviving.
- [ ] No absolute home-directory paths, real keys, personal transcripts or pairing invitations are in public material.
- [ ] Every guide labeled tested can be tied to an actual platform and revision. No skipped step appears green.
- [ ] Held work remains separate. A conflicting P0 blocks promotion of the affected flow.
- [ ] The next handoff includes unresolved drift. If a reviewer cannot establish the fact, remove the claim or label it pending and assign its verification.

When a guide is superseded, move useful decisions to its replacement, point inbound references there and remove the obsolete active version. Keep historical release evidence immutable. After removing the temporary root plan, retire references that direct agents to it and retain this register.
