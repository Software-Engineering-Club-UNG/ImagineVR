# The desktop app and its service

The contract between the desktop app (Unity) and the ImagineVR service (`openrouter-api/desktop_service.py`), version **1**. The app starts the
service as a child process, asks it for everything by HTTP on this computer, and takes it along when it goes. `openrouter-api/tests/desktop.py` is a
small app in Python that knows this page and nothing else, and `test_desktop_service.py` runs the real process with it.

A developer's server (`uvicorn`, `.env`, the root README) has nothing to do with this and works as it always has.

## Starting it

1. Make a secret for this start: 32 to 200 characters of `A-Z a-z 0-9 _ -`, from the system's random source. Never use one twice.
2. Start `python desktop_service.py` (packed later: the one executable) with **no arguments**, input and output redirected. Any working folder will do. The
   installation may be read-only and its path may hold spaces and accents.
3. Write one line of JSON in UTF-8, ending in a newline, to its input. **Keep the input open** for as long as the service is to live.

```json
{"contract": 1, "secret": "…", "data": "/Users/ana/Library/Application Support/ImagineVR/service", "catalog": "1.416.1f600467", "language": 3}
```

| Field | |
|---|---|
| `data` | an absolute path to a folder of this user's. It is made if it is missing. Everything the service writes is in it |
| `catalog` | what `Resources/CatalogVersion.txt` of the app says |
| `language` | the app's language version (`LANGUAGE_VERSION` in `imagine/version.py` is the service's) |

4. Read **one line** from its output. Allow 60 seconds for it: the first start after an installation is slow. Until it comes the state to show is *starting*.

```json
{"event": "listening", "contract": 1, "port": 53789, "pid": 89715, "instance": "1567546f20ed65b6"}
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
- Every start is a new service: another secret, port and `instance`, the headset's door shut, no worlds, no spending counted, and no key. **Nothing that was asked for before is asked
  for again**, and the app must not ask again by itself either: it may have been paid for.

## Ending it

Close its input, or `POST /control/stop`, then wait for the process. It is gone within 8 seconds, also while speech is loading, and usually in less than one; turns under way have two seconds to be
over. Kill it only after 10, and only the process object that you started. It also ends by itself when the app is killed or crashes: its input is closed then, and it looks every second whether the process that started it is still there.
(On Windows only the closed input tells it: start it in a job object that is closed with the app.)

## Asking it

`http://127.0.0.1:<port>`, with `X-App-Token: <secret>` on every request. JSON both ways. This door answers on the loopback address only. Without the secret
everything is a 401, except a `GET` of `/v1/audio/…`: those names cannot be guessed, and Unity's audio loader sends no headers.

Under `/v1/` is all that the server has for a headset and for agents, as before; this door is the desktop app's own way to it. Under `/control/` is what this page is about.

An error is `{"code": "…", "message": "…"}`, with a sentence that can be shown. Everywhere: `not_allowed` (401), `not_here` (404), `not_json` (400), `too_long` (413), `broke` (500).

| Route | Answers |
|---|---|
| `GET /control/status` | how it is (below). It costs nothing: ask once a second while something is happening |
| `POST /control/stop` | `{"state": "stopping"}`, and it goes |
| `GET /control/settings` | what is chosen (below) |
| `POST /control/settings` | the same after a change |
| `GET /control/models` | the last list of models that was fetched. Asks nobody |
| `POST /control/models/refresh` | fetches it (free, without the key) and answers with it. `catalogue.state` is `stale` if that did not work |
| `GET /control/spending` | what was spent since this start |
| `POST /control/hosting/open` | opens the headset's door |
| `POST /control/hosting/close` | shuts it: `{"state": "closed"}`, also if it was shut |

### How it is

```json
{"contract": 1, "instance": "1567546f20ed65b6", "pid": 89715, "state": "ready", "catalog": "1.416.1f600467", "language": 3,
 "speech": {"state": "ready", "code": null, "model": "base.en"},
 "generation": {"key": "set", "model": "anthropic/claude-haiku-5.5", "preset": "balanced", "revision": 0,
                "state": "unknown", "why": "not_asked", "message": "Nothing has been asked of the AI yet.", "seconds": null},
 "hosting": {"state": "open", "port": 53792, "headset_seen": 0.4}}
```

Four things are ready or not, each by itself. **Never make one light of them.**

| Of | Field | Values |
|---|---|---|
| the service | `state` | `loading_speech` (it can be typed to already), `ready`, `degraded` (it works, and nothing that is said is heard), `stopping`. *Starting* and *failed* are before and instead of the `listening` line |
| speech | `speech.state` | `missing` (`no_weights`), `loading`, `ready`, `failed` (`library`, `load_failed`), with `code` |
| building | `generation.state` | `ready`: the last request was built. `not_ready`: it will not be, and `why` and `message` say what to do. `unknown`: nobody can say yet |
| the headset | `hosting` | `closed` or `open`; `headset_seen` is how many seconds ago one with the right token last asked something, or `null` |

- `state: "ready"` says that the service runs. It says **nothing** about building.
- Say "Ready to build" only when `generation.state` is `ready`. With a key and `unknown`, show `message`. The most that may be said before the
  first world has been built is "Key accepted, model selected."
- `generation.why` is `no_key`, `not_asked`, `key_accepted`, or how the provider failed: `key_rejected`, `out_of_credit`, `model_unavailable`, `busy`, `provider_down`, `no_network`,
  `too_slow`, `broke_off`. An `error` in the answer to a turn has the same under `kind`, and besides them `refused`, `spending_limit`, `price_unknown` and `speech_not_ready`.
- None of it asks the provider anything. It is what the last answers said, `seconds` ago.
- Compare `instance` with the `listening` line before believing an answer.
- Setup, settings and pairing work in every state but `stopping`.

### What is chosen

```json
{"revision": 1, "preset": "balanced", "ceiling": null,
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

## The headset's door

Shut until it is opened, on a port of its own, with a token of its own.

`POST /control/hosting/open` with `{"address": "192.168.1.20", "port": 0}`; both may be left out (all addresses, any free port). Prefer the address of the network that was chosen. It answers

```json
{"state": "open", "port": 53792, "token": "…"}
```

- The token is said here once, and `status` does not repeat it. Hand it to the headset by pairing, and forget it when the door is shut. Every opening has another, and none outlives the service.
- The headset sends it as `X-App-Token`. Through this door it reaches `GET /v1/health`, `POST /v1/turn`, `/v1/speak`, `/v1/session/reset` and `/v1/session/restore`, `GET /v1/audio/…` and `/v1/gen/…`, and nothing else.
- `already_open` (409, with `port`): shut it first. `port_in_use` (409): another program has that port; offer another, and leave the program alone. `cannot_listen` (409): that is no address of this computer. `bad_address` (422).
- Shut it when hosting ends. Minimizing the app or losing its focus is no reason to.
- It is plain HTTP: on a network that others are on, they can read the token and what is said. Only a private network will do until pairing brings an encrypted way in (#278).

## What the app must never do

- Put a secret on a command line, in an environment variable, a file, a log, an event or a screenshot.
- Send the app's secret, or the address of the app's door, to the headset.
- Attach to a service that it did not start, or end a process that it did not start.
- Show "Ready to build" because a port answers, because there is a key, or because `state` is `ready`.
- Send a turn again by itself after an error, a crash or a restart.

## What it writes

In `data`: `settings.json` (what was chosen), `models.json` (the list), `service.lock` and `service.json` (which process has the folder; the lock is given back by the system however the process ends),
`logs/service.log` (at most 3 MB, two old ones included) and `logs/crash.log` (since the last start). The logs quote nothing that was said or written, and have no key and no secret.

## Packing it (for whoever does that)

Found out from the running process; nothing has been packed yet.

- **Python 3.13** and what `openrouter-api/requirements.txt` brings, resolved and pinned. These have native code: `ctranslate2`, `onnxruntime` (83 MB, the largest), `av` with the FFmpeg libraries in `av/.dylibs`, `numpy`,
  `tokenizers`, `pydantic_core`, `PIL`, and small ones like `ujson`, `yaml`, `hf_xet` and `google.protobuf` that came along; a packing tool that follows imports misses `faster_whisper`, which is only imported when speech is loaded.
- **Data files that are not Python**: `faster_whisper/assets/silero_vad_v6.onnx` (without it speech loads, and fails at the first recording), `certifi/cacert.pem`, `tzdata` if the system has none.
- **Ours**: `desktop_service.py`, `imagine/` with `prompt.md` and `prompts/*.md`, and beside `imagine/` a folder `shared/` with `catalog.json` and `playbook/*.ndjson`. (`config.py` looks for `shared/` next to `imagine/` first.)
  Not `tests/`, `evals/`, `scripts/` or any `.env`.
- The weights of the speech recogniser are not needed in it.
- `onnxruntime` counts its use for Microsoft by default, also on macOS. The service sets `ORT_DISABLE_TELEMETRY=1` before it is loaded, and with that it writes and sends nothing. Leave that in, and look
  again when its version changes.
- Sign the native libraries before the app around them. Nothing is written into the installation, not even compiled Python, so a signature stays whole; compile it beforehand for a quicker start.
- Start the packed one from a folder with spaces and accents, on an account that has no Python, with the network off: it should say `listening` and be `degraded`.
