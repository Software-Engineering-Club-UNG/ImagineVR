# ImagineVR Beta 1 · Agent handbook

**One Mac, one Quest 3S, one wearer.** Use [the release checklist](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294) to find work, [the evidence register](beta/FRESHNESS.md) to check what can be trusted, and the primary checkout’s temporary `PLAN.md` for scheduling while it exists. These guides specify expected behavior. Only a dated result for a matching build demonstrates that behavior.

## Read by responsibility

| If you own… | Read first | Bring back |
|---|---|---|
| Integration and triage | [Issue map](beta/ISSUES.md) · [Freshness rules](beta/FRESHNESS.md) | Actual issue, base and result commits, affected guides and evidence |
| First run and pairing | [First-run journeys](beta/first-run.md) | A new profile reaching the workshop with each pairing method, including a denied permission |
| Speech and models | [AI settings and billing](beta/ai-settings.md) | Provider dispatch counts, per-turn settings and an actionable failure example |
| Room, simulation or cameras | [Hosted simulation](beta/hosted-simulation.md) | A shared revision trace and a no-viewer comparison |
| Saves and recovery | [Checkpoint recovery](beta/recovery.md) | A restart from each interrupted write and a late-acknowledgment result |
| Telemetry and feedback | [Session evidence](beta/feedback.md) | Paired redacted and opt-in exports from synthetic data |
| Test design | [Acceptance scenarios](beta/acceptance.md) · [Joint playtest](beta/playtest.md) | Repeatable automation evidence, then separately recorded observations with the user |
| Release | [Mac and Quest packaging](beta/mac-release.md) | A matching artifact pair, checksums, manifest and limitations |

### Coordinate before filing or coding

1. Check [#294](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294) and recent issues by title, including closed ones. Claim one outcome. Refer to the issue map before opening another ticket. Use #305–#310 for the diagnostics and feedback work. The implementation session owns code and field evidence.
2. Keep #295 for local interrupted autosaves, #296 for provider-level failures, #297 for presets and spending, and #298 for control copy. #300 covers cross-device checkpoint acknowledgments and #302 covers replay at room admission. Do not duplicate their underlying work.
3. The service and Unity lanes must review one wire contract together before either relies on it. The integration checkout’s `docs/hosted-play.md` is the intended home for the implementation contract. Until agreed, use fixtures and mark assumptions. Keep these guides focused on observable invariants.
4. Recheck the primary checkout at each handoff. Separate worktrees may not contain these planning files. An alert that watches only top-level Markdown cannot prove nested documents stayed unchanged. Read the register and each relevant guide directly.
5. Do not run or close the 15 held issues. Record any collision between a held issue and a beta gate in the release checklist. Do not claim a blocked path passed.

### Keep the handoff useful

Every handoff names a responsible lane, the earliest open dependency, evidence that could disprove the last result, and a recovery action. A missed documentation review blocks the affected claim. Continue independent work. Do not mark a whole milestone verified from a passing unit test.

The permanent source of release scope is #294. The planning file can be removed after its cleanup conditions are met without removing this handbook.
