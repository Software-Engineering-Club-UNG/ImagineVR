# PLAN.md — ImagineVR Beta 1
## The first experience worth sharing

**Target:** Apple silicon Mac + standalone Meta Quest 3S

**Release philosophy:** Quality over deadline

**Execution:** Autonomous, continuous, research-driven development

**Primary objective:** Deliver a polished, installable, integrated beta that the user can genuinely explore, evaluate and enjoy.

## Start here — handoff to the implementing session

This is a plan for the session that owns development. Start with the [agent handbook](docs/BETA.md), [release tracker #294](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), [issue map](docs/beta/ISSUES.md) and [documentation review gate](docs/beta/FRESHNESS.md). A ticket or guide describes intended work. Neither establishes that a build exists or a test passed. The user is reserving the 15 issues in section 21 for a joint headset session.

Read this file from the **primary checkout root**. A linked worktree may not include this local plan. The previous `.claude/worktrees/handover/PLAN.md` contains batch history and helper references. Keep that history, but use the order here once the user starts the implementation session. Do not launch a competing swarm.

### First dispatch

1. Run the root timestamp check, inspect the live worktrees, refresh the [open issues](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues) and read [#273](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/273). Reconcile in-flight work with the orchestrator. Finish a near-complete batch or checkpoint it on its own branch. Do not schedule more gateway, gallery or multiplayer work ahead of hosted solo play.
2. Record a tested baseline on the current integration line. In the Unity lane prove a standalone Mac build and an isolated Quest APK can be produced. In the service lane prove a packaged worker can launch from a clean directory, load Whisper locally and answer a scripted turn. Resolve storage and packaging problems now.
3. Agree on the first end-to-end scenario before expanding the UI. A simulated wearer pairs, enters, picks up a ball, scores exactly once on the Mac, changes the world through a scripted turn, grants and revokes viewing, reconnects, saves and exports a feedback marker. Repeat on a fresh profile. This exercise is additional to physical testing with the user.
4. Keep one evidence row per milestone in the active handover with owner, SHA, actual checks and results, artifact paths, known gaps and the next action. On resumption, verify the evidence and pick up the earliest incomplete dependency. Mark simulated, installed-app and physical results separately.

### Queue and exit checks

| Order | Existing GitHub work | What unlocks the next step |
|---|---|---|
| 0 · Baseline | #268–#272, Mac and APK portions of #290–#291 | Matched development artifacts, service smoke test, isolated profiles and a trace crossing processes |
| 1 · Host | #274–#277 | Double-click launch, setup, real readiness checks, no active player or paid request in an empty lobby |
| 2 · Connect | #278, #285, #279 | Both pairing paths implemented, one accepted seat, no credential in the invitation and automatic expiry |
| 3 · Play | #280–#282 with the minimum shared contracts from #101, #103–#106, #108 and #109 | One authoritative simulation, one logical generation, a usable interaction and a passing fault-injection replay |
| 4 · Protect and observe | #283–#284, #286–#287, #171, #272 | Safe recovery, independently controlled live viewing and a correlated diagnostic export with consent tests |
| 5 · Refine | #165, #185, #186, #188, #261, #262, relevant #138 work | Playable workshop, corrected guidance, voice and typed fallbacks, feedback and two visual reviews |
| 6 · Deliver | Mac and Quest scope of #290–#291 | Gate B evidence, matched app and APK preserved, then the user’s Gate C checklist |

Sections 5 and 6 supply supporting work. The [86 planning references](docs/beta/ISSUES.md) are mapped to GitHub owners or explicit follow-up decisions. Do not refile them from this list. Recheck live scope before opening a new issue. Windows verification and full multiplayer are not prerequisites for the first paired build.

### Start with the correct ticket

| Focus | Owner issues |
|---|---|
| Early safety checks | #295 local interrupted save, #299 profile isolation, #301 absent player, #320 input and viewer isolation |
| Service | #296 provider errors, #297 models and cost, #302 duplicate admission, #304 storage exhaustion |
| First run | #298 controls, #311 free workshop, #312 network help, #313 two visual reviews |
| Active play | #314 transport pressure, #315 spectator load, #316 usable outcomes |
| Recovery | #300 save acknowledgment races and #319 rule transitions and motion |
| Diagnostics | #305 trace, #306 consent, #307 retention, #308 feedback, #309 archive, #310 review |
| Before promoting | #303 artifact rehearsal, #317 endurance, #318 documentation review |
| Later, separate from the gate | #321 private comparisons and #322 camera experiments |

At every handoff name the guide affected, the revision checked, observed evidence, owner and next invalidating change. Use the [freshness register](docs/beta/FRESHNESS.md) even if the existing status check passes. A reference to an older source revision is a lead for investigation, never verification of a newer build.

**Stop conditions for promotion.** Never promote a build that can destroy a complete world, expose credentials, charge twice, accept an absent player or let a spectator control gameplay. If a held defect affects the candidate, record the blocked path and preserve a development build without claiming that path passed. Keep all independent work moving.

**Where to find the result.** Section 19 defines the release gates. Section 20 defines the files in `Beta/`. Section 18 is the tester’s first session. Section 24 governs cleanup only after the work is done.

---

# 1. Read this before doing anything

The user is stepping away from their computer and entrusting the development session with building the best first beta possible.

You have permission to exercise engineering and product judgment, research technical solutions, identify defects, create additional GitHub issues, improve the experience, implement features, run tests and produce local builds.

Do not wait for the user to direct every decision.

The user has explicitly prioritized:

1. A refined first experience.
2. Reliable Mac and Quest 3S integration.
3. Desktop-authoritative simulation.
4. Easy AI configuration and sensible defaults.
5. Independent desktop spectating.
6. Reliable world generation and interaction.
7. Comprehensive engineering diagnostics and product research.
8. Installable applications.
9. Continued development after completing the beta.

There is no artificial morning deadline. Do not sacrifice quality to claim completion.

**The deliverable is a working product, its supporting evidence and an actionable development backlog.**

## Non-negotiable instructions

- Read `AGENTS.md` and run its mandatory timestamp check.
- Refresh the current GitHub board and integration branches.
- Read the existing swarm handover and agent instructions.
- Preserve work already completed or currently in progress.
- Supersede the previous remaining execution order with this plan.
- Continue using the existing two implementation lanes.
- Never run concurrent Unity operations on this Mac.
- Never use `git stash` across worktrees.
- Never test against the user's real save folders.
- Preserve existing standalone functionality.
- Never fabricate test results, hardware validation or completion.
- Never commit credentials, personal transcripts or private diagnostics.
- Do not publish public releases, push to `main` or open pull requests without authorization.
- Preserve existing issue-closing permissions and verification requirements.
- Do not install Windows development modules or pursue Windows packaging during this release.
- Do not spend the user's OpenRouter credits automatically.
- Respect all explicitly held headset issues.

Maintain a durable execution record in the existing handover directory. Record milestone status, commits, evidence, discoveries, blockers and artifact locations.

If context becomes limited, prepare a precise continuation handoff. Resume from verified progress.

---

# 2. Product vision

ImagineVR should feel like an interactive creative instrument.

The user should be able to stand in an empty virtual environment, describe something extraordinary, watch it emerge, physically interact with it, change it and return to it later.

The computer becomes the intelligence and simulation host. The headset becomes the player's immediate connection to the world.

The person at the computer can participate as an observer. A solo player can leave the computer unattended.

## The ideal first ten minutes

| Time | Experience |
|---|---|
| 0–1 minute | Open ImagineVR and see a polished introduction |
| 1–2 minutes | Enter an OpenRouter key and accept recommended settings |
| 2–3 minutes | Pair the Quest through QR or local discovery |
| 3–4 minutes | Enter a welcoming, responsive VR environment |
| 4–5 minutes | Speak a first world request |
| 5–6 minutes | Watch the world emerge and begin interacting |
| 6–7 minutes | Modify something through natural language |
| 7–8 minutes | Complete a small activity or experiment |
| 8–9 minutes | Save the world and optionally enable spectating |
| 9–10 minutes | Provide feedback and discover another possibility |

These are usability targets. Model downloads and live generation times must be presented honestly.

## The signature demonstration

Use this experience as a release benchmark:

> “Build me a small moon base with an airlock, a rover, a basketball hoop and a ball. Make gravity lower outside.”

Then:

- Walk through the base.
- Operate the airlock.
- Pick up the ball.
- Attempt a basket.
- Explore outside.
- Ask for a modification.
- Observe the interaction from the desktop.
- Save the world.
- Disconnect and reconnect.
- Continue playing.

The benchmark must exercise the general-purpose generation and runtime systems.

Never introduce hidden special handling that recognizes this demonstration and substitutes a predetermined successful world.

---

# 3. Technical assessment

The project already has significant engineering foundations.

- A procedural Unity world engine.
- ImagineScript and its server-side validation.
- Parallel model-driven generation.
- Local speech recognition.
- Streaming generation and progressive refinement.
- Physics, creatures, vehicles and gameplay systems.
- World persistence, history and recovery.
- Generation feedback informed by actual Unity outcomes.
- Extensive automated testing.
- Existing desktop and Android build infrastructure.

Preserve these investments.

The greatest risks are integration, state ownership, packaging, user experience, generated-world reliability and insufficient physical testing.

## Findings from the current repository

These findings should inform the first implementation pass. Recheck them against the latest integration revision before changing code.

| Finding | Consequence | Priority |
|---|---|---|
| Unity currently has `runInBackground` disabled | Minimizing the host could interrupt simulation | Critical |
| Application initialization creates a complete local player | Desktop hosting could create a phantom participant | Critical |
| Missing player head references can resolve to the world origin in zone checks | Invisible players could activate gameplay | Critical |
| Pause and quit autosaves bypass some ordinary unsettled-build checks | An incomplete build could replace a complete recovery point | Critical |
| Desktop and XR input share the existing rig | Spectator input could accidentally affect gameplay | Critical |
| Server health reports configuration without proving provider readiness | Invalid credentials could appear healthy | High |
| Provider failures can be retried before any valid statement arrives | Permanent failures may waste time or cause redundant requests | High |
| Unity logs currently record player content | Diagnostic exports require explicit privacy controls | High |
| XR onboarding describes touching objects despite grip-based pickup | First-time users may learn incorrect controls | High |
| Existing save snapshots have different requirements from live replication | Replaying saves alone cannot guarantee synchronized gameplay | Critical |
| The server has optional generation budgets that do not necessarily constrain core requests | Spending controls require accurate explanations | High |
| The desktop verification build is developer-oriented | A dedicated consumer-facing application entry point is needed | High |

Treat possible defects as investigation targets until reproduced. Write regression tests before fixing them.

## Current machine constraints

During planning, this development Mac had:

- Apple silicon.
- 8 GB of memory.
- Unity 6000.3.26f1.
- Android SDK, NDK and Java tooling.
- Mac standalone support.
- A locally available Whisper model.
- Approximately 9 GB of available storage.

Recheck these at execution time.

Avoid unnecessary additional Unity libraries, large simultaneous builds and uncontrolled dependency caches.

---

# 4. Research and product discovery mandate

The executing agent is responsible for ongoing software engineering research and product discovery.

Do not assume the existing GitHub board describes everything required for a great product.

## 4.1 Engineering research

Before implementing an unfamiliar subsystem:

1. Inspect the existing architecture.
2. Read current official documentation.
3. Identify platform constraints and common failures.
4. Compare at least two approaches when the decision is expensive to reverse.
5. Select the simplest approach that satisfies the product requirements.
6. Record meaningful architectural decisions.
7. Create GitHub issues for discovered work.
8. Validate assumptions with small experiments before committing to large rewrites.

Prioritize official sources:

| Subject | Research starting point |
|---|---|
| Quest QR tracking | [Meta MR Utility Kit QR documentation](https://developers.meta.com/vr/documentation/unity/unity-mr-utility-kit-qrcode-detection/) |
| Quest lifecycle | [Meta application lifecycle guidance](https://developers.meta.com/vr/documentation/unity/unity-lifecycle/) |
| Quest accessibility | [Meta accessibility guidance](https://developers.meta.com/vr/design/accessibility/) |
| Quest performance | [Meta performance requirements](https://developers.meta.com/vr/resources/vrc-quest-performance-1/) |
| Quest quality | [Common Meta VRC failures](https://developers.meta.com/vr/resources/publish-common-vrc-failures/) |
| Frame diagnostics | [OVR Metrics definitions](https://developers.meta.com/vr/documentation/unity/ts-ovrstats/) |
| Unity background execution | [Application.runInBackground](https://docs.unity3d.com/ScriptReference/Application-runInBackground.html) |
| Networked simulation | [Unity prediction concepts](https://docs.unity.cn/Packages/com.unity.netcode%401.9/manual/intro-to-prediction.html) |
| Mac local networking | [Apple TN3179](https://developer.apple.com/documentation/technotes/tn3179-understanding-local-network-privacy) |
| Mac credential storage | [Apple Keychain Services](https://developer.apple.com/documentation/security/storing-keys-in-the-keychain) |
| Mac packaging | [Apple distribution signing guidance](https://developer.apple.com/documentation/xcode/creating-distribution-signed-code-for-the-mac/) |
| Python packaging | [PyInstaller documentation](https://www.pyinstaller.org/en/stable/) |
| OpenRouter models | [Model catalog API](https://openrouter.ai/docs/api/api-reference/models/get-models) |
| OpenRouter limits | [Credit and rate-limit documentation](https://openrouter.ai/docs/api_reference/limits) |
| Usability research | [Moderated usability testing guidance](https://www.gov.uk/service-manual/user-research/using-moderated-usability-testing) |

Important findings from this research already influence the plan:

- Meta distinguishes input focus loss from application pause. Handle both appropriately.
- Apple local-network privacy affects Bonjour discovery and requires understandable permission recovery.
- Unity background execution needs explicit configuration.
- OpenRouter credit failures and rate limits require different recovery paths.
- Quest QR tracking has device, permission and payload constraints.
- Python packaging must include its native runtime dependencies.
- Usability research should measure users completing meaningful tasks.

## 4.2 Product discovery

Research comparable products and adjacent experiences, including:

- Social VR applications.
- Creative sandbox games.
- VR development tools.
- Generative world-building applications.
- Local AI applications.
- Desktop companion applications.
- VR casting and spectator experiences.
- Level editors and creative workflows.

Study interaction patterns, onboarding, error recovery, discoverability, creative control and accessibility.

Develop original ImagineVR solutions.

For each useful finding, record:

- The user problem.
- Supporting evidence.
- Proposed experience.
- Engineering cost.
- Expected user benefit.
- How success would be measured.
- Whether it belongs in Beta 1 or later.

Do not manufacture interviews, user preferences or playtest outcomes.

## 4.3 Continuous discovery loop

After each completed milestone, ask:

- What would confuse someone seeing this for the first time?
- What requires developer knowledge?
- Where could the player lose work?
- What happens if an operation fails halfway through?
- What happens if the wearer removes the headset?
- Can someone understand what the AI is doing?
- Can someone recover without restarting?
- Does the application explain what the user should do next?
- Is the feature enjoyable?
- Would a screenshot or recording of this look like a finished product?
- What evidence would help diagnose a reported failure?

Create issues from meaningful discoveries throughout execution.

Research and backlog expansion must support progress toward the playable beta. Do not allow research to become an endless substitute for implementation.

---

# 5. GitHub issue expansion

The user explicitly authorizes creating additional GitHub issues supporting this plan.

The following are proposed issue specifications. Search existing open and closed issues before posting them. Extend or link existing work where appropriate and create separate issues for independently testable new work.

Do not assume issue numbers in advance.

## Issue-writing standard

Every new issue must include:

- Priority.
- User-facing problem.
- Evidence or investigation hypothesis.
- Proposed behavior.
- Acceptance criteria.
- Verification scenarios.
- Relevant existing implementation.
- Dependencies.
- Release classification.
- Research references where applicable.

Use the existing repository conventions and relate relevant tickets to desktop tracking issue #273.

Create issues in coherent batches. Prioritize critical defects and release-blocking work before optional enhancements.

Suggested release classifications:

- **P0:** Data loss, unauthorized spending, credential exposure, unusable core application.
- **P1:** Required for the complete first beta.
- **P2:** High-value refinement or a subsequent enhancement.
- **P3:** Experimental or longer-term product direction.

## 5.1 Release engineering and reliability

| ID | Proposed GitHub issue | Priority |
|---|---|---|
| REL-01 | Produce a reproducible paired Mac and Quest build with one shared build identifier | P1 |
| REL-02 | Verify an installed Mac application without access to the source checkout | P1 |
| REL-03 | Detect incompatible host and headset versions before starting a session | P1 |
| REL-04 | Protect personal saves and settings when installing beta builds | P0 |
| REL-05 | Recover gracefully when the desktop machine runs low on storage | P1 |
| REL-06 | Prevent duplicate host processes and orphaned AI services | P1 |
| REL-07 | Preserve the last verified beta when generating a new candidate | P1 |
| REL-08 | Identify abnormal shutdown and offer a recovery report on next launch | P1 |
| REL-09 | Verify packaged native libraries, licenses, signatures and executable permissions | P1 |
| REL-10 | Automatically generate a trustworthy release manifest and compatibility report | P1 |

## 5.2 First-run experience

| ID | Proposed GitHub issue | Priority |
|---|---|---|
| UX-01 | Build a guided setup flow with a visible readiness checklist | P1 |
| UX-02 | Explain data handling and generation costs in plain language | P1 |
| UX-03 | Provide a no-charge local readiness and connectivity test | P1 |
| UX-04 | Add a connection troubleshooting screen with device-specific guidance | P1 |
| UX-05 | Correct inconsistent control instructions throughout the first-use experience | P1 |
| UX-06 | Offer a skippable guided first world that teaches through interaction | P1 |
| UX-07 | Replace technical server errors with actionable player-facing guidance | P1 |
| UX-08 | Remember completed onboarding and support repeating it from Settings | P1 |
| UX-09 | Provide contextual examples based on what the player has already built | P2 |
| UX-10 | Introduce a coherent visual design system across Mac and VR | P1 |
| UX-11 | Verify every interactive control has a clear selected, disabled and error state | P1 |
| UX-12 | Provide a keyboard and controller controls reference accessible during play | P1 |

## 5.3 AI generation and cost management

| ID | Proposed GitHub issue | Priority |
|---|---|---|
| AI-01 | Discover compatible OpenRouter models and recover from retired selections | P1 |
| AI-02 | Provide Fast, Balanced and Quality presets with transparent behavior | P1 |
| AI-03 | Allow independent model selection for generation, modeling, gameplay and conversations | P1 |
| AI-04 | Distinguish invalid keys, insufficient funds, rate limits and transient provider failures | P1 |
| AI-05 | Prevent retries of permanent provider failures and uncertain paid turns | P0 |
| AI-06 | Display session spending, estimated costs and unknown pricing accurately | P1 |
| AI-07 | Support an optional enforced application spending ceiling before provider dispatch | P1 |
| AI-08 | Preserve successfully placed objects when an AI response fails mid-stream | P1 |
| AI-09 | Show which generation stages have completed and which remain | P1 |
| AI-10 | Generate a human-readable explanation of incomplete or substituted elements | P1 |
| AI-11 | Verify that a generated interactive element can actually be operated | P1 |
| AI-12 | Detect repeated generation failures and suggest a targeted recovery action | P1 |
| AI-13 | Compare model configurations against a reproducible hosted-world benchmark | P2 |
| AI-14 | Support targeted regeneration of a failed component without replacing its surroundings | P2 |
| AI-15 | Let the player request additional detail while preserving current gameplay progress | P2 |

## 5.4 Networking and simulation

| ID | Proposed GitHub issue | Priority |
|---|---|---|
| NET-01 | Continue desktop simulation while minimized or unfocused | P0 |
| NET-02 | Separate runtime roles before creating local gameplay objects | P0 |
| NET-03 | Prevent missing or stale player poses from activating origin-based gameplay triggers | P0 |
| NET-04 | Separate spectator controls from all player input actions | P0 |
| NET-05 | Preserve stable identity for repeated and procedurally generated object instances | P1 |
| NET-06 | Synchronize held-object ownership across disconnect and reconnect | P1 |
| NET-07 | Resolve reordered and duplicated gameplay commands exactly once | P0 |
| NET-08 | Bound outbound state queues and prioritize critical interactions over cosmetic updates | P1 |
| NET-09 | Add a configurable network impairment harness for hosted play | P1 |
| NET-10 | Recover when the Mac changes network interfaces or IP addresses | P1 |
| NET-11 | Explain denied local-network access and blocked discovery on macOS | P1 |
| NET-12 | Reconcile different desktop and headset simulation timelines without camera displacement | P1 |
| NET-13 | Suspend hosted activity when the last ready headset disappears | P0 |
| NET-14 | Measure actual interaction latency separately from rendering latency | P1 |
| NET-15 | Restore authoritative state after a snapshot revision gap | P1 |

## 5.5 Persistence and world integrity

| ID | Proposed GitHub issue | Priority |
|---|---|---|
| SAVE-01 | Prevent pause or quit during generation from replacing a complete recovery save | P0 |
| SAVE-02 | Make repeated background-save and quit callbacks idempotent | P0 |
| SAVE-03 | Validate hosted checkpoints before replacing the last known-good copy | P0 |
| SAVE-04 | Preserve meaningful dynamic object state across hosted recovery | P1 |
| SAVE-05 | Verify pending rules and delayed actions survive save and restore exactly once | P1 |
| SAVE-06 | Preserve the headset's original world when joining or leaving a hosted session | P0 |
| SAVE-07 | Recover safely from a desktop crash during a save transfer | P0 |
| SAVE-08 | Show when the current world was last successfully synchronized | P1 |
| SAVE-09 | Detect unavailable save storage before announcing success | P1 |
| SAVE-10 | Provide disposable sample worlds for testing with no effect on personal saves | P1 |

## 5.6 Diagnostics and feedback

| ID | Proposed GitHub issue | Priority |
|---|---|---|
| LOG-01 | Correlate host, service and headset events under one diagnostic session | P1 |
| LOG-02 | Introduce explicit Beta Research Mode for detailed transcripts and outcomes | P1 |
| LOG-03 | Record a rolling diagnostic history around feedback markers | P1 |
| LOG-04 | Submit voice feedback without triggering a generation turn | P1 |
| LOG-05 | Collect feedback while disconnected and synchronize it once | P1 |
| LOG-06 | Export a complete cross-device diagnostic archive from the Mac | P1 |
| LOG-07 | Generate a readable session summary for engineering and product review | P1 |
| LOG-08 | Guarantee credential and pairing-secret redaction throughout exported diagnostics | P0 |
| LOG-09 | Track generation correction, cancellation and abandonment patterns | P1 |
| LOG-10 | Preserve diagnostic context after a crash without corrupting existing records | P1 |
| LOG-11 | Bound logging overhead, file size and retention on both devices | P1 |
| LOG-12 | Provide an offline diagnostic replay of recorded gameplay events | P2 |
| LOG-13 | Turn selected feedback into a locally reviewed GitHub issue draft | P2 |
| LOG-14 | Compare two beta sessions and identify performance or usability regressions | P2 |

## 5.7 Spectating and experience refinement

| ID | Proposed GitHub issue | Priority |
|---|---|---|
| VIEW-01 | Smooth spectator follow movement and handle walls and obstructed views | P1 |
| VIEW-02 | Frame the current activity automatically when the player changes location | P1 |
| VIEW-03 | Provide an overhead view that scales to the actual generated world | P1 |
| VIEW-04 | Display player hands, held objects and successful interactions accurately | P1 |
| VIEW-05 | Immediately clear spectator content after consent withdrawal | P0 |
| VIEW-06 | Provide a clean presentation mode without engineering overlays | P1 |
| VIEW-07 | Automatically reduce desktop rendering load when the host is under pressure | P1 |
| VIEW-08 | Bookmark camera positions for memorable moments | P2 |
| VIEW-09 | Offer an optional cinematic camera that follows interesting authorized events | P2 |
| VIEW-10 | Capture an optional local highlight reel after explicit recording permission | P3 |

These 86 candidate specifications are a discovery inventory. Some overlap with the existing board. Consolidate overlaps and post the genuinely independent work.

### First regression investigations

Confirm these observations against the live branch and capture a failing test before classifying a hypothesis as a confirmed defect. Leave the held work in section 21 untouched.

| Draft | Reproduction | Required evidence |
|---|---|---|
| SAVE-01/02 | In a disposable profile, save a complete world, start a replacement, pause after the first placement and quit before completion. Compare the pause/quit path in `Saves.Leave` with the unsettled check in `KeepProgress`. | Restart recovers the prior complete world. Any partial build is identified separately. Repeated shutdown cannot evict the last complete backup. |
| NET-01 | Minimize the built host for 10 minutes during an active, consented session. Run a timed door, moving ball and one-shot reward. Repeat with the viewport disabled. | Record authoritative ticks, score, connection continuity and rendering load. Restoring the window produces no catch-up burst. |
| NET-03/04 | Put a trigger at the origin, remove the tracked player proxy and fly the spectator through it. Send keyboard input while changing desktop focus. | No player event, reward, grip, reset or model turn. The real wearer can trigger the event exactly once after resynchronization. |
| REL-04 | Launch a fixture with decoy settings and photo directories. Trace reads by `ImagineSettings.Load` and writes by the held camera as well as ordinary saves. | All paths stay inside the disposable profile. No request reaches a configured personal endpoint. Marker files and unrelated data stay unchanged. |
| AI-04/05 | Script invalid credentials, insufficient credits, a rate limit, a response cut off after one placement and a lost final acknowledgment. | Show a distinct user action per failure. Count provider dispatches and accepted statements. No blind retries, double billing or duplicate placements. |
| UX-05 | Compare the welcome text, contextual hints, controls reference and actual action bindings. Check the instruction to take an object by touch versus grip. | Each prompt describes the real binding and disappears after success. Record any physical-device question for the joint session. |
| LOG-08 | Inject unique marker credentials, personal paths and transcript phrases into status, errors, Unity warnings and a feedback export with research mode both on and off. | Unzip both archives and inspect every member. Secrets are absent in both, and unapproved text is absent from the redacted package. |

Create further issues as implementation and testing reveal new problems.

---

# 6. Development organization

Continue the two-lane workflow.

| Milestone | Lane A — Unity and Quest | Lane B — Service and infrastructure |
|---|---|---|
| 0 | Current integration verification | Complete active server batch |
| 1 | Desktop application entry and splash | Packaged service and configuration |
| 2 | First-run UI and connection screens | Model catalog, credentials and service readiness |
| 3 | Quest pairing and lobby | Discovery, secure pairing and room lifecycle |
| 4 | Authoritative Unity simulation | Ordered replication and test harness |
| 5 | Hosted hands, movement and gameplay | Speech and generation integration |
| 6 | Spectator cameras and consent | Diagnostics and session collection |
| 7 | Save recovery and onboarding | Export, feedback and packaging |
| 8 | Regression and visual refinement | Fault injection, reliability and integration |
| 9 | Final Mac and APK builds | Release verification and documentation |

Run independent engineering research alongside implementation where practical.

Before splitting cross-device work, agree on a concise shared contract. Avoid two agents independently inventing incompatible network messages or state representations.

The orchestrator must review changes, verify acceptance criteria and test the integrated result.

---

# 7. Build a working release pipeline first

**Existing issues:** #268, #269, #271, #272, #290, #291.

Do not wait until the end to discover that the product cannot be packaged.

## Phase 0A — Verify the baseline

- Complete or safely checkpoint active batches.
- Run the full server, script and Unity suites.
- Verify the current catalog.
- Verify the Unity Android and macOS build environments.
- Verify CPU architecture and native dependencies.
- Verify Whisper weights by opening the actual model.
- Verify that test profiles cannot reach personal saves.
- Record the baseline commit and existing failures.

## Phase 0B — Produce preliminary artifacts

Produce an early development candidate containing:

- A launchable Mac application.
- A working packaged service.
- A Quest APK.
- Matching version metadata.
- A diagnostic output directory.

This candidate is an engineering checkpoint. It does not qualify as the final beta.

Repeat packaging whenever significant infrastructure changes invalidate earlier evidence.

## Phase 0C — Establish release isolation

Create a durable local beta output directory outside the temporary agent worktrees.

Never overwrite the most recent verified candidate while building another.

Maintain separate folders for:

- Development builds.
- Candidate builds.
- Verified builds.
- Test evidence.
- Diagnostic exports.

---

# 8. Desktop application

**Existing issues:** #273–#277.

Use the Unity project as the desktop frontend and authoritative simulation host.

Package the existing FastAPI service alongside it.

## Runtime modes

| Mode | Responsibility |
|---|---|
| Desktop Host | Room management, AI service and simulation |
| Quest Hosted | XR rendering, local tracking and interaction |
| Standalone | Existing independent behavior |
| Developer/Test | Existing desktop development and automated fixtures |

Select the runtime mode before creating player objects.

Use explicit runtime roles throughout input, rendering, networking, saves and application lifecycle.

## Visual direction

Build a polished interface that belongs to ImagineVR.

- Dark charcoal and deep blue surfaces.
- Restrained luminous accents.
- Existing terminal-inspired typography for identity and technical information.
- Clear proportional typography for ordinary controls.
- Strong visual hierarchy.
- Generous spacing.
- Consistent cards, buttons and navigation.
- Smooth, purposeful transitions.
- Accessible foreground contrast.
- Reduced-motion settings.
- High-DPI support.
- Keyboard and trackpad navigation.

Avoid excessive decoration, endless dashboards, exposed developer controls and decorative statistics with no clear purpose.

### Splash screen

A blinking prompt types:

> Imagine a forest at sunrise.

The typed request becomes a small procedurally assembled landscape around the ImagineVR wordmark.

Make this lightweight and entirely local.

- Skip with click, Enter, Space or Escape.
- Advance automatically within three seconds.
- Provide a still alternative.
- Do not perform paid generation.
- Do not block setup on network availability.
- Never allow skip input to activate an underlying control.

### Home screen

The primary action is **Host a Session**.

Secondary actions:

- Continue previous session when available.
- Settings.
- Diagnostics and Feedback.
- Connection Help.
- Quit.

Show an understandable readiness summary.

### Hosting screen

Suggested layout:

```text
┌────────────────────────────────────────────────────────────┐
│ ImagineVR                    Hosting     Settings     Help  │
├───────────────────────────────────────┬────────────────────┤
│                                       │ Connection         │
│                                       │ Quest 3S           │
│       Live world / Pairing QR         │ Network status     │
│                                       │                    │
│                                       │ AI status          │
│                                       │ Model              │
│                                       │ Speech recognition │
│                                       │                    │
│                                       │ Session activity   │
├───────────────────────────────────────┴────────────────────┤
│ Camera controls      Feedback      Diagnostics     End     │
└────────────────────────────────────────────────────────────┘
```

Use a large live viewport when watching is enabled. When hosting privately, show operational information without displaying the player's world.

Keep advanced diagnostics collapsible.

### Managed service

The application must automatically:

- Start one owned service.
- Prepare local speech recognition.
- Verify actual readiness.
- Handle startup failures.
- Detect conflicting ports.
- Remain operational when minimized.
- Recover from service failures safely.
- Close child processes and networking resources on exit.

Never require the tester to install Python, Unity, `uv`, dependencies or edit environment files.

Use a packaged, Apple silicon-compatible runtime and include required prompts, catalog files, native libraries, examples and notices.

Test the distributed application from a different directory with the development checkout unavailable.

---

# 9. AI configuration

**Existing issue:** #276.

The ordinary first-run setup should only require an OpenRouter API key.

## Recommended defaults

| Setting | Default |
|---|---|
| Provider | OpenRouter |
| Generation model | `anthropic/claude-haiku-5.5`, when available |
| Asset modeling | Inherit generation model |
| Detail and gameplay | Inherit generation model |
| NPC conversations | Inherit generation model |
| Speech recognition | Local faster-whisper |
| Speech model | `base.en` |
| Processing | CPU |
| Reasoning | Off |
| Quality preset | Balanced |
| Generation depth | 2 |
| Generated images | Off |
| External speech synthesis | Off |
| Hosting | Private LAN |
| Spectating | Requires wearer consent |
| Research logging | Offer explicit enrollment during setup |

### Setup wizard

1. Welcome and explanation.
2. OpenRouter key entry.
3. Credential verification.
4. Compatible model discovery.
5. Recommended configuration.
6. Local speech preparation.
7. Network readiness.
8. Privacy and research preferences.
9. Start hosting.

Allow users to revisit any completed step.

Opening the app never initiates a paid model request.

### Model selection

Implement three understandable presets.

**Fast**

- Favor immediate interaction.
- Use the existing lightweight sketch behavior.
- Minimize optional model calls.

**Balanced**

- Use existing depth-two generation.
- Allow detailed assets, world dressing and gameplay generation.
- Preserve tested default limits.

**Quality**

- Allocate additional detail work within configured token, time and spending constraints.
- Preserve the selected model unless the user explicitly changes it.
- Keep optional paid image generation disabled unless separately enabled.

Advanced settings expose independent models for each existing generation role.

Show prices, context information and availability when known.

Never silently switch to a more expensive model.

Because existing Python configuration is initialized at import time, introduce a validated immutable configuration snapshot for each turn. Apply changes between turns, or perform a controlled restart with complete recovery if a setting genuinely requires it.

### Spending controls

Show:

- Current model.
- Session cost.
- Latest turn cost.
- Provider-confirmed versus estimated costs.
- Input and output usage.
- Additional modeling or refinement requests.
- Unknown pricing.

Support a voluntary session spending ceiling, disabled by default until configured by the tester.

For an enabled enforced ceiling, reserve sufficient budget before dispatch, include concurrent requests and decline further calls when safe reservation cannot be established. Never represent an approximate application estimate as a guaranteed provider-side billing limit.

Treat authentication, exhausted credits, unavailable models, rate limiting, timeouts and failed streams as distinct conditions.

### Credentials

Use macOS Keychain for persistent storage and an in-memory option for temporary use.

Never expose the API key through:

- APK configuration.
- Command-line parameters.
- Diagnostic logs.
- Feedback exports.
- Public repositories.
- Desktop pairing invitations.
- Unexpected provider destinations.

---

# 10. Hosting and pairing

**Existing issues:** #274, #278, #279, #285 and relevant parts of #101–#106.

Build a private single-headset room first.

Do not require the full multiplayer backlog to be completed.

## QR pairing

Use supported Quest 3S QR detection.

- Large, high-contrast standard QR.
- No embedded logo.
- QR version at most 10.
- Enlarge and regenerate controls.
- Visible expiration.
- Clear framing instructions.
- Request spatial permission only when necessary.
- Stop detection immediately after completion or cancellation.
- Do not retain camera imagery.

The invitation contains the information necessary to reach and authenticate the intended host. Never include long-lived secrets.

## Automatic discovery

Use local service discovery such as Bonjour and mDNS.

- Discover nearby computers.
- Distinguish computers with identical names.
- Remove stale entries.
- Handle multiple interfaces.
- Show matching confirmation details.
- Recover from denied local-network permissions.
- Continue working when camera access is declined.

Use a common authenticated pairing flow for both methods.

The QR path must remain usable when multicast discovery is blocked but direct LAN connectivity remains available.

## Connection states

| State | Expected behavior |
|---|---|
| Starting | Initialize service and dependencies |
| Waiting | Host ready without active world |
| Pairing | Accept temporary invitations |
| Connected | Device approved |
| Active | Ready headset participating |
| Suspended | Shared world frozen |
| Recovering | Verify identity and synchronize |
| Ending | Preserve checkpoints and release resources |
| Error | Offer meaningful recovery |

Initial network timing defaults:

- One-second heartbeat.
- Five-second detection window for lost connectivity.
- Sixty-second reconnect reservation.

Tune these based on testing.

Explicit exit ends play immediately.

A connected computer with no ready headset cannot play, generate or simulate an active world.

---

# 11. Desktop simulation and responsive VR

**Existing issues:** #103–#106, #108, #109, #280–#284.

This is the central engineering requirement.

## Authority

| System | Responsible device |
|---|---|
| Head tracking | Quest |
| Hand tracking and local control feedback | Quest |
| Stereo rendering | Quest |
| User comfort and immediate view updates | Quest |
| AI requests | Mac |
| Speech recognition | Mac |
| Procedural generation | Mac |
| Shared physics | Mac |
| Gameplay rules and scores | Mac |
| NPC decisions | Mac |
| Object ownership | Mac |
| Ordered world revisions | Mac |
| Personal saves and preferences | Quest |
| Spectator cameras | Mac |

Implement one authoritative simulation.

The headset may predict visual movement, but it must not independently award points, resolve conflicting actions, generate duplicate turns or maintain a second divergent world.

## Hosted protocol

Introduce a versioned hosted-session interface alongside current standalone compatibility.

Required capabilities:

- Discovery and pairing.
- Membership and readiness.
- Input focus and presence.
- Initial snapshot.
- Ordered world revisions.
- Replaceable pose updates.
- Reliable interaction events.
- Object ownership and authoritative corrections.
- Generation progress and outcome notifications.
- Checkpoints.
- Recovery and resynchronization.
- Consent.
- Diagnostic collection.

Include stable identifiers for rooms, participants, world generations, objects, actions, turns and revisions.

Reuse established authenticated transport and serialization libraries. Keep private service controls local.

## Simulation development order

1. Establish a static shared world.
2. Synchronize a moving object.
3. Replicate a tracked player.
4. Synchronize grab and release.
5. Synchronize interactions and switches.
6. Add rules and rewards.
7. Integrate streamed generation.
8. Add creatures, vehicles, weapons and custom behaviors.
9. Add checkpoint restoration and reconnect.
10. Measure real performance.

Start with approximately 30 Hz pose transmission and 20–30 Hz dynamic state updates. Tune from measurement.

Use bounded queues, interpolation and selective updates.

Never wait for a network round trip before rendering tracked head movement.

Prevent full-state retransmission every frame.

## Regression requirements

- A held object cannot duplicate.
- A repeated action cannot score twice.
- A stale command cannot mutate a replaced world.
- A dropped connection cannot spend money through queued commands.
- A spectator camera cannot enter zones or influence NPC behavior.
- A missing head cannot activate a zone at the origin.
- Desktop focus loss cannot stop active hosted gameplay.
- A disconnect does not create a second player on rejoin.

Exercise repeatable transport degradation:

| Profile | Conditions |
|---|---|
| Ideal | Local transport and no artificial impairment |
| Typical | 20 ms added latency and small jitter |
| Degraded | 75 ms added latency and 2% packet loss |
| Poor | 150 ms added latency and 5% packet loss |
| Interrupted | Complete disconnect followed by recovery |

Confirm actual behavior using normalized state comparisons and seeded interactions.

---

# 12. Make generated worlds genuinely playable

**Existing issues:** #165, #185, #186, #188, #224–#226, #261, #262, #268–#272.

The most important product measure is whether the user can do what they asked for.

A world containing a basketball hoop and an unusable ball has not fulfilled a basketball request.

## Evaluate each generated world

Where supported by the existing language and runtime, check:

- Are the requested objects present?
- Are important objects visible?
- Are they reachable?
- Do interactions work?
- Can the player understand what to do?
- Is the environment physically navigable?
- Does the score change correctly?
- Are custom models actually represented?
- Did an edit destroy anything unintentionally?
- Can the experience survive saving and loading?

Use actual Unity outcomes alongside server-side checks.

### World quality report

After generation, provide a short player-facing summary:

- What was created.
- What is ready to use.
- What is still being refined.
- Anything that could not be completed.
- A useful first action.

Do not overwhelm players with technical reports. Place detailed evidence in diagnostics.

### Intelligent recovery

When part of a request fails:

- Preserve successful elements.
- Identify the specific missing requirement.
- Attempt the existing permitted repair within budget.
- Offer a targeted follow-up.
- Avoid replacing the entire world.
- Avoid repeated automatic spending.

### Generation phases

Show meaningful states:

- Listening.
- Transcribing.
- Understanding.
- Building the environment.
- Preparing interactions.
- Refining details.
- Ready to explore.
- Complete.

Only display stages that are actually occurring.

Offer cancellation throughout applicable stages.

Allow interaction with completed portions while optional refinement continues.

---

# 13. A delightful first-world experience

The first environment determines whether the user understands the product.

Build an optional guided experience using existing procedural systems.

## The workshop

Provide a lightweight, locally available introductory environment after the wearer has joined a session.

It should demonstrate:

- A clearly interactable object.
- A reachable button or lever.
- A small physics interaction.
- A visible consequence.
- A simple goal.
- A natural transition to creating something original.

No paid generation is necessary to experience the workshop.

Use it to verify controller interaction, rendering, simulation, communication and spectator functionality even when OpenRouter is unavailable.

The workshop must be skippable and must not overwrite personal worlds.

## First five interactions

Teach through doing:

1. Look around.
2. Pick something up.
3. Activate something.
4. Change the environment.
5. Create and save something personal.

Show concise instructions near the relevant interaction.

Do not require reading a wall of text.

## Starter inspiration

Offer categorized suggestions:

| Category | Example |
|---|---|
| Explore | A floating island with waterfalls and an observatory |
| Play | A bowling alley with a working score counter |
| Experiment | A room with low gravity and colorful bouncing balls |
| Create | A small studio filled with interactive sculptures |
| Adventure | An ancient temple with a hidden mechanical door |
| Relax | A quiet lakeside cabin at sunset |
| Drive | A canyon course with a small rover |
| Discover | A miniature solar system I can walk through |

Suggestions must use the ordinary generation pipeline.

### Additional refinement

- Ensure important messages remain readable in bright and dark worlds.
- Provide real interaction affordances.
- Keep terminal history available.
- Avoid displaying false success.
- Maintain a clear distinction between listening, waiting and failure.
- Make stopping an action discoverable.
- Avoid unsolicited camera motion.
- Never cover critical gameplay unnecessarily.

---

# 14. World persistence and recovery

**Existing issues:** #138, #283, #284 and relevant portions of #105, #106 and #126.

The player must be able to trust the application.

## Ownership

The Mac maintains the live authoritative working state.

The Quest owns the user's private save library.

Transfer only explicitly selected worlds and necessary checkpoints.

## Save requirements

- Versioned snapshots.
- Durable acknowledgment.
- Previous valid backup.
- Atomic replacement.
- Restoration after abnormal termination.
- Clear success and failure messages.
- Visible last synchronization time.
- Compatibility with existing saves.

Preserve meaningful supported gameplay state, including custom assets, terrain changes, object identities, rule progress, scores, doors, held items, scheduled actions and dynamic state.

Never treat a response generated by the AI as proof of what the runtime accepted.

## Critical regression scenarios

- Pause halfway through generation.
- Quit immediately after a pause.
- Terminate the host while writing.
- Remove connectivity during checkpoint transfer.
- Simulate insufficient storage.
- Restore a deliberately truncated snapshot.
- Save during a distraction or pending interaction.
- Load while a stale network update is in flight.
- Return from a hosted world to a previous private world.

Protect complete recovery snapshots from partially built replacements.

Explicitly test the known handover concerns involving pending rule transitions and the recovery of moving objects.

---

# 15. Spectator experience

**Existing issues:** #286 and #287.

A live spectator interface is a required beta feature.

## Three camera modes

### Follow

- Smooth third-person view.
- Sensible distance.
- Obstruction handling.
- Stable horizon.
- No influence on headset camera movement.

### Free camera

- Keyboard, mouse and trackpad navigation.
- Adjustable speed.
- Focus on selected objects.
- Reset framing.
- Clear controls reference.

### Tabletop

- Overhead view.
- Zoom and orbit.
- Frame the play area.
- Observe player movement and unfolding interactions.

## Spectator presentation

Offer two presentation styles:

**Clean View**

Designed to watch or demonstrate the experience without UI clutter.

**Developer View**

Optional overlays showing connection health, simulation performance, frame timing, object count, generation progress and AI costs.

Allow smooth transitions without pausing the underlying simulation.

## Consent and privacy

- Default to private hosting.
- The wearer grants viewing permission.
- Display a persistent viewing indicator.
- Allow immediate revocation.
- Clear buffered imagery when viewing ends.
- Keep private transcripts and system overlays out of the normal spectator view.
- Never grant gameplay authority automatically.

Disabling spectating must reduce unnecessary rendering load.

---

# 16. Diagnostics, feedback and product analytics

This subsystem is essential to the purpose of the beta.

Build it so the user can return with actionable information that other agents can investigate.

## 16.1 Structured event recording

Reuse existing request IDs and tracing.

Every applicable event includes:

- Schema version.
- Build and commit identifier.
- Shared session ID.
- Device role.
- Event identifier.
- Request ID and attempt.
- World generation and revision.
- Timestamp.
- Monotonic local timing.
- Severity.
- Category.
- Bounded structured details.

Record machine-readable NDJSON.

Keep clocks and durations separate between devices.

## 16.2 Required engineering telemetry

| System | Record |
|---|---|
| Startup | Environment, versions, dependency readiness, initialization duration |
| Connectivity | Pairing, heartbeat, disconnects, resync, latency and traffic |
| Speech | Capture duration, local transcription duration, confidence when available |
| Generation | Model, requests, tokens, costs, timeouts, failures and retries |
| Runtime | Placements, substitutions, skipped operations and failed interactions |
| Physics | Significant events, ownership transitions and synchronization disagreements |
| Performance | Frame timing, memory, dropped frames, simulation time and scene complexity |
| Persistence | Save state, revisions, acknowledgments, restoration and failures |
| Reliability | Exceptions, abnormal termination and recovery |
| Product | Feature usage, discovery, corrections and explicit feedback |

Aggregate high-frequency counters every second.

Do not synchronously flush every frame or every pose sample to storage.

## 16.3 Beta Research Mode

During setup, explain and recommend a detailed research mode for this personal beta.

Require affirmative enrollment before storing transcripts.

When enabled, record:

- Recognized player requests.
- Corrections.
- Generated responses.
- Generated statements.
- Actual accepted outcomes.
- Failed and incomplete generation.
- Requests for changes.
- Repeated attempts.
- Undo and redo.
- Interaction outcomes.
- Time to first successful action.
- Time spent using generated features.
- Explicit ratings.
- Feedback notes.

Allow this setting to be disabled during a session.

Never store raw microphone recordings, camera imagery, authentication tokens, credentials or unnecessary personal files.

Do not automatically upload research data.

## 16.4 Instant feedback

Implement an accessible feedback action in VR and on the Mac.

In VR, allow the user to mark a moment and optionally dictate an explanation.

Example:

> “This door looks great, but I couldn't figure out how to open it.”

The application should associate this with:

- Current world.
- Current revision.
- Most recent generation request.
- Nearby relevant interaction events.
- Recent errors.
- Performance history.
- Current build.
- Current model configuration.

Do not send feedback speech through the world-generation pipeline.

Provide categories:

- Bug.
- Performance.
- Incorrect generation.
- Voice recognition.
- Difficult interaction.
- Confusing instructions.
- Comfort.
- Feature suggestion.
- Something I liked.
- Other.

Keep a rolling history covering 60 seconds before and 15 seconds after a marker.

Queue feedback locally during disconnection.

## 16.5 Product discovery measurements

Collect evidence to answer:

- How long does setup take?
- Where does initial pairing fail?
- How long before the player successfully generates something?
- How many requests require correction?
- How frequently does the model substitute objects?
- How often does a user receive an unusable generation?
- Which interactions are attempted repeatedly?
- How often does the user abandon a world?
- Which types of worlds retain attention?
- What does the user explicitly enjoy?
- When does generation feel slow?
- How frequently does the user need help?
- What is the cost of one successful creative experience?

Treat inferred friction as an investigation hypothesis.

Do not equate repeated requests or short sessions with dissatisfaction without supporting evidence.

## 16.6 Session Review

Build a Mac screen containing:

- Session overview.
- Searchable timeline.
- Requests and responses.
- Generation outcomes.
- Feedback markers.
- Error groups.
- Performance charts.
- Cost breakdown.
- Feature usage.
- Export controls.

Provide filters for major failures, slow requests, feedback, world changes and successful interactions.

Make the session understandable without reading raw log files.

## 16.7 Diagnostic package

Provide one-click export.

```text
ImagineVR-Feedback-<session>-<date>.zip
├── README.txt
├── summary.md
├── manifest.json
├── timeline.ndjson
├── feedback.ndjson
├── performance.csv
├── usage-summary.json
├── host/
│   ├── application.ndjson
│   ├── service.ndjson
│   └── errors.ndjson
├── headset/
│   ├── session.ndjson
│   └── errors.ndjson
└── research/
    ├── transcripts.ndjson
    ├── generation-outcomes.ndjson
    └── interaction-summary.json
```

Collect headset diagnostics through the authenticated connection with permission.

Preserve an ADB-based recovery option.

Allow a redacted export and an explicitly selected research export.

Show exactly what is included before generating the archive.

Retain at most 20 sessions or 250 MB per device by default.

Protect explicitly exported archives from automatic pruning.

## 16.8 Agent-ready bug reports

Allow the tester to select a recorded problem and generate a local issue draft containing:

- Short title.
- Expected behavior.
- Observed behavior.
- Reproduction sequence.
- Relevant timeline.
- Build information.
- Affected subsystem.
- Evidence references.
- Potential regression test.

Do not automatically publish personal diagnostic data.

---

# 17. Testing strategy

## 17.1 Required automated tests

Build on existing server, Unity and integration tests.

For every meaningful new feature:

1. Define acceptance criteria.
2. Establish an automated test where practical.
3. Ensure the test detects a broken implementation.
4. Implement the behavior.
5. Run focused tests.
6. Run the relevant full suites.
7. Integrate.
8. Verify the merged result.
9. Record evidence.

Do not weaken tests to achieve a green result.

Run the repository verification commands through the existing appropriate wrappers:

```bash
scripts/check.sh server
scripts/check.sh play
scripts/check.sh catalog
scripts/check.sh apk
```

Include script tests, built-player rendering verification, hosted integration tests and packaging checks.

## 17.2 Golden world regression suite

Create reproducible fixtures for these experiences.

| World | Important verification |
|---|---|
| Bowling alley | Physical interaction, scoring, reset |
| Moon base | Multiple requested elements and doors |
| Medieval village | Navigation, NPCs and modifications |
| Basketball court | Grabbing, throwing and scoring |
| Vehicle course | Movement and synchronization |
| Mechanical puzzle | Rules and one-time rewards |
| Nature environment | Terrain, rendering and atmosphere |
| Custom sculpture | Procedural asset generation and editing |
| Interior room | Doors, furniture and item interactions |
| Creature habitat | Autonomous movement and targeting |
| Physics playground | Multiple dynamic bodies and collisions |
| Interrupted construction | Cancellation and recovery |
| Large generated world | Memory and rendering behavior |
| Night environment | Lighting and readability |
| Saved adventure | Restoration and narrative progress |

Use scripted providers for automated tests.

Keep a separate set of held-out requests to evaluate generation quality honestly.

## 17.3 Failure injection

Deliberately test:

- Wrong API key.
- Insufficient credits.
- Provider rate limiting.
- Slow response.
- Partial stream.
- Invalid model output.
- Unsupported model configuration.
- Interrupted speech.
- No microphone permission.
- No camera permission.
- Blocked local-network access.
- Duplicate pairing attempts.
- Expired invitation.
- Invalid checkpoint.
- Host crash.
- Headset disconnect.
- Out-of-order network events.
- Missing world revision.
- Desktop minimize.
- Host restart.
- Disk-full condition.
- Diagnostic export failure.
- Unexpected application termination.

Every failure should leave the user with an understandable state and a recovery path.

## 17.4 Visual quality review

Inspect actual built application screenshots.

Capture:

- Splash.
- Home.
- Setup.
- Model selection.
- Pairing.
- Hosting.
- Live spectator view.
- Diagnostics.
- Feedback.
- Connection failure.
- Recovery.
- Representative generated worlds.

Check:

- Alignment and spacing.
- Readability.
- Text clipping.
- Button hierarchy.
- Keyboard focus.
- Disabled states.
- Empty states.
- Loading states.
- Network failure states.
- Window resizing.
- Retina display scaling.
- Bright and dark environments.
- Missing shaders and materials.

Do not accept an interface simply because it compiles.

Conduct at least two deliberate visual refinement reviews after the main interface becomes functional.

## 17.5 Performance targets

| Measurement | Target |
|---|---|
| Quest native rendering | Target 72 Hz or better |
| Frame budget at 72 Hz | Approximately 13.9 ms |
| Desktop spectator rendering | Target 60 FPS, degrade gracefully |
| Healthy LAN interaction confirmation | Below 100 ms p95 |
| Lost connection detection | Within five seconds |
| Desktop splash | Three seconds maximum |
| Diagnostic sampling | Once per second for aggregate metrics |
| Resource cleanup | No sustained unbounded growth |
| Duplicate paid generation | Zero |
| Repeated one-shot rewards | Zero |
| Complete save lost during recovery | Zero |
| Unauthorized secret exposure | Zero |

These are internal product targets. Record physical results honestly.

Measure frame-time distributions, p95 and p99 spikes, CPU load, memory, rendering load and network traffic.

Use built players. Editor-only performance numbers are insufficient.

## 17.6 Endurance testing

Run an automated endurance session lasting at least 30 minutes.

Include repeated:

- Generation.
- Editing.
- Stopping.
- World replacement.
- Grab and release.
- Saving.
- Loading.
- Toggling spectator views.
- Network interruption.
- Reconnection.
- Feedback markers.

If available resources permit, continue with a longer unattended soak test after the first candidate is preserved.

Report resource growth and identify the subsystem responsible for unexplained accumulation.

---

# 18. What the user should test when they return

Create a standalone `TEST-CHECKLIST.md` containing the following guided research session.

## Test 1 — First impressions

Without reading developer documentation:

- Open the app.
- Determine what it does.
- Configure the AI.
- Start hosting.
- Pair the headset.

Record anything confusing.

## Test 2 — Creative freedom

Ask for a world the development agents did not anticipate.

Evaluate:

- Did the AI understand?
- Did it build the important elements?
- Could you interact with them?
- Was it enjoyable?
- What would you have expected instead?

## Test 3 — Exact modification

Create a small environment.

Request:

- A different color.
- Another object.
- A change in location.
- Removal of one element.
- More detail.
- Undo and redo.

Check that unrelated elements remain unchanged.

## Test 4 — Physics

Try:

- Picking up objects.
- Throwing.
- Stacking.
- Hitting targets.
- Moving between objects.
- Opening doors.
- Using generated tools.

Record unexpected physics and uncomfortable behavior.

## Test 5 — Desktop hosting

Minimize the application and continue playing.

Confirm:

- The AI responds.
- The simulation continues.
- Head movement remains responsive.
- No desktop interaction is necessary.

## Test 6 — Spectating

Grant viewing permission.

Try each camera mode.

Confirm that spectator movement does not affect gameplay.

Revoke permission and verify that the view disappears immediately.

## Test 7 — Recovery

- Save a world.
- Disconnect from Wi-Fi.
- Reconnect.
- Restart the host.
- Reopen the world.
- Verify the important objects and progress.

## Test 8 — Feedback

Mark a frustrating moment and a successful moment.

Dictate feedback.

Open Session Review.

Export the diagnostic archive.

Confirm that someone unfamiliar with the session could understand what happened.

## Test 9 — Free exploration

Allow at least 20 minutes of completely unguided play.

Capture genuine ideas, moments of delight, confusing behavior and unexpected uses.

Do not limit experimentation to the prepared demonstrations.

---

# 19. Definition of done

## Release Gate A — Engineering candidate

- Mac application launches.
- Quest APK builds.
- Packaged service starts.
- Hosted protocol works.
- Simulated headset connects.
- Desktop simulation is authoritative.
- Generation and restoration tests pass.

## Release Gate B — Refined installable beta candidate

Required before presenting the first complete test build:

- Polished splash and home screen.
- Working API key setup.
- Model selection and defaults.
- Verified local speech recognition.
- QR and LAN pairing implementations.
- Complete solo hosting.
- Desktop-authoritative simulation.
- Responsive hosted controls.
- Generation, modification, cancellation and recovery.
- Independent spectator camera.
- World saving and restoration.
- Research logging and feedback.
- Single-click diagnostic export.
- Verified Mac application.
- Verified APK structure and build.
- Full automated regression suites.
- Completed visual refinement reviews.
- Endurance-test evidence.
- Installation guide.
- Known limitations.
- Physical test checklist.

No unresolved P0 defect in the candidate's supported paths may be silently accepted.

If a requirement cannot be completed, report the specific missing capability and preserve the latest functioning artifact.

## Release Gate C — Physical hardware qualification

Requires the user and a real Quest 3S.

Verify:

- Physical QR scanning.
- LAN discovery.
- Controller behavior.
- Microphone quality.
- Visual comfort.
- Frame timing.
- Tracking responsiveness.
- Real world generation.
- Physical object interaction.
- Spectating.
- Thermal behavior.
- Reconnection.
- Long-session reliability.

Do not block all software development while waiting for the headset.

Provide the installable candidate once Gate B is met. Clearly identify the remaining physical checks.

---

# 20. Deliverables

Create a local folder with this structure:

```text
ImagineVR/Beta/<version>/
├── ImagineVR.app
├── ImagineVR-macOS-arm64.zip
├── ImagineVR-Quest3S.apk
├── START-HERE.md
├── TEST-CHECKLIST.md
├── KNOWN-ISSUES.md
├── RELEASE-NOTES.md
├── BUILD-MANIFEST.json
├── SHA256SUMS.txt
├── screenshots/
└── verification/
    ├── automated-results.md
    ├── performance-results.md
    ├── endurance-results.md
    ├── packaging-results.md
    ├── compatibility.md
    └── hardware-validation.md
```

Provide a stable `Beta/LATEST.md` pointing to the newest verified candidate.

## Mac application requirements

- Apple silicon executable.
- Compatible packaged AI runtime.
- Working application icon and metadata.
- Accessible local speech model.
- Appropriate code signing.
- Required permissions and understandable explanations.
- Double-click launch.
- No source checkout dependency.
- No developer credentials.

Distinguish local test signing from public distribution and notarization. Do not advise disabling operating-system protections.

## Quest application requirements

- ARM64 APK.
- Correct OpenXR configuration.
- Required permissions.
- Matching protocol and catalog versions.
- No personal credentials.
- Installation instructions.
- Isolated beta application identifier to preserve existing user data.

## Manifest requirements

Record:

- Exact commit.
- Build date.
- Application version.
- Unity version.
- Architecture.
- Protocol version.
- Catalog version.
- Dependencies.
- Artifact hashes.
- Test outcomes.
- Signing status.
- Pending physical checks.

Both artifacts must come from the same verified integration revision.

---

# 21. Explicit exclusions

The following must remain outside the first release unless the user changes scope.

| Capability | Associated issues |
|---|---|
| Windows application and packaging | Windows portions of #290 and #291 |
| Multiple simultaneous headset users | Remaining #101–#124 |
| Public world sharing | #125–#137 beyond necessary validation |
| Community gallery | #141–#148 |
| Cooperative and competitive multiplayer | #149–#156 |
| Advanced NPC life simulation | #157–#164 |
| Additional language support | #166 |
| Optional gameplay expansions | #201–#204 |
| External agent gateway | Remaining #213–#222 |
| Spectator pranks | #288 |
| Desktop-controlled rover | #289 |
| Experimental texture processing | #293 |
| Cloud synchronization | Future |
| Public accounts and monetization | Future |
| Public distribution | Future |

## Explicitly held headset issues

The user wants to address these together when the headset is available.

**Do not implement, close or independently take ownership of:**

#49, #50, #51, #53, #54, #58, #64, #70, #82, #86, #87, #88, #96, #97 and #98.

Also leave #100's user-managed runner setup unchanged.

Document how these existing limitations affect the beta. Design new hosted workflows that avoid exposing the user to destructive recovery behavior without modifying the held work.

---

# 22. Continuous improvement after the candidate

Once a verified installable candidate exists:

1. Preserve its artifacts and commit.
2. Verify that the user can locate everything.
3. Continue running regression and reliability checks.
4. Review discoveries from automated testing.
5. Research the most valuable remaining improvements.
6. Create evidence-backed GitHub issues.
7. Continue implementing eligible work.

Use this priority order:

1. Data integrity and recovery defects.
2. Reliability and regression failures.
3. First-run usability.
4. Voice recognition and AI generation quality.
5. Interaction responsiveness.
6. Spectator polish.
7. Diagnostics and feedback quality.
8. Performance and resource efficiency.
9. Additional creative capabilities.
10. Optional desktop interactions.
11. World history and portability.
12. Remaining multiplayer work.
13. Broader backlog.

Maintain a separate development line after preserving the candidate.

Never replace a verified build with an unverified one.

Continue productive work until all eligible tasks are completed, execution resources are exhausted or a genuine external blocker prevents further progress.

If an external blocker affects only one feature, continue everything else.

---

# 23. Final self-review

Before declaring the beta candidate ready, conduct five independent reviews.

### Software engineering review

- Is authority unambiguous?
- Are failure modes recoverable?
- Are there duplicated implementations?
- Are resource lifetimes controlled?
- Are dependencies necessary and maintainable?

### Product review

- Can a new user understand the application?
- Does the first world feel rewarding?
- Does the user understand what they can create?
- Does the interface encourage experimentation?
- Is there an obvious next action?

### Visual review

- Does the application feel cohesive?
- Does each screen look finished?
- Is information legible?
- Do transitions communicate meaningful changes?
- Is anything visibly placeholder-quality?

### Reliability review

- Could the user lose a world?
- Could the user accidentally spend money twice?
- Could the desktop crash leave the headset stranded?
- Could a spectator interfere without permission?
- Are diagnostic records trustworthy?

### Testing review

- Are the installation instructions sufficient?
- Has the installed application actually been launched?
- Can the user collect feedback easily?
- Can another engineering agent reproduce reported problems?
- Are unsupported and untested cases honestly documented?

Resolve significant findings before promoting the candidate.

---

# 24. Handover and completion

When the user returns, the result should be immediately understandable.

Provide:

- A concise description of what is ready.
- Direct local paths to the Mac app and APK.
- Installation instructions.
- Recommended AI settings.
- How to pair the headset.
- Suggested first requests.
- How to enable spectator mode.
- How to capture and export feedback.
- Completed issue numbers.
- Newly created issues.
- Outstanding defects and hardware checks.
- Automated test and performance evidence.
- Current development status.

The user should not need to reconstruct the development session to understand how to try ImagineVR.

## Final instruction

Take ownership of the product experience. Exercise independent judgment. Research difficult problems. Improve weak areas. Discover missing requirements. Build evidence that the application works. Preserve the user's work and make the first beta something genuinely worth experiencing.

**Do not stop at a technically functional prototype when meaningful refinement remains achievable.**

When this plan has been completed, preserve the release artifacts, transfer remaining work to GitHub and the active handover, update durable documentation and verify that future sessions can continue without this file.

**Then delete `PLAN.md` itself and remove temporary references to it so a stale plan never remains behind. Do not delete the user's data, release artifacts, diagnostics, test evidence or active handover records.**
