# Mac and Quest 3S playtest workbook

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

**Can you leave the keyboard, make something worth exploring and come back to it later?** Use this workbook to find out. Bring the Mac, a standalone Quest 3S, both controllers and one idea you genuinely want to try. A friend can help with the spectator check. The rest of the experience should work alone.

For the release owner preparing [Beta 1](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), copy the relevant tasks into the candidate's testing checklist. Match button labels to the actual build. Mark unavailable features clearly. Fill in results only after running the tasks on the identified artifacts.

## Before putting on the headset

- [ ] Record the Mac app and APK build identifiers. Check that both belong to the same candidate. Keep this worksheet and any exports private.
- [ ] Use a disposable beta profile and a new test world. Leave existing saves and other installations alone.
- [ ] Connect the Mac and headset to the same local network. Record whether the Mac uses Wi-Fi or Ethernet. Omit addresses and network names.
- [ ] Choose a local workshop run or a live AI run. Setup, pairing, microphone checks and the workshop should need no paid generation. Live world requests can spend OpenRouter credits. Choose a budget before starting and stop if charges surprise you.
- [ ] Decide whether to enable research recording. Check what the app says it stores. Decline if you prefer. A simple feedback marker should still work. See [feedback and privacy](feedback.md).

Use **Pass**, **Fail**, **Blocked** or **Skipped** for each task. Record whether you did it unaided, used a hint or needed another person. A skipped or simulated task stays unverified on hardware. If you feel uncomfortable, stop and describe the last action when convenient.

| Session notes | Fill in locally |
|---|---|
| Date, tester alias and build pair | |
| Mac model, macOS and Quest software version | |
| Local workshop or live AI, selected model and preset | |
| First launch or returning player, research choice | |
| Connection method, seated or standing, observer present | |

## First visit

### 1. Get ready without a developer

Open the app and try to host. Before consulting help, say what you expect to happen next. If using live AI, enter the key privately and accept the suggested settings. Avoid copying the key into notes. Check how the app distinguishes speech preparation, network readiness and model availability.

**Pass when** you can explain what is ready, what still needs attention and what might cost money. Record time to the waiting lobby, separating any model download from hands-on setup. Note the first confusing word or control.

### 2. Pair in two ways

Start with the desktop QR code. Put on the Quest, scan the monitor and verify the intended computer before confirming. Check that joining alone does not enable watching. Leave the lobby before testing the other route.

Try **Nearby computers** without allowing camera access. Select the Mac and finish the verification in VR. If a remembered pairing would skip this step, forget only the disposable test pairing. Record each route separately.

**Pass when** each path reaches the correct host without entering an IP address, editing files or recruiting a second person. Capture the exact recovery advice if permission is denied or the computer does not appear.

### 3. Make the first interaction count

Choose the local workshop. Look for something you can pick up and a control that changes the scene. Try both before reading the hints. Put the object down and pick it up again. Find the way back to the lobby.

**Pass when** each successful action has an understandable consequence, the workshop spends no model credits and the headset remains usable without a person at the Mac. Note any difference between the illustrated control and the action that worked.

## Create, change and play

### 4. Ask for your own idea

For a live run, write down three things you expect to see or do before speaking. Make a request the examples did not suggest. Observe what the app heard, when the first object appeared, when you could use it and whether the finished result matched your intention. If you chose local-only testing, mark live generation skipped.

| What I asked for | Present? | Reachable? | Did it work? | Evidence or marker |
|---|---|---|---|---|
| 1 | | | | |
| 2 | | | | |
| 3 | | | | |

For a repeatable second run, ask for a small moon base with an operating airlock, a rover, a hoop and a ball. Ask what you can do first. Check the airlock, pick up the ball and try to score. Record substitutions honestly. A visible model alone does not establish that the interaction worked.

### 5. Test creative control

Pick an object you care about. Change its color, add a nearby object, move one element, remove the addition and ask for more detail. Undo and redo an edit. Between requests, look for an unrelated item that should stay put. Stop a longer generation after the first useful object appears.

**Pass when** the intended change is clear, unrelated objects and progress survive, and stopped work stays stopped. Mark any unexpected replacement or repeated charge. Try the text fallback once if available.

### 6. Walk away from the Mac

Minimize the Mac app before putting on the headset. Spend ten minutes exploring from VR. Stack two objects, use a tool, open a door and try a scored interaction. If using live AI, ask for a small edit. Bring the window back afterward.

**Pass when** simulation continues, a single success earns a single reward and the restored window shows current activity without a sudden burst of changes. Record any moment you had to return to the keyboard.

### 7. Let someone watch

With a trusted observer, confirm the Mac starts private. Grant viewing in VR. Ask the observer to follow you through a doorway, fly across a trigger and zoom out over the world. Revoke access while the observer is moving the camera.

**Pass when** their camera cannot change your aim, create a player, activate a trigger or spend credits. The last world image should disappear immediately on revocation. The game should continue. If alone, mark simultaneous observation pending.

## Recover and report

### 8. Come back to the same world

Save a disposable world. Write down one object's location, a door state and a score. Wait for successful synchronization. Disconnect the test headset from Wi-Fi briefly, then reconnect within the displayed countdown. Confirm the same session resumes. Separately, end hosting, relaunch the Mac app and open the last confirmed save.

**Pass when** each recorded fact matches and no action or generation repeats unexpectedly. Distinguish a resumed session from loading a previous checkpoint. Use the hosted reconnect control. Never reset a world to troubleshoot connectivity.

### 9. Leave a useful trail

Mark one delightful moment and one frustrating one. Try a short dictated note such as “The lever looked ready before I could use it.” Confirm no build started. Leave another marker while disconnected and check that it appears once after reconnection.

Open Session Review on the Mac. Find the markers, inspect the surrounding events and export a redacted archive locally. Confirm the archive identifies the build, source devices and missing data. Check that private notes and transcripts are excluded unless explicitly selected. Do not upload the archive automatically.

### 10. Spend twenty minutes doing whatever interests you

Ignore the demonstration prompts. Follow your curiosity. Afterward, answer three questions in your own words.

1. What would you return to tomorrow?
2. Where did the app get in your way?
3. What did you expect to be able to do that you could not discover?

## Hand the findings back

| Task | Result and assistance | What I expected | What happened | Marker or elapsed time |
|---|---|---|---|---|
| | | | | |
| | | | | |
| | | | | |

Stop the affected test and preserve evidence if a complete save disappears, private content remains visible after revocation, unexpected charges occur or desktop input changes gameplay. Share only reviewed, redacted details. Keep the original evidence local.

For the engineer, report pairing success separately by route, first usable action time, completed tasks without help, recovery mismatches and successful marker transfers. Attach the real-device worksheet to the local verification record. Keep automated evidence separate. Investigate individual observations before generalizing across players. Record observations touching held issues for the joint session without changing their scope or closing tickets.
