# Rehearse a clean Mac installation and promote a paired Quest APK

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

The integration owner uses this runbook for [Beta 1](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), covering the Mac and Quest portions of #275, #278, #290 and #291. The deliverable is a local Apple silicon app plus the corresponding standalone Quest 3S APK. Windows packaging, public publication and physical qualification remain separate.

## 1. Define the pair before packaging

- Select a reviewed integration commit. Record the full revision, release version, unique build ID, Unity version, dependency lock or resolved dependency list, language version, protocol and catalog fingerprint. Record the source of each value. If tracked changes remain, stop promotion until their provenance is clear.
- Use new staging and evidence directories for every attempt. Inventory free space separately for the Unity project, packaging scratch area, model cache and final destination. Include room for extraction and a second verified copy. On low disk, stop the affected stage and preserve the prior candidate.
- Confirm the Editor is closed and serialize Unity runs with the shared runner. Use disposable profiles. Collect server, script, Unity, catalog, built-player and hosted integration results separately. Record failures, skipped tests, suite counts and actual revision for each. Run a check again when its inputs change.
- Verify the installed Unity modules and Android toolchain against the candidate. [The pinned build entry points](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Editor/ImagineEditor.cs#L454-L499) write a Quest APK and a Mac snapshot-check player. Gate the consumer release on a genuine host startup in Finder. Renaming the check player is insufficient.

## 2. Inspect both packages

| Component | Evidence required before promotion |
|---|---|
| Mac host | App identity, minimum supported OS, version, build ID, Apple silicon executable, icon, purpose strings, executable permissions and default host entry point |
| Service | Owned runtime, compatible native speech libraries, tokenizer assets, TLS dependencies and notices. Load under Apple silicon without a developer interpreter or shell. |
| World resources | Correct catalog, prompt modules, primary prompt and worked examples. Verify [resource lookup](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/config.py#L53-L70) after relocation. Check for links escaping the app or pointing at a developer cache. |
| Speech | Either approved bundled weights or first-run preparation with size, progress, cancel and recovery. Test actual loading and local inference after taking internet access away. |
| Quest APK | Matching build ID, protocol and content fingerprint. Verify Android package identity, ARM64 libraries, signing fingerprint, intended OpenXR runtime, permission declarations and launch activity. |
| Both archives | No personal settings, developer credentials, logs, model requests, staging secrets, unused signing material or user saves. Inspect extracted contents too. |

Use a separate beta application identifier and separate persistent storage. [The baseline Android identifier](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Editor/ImagineEditor.cs#L111-L120) belongs to the existing installation. Preserve continuity for later beta upgrades. Avoid uninstalling the user's original app. In test profiles verify [settings overrides](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/Assets/ImagineVR/Scripts/Net/ImagineSettings.cs#L20-L42), photo paths and saves before making network requests.

Build the helper on macOS with compatible native dependencies. If using PyInstaller, follow its [platform packaging guide](https://www.pyinstaller.org/en/stable/). Sign nested code before the containing app, then verify the extracted bundle. Record the exact local signing method, verification and any distribution checks still outstanding. Follow [Apple's signing guidance](https://developer.apple.com/documentation/xcode/creating-distribution-signed-code-for-the-mac/). Never instruct a tester to disable OS protections.

## 3. Rehearse the tester's first launch

Use an isolated standard-user account on a Mac with a clean profile. Keep the source checkout, developer PATH, preconfigured credentials and global Python packages out of reach. Use a read-only app location where possible.

1. Extract the actual distribution zip to a folder containing spaces and non-ASCII characters. Launch from Finder. Verify splash, skip, readiness, keyboard navigation and Retina scaling. Decline setup initially. Observe no provider generation, active world or orphaned worker.
2. Complete setup with a scripted provider and disposable credential store. Validate [AI readiness and billing checks](ai-settings.md). Exercise a second launch, blocked port, corrupt cache and deliberate service restart. Confirm the host owns exactly one worker and leaves unrelated processes untouched.
3. Start hosting in the foreground. Explain why the Mac needs to discover and accept traffic from the headset. Verify the package has the local-network usage description and declared Bonjour service types matching actual registration. Follow [Apple TN3179](https://developer.apple.com/documentation/technotes/tn3179-understanding-local-network-privacy).
4. Test discovery and direct QR invitation redemption independently against an isolated peer. Block multicast while leaving direct LAN connectivity available, then test camera denial with discovery enabled. Reject mismatched builds and expired invitations before entering a world.
5. Minimize the Mac app for ten minutes with an active simulated wearer. Keep a timed door and one-shot reward running. Record authoritative ticks, scores, state revisions, connection health and viewport load. The [reference project setting](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/client/ProjectSettings/ProjectSettings.asset#L89) disables background execution. Verify the installed behavior directly.
6. Exercise a disconnect, resume, save, restart and consent revocation. Export a redacted package and inspect it. End hosting and quit. Confirm no lingering listener, advertisement, owned worker or pending chargeable retry.

### Distinguish similar symptoms

| Symptom | First checks | Recovery to offer |
|---|---|---|
| No host in the list | Host readiness, chosen interface, local-network permission, Bonjour registration | Explain the permission and retry discovery. Offer QR if direct connectivity works. |
| QR decodes but connect fails | Endpoint freshness, host identity, routing, firewall and Wi-Fi client isolation | Refresh invitation, verify the intended network and allow the specific app if appropriate. |
| Speech unavailable | Model files, free cache space, architecture, native library load errors | Retry preparation or use typed input. Preserve the world. |
| Mac works only from the checkout | Relative data paths, external symlinks, environment leakage | Reject the package and repeat clean installation after repair. |
| Old app opens or wrong client joins | Bundle and package IDs, build stamp, protocol, catalog | Identify the correct local pair. Never erase existing saves to resolve a mismatch. |

## 4. Promote or quarantine

Retain the final Mac app, its executable-preserving zip, Quest APK, install guide, physical checklist, known issues, release notes, manifest, SHA-256 sums and verification folder together under a unique local version. Hash the final zip and APK after signing. Record the app bundle's verified identity separately.

Before updating the local latest pointer, inject one stale APK, missing helper, mismatched catalog and damaged archive in separate staging trials. Every trial must fail without disturbing the previous good pair. Then recheck the actual extracted distribution. A development artifact with unresolved failures stays clearly labeled.

The release record must separate **simulated peer**, **installed Mac**, **APK inspection** and **physical Quest** evidence. Include who verified each result, the artifact ID, environment, observation and timestamp. Record untested conditions explicitly. Keep physical camera, microphone, hand input, comfort and headset performance checks for the joint session. Preserve user-held issues unchanged. A Mac candidate alone cannot close cross-platform work.
