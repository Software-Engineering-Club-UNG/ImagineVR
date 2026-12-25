# ImagineVR overhaul (language v3): what changed, and how to check it

> **History.** This tells of the work on language v3, before the Mac beta. It is kept for its reasons and is not to be followed. How the project works now is in `README.md`, `docs/hosted-play.md` and `docs/desktop-service.md`.

On `main`. **Unity 6000.3.26f1 compiles it, all 250 play-mode tests pass (`scripts/check.sh play`) and a Mac player draws it (`scripts/check.sh build`), but it has not been tried on a headset, and the OpenRouter image and speech calls have never been made for real.** The server half is covered by 255 pytest tests. This page is the QA agent's starting point; `docs/OVERHAUL_HANDOFF.md` has the deeper design notes.

## 1. What a user gets

- **Several model calls per new place** (server): a director lays it out; a modeller details each custom asset it sketched (`make` with `refine`); a detail pass dresses it; a play pass makes it a game and writes the closing line. Follow-ups stay one call. `IMAGINE_DEPTH=0` turns this off.
- **Worked examples** (`shared/playbook/*.ndjson`, 24 of them: bowling, golf, mini golf, race, city taxi, flight, dogfight, heli rescue, zombie waves, shooting gallery, knight quest, escape room, hockey, hoops, tanks, rollercoaster, gentle beach, solar-system tour, "surprise me", playground, castle siege, treasure dig, storm climb, farm). The two nearest a request are shown to the model; none for a request like nothing in them.
- **A game layer** in the headset: counters, objectives, stages, zones, health, win/lose, resets, scoreboards, a HUD.
- **Vehicles that drive and fly as what they are**: steering geometry and grip for cars, tracks for tanks, a flight model for planes (throttle, stall, takeoff, landing), hover for helicopters, hover bikes and dragons. Wheels roll, rotors spin, and the steering wheel turns and can be gripped.
- **Roads, cities and big ground**: street grids with buildings facing the streets, traffic that brakes, pedestrians, lamps, circuits with lap times; ground up to 1.2 km across with painted, levelled regions (greens, bunkers, runways).
- **People who talk**: anyone with a `persona` answers when the user looks at them and holds talk; a story can call the director back (`direct`).
- **Sound**: synthesised effects from recipes the model writes, and a generative score in a mood.
- **Things that swing, hang and move**: `joint` (rope, spring, hinge, slider, weld), with motors, limits and a breaking strength (`snap`).
- **Ground that can be dug**: `sculpt`, as a statement or a rule's action; shells leave craters.
- **Weather that does something**: wind that pushes and sways, storms that strike, a running day (`dawn`, `dusk`), wet and snowy ground.
- **Worlds that are kept**: `saves` keeps, loads, lists and deletes them by name, as the user left them (moved, broken, scored, dug); the last one is offered after a restart.
- **Living things** herd, flock, startle and look up at the user without being asked. Knocks, scrapes and footsteps follow the materials, and indoors, caves and water change the sound.
- **A panel that can be read**: objective, counters and gauges sit on a dark panel, on the dashboard of a ride and clear of the way ahead.
- **Colours as asked**: a strong `tint` repaints a thing and leaves its wheels, glass and trim alone. Planets are a family of assets of their own.
- **56 new library assets**: 23 articulated vehicles, 12 buildings, 21 game props.

Old headsets (no `play-v1` in `X-Client-Capabilities`) get exactly the old prompt, catalog and language: `tests/test_fanout.py::test_an_older_headset_is_one_call_with_the_prompt_it_always_had`.

## 2. Where it lives

| | Server (`openrouter-api/imagine/`) | Headset (`client/Assets/ImagineVR/Scripts/`) |
|---|---|---|
| language | `v3.py` (repair of every op/field), `expr.py`, `fix.py`, `language.py` | `Core/Statement.cs` (WorldOps), `World/World.cs` (dispatch, each op in try/catch) |
| game layer | | `Play/PlaySystem.cs`, `Play/Zones.cs`, `Play/Health.cs`, `Play/Hud.cs`, `Play/Expr.cs`, `World/Rules.cs` |
| vehicles | | `App/Drive.cs`, `App/Vehicle.cs`, `World/Articulation.cs`, `Library/MeshBuilder.cs` (part capture) |
| world | | `World/RoadSystem.cs`, `World/TerrainSystem.cs` (size, regions), `Library/Architecture.cs`, `Play/Things.cs` (surfaces, lights, effects), `Play/Lights.cs` |
| sound | `tts.py` (voices) | `Audio/Synth.cs`, `Audio/Music.cs` |
| model calls | `turn.py` (who is asked, and until when), `statements.py` (what becomes of each line), `prompts.py`, `prompts/*.md`, `router.py`, `playbook.py`, `gen.py` | `Net/TurnClient.cs`, `App/Conductor.cs`, `App/Conductor.Stop.cs`, `App/Halt.cs` (stop and undo buttons), `App/Saves.Undo.cs`, `App/ImagineApp.cs` |
| library | `shared/catalog.json` (`since: 3` entries) | `Resources/LibraryV3.json` from `scripts/library_v3.py`, loaded by `Library/Assets.ThirdVersion.cs` |

## 3. QA checklist, in order

1. **Compile.** Open `client/` in Unity 6000.3.26f1. The runtime scripts and tests type-check outside Unity (the Editor folder was not covered), so errors should be few. If there are any, look here first:
   - `Play/Expr.cs`: the nested `Node.Eval`, and the "Color Color" naming of `Kind`.
   - `World/Rules.cs`: switch sections that declare locals.
   - `App/Vehicle.cs`: the drive branch inside `Update`.
   - `World/RoadSystem.cs`: tuple and `List<object>` conversions.
   - `Play/Hud.cs`: deconstruction of named tuples.
   - `Library/MeshBuilder.cs`: `Slice`.
2. **Shaders.** `Resources/Shaders/ImagineCommon.hlsl` now has 12 light slots instead of 4 (the arrays and one `[unroll]` loop). It is the only existing shader file touched. If it fails to compile, set the arrays and loop back to 4 and set `Lights.Count` to 4.
3. **Play-mode tests.** Run `Tests/PlayTests.cs`, which covers:
   - expressions, held to the server's answers by `shared/expr-cases.json`;
   - counters, `becomes` firing on the rising edge, stages and zones;
   - part capture;
   - a car that accelerates, turns and stops, and a plane that takes off.

   The existing tests (`WorldTests`, `WalkTests`, `HeldItemTests`, `StructureTests`) must still pass.
4. **Catalog parity.** Run `ImagineVR > Export Catalog`, then `python3 scripts/catalog.py check` (expect `True`/`True`). `git diff shared/catalog.json` should be empty or only reorder nothing. If it differs, Unity is right: commit its export.
5. **Snapshot each playbook scene in a built player**: `scripts/check.sh build shared/playbook/*.ndjson`. Played like this a file skips the server's repair, so a scene with rooms is incomplete. Look for:
   - roads: grids, ovals and runways drape over the ground;
   - buildings face their street;
   - zones show their markers;
   - the HUD strip and scoreboards render;
   - lamps light the ground at night.
6. **Desktop drive test.** Use `Autopilot`, or WASD while riding:
   - `{"op":"ride","asset":"sports_car"}`: W throttle, S brake/reverse, A/D steer, Shift handbrake. Wheels roll and the front ones steer. The gauge shows km/h and gear.
   - `prop_plane`: arrows set the throttle, W/S pitch, A/D roll. It needs speed to take off.
   - `helicopter`: WASD moves it, the arrows turn and climb.
7. **Headset passes.**
   - Driving: right trigger, left trigger, left stick, and gripping the wheel with either hand.
   - Flight: left stick Y is the throttle, the right stick flies. The horizon must stay level, with the craft banking around the user.
   - A rules game: bowling (`shared/playbook/bowling.ndjson`) and golf. Check that pins tip, the frame advances and the putt rolls.
   - Combat: zombie waves, where enemies attack and the user's health and death work.
   - Moving: climb a `ladder` and a `climbing_wall`, fling off, get up over the top; swim in a `water` zone; low `gravity`. Watch for comfort, and for ending up inside anything.
   - Turret: ride the `tank`; the guns follow the right hand, the reticle marks the landing point, shells explode (and hurt whoever is near, the user included).
   - Armies: two `team`s of twenty with `attack`; frame rate, and that allies never hurt the user.
   - New this time: a rope swing and a motorised drawbridge; dig a hole and walk into it; a storm (the flashes must be comfortable); save, restart, "bring back my last world"; a herd of twenty and the frame rate; volumes, and the echo in a cave.
   - Big ground: drop balls 300 m out on `vast` terrain. Look for hitches as the solid ground follows.
   - Talking: stand in front of a character with a persona, hold A, ask something. The voice needs `IMAGINE_TTS` set on the server.

## 4. Known gaps (deliberately not done, or not verifiable here)

- **Generated pictures** (off unless `IMAGINE_IMAGES=on`; each costs money) show as the sky or on the largest face of a plain shape, at most 12 at once. Not on other assets, though the server still makes one for them. No real picture has been fetched yet.
- **Saved worlds**: at most 30, of 512 KB and 600 statements each. A bigger place is not saved over a whole one: the user is told, and what fits of it is kept as a recovery copy (`_auto_part`, `_last_part`). Each save is two files, the newest and the one before it (`.bak`); a damaged one is never loaded while the other is whole, and never replaces it. What is done between requests is written down within 30 seconds, and when the app is left. While a turn, an undo or a load is under way the whole place from before it is what is kept, written down as the change begins if it was not yet; if the app is left then, what had been built goes beside it (`_auto_begun`, `_last_begun`: "the unfinished world") until something whole is newer. The last 10 deleted worlds wait in `deleted/` and can be brought back; renaming and that need a headset that sends `saves-v2`. A load says whether it is of where the user was (`which`: `last`, `whole`) or of a save by name (`named`); a bare "last" that could be either is asked about. The server must be as new as the headset (`POST /v1/session/restore`): until it has taken a loaded place, no turn is sent (`TurnClient.Restored`).
- **Undo and redo** go through the last 20 changes, in at most 4 MB (`Saves.Undo.cs`, `MostSteps`, `MostHeld`); the oldest go first, and none are there after a restart. The place is noted just before a turn first changes it, not when it is asked for, so what happens by itself after the turn (a tower the user knocks down) goes with it. A place of over 2400 statements is not noted, and undo says so. A headset that sends `X-History` (how many can be undone, and redone) is sent a `history` statement when that is what was asked for. The left menu button has not been tried on a headset.
- **Sculpted ground** is solid on a 2.5 m grid, coarser than it is drawn, so things may float or sink a little in a small crater. `vast` ground gets no craters from explosions.
- **Joints** do not hold creatures or things on a path. 24 pieces to a chain, 64 links in all.
- **The clock** (`sky` with `cycle`) replaces the sky's own colours while it runs.
- **`modify` ignores** `bounce`, `mass`, `friction`, `surface`, `label`, `light` and `sign`. Vehicle guns ignore `ammo`, `reload` and `recoil`.
- **Talking to a character** works only for live creatures. A persona makes a still person into a `guard` creature (`ObjectSystem.Spawn`).
- **Finishes and patterns** are drawn by `LitPlus.shader` from a value packed in UV1.y (`Library/Finishes.cs`). Glass is opaque. Patterns show seams on curved shapes.
- **Turrets** (`App/Gunnery.cs`, `World/Turret.cs`): walking creatures do not aim one, being drawn as one mesh.
- **The model's control descriptions in `prompts/ride.md` must match `Vehicle.ReadDrive`.** Change both together.

## 5. Server settings (all optional)

`IMAGINE_DEPTH` (0 one call, 1 + modellers, 2 + passes [default], 3 + concept pictures), `IMAGINE_CRAFTS` (4), `IMAGINE_EXAMPLES` (2), `IMAGINE_CRAFT_MODEL` / `IMAGINE_PASS_MODEL` / `IMAGINE_NPC_MODEL` (default `IMAGINE_MODEL`), `IMAGINE_TURN_SECONDS` (70), `IMAGINE_TTS` (`off`, `openrouter`, `elevenlabs`, `local`, `on`), `IMAGINE_TTS_MODEL`, `IMAGINE_TTS_VOICES` (JSON), `IMAGINE_TTS_LOCAL_MODEL` / `IMAGINE_TTS_LOCAL_VOICES` (Kokoro files), `IMAGINE_IMAGES` (`on` to make pictures), `IMAGINE_IMAGE_MODEL`, `IMAGINE_GEN_CACHE`, `IMAGINE_PLAYBOOK`.

New routes: `POST /v1/speak` (a voice for a line a rule speaks), `GET /v1/gen/{key}` (a generated picture; 202 while it is being made). New request headers: `X-Play-State`, `X-Talk-To`, `X-Quality` (`sketch`: see `openrouter-api/README.md`; no headset sends it yet); JSON `{"event": "..."}` is a story event turn.
