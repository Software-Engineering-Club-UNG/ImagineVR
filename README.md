# ImagineVR

![Speak a world into being: ImagineVR's glowing terminal surrounded by a forest at dawn.](docs/images/speak-a-world.png)

Hacklanta 2 submission (Creative track).

A voice-driven VR sandbox for Meta Quest 3S: Garry's Mod with a voice, behind a terminal that
behaves like an agentic coding CLI. You stand in a dark room, say what you imagine, and it is
built around you as you watch. Then you poke at it: hold it, throw it, ride it, shoot it.

`old_main` is the first version, kept for reference. `main` is the rewrite described here.

## A look inside

<table>
  <tr>
    <td width="50%"><img src="docs/images/built-for-vr.png" alt="Built for VR: Meta Quest headsets and controllers." width="100%"></td>
    <td width="50%"><img src="docs/images/watch-it-build.png" alt="Watch it build: the terminal bringing a lunar landscape to life." width="100%"></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/many-places.png" alt="One idea, many places: a forest, the moon, a neon landscape, and a medieval village." width="100%"></td>
    <td width="50%"><img src="docs/images/make-it-playable.png" alt="Make it playable: a dinosaur world with a tool held in front of the terminal." width="100%"></td>
  </tr>
</table>

## How it fits together

The headset is thin. It records push-to-talk audio, sends it to the server, and plays what
comes back.

1. The server transcribes the audio (faster-whisper, on its own CPU).
2. It sends the text, the current world and what the user is holding to a model through OpenRouter. In the Mac app the host can choose their own
   Claude instead: the packed service is then also an MCP server, Claude waits for wishes and writes them, and nothing goes to OpenRouter
   (`docs/desktop-service.md`, "Who builds").
3. It repairs the reply and streams it back as **ImagineScript**: one JSON statement per line.
4. The headset plays each statement into the terminal and the world as it arrives.

```
client/           Unity 6000.3.26f1 project (Quest 3S, plus a desktop mode for working without one)
openrouter-api/   FastAPI server: speech to text, the model call, the language, streaming
shared/           catalog.json: exported from Unity, read by the server. Do not edit by hand.
.github/          The workflow that tests the server. Nothing is deployed.
scripts/          headset_log.py (pull and read session logs), hosted_trace.py (join the traces of a hosted game), unity.ps1 (Windows wrapper)
```

## The language

`openrouter-api/imagine/prompt.md` is the reference: it is what the model is told. In short:

| | |
|---|---|
| the place | `sky`, `terrain` (types, materials, `features`, `patches`), `weather`, `ambience`, `physics`, `player`, `clear` |
| things | `spawn` (one, or a `repeat` run or ring, or travelling a `path`), `scatter` (many: `clusters`, `along`, `where`), `give`, `ride`, `modify`, `remove` |
| on any thing | `behavior` (alive: wander, chase, flee), `physics` (loose), `solid` (a body), `motion`, `tint`, `scale` |
| anything the library lacks | `make`: a new asset from parts (cube, blob, lathe, slab, tube, ... with `mirror` and `repeat`), optionally with `fires` |
| reactions | `when`: an event (`hit`, `near`, `grab`, `use`, `every`, `start`), a target, and a list of actions |
| talk | `think`, `say` |

There are no scenario features: no kits, no game modes. Bowling is loose pins on a slippery
lane, a zone behind them and a rule about what is still standing; a city to drive through is a
`road` grid with buildings and traffic and a `ride`; a shooting gallery is targets on paths and a
`when hit` rule that adds to a counter.

**Language v3** (headsets that send `play-v1`; see [docs/OVERHAUL.md](docs/OVERHAUL.md)) adds
counters, zones, stages, health, a HUD, roads, drive models for anything ridden, parts that move,
people who answer when spoken to, synthesised sound and music; and builds a new place with several
model calls at once (a director, modellers, a detail pass, a play pass), shown worked examples of
requests like the one made (`shared/playbook`). The reference is `openrouter-api/imagine/v3.py`
and `openrouter-api/imagine/prompts/`. Older headsets get the language above, unchanged.

**Exact edits** (headsets that send `edits-v1`; `imagine/exact.py`, `ObjectSystem.Exact.cs`,
`prompts/exact.md`): a `modify` can take a label, a sign or a light off a thing (`unset`), and `move`
and `turn` one still thing by so much, counted from how it stands and as the user faces. What a save
keeps and the next prompt says is where it came to, never that it was moved. What cannot be done
exactly is not done at all, and the user is told why: several things of one name, one that moves or is
loose, a wall in the way, or the user standing where something solid is to go. A `spawn` can stand
`on` one still thing, with an `offset` along that one's own sides (`ObjectSystem.Onto.cs`): the headset
finds the flat top in what is drawn of it, puts the thing there touching and clear of what else is on
it, and says where that is. It goes along when that is moved, and is put nowhere when there is no room.
`arrange` spaces three or more still things evenly between the first and the last it names: all of them,
or none and why.

**The style of a place** (headsets that send `style-v1`; `imagine/style.py`, `prompts/style.md`): the director says once, in the
answer it is writing anyway, what a new place is built in: a palette by role (`main`, `second`, `accent`, `glow`), finishes, and what
has a colour of its own. Everyone who adds to the place is told of it, the modellers too, then and later. It is saved with the place, a
`clear` ends it, and another one changes only what is built after it: nothing that stands is repainted, and nothing checks the
colours a writer chose.

**What a player locks** (headsets that send `locks-v1`; `imagine/locks.py`, `Locks.cs`): "lock the clock tower", "lock everything", "unlock
the castle". No model is asked, and none can lock or unlock anything. A locked thing is not changed, moved, replaced or removed by a
builder or the story, nor is the `make` it is made by: a change to several things is made to the others, and the player is told of the
rest. A `clear`, or another interior, that would take it away ends the building of that turn. The game's own rules, hands, undo, loading
and starting over do as ever. The lock is a field of the thing's statement (`"locked":true`), so it is in every save, and an older
server or headset passes over it; the headset holds to it even when the server does not. "Lock the door", or a chest or a gate, is the
game's: "lock the gate as it is" is this.

**A preview** (`imagine/preview.py`; any headset): "preview turning the village into a harbour", "clear everything and build a moon base, but
show me first". The whole request is worked out on a copy of the session, and the player is told what it would take away, add, change
and set, a clear and another ground first. "Apply it" plays those very statements, with no model call; "cancel", ten minutes, or any
change to the place since end it, and they are told which. Until it is applied the place, its history and the conversation know nothing
of it. It is applied once. Saved places, preferences, undoing and what the story does are not previewed.

**What a player prefers** (headsets that send `prefs-v1`; `imagine/prefs.py`, `prompts/prefs.md`, `Preferences.cs`): the headset has
the list and sends those that are on with each request, as `X-Preferences`: `{"soft":["short explanations"],"firm":["no combat"]}`. Every
writer of that turn is told of them, and the server keeps none. A `prefs` statement changes the list, only in answer to the
player, and only with words that are in their request.

Every worked example is played by the tests, from its lines to the turn after it. A new one needs a
row in `shared/playbook-cases.json` (what it comes to, and what is said next) and somebody to play
it in `PlaybookTests.Plays.cs`; until it has both, the tests fail and say so. After changing one,
run `python tests/test_playbooks.py` in `openrouter-api`: it writes what Unity plays.

## Lessons from the first version (read before changing how things work)

1. **Check a build, not the editor.** Scenery was drawn with GPU instancing from materials
   made at runtime. The editor drew it. The headset build stripped those shader variants and
   drew nothing but creatures and held things, for the whole first day, while every log said
   "placed". Scenery is now combined into ordinary meshes on ordinary renderers
   (`ObjectSystem.Rebuild`). Before trusting any change to how things are drawn, run the
   snapshot tool against a built player (below).
2. **Log what is drawn, not what was asked.** The session log's `state` line now carries
   `renderers`, `drawn` and `triangles`, and each `placed` line says how many items exist.
   "The user says nothing is there" plus `drawn: 0` is a bug in the app, not in the prompt.
3. **Do not explain a bug with a story.** The model told the user things were "too far away"
   and moved them closer four times. Prompt changes cannot fix a client that is not drawing.
4. **Repair, never refuse.** The old `blueprint` was rejected whole for one bad field, and
   the user watched "rejected" scroll past. `language.py` and `Maker.cs` clamp, default and
   skip a bad part; nothing the model writes is turned away.
5. **One representation.** A made thing is an `AssetDef`, the same as a library one, so
   every feature works on it for free. The old version had five parallel object systems and
   each new feature worked on some of them.
6. **The headset owns its own state.** It used to mirror rule state to the server before each
   turn; a redeploy made every turn fail with 409 until the user reset. Now the server only
   remembers the statements it sent, and the headset sends one line about the user's hands.
7. **Every turn pays for the prompt.** It went from about 80 KB to about 20 KB. There is a
   test that fails if it grows past 24 KB.
8. **General beats special.** Each kit and demo made one request look good and taught the
   model to reach for it everywhere.
9. **Scenery has a budget.** A scene over 200,000 triangles is drawn with less detail far off
   (`ObjectSystem.Budget`). `census.ndjson`, beside the pictures of `check.sh look`, says what
   each scene costs: read it after adding an asset or an example.
10. **Global shader colours need `.linear`.** `Shader.SetGlobalColor` does not convert them, so
    a colour set without it comes out washed out.
11. **A test that passes once may be lucky.** The wrecking ball example won 6 swings in 8.
    Where physics decides, measure ten goes, and leave room between winning and losing.

## Server

```
cd openrouter-api
cp .env.example .env            # add OPENROUTER_API_KEY; without one, turns answer "no model connected"
uv run --python 3.13 --with-requirements requirements-dev.txt python -m pytest -q
uv run --python 3.13 --with-requirements requirements.txt uvicorn app.main:app --host 127.0.0.1 --port 8080
uv run --with httpx python scripts/smoke.py          # against a running server with a key
```

Routes: `POST /v1/turn` (audio or text in, streamed NDJSON out), `POST /v1/session/reset`,
`POST /v1/session/restore` (the statements of the place the headset is in; with `X-Continues-Session`,
the session whose conversation goes on in it, as after a turn that was stopped),
`GET /v1/health`, `GET /health`. Headers: `X-App-Token`, `X-Session-Id`,
`X-User-Pose` (`x,z,yaw` or `home`), `X-User-State` (what they hold and ride).

For a program that writes ImagineScript itself, and has the same `X-App-Token`: these only answer. They ask no model, make no
picture or voice, and touch nobody's session.

- `GET /v1/agent/guide`: every operation, rule action and event with its fields, units, limits, defaults and a small example, and
  where a position is counted from. With the player's `X-Client-Capabilities` it is what that player can be sent; without the
  header it is the whole language (`"negotiated": false`), and says which capabilities each part `needs`. `pictures` tells a headset
  that shows none (`player_cannot_show`) from a server that makes none now (`generation_off`). Its `ETag` changes with
  the language, the catalog and the server's settings. None of it is written down twice: `imagine/fields.py` asks the checker, so
  a new field has only to be given its words in `imagine/described.py`, and `tests/test_guide.py` fails until it has them.
- `GET /v1/agent/assets?q=desk lamp` looks in the library of the player whose `X-Client-Capabilities` are sent. `exact` is the one
  asset a statement with that name would use, or null with `why` (`unknown`, `several` have the name, `not_for_this_player`);
  `suggestions` are only like it, each with its `match`. Each asset comes with its height at scale 1, category, aliases, and what the
  player can do with it; what the catalog does not tell is null. Without `q` it is the whole library, and `category` narrows either.
  `limit` is 1 to 50 (usually 20); `next` is the `page` to ask for then, refused with 409 when the library has changed since.
  `GET /v1/agent/assets/{id}` is the asset with that id to the letter, or 404.
- `POST /v1/agent/check` with `{"script": "...", "scene": "..."}`, each one statement a line, tells what would become of the script,
  and does nothing: it goes through the checker, the policy, the locks and the game check of a turn, in a place of its own, which is empty
  or made of the statements in `scene` (as a player keeps them). `script` comes back as the player would be sent it, and checked again it
  comes to itself; an asset that nobody has keeps the name it was given. Each of `lines` has the number of the line as it was written, a
  `status` (`accepted`, `adjusted`, `skipped`, `unresolved`), the lines it `becomes`, the `changes` field by field, and `problems` with a
  `code` and what it is about: `unknown_asset` is not `impossible`. `about` says what those mean. `added` are lines the check wrote to put
  a game right. Nothing is modelled, pictured or said aloud. A script has at most 400 lines, 200000 letters and 20000 in a line (413).

Standalone play connects to a service that you run on a machine the headset can reach. The Mac beta app manages its own service for paired play.
Sessions live in memory: a restart, or half an hour without a turn, and the server has forgotten the
world. The headset still has it, so a turn from a place with something in it carries
`X-Session-Expected`. A server that does not know the session answers 409 before it runs anything; the
headset then gives it the place (`POST /v1/session/restore`, from its ledger) and sends the same turn
once more, never a third time. What was said before, to the builder and to the characters, is lost, and
the terminal says so. An older headset or server goes on as before: the model starts from "empty".

The server remembers what it wrote, which is not always what stands. With each turn the headset says, in
`X-Outcomes`, what became of the lines before it: failed, skipped, shown as another asset, stood
elsewhere than written, or never arrived (`Outcomes.cs`, `imagine/feedback.py`). The next prompt says so
beside the thing it is about. It goes with the request, so nothing waits for it, and it is all that is so
and not only what is new, so one that is late or comes twice changes nothing. Each side does without it.

## Client

For the beta pairing flow, open **Host a session** on the Mac, then **Open to nearby headsets** and **Pair a headset**. In the beta Quest app, choose **Nearby computers** and enter the six digits or choose **Scan desktop QR**. Both devices need to be on the same private network. The Quest's **Play standalone** option opens the standalone player. During hosted play the headset handles walking, climbing and immediate grip feedback. The Mac resolves throws, tool use, doors and shared effects. Look at a nearby character when you send your words to speak to them. On an armed ground ride, **B** fires once per press. In an armed aircraft, hold the right trigger to fire. See [Hosted play](docs/hosted-play.md) for development status and verification commands. When the wearer allows watching, **Live view** on the Mac opens **Through their eyes** and also offers **Follow**, **Free flight**, and **Tabletop**. If they allow **Help** or **Mischief** too, whoever is at the Mac can send them fireflies that show a way, a parade of ducks or a silly hat. The headset tells you when **B** can send those effects away. If they allow **Rover**, whoever is at the Mac can drive a toy car about their feet, which they can pick up. No model is asked for it, and it is in no save, rule or score.

In a hosted world, a request like “put a pine tree in front of me” uses where the wearer was looking when they asked. Checking the words first keeps that place if the wearer walks or turns before approval.

Characters in a hosted world speak with the Mac's own voices: free, with no key, and nothing leaves the Mac. **Character voices**, under **Speech** in the Mac app's settings, switches that off, and they babble. A server of your own does the same with `IMAGINE_TTS=mac`. When a rule of the world calls its story back, the Mac asks the builder what comes next, after everything that the wearer has asked for.

Open `client/` in Unity 6000.3.26f1, open `Assets/ImagineVR/Scenes/Main`, press Play.
Desktop: **Enter** types, **Space** speaks, right mouse looks, **WASD** moves, hold **E / Q** to grab with the right / left hand; release to drop or throw
(while you type, letters are only letters: what you hold stays in your hand, and is put down when you are done if you let go of the key),
click uses what is in the right hand and **Z** what is in the left, **H** says what each thing in your hands does (press it again to put it away) and with empty hands tries your microphone, **C** folds the terminal, **F12** starts over, **Esc** stops what is being built, **U** (or hold **Esc**) undoes the last change and **Y** redoes it. Headset: hold **A** to speak,
**Y** folds the terminal, **X** recentres it, hold **X** two seconds to start over, press **menu** (on the left
controller) to stop what is being built, hold it to undo the last change (and press **B** while you hold it to redo), click the left thumbstick to be told what the things in your hands do, or with empty hands and standing still to try your microphone, grip
must stay squeezed to hold any item; release drops or throws it. Trigger uses held items, left stick moves/strafes, and right stick turns 45 degrees. What drives goes by its own controls, and a label says which as you get on: a car by the right trigger, with the left trigger to brake and the left stick to steer. Touch and trigger alone do not grab. Grip a ladder or anything made climbable and pull to climb, hand over hand (desktop: hold E or Q at it, then WASD). Point an empty hand at a nearby door and press trigger to open it (desktop: look and press F). See [explorable interiors](INTERIORS.md).

A build for the Mac opens as the **host**, which is no player: it has no world, hands, microphone or saves of its own, and none of the keys above do
anything in it (`Startup.cs` decides what a run is, `HostApp.cs` is what opens). It goes on at full speed when its window is minimised. It begins with an opening of three
seconds at most, which a click, Enter, Space or Esc skips, and goes on to its home screen. There it says what is ready, each part by itself, opens **Host a session** (with pairing, live view, research deletion, review, feedback and export), and keeps **Review**, **Feedback** and **Export** reachable without starting a room.
What is chosen in its settings (skip the opening, reduce motion; it also does as the Mac's own setting says) is in `host.json` in the app's folder.

The host starts the server by itself, as a process of its own that ends with it ([the contract](docs/desktop-service.md)). It is started from two places and no other: the one that is packed
in the app (`scripts/check.sh app` packs both together into `client/Builds/mac/ImagineVR Beta.app`), or the one that a developer names. So, with the app from `scripts/check.sh build host` and the server out of this repository:

```
"client/Builds/ImagineVRCheck.app/Contents/MacOS/ImagineVR Check" -imagineService "$PWD/scripts/service.sh"
```

It needs `uv`. It reads no `.env` and nothing of your own server's: what it keeps is in `service/` in the app's folder, its log in `service/logs`. Without a service the app says so, and can be looked at.

Under **Settings** in it are the key for the AI, the files that speech needs, the quality and the models, and a limit on spending. It opens and is set up without asking for anything that costs:
the key is only checked, the speech files (148 MB) and the list of models only fetched, when somebody presses for it. The key goes to the service, which has it in memory, and if you want it
remembered to the Keychain of the Mac (`MacKeychain.cs`), never to a file. It isn't the key of your `.env`. Each build that isn't signed is another app to the Keychain, so the Mac asks whether it may read a key that an earlier one kept.

`scripts/check.sh service` starts the app and the real service, hears that speech is ready, and sees that nothing is left running. It is not among the tests of `play`, as it reads the real
speech weights from your Hugging Face cache.

For the player that Play in the editor gives, ask for it:

```
open client/Builds/ImagineVRCheck.app --args -imaginePlayer
```

The player takes the whole screen, and Unity remembers that: a host opened after it has the whole screen too, until Ctrl+Cmd+F. Pictures (`scripts/check.sh build`)
need no such argument, a headset is always a player, and so is a Windows build for now.

Stopping and undoing are done by the headset itself, with or without a server. What was built
before a stop stays, and what comes later is ignored. Undo takes back the last turn that changed
the place, all of it, whether the user or the story started it, and puts back what had happened there
(score, doors, damage, what was held) and what a rule had still to do after a `delay`. Again goes back one more, and redo comes forward again,
until something new is changed; talk, and an edit that comes to nothing, leave both as they were. The last 20 changes are kept, in no more
than 4 MB of memory (eight places as big as a save can be), and the oldest go first. Starting over forgets them, a restart too, and saved places are left alone.
"Undo that", "undo the last three" and "redo" do the same by asking (`imagine/history.py`): the server hears it and the headset does it, with no model call.

What is asked for while something is being built waits its turn at the foot of the terminal, under a number. One of
those can be taken back before it is sent, and nothing else changes: press its number (**1** to **9**), or in a headset point
an empty hand at it and pull the trigger. One that has started is stopped like any other.

Above that stands what the last build came to: what was built, set, changed and removed, and what is not as it was asked for.
It is counted from what really stands there (`Recap.cs`), without the server or the AI, and one that was stopped or failed says so.
**I**, or an empty hand pointed at it and the trigger, prints all of it.

The terminal can be read back while the building goes on: **Page Up** and **Page Down**, or in a headset the right stick up and
down while on foot (hold it to go on turning). The lines stay where they are while more come in, and the terminal says how many;
**End** or **C**, or **Y** in a headset, goes to the latest. The last 300 lines are kept.

A place is saved, loaded, renamed and deleted by saying so ("save this as my castle", "call it ice castle instead",
"delete my castle", "bring back the deleted castle"); the last 10 deleted are kept. Where you were is kept by itself while
you play, and offered after a restart: "bring back my last world". If you left in the middle of a build that is the place from
before it, and what had been built by then is "the unfinished world".

Say what you prefer in every place, and it is kept on the headset, in a file of its own: "remember that I prefer short
explanations", "never build me any combat". What rules something out holds whatever you ask for; anything else gives way to the
request, and "just this once" sets it aside for one. "Show my preferences" lists them by number; then "turn off preference 2",
"change preference 1 to ...", "forget preference 2", "turn my preferences off", "forget all my preferences". The terminal says which
apply as each place is built. They are in no saved world and not in the session log.

The [held-item expansion](HELD_ITEMS.md) adds 100 built-in item recipes with native trigger/throw behaviors, plus upgrades to existing fishing rods, boomerangs, discs and portable lights.

The headset reads its server URL and token from `imagine.json` in the app's files folder
(falling back to `Resources/ImagineSettings.asset`). On a Quest that is
`/sdcard/Android/data/com.hacklanta.imaginevr/files/`.

A beta is an app of its own, `com.hacklanta.imaginevr.beta`, called ImagineVR Beta: it installs beside the
other, has a folder of its own, and starts with no address, saves or photos. Nothing is brought over from the other and
nothing of it is changed. `scripts/check.sh apk beta` (or ImagineVR, Build Quest APK (beta)) builds it as
`client/Builds/ImagineVR-beta.apk`.

Whose folder the app is in is said in one place (`Profile.cs`). Tests and pictures get one that they made and marked, before
the app starts: settings, saves, preferences, photos and logs are read and written there, and no server is asked unless that
folder has an `imagine.json` naming one. Only a folder with a run's own mark in it (`.imaginevr-run`) is ever cleared away.

### From the command line (macOS; the editor must be closed)

Everyday checks need no headset and no build:

```
scripts/check.sh play                 # every play mode test, about a minute
scripts/check.sh play "PlayTests"     # only some of them
scripts/check.sh look a.ndjson        # play a script and save a picture, about 25 seconds
scripts/check.sh build a.ndjson       # the same from a real Mac player: after changing shaders or materials
scripts/check.sh look host            # the opening and the screens of the Mac app that hosts, in every state (or: build host)
scripts/check.sh server               # server tests, a few seconds
scripts/check.sh service              # the Mac app with the real service, by hand
scripts/check.sh hosted               # the headset's end of the line and both worlds with the real service, by hand
```

`play` passes only if Unity exits well, no test failed and at least one passed; it prints how many
were skipped or inconclusive.

Among them, `LiveTurnTests` starts the real server on a free port of this machine, with a scripted
model and speech (`openrouter-api/tests/live_server.py`; no key and no paid call), and holds a
conversation with it from the app. It needs `uv` (or `IMAGINE_TEST_PYTHON`, a python with the
server's requirements) and fails without one. `WorldTwinTests` plays seeded sequences of edits and
compares what stands with what the server holds after each; `python tests/test_worlds.py` in
`openrouter-api` writes what it plays, and a failure says how to run only the failing case again.

`look` and `build` pass only if Unity (and the player) exit well and that run made every picture, whole enough to decode:
one at each of `SNAP_TIMES` (default 8 seconds) and a `_final_` one taken when the script has played
and the world has stopped changing, which is what `census.ndjson` counts. `manifest.ndjson` names
them: `name_t8_y0.png`, or `name-folder_...` where two scripts have one file name, and more places
where two times or yaws would read the same. Each script starts in a fresh app, and saved worlds, photos and session logs go to `profile/` under
the output folder, never to your own; your own address and token are not read. `python3 scripts/test_check.py` tests the wrapper without Unity.

For a Mac app that needs no Python, `python3 scripts/pack_service.py` packs the server into an app of its own and tries it out
([`docs/desktop-service.md`](docs/desktop-service.md), "Packing it"); `python3 scripts/test_pack.py` tests that, and packs nothing. `scripts/check.sh app` makes the whole Mac app, with the server in it, and `scripts/check.sh pair` puts it
together with the APK of the same source ([`docs/desktop-service.md`](docs/desktop-service.md), "Pairing").

A picture can be fine and the lighthouse in it behind a wall. A script with `name.see.json` beside it
is also asked whether what that names can be seen:
`[{"id":"lighthouse"}, {"id":"trees","instance":1,"min":0.6,"yaw":90}]`. `id` is a thing or a group,
`instance` one of them, `min` the least part of it that must be in view (a quarter), `area` the least
part of the picture (0.0002; give both as 0 for what is small or half hidden on purpose), `yaw` and
`pitch` the way the player looks. It fails as occluded, off camera or absent, and leaves the view and
a picture of what was measured. Scripts with no such file are as before;
`scripts/fixtures/visibility/` has one that passes and one that must not.

The output folder is `$CHECK_OUT`. With none given, every run makes a new one under `$TMPDIR` and
prints its path, so runs at once do not touch each other's results. A folder you name yourself is one
run's at a time: a second is refused while the first is going.

`scripts/check.sh apk` makes the headset build, and `scripts/check.sh apk beta` the one that installs beside it. It is slow and large: use it only to put the app
on a headset. The commands underneath:

```
UNITY=/Applications/Unity/Hub/Editor/6000.3.26f1/Unity.app/Contents/MacOS/Unity

# compile and run the play mode tests (name the target: after a headset build the project stays set to Android)
$UNITY -batchmode -projectPath client -buildTarget StandaloneOSX -runTests -testPlatform PlayMode -testResults out.xml -logFile log

# play scripts and save pictures (no -quit, no -nographics)
$UNITY -batchmode -projectPath client -executeMethod ImagineVR.EditorTools.Snapshot.Run \
  -snapScripts "$PWD/a.ndjson;$PWD/b.ndjson" -snapOut "$PWD/out" -snapTimes 8 -snapYaws 0,90 -snapBare 1

# CHECK A BUILD: the same thing inside a real player, which strips shaders as the headset build does
$UNITY -batchmode -quit -projectPath client -buildTarget StandaloneOSX -executeMethod ImagineVR.EditorTools.Builder.BuildMacCheck
"client/Builds/ImagineVRCheck.app/Contents/MacOS/ImagineVR Check" -batchmode \
  -snapOut "$PWD/out" -snapScripts "$PWD/a.ndjson" -snapBare 1 -snapProbe 1
cat out/census.ndjson      # renderers, items and triangles really drawn; and the instancing probe

# the headset build, and the catalog (commit shared/catalog.json after changing the library)
$UNITY -batchmode -projectPath client -buildTarget Android -executeMethod ImagineVR.EditorTools.Builder.BuildAndroid
$UNITY -batchmode -quit -projectPath client -executeMethod ImagineVR.EditorTools.Catalog.Export
```

A script is a file of ImagineScript lines, such as the examples in `prompt.md`. Each run
dirties `Resources/Fonts/ImagineMono.asset`; restore it with `git checkout` before committing.

### Comparing models and prompts

`openrouter-api/scripts/compare.py` runs the requests in `openrouter-api/evals/cases.json` through two
configurations (models, prompts, prices) and says, case by case and category by category, what got
better and what got worse: what was asked for and came, changes nobody asked for, failures, time,
requests and cost (unknown where no price is known). `--live --max-requests N` asks the real models,
which costs money, and records what they answered; given two recordings it asks nobody.

### Continuous integration

`.github/workflows/test-unity-client.yml` runs on changes to `client/`, `shared/` and `scripts/`:
the check script's own tests, then on our own Mac the play mode tests with catalog parity, and a
built player's pictures. Each job uploads its logs, results and pictures and names the commit and
Unity version in its summary.

The Unity jobs are off until a runner is set up. Until then they are skipped and the `result` check
fails at once, saying the client was not tested. Nothing is required of a pull request, so this does
not block merging. Set up once, by hand, in this order (the repository is public):

1. Settings, Actions, General, "Approval for running fork pull request workflows": choose "Require
   approval for all external contributors". A fork can edit the workflow file and aim a job at our
   machine, so read a fork's changes to `.github/` and `scripts/` before approving its run.
2. Prepare a Mac, preferably one used for nothing else, or at least a separate user account: Unity
   6000.3.26f1 with Mac build support in the Hub's default folder, licensed for that user (no
   licence secret is used), git-lfs, and `uv` (the live test starts the server with it).
3. Add a self-hosted runner there with labels `self-hosted`, `macOS`, `unity-6000.3.26f1`, started
   from a logged-in desktop session (the player draws).
4. Settings, Secrets and variables, Actions, Variables: add `UNITY_RUNNER` with the value `true`.
5. Run the workflow by hand (Actions, "Test Unity client") and see all four jobs pass.

The Unity jobs skip pull requests from forks, so `result` fails on one until a maintainer pushes it
to a branch here. To block merges, require the `result` check; a workflow filtered by path never
reports on other pull requests, so requiring it also stops those until the filter is removed. If the
runner is offline, the Unity jobs stay queued (GitHub gives up after a day): that is not a pass.
Headset performance is not measured here.

### Session logs

Every run writes an NDJSON log (the newest 20 are kept): on Quest in
`/sdcard/Android/data/com.hacklanta.imaginevr/files/logs`. `python3 scripts/headset_log.py pull`
(`pull beta` for a beta) copies them into the ignored `headset-logs/` and prints the newest as a timeline. They contain
what people said, but not what they say they prefer in every place: of such a request only the length of each line is there.

Every request has a name made of chance that the headset sends with each attempt at it, so that one
that felt slow can be followed on both sides. With the server's log in a file,
`python3 scripts/headset_log.py trace headset-logs/session-....ndjson --server server.log` prints for
each request its attempts, when the first of the reply came, the first thing appeared, what was
asked for could be used and all of it was up, and on the server when it was heard, the model's first
word and the end. The two clocks are never compared, and nothing that was said is printed.

When a headset plays in the Mac's world, the headset, that world and the service each write a trace, `trace-*.ndjson`, with no words
in it. `python3 scripts/hosted_trace.py FILE_OR_FOLDER...` joins those of one game into one timeline: how long each step
took, how sure that is between two devices, and what nobody wrote down, which is `unknown` and never 0.
A game that goes well is a few lines a minute; around trouble there is all of the minute before it. While a game runs, what a crash would
lose is beside the trace in `held-*.ndjson`; the script takes in what a process left there that never closed it.

### Code map

```
client/Assets/ImagineVR/Scripts/
  App/       Startup (what a run is: a player, pictures or the host), ImagineApp (builds everything of a player), Rig (head, hands, input, Grabber),
             Vehicle (ride), Conductor (plays statements at a readable pace), Hints, PressHint (what a switch says when an empty hand points at it),
             GoalMark (over what the objective is about, or an arrow to it),
             SessionLog, SnapshotRunner (pictures, in the editor or a built player)
  Host/      HostApp (the Mac app that hosts), Opening and Clearing (what it begins with, drawn in code), HostWorld (the hosted Unity world and spectator lifecycle),
             SpectatorCamera (read-only Through their eyes/Follow/Free flight/Tabletop camera with zero colliders/triggers/tags),
             Tray (what a friend at the Mac is about to send, and how it would look), Places (where it may be put, and why not),
             HostScreens (Home, settings, help), Readiness (what Home is told of the service),
             HostSetup (who builds: the key; speech), HostClaude (who builds: Claude), HostChoices (quality, models, spending), HostingSheet, WatchSheet, ReviewSheet (a session's figures and timeline), ReviewNotes (its notes), FeedbackSheet, ExportSheet: each a HostSheet, made of what is in HostLook, HostField and HostList,
             HostService (starts the service, watches it and ends it; what is asked of it is in .Key and .Asks), ServiceProcess and ServiceDoor (its process, and the way to ask it),
             MacKeychain (where the key is remembered),
             MacSystem (asks the Mac whether it wants less motion, and not to slow the host down)
  Hosted/    the headset's end of the line to a Mac and the Mac's hosted authority (docs/hosted-play.md): MacLink, QuestLobby, KeyPad, HostedPlay, HeardCard, Nearby, Knock and Passkey,
             Carrier and SpareCarrier (TLS held to one certificate), Seat, HostedSaves (headset save shelf & return point), HostedWorld (+ Checkpoints), Authority (+ Actions, Load), Follower, Wire,
             PlayAlong (what both apps draw of what is sent: Fireflies, Ducks, Hat), Offers (what the Mac asked the service to show, and what became of it),
             Rover (the toy car: what both ends know of it, and how it looks), RoverCar (the Mac's, which drives), RoverSeen (the headset's, which a hand takes), RoverAsks (what the Mac asks the service of it),
             IReplica, HostedKeep, Trouble, HeadsetTrace (headset and host allowlisted traces; TraceKeeper says which lines are worth writing, HeldFiles has what a crash would leave)
  Core/      MiniJson, Statement
  Net/       TurnClient (POST, streamed NDJSON reply), ImagineSettings
  Voice/     push-to-talk; Ear (the microphone, which a test can replace), SoundCheck (tries it, in memory only) and VoiceTrial (the same while playing alone)
  Terminal/  the terminal
  World/     World (dispatches statements), SkySystem, TerrainSystem, WeatherSystem,
             ObjectSystem (spawn, scatter, and how scenery is drawn), Maker (`make`),
             Rules (`when`), PropSystem (loose and held things), Creature (alive), Mover (paths)
  Library/   MeshBuilder and the asset recipes: every model is code, there are no art files
  Audio/     Sfx and AmbienceSystem: every sound is synthesised
openrouter-api/imagine/
  main.py (routes), turn.py (one turn), statements.py (each line of it), language.py (repairing statements, the world as the
  server knows it), catalog.py, llm.py (OpenRouter streaming), stt.py, prompt.md
```
