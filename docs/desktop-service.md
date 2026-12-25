# The desktop app and its service

The contract between the desktop app (Unity) and the ImagineVR service (`openrouter-api/desktop_service.py`), version **2**. The app starts the
service as a child process, asks it for everything by HTTP on this computer, and takes it along when it goes. `openrouter-api/tests/desktop.py` is a
small app in Python that knows this page and nothing else, and `test_desktop_service.py` runs the real process with it.

A developer's server (`uvicorn`, `.env`, the root README) has nothing to do with this and works as it always has.

## Starting it

1. Make a secret for this start: 32 to 200 characters of `A-Z a-z 0-9 _ -`, from the system's random source. Never use one twice.
2. Start `python desktop_service.py` (packed later: the one executable) with **no arguments**, input and output redirected. Any working folder will do. The
   installation may be read-only and its path may hold spaces and accents.
3. Write one line of JSON in UTF-8, ending in a newline, to its input. **Keep the input open** for as long as the service is to live.

```json
{"contract": 2, "secret": "…", "data": "/Users/ana/Library/Application Support/ImagineVR/service", "catalog": "1.416.1f600467", "language": 3, "build": "1.0.0-70f2c0e"}
```

| Field | |
|---|---|
| `data` | an absolute path to a folder of this user's. It is made if it is missing. Everything the service writes is in it |
| `catalog` | what `Resources/CatalogVersion.txt` of the app says |
| `language` | the app's language version (`LANGUAGE_VERSION` in `imagine/version.py` is the service's) |
| `build` | which build of the app this is: 1 to 64 of `0-9 A-Z a-z . + _ -`. A headset is told it, and shows it when the two do not fit |

4. Read **one line** from its output. Allow 60 seconds for it: the first start after an installation is slow. Until it comes the state to show is *starting*.

```json
{"event": "listening", "contract": 2, "port": 53789, "world": 53790, "pid": 89715, "instance": "1567546f20ed65b6"}
{"event": "failed", "code": "wrong_catalog", "message": "The app and its service are not of the same version. Install ImagineVR again.", "retry": false}
```

After that line nothing more is written to the output. After `failed` the process ends with code 1. If it ends with no line, or later with a code
other than 0, it crashed.

| `code` | `retry` | What it means |
|---|---|---|
| `damaged_installation` | no | a file or a library is missing or cannot be read; `detail` has the kind of error |
| `wrong_catalog`, `wrong_language` | no | app and service are of different versions; `catalog` and `language` are the service's |
| `wrong_contract` | no | the service speaks another version of this page: `contract` |
| `bad_hello`, `no_hello` | no | the first line made no sense, or did not come within 15 seconds |
| `data_folder` | yes | the folder cannot be made or written to |
| `already_running` | yes | this user has a service with this folder already; `pid` is only for showing |
| `cannot_listen` | yes | the computer gives no port |

`retry` says whether starting it again, with nothing changed, may help. `message` can be shown as it is.

### When it fails

- `retry: false`: show the message, offer **Quit**, and do not start it again by yourself.
- `retry: true`, or a crash: start it again after 1, 2, 4 and 8 seconds, then stop and offer **Try again** and **Quit**. Begin counting anew when it has been up for a minute.
- `already_running`: another window of the app has it. Bring that one to the front, or say so. The service has waited for one that was on its way out already.
- Every start is a new service: another secret, port and `instance`, the headset's door shut, no worlds, no spending counted, and no key: give it the key again (below). **Nothing that was asked for before is asked
  for again**, and the app must not ask again by itself either: it may have been paid for.

## Ending it

Close its input, or `POST /control/stop`, then wait for the process. It is gone within 8 seconds, also while speech is loading, and usually in less than one; turns under way have two seconds to be
over, and so has the last save of a headset that plays here. Kill it only after 10, and only the process object that you started. It also ends by itself when the app is killed or crashes: its input is closed then, and it looks every second whether the process that started it is still there.
(On Windows only the closed input tells it: start it in a job object that is closed with the app.)

## Asking it

`http://127.0.0.1:<port>`, with `X-App-Token: <secret>` on every request. JSON both ways. This door answers on the loopback address only. Without the secret
everything is a 401, except a `GET` of `/v1/audio/…`: those names cannot be guessed, and Unity's audio loader sends no headers.

Under `/v1/` is all that the server has for a headset and for agents, as before; this door is the desktop app's own way to it. Once a world has said `hello` for hosted play, `/v1/turn` here takes only what "Saying and building" in `docs/hosted-play.md` lets through, and `/v1/speak` is shut, until the service starts anew. Under `/control/` is what this page is about.

An error is `{"code": "…", "message": "…"}`, with a sentence that can be shown. Everywhere: `not_allowed` (401), `not_here` (404), `not_json` (400), `too_long` (413), `broke` (500).

| Route | Answers |
|---|---|
| `GET /control/status` | how it is (below). It costs nothing: ask once a second while something is happening |
| `POST /control/stop` | `{"state": "stopping"}`, and it goes |
| `POST /control/key` | puts in a key, the first or another: `{"key": "…"}`. Answers with `generation` as in the status |
| `POST /control/key/forget` | forgets it. The same answer |
| `POST /control/key/check` | asks OpenRouter whether it takes the key. Free, and only when this is asked |
| `POST /control/speech/check` | looks for the weights again, opens them and has them hear a test recording. Answers with `speech` when that is over: a few seconds, allow 60 |
| `POST /control/speech/download` | begins to fetch the weights, or goes on with it. Answers at once |
| `POST /control/speech/cancel` | stops that and removes what came |
| `GET /control/settings` | what is chosen (below) |
| `POST /control/settings` | the same after a change |
| `GET /control/models` | the last list of models that was fetched. Asks nobody |
| `POST /control/models/refresh` | fetches it (free, without the key) and answers with it. `catalogue.state` is `stale` if that did not work |
| `GET /control/spending` | what was spent since this start |
| `GET /control/claude`, `POST /control/claude` | how Claude stands, and on and off: "Who builds" (#325) |
| `GET /control/room`, `POST /control/room/open`, `POST /control/room/close`, `POST /control/room/end`, `POST /control/room/alias` | a headset that plays here: `docs/hosted-play.md`, for these and the next two |
| `GET /control/pairing`, `POST /control/pairing/open`, `POST /control/pairing/close` | the code on the screen |
| `GET /control/devices`, `POST /control/devices/forget` | the headsets that this Mac knows |
| `POST /control/research/delete` | turns off research and removes service research for the current session. No arguments. `{"ok":true}` when removed or absent, `{"ok":false}` without a session or on failure |
| `GET /control/feedback`, `POST /control/feedback` | lists or records feedback markers and optional notes for the current session with zero provider or world changes (#308) |
| `GET /control/export/preview`, `POST /control/export`, `POST /control/export/delete` | previews, atomically builds (redacted by default) and deletes local diagnostic ZIP archives under `exports/` (#309) |
| `GET /control/reviews` | the sessions that there are, newest first: "Reviewing a session" (#310) |
| `GET /control/review` | the figures of one of them |
| `GET /control/review/events` | what happened in it, in pages |

### How it is

```json
{"contract": 2, "instance": "1567546f20ed65b6", "pid": 89715, "state": "ready", "catalog": "1.416.1f600467", "language": 3,
 "previous_exit": {"clean": true},
 "speech": {"state": "ready", "code": null, "message": null, "model": "base.en", "copy": "app",
            "download": {"state": "none", "code": null, "message": null, "from": "huggingface.co", "licence": "MIT", "size": 147769510, "done": 0, "lacking": 0}},
 "generation": {"key": "set", "model": "anthropic/claude-haiku-5.5", "preset": "balanced", "revision": 0,
                "state": "unknown", "why": "not_asked", "message": "Nothing has been asked of the AI yet.", "seconds": null},
 "room": {"state": "active", "why": null, "left_ms": null, "alias": "ImagineVR K7Q2", "address": "192.168.1.20", "port": 53792, "label": "M4T9",
          "addresses": [{"address": "192.168.1.20", "interface": "en0"}], "advertised": "on", "world": true, "trace": "5c0f…"}}
```

Four things are ready or not, each by itself. **Never make one light of them.**

| Of | Field | Values |
|---|---|---|
| the service | `state` | `loading_speech` (it can be typed to already), `ready`, `degraded` (it works, and nothing that is said is heard), `stopping`. *Starting* and *failed* are before and instead of the `listening` line |
| speech | `speech.state` | `loading`, `ready` (it has made out a test recording since it was opened), `missing`, `failed`: below |
| building | `generation.state` | `ready`: the last request was built. `not_ready`: it will not be, and `why` and `message` say what to do. `unknown`: nobody can say yet |
| the headset | `room` | as `GET /control/room`: `closed` until its door is opened, `waiting`, `pairing`, then `connected`, `active`, `suspended`, `recovering` |

- `state: "ready"` says that the service runs. It says **nothing** about building.
- Say "Ready to build" only when `generation.state` is `ready`. With a key and `unknown`, show `message`. The most that may be said before the
  first world has been built is "Key accepted, model selected."
- `generation.why` is `no_key`, `not_asked`, `key_accepted`, or how the provider failed: `key_rejected`, `out_of_credit`, `model_unavailable`, `busy`, `provider_down`, `no_network`,
  `too_slow`, `broke_off`. An `error` in the answer to a turn has the same under `kind`, and besides them `refused`, `spending_limit`, `price_unknown`, `speech_not_ready` and `not_made_out`. A `say` that takes the place of an answer has one too: `no_key`, or `not_heard` when there were no words in a recording.
- None of it asks the provider anything. It is what the last answers said, `seconds` ago.
- Compare `instance` with the `listening` line before believing an answer.
- Setup, settings and pairing work in every state but `stopping`.

### The key

The service holds the key in memory and nowhere else. It is in no file, log, answer, argument or environment, and it is gone when the service is. **Keeping it is the app's part**, and the Keychain is the only place for it.

`POST /control/key` asks nobody anything: afterwards `generation` has `"key": "set"`, `"state": "unknown"`, `"why": "not_asked"`. What has no shape of a key is a 422 `not_a_key`, and the one that was there stays. A key that is
replaced or forgotten counts from the next request that is sent, also for a turn under way; what had been sent already goes on and may be paid for.

`POST /control/key/check` answers

```json
{"result": "accepted", "message": "Key accepted, model selected.", "budget": {"limit": 20, "left": 12.5, "resets": "monthly"}, "generation": {}}
```

- `result` is `accepted`, `no_key`, `key_rejected`, `out_of_credit`, `busy`, `provider_down`, `no_network`, `too_slow` or `broke_off`. Nothing else that OpenRouter said is passed on. 409 `changed_since`: there was another key before it had answered.
- `budget` is in US dollars and **of that key**, not of the account: say "This key may still spend $12.50 this month." `limit: null`: the key has no limit of its own. What is left on the account is not known here, and only a management
  key could ask. Never ask for one. Do not keep the amounts.
- `accepted` is not "Ready to build". Offer this as a button; never do it on opening, on a timer, or by yourself after a key was put in without saying so.

What the app has to do:

1. Before the key is typed, say where things go: what is said is made out on this computer, and the text of it, with what stands in the world, goes to OpenRouter and the maker of the chosen model.
2. Take it in a masked field. Offer **Use for this session** and **Remember on this Mac**. Send it with `POST /control/key`, then clear the field. Never put it into `PlayerPrefs`, a log, an event, a crash report or the clipboard.
3. To remember it, write **one** generic password to the user's Keychain with the Security framework (`SecItemAdd`, `SecItemUpdate`, `SecItemCopyMatching`, `SecItemDelete`), which the app calls itself (`MacKeychain.cs`): service = the bundle identifier followed by `.openrouter`,
   account = `openrouter`, not synchronized (`kSecAttrSynchronizable` false), and `kSecAttrAccessibleWhenUnlockedThisDeviceOnly` where the app has the data protection keychain (that takes a signature with a team; without one it is the login keychain, which has no such setting). Not with the `security` command: its arguments can be read by every program of the user.
4. Read it after `listening`, at every start and after every restart, and send it. `errSecItemNotFound` (-25300) is no error: there is none.
5. If the Keychain is locked, refuses or is not there, say so and offer to use the key for this session. **Never write it anywhere else instead.** An app that is signed anew for each build is another app to the Keychain and is asked about again.
6. **Replace**: `POST /control/key`, then `SecItemUpdate`. **Forget**: `POST /control/key/forget` first, so that it stops at once, then `SecItemDelete`; if that fails, say that it is still kept.
7. Show that there is a key, never the key: not its beginning or its end either.

### Speech

What is said is only ever made out on this computer. Without the weights there is no hearing, and nothing takes its place by itself: everything can be typed. A turn with a recording is answered with an `error` of the `kind` `speech_not_ready` then.

| `speech.state` | `code` | Offer |
|---|---|---|
| `loading` | | wait. What is said now is made out when it is there |
| `ready` | | nothing. `copy` is `app`, or `shared`: another program had fetched the same files, and they are used where they are and only read |
| `missing` | `no_weights` | **Download** with `size`, or type |
| `missing` | `damaged` | the same: there are files, and they are spoiled or not all there |
| `failed` | `library` | install ImagineVR again |
| `failed` | `load_failed`, `not_heard` | **Try again** (`check`). The files are whole, so another download is no help |

The weights come from Hugging Face (`Systran/faster-whisper-base.en`, MIT licence, one fixed revision) and are fetched **only** after `download`. Before that show `from`, `size` (bytes), and `lacking` if it is not 0: that much room has to be made first, 50 MB to spare included.
Say that Hugging Face sees the address of this computer, as with any download.

- `download.state` is `none`, `running` (`done` of `size`: ask for the status about once a second), `checking` (all there, being tried; it cannot be stopped now) or `failed` with a `code`. When it has worked it is `none` again and `speech` is `ready` with `copy: "app"`.
- `download` may be asked again at any time. Running, it changes nothing. After a failure or a restart it goes on from `done`, which may be more than 0 in the state `none` too: offer **Go on** and **Remove**. It never begins or goes on by itself.
- 409 `already_there`: the app has its own whole copy. 409 `no_space`: nothing was begun, and `lacking` is how many bytes are missing.
- `download.code`: `no_network`, `source_down` (it broke off, or they answered with an error), `damaged_download` (every byte is held against what it should be; it begins anew), `no_space` (the disk filled up meanwhile; what had come was
  removed), `cannot_write`, and `library`, `load_failed`, `not_heard` when it came whole and did not pass.
- `check` also finds out whether the files in use have been spoiled since: speech that was `ready` is `missing` then, with `damaged`, and can be downloaded.
- Whatever was in use before stays in use until the new copy has opened and made out the test recording. Speech that is `ready` stays so while something is fetched, is stopped or fails.

### What is chosen

```json
{"revision": 1, "preset": "balanced", "ceiling": null, "voices": true,
 "models": {"builder": {"id": "anthropic/claude-haiku-5.5", "name": "Claude Haiku 5.5", "chosen": false, "context": 1000000,
                        "price": {"in": 0.1, "out": 0.5, "cached_in": 0.01, "each_request": 0, "above": [{"tokens": 100000, "in": 0.5, "out": 2.5}]},
                        "state": "offered", "why": null, "instead": null}, "modelling": {}, "detail": {}, "characters": {}},
 "problems": [{"field": "models.builder", "code": "not_offered", "message": "OpenRouter doesn't offer this model any more."}],
 "presets": [{"id": "fast", "about": "…", "modelled_in_detail": 4}],
 "optional": {"pictures": false, "paid_voices": false, "thinks_first": false},
 "catalogue": {"state": "fresh", "fetched": "2026-12-24T06:23:22+00:00", "why": null, "count": 480}}
```

Change it with any of `{"preset": "fast", "models": {"builder": "maker/model", "detail": null}, "ceiling": 2.5, "revision": 1}`. What is left out stays; `null` is what comes by itself. With one thing
wrong nothing is changed and the answer is a 422 `refused` with `problems`, one for each field. `revision` is the one that was on the screen: if it is not the last any more the answer is a 409 with the problem `changed_since`.

- It holds from the next turn on. A turn under way goes on with what it began with.
- `fast`, `balanced`, `quality`. None changes a model or turns pictures on. `modelled_in_detail` is the most of them in one request; `fast` only does it when "more detail" is asked for.
- `modelling`, `detail` and `characters` are as `builder` until they are chosen (`chosen`).
- Prices are US dollars for a million tokens; `above` is what it costs from so many tokens read on. `null` is **not known**, and must not be shown as free. Zero is free.
- `state` of a model: `offered`, `unchecked` (there is no list yet), `unusable`, with `why`: `not_offered`, `expired`, `batch_only`, `not_text`, `no_chat`, `reads_too_little`, `writes_too_little`. `instead` is something to offer in its
  place, with its price and whether it is `dearer` (`null`: not known). Never change a model without being told to.
- `ceiling` is the most that everything since this start may cost, in US dollars; `null` is no limit. It is held to beforehand with the most a request could cost, so
  it stops some way short, and nothing whose price is not known is asked. No pictures or paid voices are made with it. It is this app's own: say that only a limit set at OpenRouter holds for the key.
- `voices` is **Character voices** (on the app's page **Speech**), `true` as it comes: what characters and the narrator say is spoken by the voices that come with macOS (`/usr/bin/say`). They are free, need no key and nothing leaves the Mac, so they speak with a `ceiling` and while Claude builds too. It counts from the next line on. With `false` nothing speaks, and the headset babbles. The words go in by the program's input and never as an argument, orders to `say` in them (`[[…]]`) are left out, and the sound file is deleted as soon as it is read. Each voice of the language has one of the installed voices, or a plain one if that isn't there; nothing is downloaded. Two lines are made at a time, for 20 s each at most. While somebody plays, a word that nobody hears is made first, since the first line of all takes a Mac some seconds.
- `optional` is what else would send something out, all off as it comes. `problems` may also have `price_unknown`, `media_off` and `not_saved`.
- `/control/models` answers `{"catalogue": {…}, "models": [{"id", "name", "price", "context", "writes", "thinks_first", "expires", "roles": ["builder", …], "why_not", "recommended"}]}`, what can be used first.
  Offer for each role what has it in `roles`. `thinks_first`: it cannot be told not to think before it writes, so the first thing appears later. That a model is on the list does not show that this key may use it.

### What was spent

```json
{"since": "2026-12-24T06:23:22+00:00", "session": {"requests": 9, "in": 51200, "out": 8100, "confirmed": 0.0091, "calculated": 0, "estimated": 0.0004, "unpriced": 0},
 "last_turn": {"requests": 4, "in": 24000, "out": 4000, "confirmed": 0.0042, "calculated": 0, "estimated": 0, "unpriced": 0, "by": {"director": 1, "craft": 3}, "pictures": 0, "voices": 0},
 "under_way": {"requests": 1, "at_most": 0.012, "unpriced": 0}, "unresolved_at_most": 0.0031, "ceiling": 2.5, "left": 2.4754}
```

`confirmed` is what OpenRouter said, `calculated` is its tokens at its prices, `estimated` is a guess for requests that broke off, and `unpriced` is how many requests nobody has a price for. **Show them apart, or
say in a sum what is in it.** `unresolved_at_most` is how much more the estimated ones may have cost. It begins at nothing with every start: call it "since ImagineVR was opened".

## Who builds (#325)

OpenRouter with a key of one's own, or the Claude that somebody already uses on this Mac, which comes in through an MCP server (`docs/beta/claude.md`). The answers that the Mac's page is tested against are `shared/desktop-claude.json`.

**The choice** is `by` in the settings: `openrouter` (as it comes) or `claude`. `POST /control/settings {"by": "claude"}`, with the other fields or alone, is kept like them and counts from the next wish. Anything else is a 422 with the problem `unknown_builder` for `by`. The key is kept and forgotten as ever, and not used while `by` is `claude`.

**Never a silent change.** While `by` is `claude`, OpenRouter is asked nothing by a wish, a character, an event or a voice, with or without a key: no model, no picture and no paid voice (`optional` is not looked at). Speech is made out on this computer as ever, and characters speak with the Mac's own voices if `voices` is on. What the app itself asks for (`/control/key/check`, `/control/models/refresh`) still goes where it says.

**On and off** is separate from the choice, and off as it comes: choosing Claude lets nobody in. `POST /control/claude {"on": true}` opens Claude's door; `{"on": false}` (**Disconnect**) shuts it at once, also halfway through a job. Choosing `openrouter` shuts it and switches it off. `on` is kept from one start to the next; the pass and the port are new at each. Answers of `GET` and `POST`:

```json
{"by": "claude", "on": true, "state": "listening", "seconds": 12,
 "command": ["/Applications/ImagineVR Beta.app/Contents/Helpers/ImagineVR Service.app/Contents/MacOS/ImagineVR Service", "mcp"],
 "line": "claude mcp add --scope user imaginevr -- '/Applications/ImagineVR Beta.app/Contents/Helpers/ImagineVR Service.app/Contents/MacOS/ImagineVR Service' mcp",
 "bundle": "/Applications/ImagineVR Beta.app/Contents/Resources/ImagineVR.mcpb",
 "move_first": false,
 "say": "Build for ImagineVR: …"}
```

- `command` is what an MCP client starts, `line` the same as one line for Claude Code, quoted as a shell needs it (the packed program's path has spaces). `bundle` is the file that **Add to the Claude app** opens, `ImagineVR Beta.app/Contents/Resources/ImagineVR.mcpb`, made by `scripts/pack_app.py`; `null` when there is none (run from source): offer no button then. The bundle holds no program: it starts the one of the app in `/Applications` or `~/Applications`. `say` is what to tell Claude, to be copied as it is. The service changes no settings of Claude's.
- `move_first`: macOS runs the app from a passing place (`/AppTranslocation/`), so there is no lasting address: `command`, `line` and `bundle` are null, say that the app has to be moved to Applications first. `on: true` is a 409 `move_first` then.
- `on: true` while `by` is `openrouter` is a 409 `not_chosen`. A door that cannot be opened (its file cannot be written) is a 500 `cannot_write`, and it stays off. What is not `{"on": true|false}` is a 422 `not_understood`.

| `state` | | Say |
|---|---|---|
| `off` | switched off, or `by` is `openrouter` | |
| `waiting` | on, and no Claude has come in, or it is gone (not heard from for 15 s) | Waiting for Claude |
| `connected` | Claude has the tools and is not waiting for a wish | Tell Claude to build |
| `listening` | it waits for the next wish, or did within the last 20 s | Ready |
| `building` | it has a job | Building |

`seconds`: how long it has been so. The status (`GET /control/status`) has `"builder": {"by": "claude", "state": "listening"}`, and its `generation` speaks of whoever is chosen, with `"by"`:

| `by` is `claude` and Claude is | `generation.state` | `why` | `message` |
|---|---|---|---|
| `off` | `not_ready` | `claude_off` | Claude is switched off. |
| `waiting` | `not_ready` | `claude_not_listening` | No Claude is connected yet. |
| `connected` | `not_ready` | `claude_not_listening` | Claude is connected and not waiting for wishes. |
| `listening`, `building` | `ready` | null | Claude is listening. / Claude is building. |

`generation.key` says `set` or `none` as ever and decides nothing then. So "AI provider" on Home is ready when `generation.state` is `ready`, whoever builds. `GET /control/spending` adds nothing for a wish that Claude builds: say that nothing is spent on OpenRouter and that Claude's own limits apply.

### Claude's door

On the same port on the loopback address, under `/claude/`. It takes its own pass and nothing else: not the app's token, and the pass opens no other route. While it is on, `claude.json` in the data folder (mode 0600: port, pass, instance) is how the program started with `mcp` finds it (with `--data <folder>`, which `command` has when the folder is not one it would find itself: `ImagineVR*/service` in `~/Library/Application Support`, or one level below); switched off, stopping or gone, there is no file and every `/claude/` route is refused. A file that a service which was killed left behind is removed at the next start. One Claude builds at a time, and it is the one that asks for jobs: being there takes nothing (the Claude app and every window of Claude Code that has the server say that they are there), `next_job` takes the seat unless the one that has it is at a job, waits for one or did within 20 s, and then the other is told that one is building. The routes are between the service and its own `mcp` side; what Claude sees are the tools of `docs/beta/claude.md`.

The words of a wish come to Claude as `"player_said"`, apart from anything that tells it what to do.

What keeps a long answer whole and a careless one useful:

- `how_to_build` is longer than the 50,000 characters after which Claude Code puts a tool's answer into a file (code.claude.com/docs/en/mcp). It comes in parts that are each under that (`part`, and the answer says how many there are), and its entry in `tools/list` says `anthropic/maxResultSizeChars` besides.
- `lines` of `build` may be statements written out, statements as objects, or several in one string (a list, side by side or one under another), with or without a fence of code around them; `lines` may be one such string alone. The answer says of each by `line`, its number in the list, and by `part` when one string held several. What cannot be read of one string is said once.
- A call that is given up (Esc, a client that lets it go) ends the wait: nothing is taken for it, and lines already handed in stay. `next_job` asked again by the one that has the seat, while its job is still open, gives the same job; once something has been built for it, with `"open": true` and what to do. A newer `next_job` ends an older one that still waits.

### A wish that Claude builds

It is a turn like any other: the same lines to the world, the same checker, repairs, saves and undo, Stop and a new world end it as ever. One job at a time. Besides:

- While it lasts, the turn sends `{"op": "status", "state": "waiting", "by": "claude", "at_most": 600}` every 5 s until Claude takes the job (**say that Claude is being waited for, not that something is built**), then the same with `thinking`, and with `building` once the first line is there. With a headset the same is the `state` of `turn` (`docs/hosted-play.md`).
- The limits (to be measured with a real Claude; these are to begin with): 45 s for a listening or connected Claude to take the job, 180 s from then to its first line, 180 s between two `build` calls, 600 s in all. They stand still while the world does.
- Somebody stands there and watches, which is worth more than any limit: `how_to_build` and the prompt say to hand in the ground, the sky and the first few big things at once in a small `build`, then to go on in pieces of some 10 to 20 lines.

**The other clocks along the way of a wish**, and which give way:

| Clock | Where | For a turn that Claude builds |
|---|---|---|
| `TotalTimeout`, 90 s | the app, `TurnClient` | **gives way**: `at_most` seconds and 30 more, as soon as a `status` line has `at_most` |
| `LineTimeout`, 15 s | the app, `TurnClient` | stays: a `status` comes every 5 s |
| `TURN_SECONDS`, 70 s | the service, `deadline.py` | gives way to the limits above (the service's work) |
| no word from the world about a wish, 30 s | the service, `wishes.py` | stays: the world says `played` at least every 10 s for the wish whose turn it is |
| the lease, 1 s | the world | stays: it is about the room, not the turn. The limits stand still while the room is not `active` |
| the headset | `Seat`, `HostedPlay` | has none for a wish. It shows the `state` it is given, and needs words for `waiting` |
- A character's words are a job as well. A world's own event is one only if Claude is listening at that moment; else it is left out without a word.

How it can end badly. Each is an `error` of the turn with this `kind`; `retryable` is true. The sentence is what the wearer reads:

| `kind` | When | `message` |
|---|---|---|
| `claude_off` | switched off, before or during | Claude is switched off on the Mac. Switch it on there, then ask again. |
| `claude_not_listening` | no Claude is connected (at once), or it did not take the job in 45 s | Claude isn't waiting for wishes. On the Mac, tell Claude to build for ImagineVR, then ask again. |
| `claude_busy` | a job is still being built after 45 s of waiting | Claude is still building the last one. Ask again when it is done. |
| `claude_gone` | it went away with the job | Claude went away. What's built so far stays; ask again. |
| `claude_slow` | a limit of time | Claude took too long, so I stopped waiting. What's built so far stays; ask again. |
| `claude_gave_up` | `give_up` | Claude's own sentence, 200 characters at most |

For Claude, a job that is over says why when it is spoken of again: `done`, `stopped`, `new_world`, `headset_gone`, `too_slow`, `switched_off`; an id that was never a job is `no_such_job`. The next `next_job` goes on as ever.

The traces say who built (`dispatched` with `who: "claude"`) and how long it took, and nothing of what was said. A turn that Claude builds costs nothing on OpenRouter: its `turn_over` has no requests.

## Reviewing a session

Made of what is on the disk of this Mac: the traces (`docs/hosted-play.md`, "Traces"), the markers and what was said with them. A review reads: it changes no file and asks nobody, and it works for a session that is over, also after the service was started anew. `session` is the `trace` of the room; without it, the one that goes on now. Reading a long session takes some seconds: ask when somebody wants to see it, not every second. Errors: `bad_session`, `bad_show`, `bad_request`, `bad_after` (422), `no_such` (404: nothing of that session, or of that marker), `not_now` (409: no `session` and none is going on).

**`GET /control/reviews`** answers `{"sessions": [{"session_id", "began_utc_ms", "ms", "sources": {"headset", "host", "service"}, "markers", "now"}], "more"}`. `ms` is how long the Mac's service wrote of it (else the world, else the headset), `sources` how many processes of each wrote a file, `now` whether it is the session going on. 100 at most; `more` says how many are not listed. `began_utc_ms` is for showing only.

**`GET /control/review?session=`** answers with the figures. What is counted is `{"n", "of", "unavailable"}`: `n` had it, out of `of`, and of `unavailable` it is not known. `n` is null where those who would have written it wrote nothing at all. What is measured is `{"n", "of", "unavailable", "why", "median_ms", "worst_ms"}`: `n` of the `of` have a value; `why` counts the others by `not_written` (one of the two lines is not there), `not_comparable` (both are, and no clock says how long it was) and `no_event` (nobody writes that moment). `median_ms` and `worst_ms` are `[at least, at most]`, the same twice where one process saw both ends, and null without any value. A time is never taken from two clocks but as such a range.

| Field | |
|---|---|
| `session_id`, `began_utc_ms`, `ms`, `sources`, `events` | as above; how many lines the traces have |
| `setup` | `paired` (how often a headset was let in at the door), `ways` (by how), `entered_ms` (from that to being in the world) |
| `pairing` | `ms`, of every `paired` that was not a remembered headset: all unavailable, as nobody writes when the code was shown |
| `wishes` | `attempted`: all that anything was written of. `accepted`: it ended `done`, or something of it was placed, shown or usable. `usable`: the headset wrote that it could be used. `unverified`: accepted, and nobody wrote that. `outcomes`: `done`, `stopped`, `failed`, `unknown`. They are four counts and not one rate, and a wish that was tried again is one |
| `generation` | per wish: `asked_to_first_token_ms`, `dispatched_to_first_token_ms`, `asked_to_placed_ms`, `asked_to_shown_ms`, `asked_to_usable_ms`, `turn_ms` |
| `corrections` | `after_undo`: the wishes said next after something was taken back. Nothing that is written says more of one wish putting another right |
| `retries` | `asked_again`: the world asked for its turn once more. `provider_again`: within one turn a provider was asked once more for the same job. Not told of shapes, voices and pictures (`craft`, `voice`, `picture`): a turn asks for several of them |
| `first_use` | `first_action_ms`, `first_usable_ms`: from first standing in the world |
| `stops`, `failures` | counts of wishes, with `by_code`; `no_code` is one that has none (the wearer's own stop) |
| `actions`, `refused_actions` | `total` and `by_do`, so that `undo`, `redo` and `reset` are each under their own name; those that were not done, `by_code`. Since traces of version 2 an action is written only around trouble (`docs/hosted-play.md`, "What is written"): the total is what each minute counted, and `unavailable` is of the actions that are written |
| `answered` | from the wearer's hand to the answer, at the headset: `median_ms`, `worst_ms`. Of version 2 the middle is that of the minutes' middles. Null where nothing says |
| `saves` | `n`, `durable`, `failed`, `unknown`, `durable_ms` |
| `breaks` | `n`, `recovered`, `ended`, `open`, `why`, `recovery_ms`, `never_came_back`, `app_left_ms` |
| `feedback` | `markers`, `by_category`, `by_source`, `rated`, `ratings` (how many gave which number: only the wearer's own), `notes` (how many have one, not what it says), `partial` (markers around which not all is there) |
| `costs` | `wishes` (of how many the cost is written), `requests`, `confirmed`, `calculated`, `estimated`, `unpriced_requests`, `beside`, and `by_outcome` with the same for those that ended each way. The sums are of the wishes whose cost is written and are null where there is none. What the three words mean, and `beside`: "Traces" |
| `missing` | `sources` (who wrote nothing), `unclosed` (by role, processes that ended without closing: their last minute is read from what they left, `docs/hosted-play.md`), `lost` (lines that are not there, by role), `dropped` (left out, by why), `unreadable_lines`, `unknown_versions` (lines of a newer build, by its `schema_version`), `unread_files` (too long, or not a plain file), `clock_unknown` |

A break after which the headset was never there again, at which it was only left (its app put away, taken off, or a goodbye), is how somebody stopped playing and not a break: it is in none of these figures, and `app_left_ms` says how far into the session it was. Any other that was never mended counts, and `never_came_back` says so. The session's notes judge it by the same function.

Nothing of this is a judgement. An undo, a stop or leaving early is counted as what was seen; only a number that the wearer gave is a rating.

**`GET /control/review/events?session=&show=&marker=&request=&after=&at=`** answers `{"session_id", "show", "total", "items", "next"}` with 200 items at most, in the order in which they were, as far as that is known. `after` is the `next` of the page before; `next` is null on the last one. `at` is the id of an item, for whoever wants to see its place (a note's `evidence`): the page then begins five items before it, or at the start, and goes on from there as any other. The answer to it has `found`: false if there is no such item among what is shown, and then it is the first page. With `after`, `at` counts for nothing. An item with `"kind": "event"` is a line of a trace: `id`, `ms` (`[at least, at most]` since the session began, or null), `role`, `process`, `event`, `epoch`, `world_generation`, `revision`, `action`, `attempt`, `request`, `details`, `error`, `slow`. One with `"kind": "feedback"` is a marker: `id`, `ms` (when the Mac had it), `marker_id`, `source`, `category`, `rating`, `request`, `revision`, `partial`, `why`.

| `show` | |
|---|---|
| nothing | all there is |
| `errors` | a wish that `failed` or was `not_heard`; an action that was not `done`; a save that `failed`; a link that broke without a `bye`; a room that was `suspended`, but not for a headset that was lifted (`not_ready`); an effect that the Mac's world should not have asked for; lines that were `dropped` |
| `slow` | the line with which something long ended: an action confirmed after over 250 ms; a first word over 5 s after a provider was asked; a first thing shown over 10 s, or usable over 30 s, after the asking; a turn of over 30 s; a save that took over 2 s; a second in which a process was 100 ms late, something waited 250 ms, or 8 pictures or more were slow |
| `feedback` | the markers alone |
| `world` | `committed`, `applied`, `first_placed`, `first_shown`, `usable` |

`marker` is what is around one: from 60 s before it to 15 s after, by the clock of the Mac's service, and the lines of the wish that it names. The answer then has `window`: `marker_id`, `before_ms`, `after_ms`, `partial`, `why` (`cut_short`: the game ended before the 15 s were over, or they are not over yet; `dropped`: lines were left out; `not_kept`: no window was written down; `no_clock`: it cannot be said when it was) and `unplaced` (lines of which no clock says whether they are in it). `request` is one wish from end to end: its own lines, the commits in which it was put down and seen, and its markers.

**Words.** No answer has any, unless it is asked for them: `include_research=1` adds `words`, by request, of the wishes in that page, from what was recorded with the wearer's consent; `include_notes=1` puts its `note` on a marker.

The archive's `summary.txt` has the same figures, one line `figures.<field>: <JSON>` for each but `session_id`, from the same function.

## Session notes (#324)

After a session the service writes one page about what went wrong in it. It is for whoever mends ImagineVR, and it is read on the Mac and nowhere else. The host switches it on; it is off until they have.

**The switch.** `notes` in the settings, `true` or `false`, kept like the rest; `POST /control/settings {"notes": true}`. `GET /control/settings` tells `"notes": {"on", "model", "chosen", "price", "at_most"}`: `price` as that of a model, `at_most` the most in US dollars that the notes of one session can cost with that model (`null`: nobody knows, or Claude is the builder). Another model is chosen with `{"models": {"notes": "..."}}`; it is not among `models` in what is told, and it does not follow the builder's.

**When.** A session is what the traces call one: from a headset being admitted until the room is closed or ended, or another is admitted. Some seconds after its end the service makes the notes, when the switch is on. Nothing else starts them by itself: no empty room, no restart, no session from before. Closing the app while they are made ends that; what was on its way is not sent again. **Make notes** (below) does it for any session that is on the disk.

**The case.** Made by our code out of what a review reads, at most 12,000 characters:
- `figures`: the session in short, with a review's names (`wishes`, `asked_to_shown_ms` and the others as `median_ms` and `worst_ms`, `transcribed_ms`, `frames`, `breaks` with each `recovery_ms`, `refused_actions`, `saves`).
- `groups`, at most 24: one kind of line with one code, with a sentence for it (`means`), how often (what two ends saw of one thing within a second is once), when, `every_ms` when the distances are even, `always_with` for groups that come within a second of it, `took_ms` where the time is the trouble, `refused_between` (tries refused while what was late to use could already be seen), `follows` for a group that only comes of another (it has no `around`; the same refusal seen at the other end also says so in `also`), three of its lines with their `details`, and `around` the first of them: the nearest lines of all three ends, and of its wish, with how many ms away. Speech that took 4 s or more, and something seen 3 s or more before it could be used, are trouble too.
- the marks that are not `liked`.

When it is too long, what goes is, in this order and the least of the trouble first: `around`, `details`, words, marks beyond eight, all but one line of each, then groups. No group and no such mark: the page says so in two lines, nobody is asked. Words of the player, and what they wrote with a mark, are in it only if research recording was on in that session, only for the wishes of the case, and cut to 200 characters each. Without that there is no word of theirs in it.

**Who is asked.** With OpenRouter: one request, no tools, a short answer, counted against the spending limit and on its own line in `GET /control/spending` (`"notes": {...}`, in the shape of `session`). It is asked again only when the failed one cannot have been paid for. With Claude as the builder: a job of the kind `notes` for a connected Claude in place of that request (`next_job` hands the case as `what_happened`, and `build` takes one object a note). A wish comes before it: the job then ends and the groups are the page.

**What comes of it.** At most five notes. Each has to name lines or marks of the case (`evidence`); one that names none, or one that is not there, is dropped. The counts, times, "seen in N of the last M", the order and the area's name from the fixed list are put in by our code. **Stopped play** is what ended the session or kept it from going on: a program that ended without closing, a world that could not be saved, a headset that was back only after more than 15 s. A wish that failed, and a line that came back, **hurt** it. A line that **never** came back is how most sessions end: a goodbye is nothing; if the headset says that its app was put away, or it was taken off within a minute before, it is nothing either (`breaks` in the case has `never_came_back` and `app_left_ms`); else it is a group of its own, `link:gone`, which is *odd*, and *stopped play* only when the headset's program ended without closing or it was turned down on the way back.

If nobody could be asked, or nothing of the answer can be used, the groups themselves are the notes and `why` says which: `off`, `no_key`, `limit`, `price_unknown`, `failed`, `bad_answer`, `claude_not_listening`, `wish_first` (a wish came while Claude was writing them). Their titles are the sentences (`openrouter-api/imagine/trouble.py`; a kind or code without one reads `kind: code`), what only follows from another is told with it, and the page says how often and how far into the session, with the ids short at the end of the line. "seen in" is left out while there is only one session. Closing the app while they are made leaves none; **Make notes** does it then.

**Where.** `data/notes/notes-<session>.json` and `.md` (40 lines at most). They are kept as long as the session and go with it. Export takes the page along as `notes.md`; if words went into the case, only when words are exported too.

| | |
|---|---|
| `GET /control/notes` `?session_id=<16 hex>` | `{"session_id", "state": "none" or "making" or "made", ...the page's parts when made}` |
| `POST /control/notes` `{"session_id"}` | makes them, or makes them again. Answers at once with `state: "making"`. Asks an AI only when the switch is on; else the groups, `why: "off"`. 404 `no_such`, 409 `busy` while notes are being made or a headset is playing that very session |
| `GET /control/reviews` | each session has `"notes": true` or `false` |

When `made`: `shared/desktop-notes.json` has the whole shape, for the Mac's pages. `page` is the markdown that **Copy for an agent** copies. A note's `evidence` are ids of the timeline (`GET /control/review/events`), so a note leads to its place.

## The headset's door

Another door altogether, on a port of its own and by TLS, and shut until the app opens it with `POST /control/room/open`. By it one headset, which has shown who it is, plays in the world of the app: `docs/hosted-play.md`
is the contract between the headset, the service and the app's world. "What the app asks" there has the routes under `/control/room`, `/control/pairing`, `/control/devices` and `/control/research` one by one, with their answers and errors.

- Nothing of the door that this page is about can be reached by it, with whatever secret.
- `world` in the `listening` line is a third port, on the loopback address, for the WebSocket of the app's world.
- Contract 1 had `/control/hosting/open`, plain HTTP with a token. It is gone.

## What the app must never do

- Put a secret on a command line, in an environment variable, a file, a log, an event or a screenshot.
- Send the app's secret, or the address of the app's door, to the headset. Show the code and the QR anywhere but on the panel for pairing.
- Attach to a service that it did not start, or end a process that it did not start.
- Show "Ready to build" because a port answers, because there is a key, or because `state` is `ready`.
- Send a turn again by itself after an error, a crash or a restart.

## What it writes

In `data`: `settings.json` (what was chosen), `models.json` (the list), `service.lock` and `service.json` (which process has the folder; the lock is given back by the system however the process ends),
`logs/service.log` (at most 3 MB, two old ones included; warnings, errors, and what tells of starting and stopping, with no line for what went well) and `logs/crash.log` (since the last start), `speech/` (the weights, 148 MB, and one unfinished download), `trace/` (what became of the last 20 games with a headset, 250 MB at most: `docs/hosted-play.md`, "Traces"; the app writes its own there too), `feedback/` (markers and optional notes), `research/` (opt-in session text, cleared when deleted), `exports/` (user-created diagnostic ZIPs), and `hosted/`, which only this user may read: `host.pem` (the key of the headset's door), `devices.json` (the remembered headsets) and `name.json`. The logs quote nothing that was said or written, and have no key and no secret.
The file `settings.json` has no key either. Everything here may be put into a report by the user, but leave out `speech/`, and **never put in anything from `hosted/`**: with `host.pem` somebody can pass for this Mac.

## Packing it

`python3 scripts/pack_service.py` makes `client/Builds/service/ImagineVR Service.app` (148 MB, macOS 14 or later, Apple silicon): the service with a Python of its own, for the Mac app to have in
`Contents/Helpers`. It fetches Python and the libraries, each held to the checksum in `openrouter-api/packing/requirements.txt`, and packs them with PyInstaller by `openrouter-api/packing/service.spec`.
What comes out takes the last one's place only after it has been

- **looked at**: the prompts, the worked examples, the catalog and the test recording are those of this source; no `.env`, no tests, no link that leads out, no folder of whoever packed it; every
  library for Apple silicon alone, for no later macOS than the app says, and in need of nothing but the system and what is packed; the signature whole;
- **run**, moved to a folder with a space and an accent that may not be written to, for a user who has nothing yet, with no network and nothing of a developer's to be read: it has to say `listening` and be
  `degraded`, and with the speech files of this Mac (if there are any) `ready`; to pack diagnostics and remove them, and with speech to hear a request spoken to it (without a model, it answers that there is none);
  to go when its input is closed, and within a few seconds leave no process, and nothing written into the app.

`service.json` beside it says what it was made of, from which revision (`changed`: with changes that are not committed), and how that went. `--check` does both to one that is there.

- **Where it goes**: `Contents/Helpers/ImagineVR Service.app/Contents/MacOS/ImagineVR Service` in the app's bundle (`ServiceProgram.Packed` in the app). It is an app within the app, so it is signed by itself, and what it needs lies in its own
  bundle. The app starts that file with no arguments, or the one that a developer names after `-imagineService`, and looks for it nowhere else.
- **The whole Mac app**: `scripts/check.sh app` has Unity build it (the beta, with an identifier of its own), packs the service if the one that is there is of another source, and puts the two together
  (`scripts/pack_app.py`): `client/Builds/mac/ImagineVR Beta.app`, 227 MB, and `app.json` with what it is made of. Code for Intel and the folders of this Mac are taken out, the icon (`scripts/icons`) and what
  the system asks about the network are put in. Then a copy is opened, with no window, under another identifier so that no preferences of the user's are touched, and behind the same walls: the service has to
  come up out of the app, listen on this Mac alone, stay, and be gone when the app is killed. It refuses what is not committed.
- After a change to `requirements.txt`: `--lock`, and look at what else changed with it. `scripts/test_pack.py` fails until then.
- **PyAV is left out** (`packing/left-out.txt`). `faster_whisper` imports it to open files of sound, and we only give it samples. With it came 45 MB of FFmpeg and two encoders under the GPL.
- `onnxruntime` counts its use for Microsoft by default, also on macOS. The service sets `ORT_DISABLE_TELEMETRY=1` before it is loaded, and with that it writes and sends nothing. Leave that in, and look
  again when its version changes.
- The licences of all of it are in `NOTICES.txt` in the app. `licences_missing` names what has none: look for it, and put it into `packing/licences`.
- `known.pcm`, the test recording: 4.7 seconds of President Kennedy's inaugural address of 1961, a work of the US government; without it speech is never `ready`.
- It is signed ad hoc, which is enough on the Mac that made it. For any other: sign it with a Developer ID before the app around it, and have that notarized (#303). Nothing is written into the
  installation, so a signature stays whole.

## Pairing

`scripts/check.sh pair` (`scripts/pair.py`) takes what `scripts/check.sh app` and `scripts/check.sh apk beta` have made and, if the two are of one
source and all is well, puts them into a new folder `client/Builds/pairs/<version>-<number>-<revision>`: the Mac app, its zip, the APK, `pair.json`,
`INSTALL.md` (how to install both, what was tried, what is not known, checksums), the papers for whoever tries it out of `docs/play`, the evidence and `SHA256SUMS`. It builds nothing, starts no Unity
and publishes nothing. `client/Builds/pairs/latest.json` names the last pair that passed. It is replaced at the very end, in one step: whatever
fails or is killed before that leaves it, and the folder that it names, as they were. A folder that is there is never written into. One that a killed
run left under its name and `latest.json` does not name was never made the latest: remove it by hand.

### What a build says of itself: `imaginevr-build.json`

Both builds carry one small file, written by `ImagineEditor` into `client/Assets/StreamingAssets/imaginevr-build.json` before `BuildPipeline.BuildPlayer`
and removed afterwards (with the `.meta` files that Unity made for it). Unity puts it at `assets/imaginevr-build.json` in the APK and at
`Contents/Resources/Data/StreamingAssets/imaginevr-build.json` in the Mac app. `scripts/check.sh`
tells it the revision and whether anything was changed. A build from Unity's menu has no such file, and `pair` refuses it.

```json
{"revision": "1482734b0c6e0f4f7a0d2f7f3d6a9b1c2d3e4f50", "changed": false, "protocol": 1, "catalog": "1.416.1f600467", "language": 3, "built": "2026-12-24T12:00:00-05:00"}
```

UTF-8 JSON, one object, all six fields.

| Field | Type | What |
|---|---|---|
| `revision` | string | `git rev-parse HEAD`: all 40 hex digits |
| `changed` | boolean | whether `git status --porcelain -- openrouter-api shared scripts client/Assets client/Packages client/ProjectSettings` said anything **before** Unity began (Unity writes into some of its own files as it builds) |
| `protocol` | number | the newest version of hosted play that the client speaks (`docs/hosted-play.md`); the service's is the second of `SPEAKS` in `imagine/pairing.py` |
| `catalog` | string | `Resources/CatalogVersion.txt`, without the line break at its end |
| `language` | number | `Statement.Language` |
| `built` | string | when the build began, ISO 8601 with the offset from UTC |

### The APK

It is read with Python alone. It has to be `com.hacklanta.imaginevr.beta`, of the same `versionName` as the Mac app, `minSdkVersion` 32, ask for
`INTERNET` and `RECORD_AUDIO`, have libraries for `arm64-v8a` only (with `libil2cpp.so`, `libunity.so`, `libopenxr_loader.so`), and have a signing
block. The signature itself is not verified. Its CRCs are checked, and `<name>.apk.sha256` beside it if there is one.

### Evidence

A pair needs a run of the `server`, `scripts` and `play` tests for its revision, with nothing failed. Right after each run, with nothing changed:

    python3 scripts/pair.py --record play "$CHECK_OUT/play.xml"                 the numbers are read from Unity's report
    python3 scripts/pair.py --record server report.txt --passed 3215 --failed 0
    python3 scripts/pair.py --record scripts report.txt --passed 46 --failed 0

They go to `client/Builds/evidence`. What was tried on hardware is put down by hand, as `hardware-<anything>.json` in that folder:
`{"revision": "…40 digits", "device": "quest" | "mac" | "both", "observed": "what was done and seen", "at": "…"}`. Without one for this revision,
`INSTALL.md` says "not tried".

### What the trial of the app does not show

The app out of the zip is started on the Mac that made it, behind the walls of the rehearsal above, and its service hears a spoken request. No model
answers: the packed service takes no other address for one than OpenRouter's, which the walls shut out. A clean user account, Finder, another Mac and
the headset are for somebody to try. It needs the speech weights of this Mac (`~/.cache/huggingface`), and fetches nothing.
