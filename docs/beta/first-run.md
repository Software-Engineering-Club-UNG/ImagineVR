# From a cold Mac to the first successful throw

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

**Success means the wearer can leave the keyboard.** They can get into a world, use something, change it and retain it without someone operating the Mac. The camera, research mode, microphone, network discovery and an AI provider are separate capabilities. A failure of one should leave the others understandable.

## The route through the app

| Screen | Primary action | What the user can trust |
|---|---|---|
| Splash | Skip | Local artwork only. The skip key never activates the next screen. At most three seconds, still version available. |
| Home | Host a session | A familiar Mac app, clear settings and connection help. Continue appears only for a valid recoverable session with the wearer present. Never show a previous person's world. |
| Setup | Use recommended settings | Masked key, temporary or Keychain storage, pricing information, visible selection and an alternative **Try local workshop**. No charge for setup. |
| Prepare | Continue to pairing | Independent rows for local service, speech, provider and headset. Download progress, cache verification, cancellation and retry apply to the affected row only. |
| Waiting | Show pairing QR | Mac name, discovery state, enlarge, refresh, countdown and help. Explain that the wearer confirms entry. No active simulation. |
| Quest lobby | Scan desktop QR or Nearby computers | Equal access to both options. Confirmation shows which computer receives input and what information it processes. |
| Connected | Enter workshop or start a world | Enter explicitly in VR. Keep private hosting as the default. Offer research recording separately. |
| Playing | Speak or type | Current action, next usable control and save status remain visible as needed. Camera movement on the Mac cannot change play. |
| Leaving | Save and leave | Show what has actually reached the headset, disclose unsaved work and offer a safe way back. Closing the Mac window during play offers background hosting, end or cancel. |

Do not collapse four different questions into one green dot. A valid key does not prove a model is reachable. A discovered computer is not paired. A paired headset is not ready. A generation returning text does not prove the result is playable.

## Two ways to reach the same lobby

### QR first

1. The Mac opens a pairing window and displays a large conventional QR symbol on a plain field with a clear border, high contrast and no logo. Use a compact invitation that fits version 10 or below. Do not place the code in a window title, event payload or diagnostic screenshot.
2. Explain the requested permission just before the wearer chooses **Scan desktop QR**. Use the supported tracker and consume decoded trackables. Render a comfortable framing guide. Offer **Nearby computers** and **Cancel** throughout.
3. Stop tracking on success, cancellation, timeout or suspension. Validate the invitation format and host identity before displaying a confirmation. Never open arbitrary scanned URLs. Confirm on Quest without needing a second operator at the Mac.
4. Hide the code and invalidate it on use, replacement, exit or expiry. If the QR is still visible in successive frames, process one attempt. If discovery also succeeds, both paths converge on a single admission decision.

Verify the tracker on a **standalone Quest 3S** using [Meta's QR guidance](https://developers.meta.com/vr/documentation/unity/unity-mr-utility-kit-qrcode-detection/). A fixture proves parsing only. Use a monitor at two different display scales and test glare, poor framing, denial, stale codes and rescanning.

### Nearby computers first

Show a list that updates while the panel is open. Advertise a short, non-personal host alias, protocol compatibility and service location on the chosen local interface. Never advertise player names, worlds, tokens or private session identifiers. Deduplicate interfaces using host identity and distinguish same-name machines with a short display suffix.

Use matching confirmation details on both screens. A solo wearer can remember or see the displayed information before confirming via controller. Neither a display name nor a network address authenticates the host. Use a maintained secure pairing facility with encrypted transport and explicit binding to the selected device. A different identity at a familiar address requires a fresh confirmation.

Read [Apple's local network privacy guidance](https://developer.apple.com/documentation/technotes/tn3179-understanding-local-network-privacy) when testing the packaged app. Exercise permission denial with the actual signed application and its helper. Recheck identity and permissions after replacing the build. Do not advise disabling firewall protections.

### What the app should say

| Observation | Suggested message | Recovery and invariant |
|---|---|---|
| Local-network access denied | “Allow ImagineVR to find devices on your local network.” | Show the relevant Mac settings route and retry. Do not label this a headset failure. |
| Discovery empty, direct connection possible | “No computers found yet. Try scanning the code on your Mac.” | Switch paths without granting camera access automatically. |
| Camera permission denied | “You can still connect through Nearby computers.” | Open the nearby list without repeating a permission request. |
| QR decoded but address unreachable | “The code worked. Your headset can’t reach this Mac.” | Explain guest Wi-Fi isolation, wrong network and firewalls. A QR cannot bypass network isolation. |
| Host identity changed | “This computer's identity has changed. Pair again to continue.” | Stop before transmitting a save, private content or voice. Never auto-trust the old hostname. |
| Invitation expired or redeemed | “Show a new code on the Mac.” | No occupied seat or background retry loop. |
| Catalog or protocol incompatible | “Install the matching app and headset build.” | Show short build IDs and preserve the current local scene. |
| Provider unavailable | “World generation is unavailable. The local workshop still works.” | Offer local play, AI settings on Mac or a safe exit. Never bill a probe. |
| Link interrupted | “Reconnecting. Your world is paused.” | Show remaining grace and Leave. Do not direct the user to any reset control. |

## A workshop that earns its place

Use the same placement, physics, interaction and score systems as generated worlds. Give the workshop an unmistakable label and disposable state. This is a learning space, never a substitute for an unsuccessful live request.

1. Put a ball on a stand within reach, with a large goal away from the wearer's face. Confirm reachability for a seated and standing proxy. Draw attention to the ball with a stable outline and a brief grip hint.
2. Wait for the host to confirm a grab before advancing. If the wearer misses, keep the object in reach. Release into the goal advances the score once. A separate, simple button returns a missed ball without resetting the scene.
3. Let a nearby switch change the lighting. Explain cause and effect through the visible result. Demonstrate undo or reversal using the actual supported action.
4. Offer **Make your own world**, **Try again** and **Leave**. Explain when the first paid request would be sent. If available, prompt for a creative change. Never automatically send an example.
5. Keep the tutorial skippable and replayable. Store completion as a local preference independent of a hosted save. Do not let a rehearsal replace the wearer's most recent personal world.

## Visual acceptance

Review the installed Mac app at 1280×720, a larger Retina window, keyboard-only and trackpad-only. Use short and long model names, unavailable prices, an expired QR, offline setup and a partially completed download. Verify focus order, clipping, retry placement, reduced motion, contrast and status text without relying on color. Include a screenshot of a failure path in each review.

In VR, compare the same instructions against bright sky, dark interiors and an active build. Verify actual grip labels against bindings, avoid coupling critical information to audio, keep a controller-only exit available and never move the wearer's camera to gain attention. Consult [Meta accessibility guidance](https://developers.meta.com/vr/design/accessibility/). Reserve physical comfort judgments and held issues for the joint session.

See [AI settings](ai-settings.md), [host authority](hosted-simulation.md), [recovery](recovery.md) and [playtest workbook](playtest.md).
