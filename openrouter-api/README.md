# openrouter-api

FastAPI backend for ImagineVR, adapted from Israel-Jauregui's `online-ready`
commit `e5f8c5a`. It exposes Unity's `/v1/turn`, `/v1/session/reset`, and
`/v1/health`, plus the existing `/`, `/health`, `/docs`, and `/openapi.json`.

Push-to-talk WAV uploads are transcribed locally with faster-whisper; the text, the
session's world and what the user is holding go to OpenRouter. The reply is repaired
(never refused) by `imagine/language.py` and streamed back to Unity as NDJSON. The language
itself is described in `imagine/prompt.md`, which is what the model is told; the root README
has a summary. The Unity-exported catalog is authoritative; do not edit it by hand.

`openrouter-api/imagine/` is the only backend code. Configure local settings in
`openrouter-api/.env`.

The catalog, the prompts and the worked examples are read again, together, at the first turn after any of their files
changes. If the whole set cannot be read, the last one that could be stays in use and the log says which file is at
fault; a server that has no good set does not start.

Development and CI use Python 3.13.16 and local faster-whisper `base.en` on CPU with int8
inference, four CPU threads and a beam of 5 (`IMAGINE_STT_BEAM`), primed with the names of what
is in the speaker's world. No speech provider key or per-transcription charge is required. Audio
stays on the machine running the server; only the resulting text goes to OpenRouter. Whisper
startup failures are explicit, never a hosted fallback. ONNX Runtime, which finds the speech in a recording, reports its use to Microsoft unless
`ORT_DISABLE_TELEMETRY` is set; the server sets it.

## Running it

There is no hosted server and nothing deploys this. Run it locally (below) and point Unity at it
with a matching token and catalog. Keep the committed Unity `AppToken` as `dev-token`; never put a
real token in Git or a PR. An application token in a shipped client is a demo access control, not a
substitute for individual-user authentication. Configure provider spending limits.
Sessions are in memory and are lost on restart. Audio is not intentionally persisted. The server's log says how each turn went (its
kind, how long it took, what was dropped and why a call failed) and quotes nothing that was said, or written for the player,
unless `IMAGINE_LOG_CONTENT=on`; what it has instead is how many letters that was. Headset session logs do include what the
user said. Tokens are never logged.

From `openrouter-api`, run `python scripts/smoke.py` with `IMAGINE_URL` and
`IMAGINE_APP_TOKEN` set. It is the acceptance check for the model and the prompt together
(depth of a first build, a city to drive, made things, rules, controls, characters, story
events). It sends the shipping app's capability header (`modern`) and, for a few cases, an
older app's (`legacy`), checks every turn and names the one that failed; live execution incurs
model usage, and it exits 1 if the server has no key. Test a real audio upload
and the Unity/headset path separately; the smoke script tests text turns.

The desktop app starts a service of its own, `desktop_service.py`, which reads neither the environment nor `.env`, has a private way in for the app
and quite another one for a headset that plays in the app's world (`docs/hosted-play.md`), fetches the speech weights when it is told to, holds the key in memory only, and goes when the app does. `docs/desktop-service.md` is the contract between the two. Nothing in this
file is needed for it, and nothing here changes with it.

For local development, copy `.env.example` to `.env` and set provider keys.
Without a key every turn answers that no model is connected: there is no offline director.
Production fails startup if the OpenRouter key/client token are missing or local
Whisper cannot load. What it means when OpenRouter does not answer is in `imagine/provider.py`, for turns, pictures and voices alike:
a rejected key, an empty balance, a model that is not there and a refused request are never asked again; a request that was turned away
because the provider is down or busy, or that never left this machine, is asked once more after the time the provider names (or a second),
if the turn still has the time; and one that may have been paid for, because it had been taken and broke off or went silent, is not asked
again by itself. What was built stays, and the player is told what is wrong and what to do. The `error` statement has the `kind` beside its words.
`GET /v1/health` says under `provider` whether something asked now would be built (`ready`, `not_ready`, `unknown`), `why`, and how many
`seconds` ago that was learned. It is what the last answer said: looking asks nobody.
Streams with `[DONE]` accept missing/provider-specific finish reasons; `length`,
`error`, `content_filter`, and disconnection before `[DONE]` still fail explicitly.
Provider-error diagnostics include a bounded, credential-redacted message.
Local transcription permits one recording at a time across sessions to avoid CPU
oversubscription; turns within a session also remain serialized. Empty-line
heartbeats keep Unity's connection alive while waiting or transcribing.

`IMAGINE_STT_MODEL` picks the Whisper model (`small.en` is more accurate than `base.en` and roughly
three times slower per spoken turn on CPU).

## What a turn costs

A request to build a place sets up to eight model calls to work. When it is over the log has one line for all of
them, `turn of <session> used {...}`: each request with its tokens, its cost and when it began, wrote its first line and
ended, the totals, the retries, and the seconds to the first status, to the first change sent to the headset, to when they
could do what they asked to do (`usable`, where they did) and to `done`. `skipped` is who there was no room for, and `late` who there was no time to ask, or to ask again. Tokens are the
provider's count, or an estimate marked `estimated` where it gave none (a call that was cut off).
`cost` is US dollars: what the provider said, else the tokens at your prices. `null` means that nobody knows, and `unpriced`
says how many requests are missing from the sum. Pictures and voices are made outside the turn: it counts how many it asked
for and does not price them.

| Setting | Default | |
|---|---|---|
| `IMAGINE_TURN_SECONDS` | 70 | when a turn has to be over |
| `IMAGINE_TURN_TOKENS` | 32,000 + 9,000 for each of `IMAGINE_CRAFTS` | the most tokens all calls of a turn may write; 0 for no limit |
| `IMAGINE_TURN_COST` | 0 (no limit) | the most a turn may cost in US dollars; needs `IMAGINE_PRICES` |
| `IMAGINE_PROMPT_LETTERS` | 80,000 | the most one call is told, instructions included; 0 for no limit |
| `IMAGINE_PRICES` | none | `{"model": [in, out]}` or `[in, out, cached in]`, US dollars for a million tokens |

What a call could write at most is set aside before it starts. The answer itself is always asked for.
Nothing else is begun in the last 7% of the time (5 seconds of 70), and nothing at all is asked for again then. A request that was turned away
(`"outcome":"turned away"`, with `why`) cost nothing.
When there is no room for everything the finer models go first, then the dressing, then the game, then what the library
lacks; the user is told that some of it was left out. Putting right a game that cannot be played (below) has what the others
left. The default for tokens is what a turn takes when every call
writes all it may, so it only stops retries from adding up. With `IMAGINE_TURN_COST` set, a call to a model with no known price is not
made unless it is the answer itself.

### What can be chosen while it runs

The environment says how a server begins. The desktop app can lay a preset, models and a limit on spending over that
(`imagine/settings.py`). Each change is another numbered revision, checked as a whole. A turn takes one as it begins and keeps it for every
call it makes, retries and repairs included; the next turn takes the next. Its number is `settings` in the log line. With nothing chosen
everything is as the environment says.

| Preset | |
|---|---|
| Fast | a new place is a quick sketch (below), a change is one call; "add detail" still sets the others to work |
| Balanced | the settings of the environment as they are |
| Quality | up to six things modelled in detail (`IMAGINE_CRAFTS`, if that is more), with the tokens for it unless `IMAGINE_TURN_TOKENS` is set |

No preset chooses a model or turns pictures on. `imagine/offered.py` reads OpenRouter's public list of models, when somebody asks for it and
without the key: what each costs, and whether it can do what a turn needs. A chosen model that is no longer offered stays chosen, and
is reported with something to take instead. `IMAGINE_PRICES` goes before the prices of the list.

`imagine/spending.py` adds up what was spent since the server started, and keeps what the provider confirmed, what was worked out from
its tokens, what is estimated and what nobody has a price for apart. The limit covers all of it, over all turns and players. With one set, a request,
the answer itself too, is sent only if the most it could cost still fits beside what is under way. The most is one token for each
byte it reads and everything it may write, which is several times what most requests come to. A model with no known price is not asked, and no
pictures or paid voices are made. It is this server's limit: only one set at OpenRouter holds for the key.

### A game that cannot be played

When everything is written, `imagine/playable.py` looks at the whole game for what can never happen: a rule that waits for
a counter to pass its own `max`, a target or a zone that is not there and that nothing brings, conditions that contradict
each other, a stage nothing leads to. What can be put right one way only is; for the rest the model is asked once
(`repair` in the log line). Each change is tried on a copy of the world first and is sent only if it leaves fewer such
faults and no new one. If one is left, or there was no time or room to ask, the closing words say what does not work, and the
log says so, with the rule's id if it may quote (`IMAGINE_LOG_CONTENT`). Nothing built is taken away, and a place without a way to win is not a fault.

### Where the goal is

One optional field, `at`, says what an objective is about: the id of a thing or of a zone. It is in three places, `hud` beside `objective`, `stage` beside `goal`, and the rule action `objective` beside `text`. (Everywhere else `at` is a position, and `hud.board.at` still is one.) Only a headset that says `goal-v1` is ever sent it; any other gets the words as they were (#262).

- **It is never a reason to refuse.** A list of names gives its first. A position, a number or `player` is dropped, and the wearer is told that the goal is not marked. Without words there is nothing to mark, and it goes silently.
- **It is a name, not a place.** It may be of what is built later in the same turn. The world that plays it looks for it whenever it may have moved: a thing or a zone of that id, something named after it (`coins_1`), or nothing is shown. What a thing is counts only when a rule made it without a name. When the thing goes, the mark goes; the words stay.
- **It belongs to its words.** Another objective has its own mark or none; `hide` and a cleared world take it away; words for a moment (`banner`) leave it. A stage's `goal` brings its mark with it, and a stage without a goal changes neither.
- **A mark on nothing costs nothing.** Whoever wrote it hears of it together with what else has to be put right at the end of the turn, never in a request for it alone. The wearer hears nothing, and nothing is taken out of the game to put it right. A Claude that builds is told in its answer.

`shared/goal-cases.json` has each of these as statements and what is marked after each.

### What a build is held to

Up to eight calls write one place. `imagine/brief.py` reads from the words of the request, with no model call, what each of them
has to keep to: how many of what ("three bells"), what there is to be none of ("no enemies"), and what stands and is to stay ("keep
the old oak"). The director, both passes and a repair are told all of it, in the user's words; a modeller only what is said of
the thing it models, and what there is to be none of. It holds until they say something else about the same thing, or the place is
cleared. What is not plainly said is left alone, and a small edit is told none of it.

What the player prefers in every place comes with the request (`X-Preferences`, `imagine/prefs.py`) and is told to every call,
small edits, questions and characters too. It goes into no session and no world, and of a turn in which they said what they
prefer the session remembers only that they did. The log quotes neither; with `IMAGINE_LOG_CONTENT=on` it may quote a line that a
model wrote and that was dropped, and that can repeat one.

### Only one part of the place

"Redecorate only the market", "tidy up the kitchen", "add lamps, but only in the hall" set a limit (`imagine/area.py`). The part is a room
of the interior, a zone, or the things that have the name, found by what is here and with no model call. One that is not known, or could
be two, changes nothing: they are told what is known. Every writer of the turn is told of the limit, and every statement is held to it
before it stands, whoever wrote it: the director, a pass, or whoever is asked to put the game right. A change to a group that is
in and out of the part is made to those in it. What the whole place shares stays as it is: the sky, the ground, the rooms themselves, how
a thing is made that stands elsewhere too, a counter, a rule that reaches out of it. What was left so is told once at the end, to be
asked for by itself. The limit is of that one request. Without an "only" it takes a room that they name and nothing else asked for;
"make the kitchen bigger", or brighter, is of the building and no such request.

### Which one is meant

"Remove the tower" where there are two is answered with a question before any model is asked (`imagine/which.py`): "Which tower do you
mean: the one 7 m ahead on your left or the one 15 m behind you on the right?" Nothing is changed, so there is nothing to undo. What they
answer is held to the ids of those that were read out, as they stood then; if one has gone, moved or changed since, or two minutes have
passed, or they have spoken of something else, they are asked again. In the turn that follows only the one they chose can go, whatever the
model writes, and an answer that is none takes away neither. It is asked only of one single thing that is to go or to be replaced, by a
name that several have. "The red tower", "the tower on the left", "both towers" and "tower 2" say which, and go on as they came, as does
whatever lives, moves or lies loose: nobody here knows where that is by now.

### What they want to do comes first

Where a request says what they want to do (play a drum kit, pull a lever, a target game), its writers are told to begin with that, and the
dressing is not handed over until it is whole, as long as somebody who may write what is wanting is still at work
(`imagine/usable.py`). Of a place to be in nothing of this is said, and nobody is told to make a game of it. Once all that it takes has
been sent, a headset that sends `ready-v1` is told what that is:
`{"op":"ready","needs":["when:opens","thing:lever"],"text":"You can use the lever already, while the rest is being built."}`. It tells the
player when all of `needs` stands there, and says nothing if some of it never does. Who comes later sets no counter back and counts nothing
twice, and a rule or a counter that is only put right carries `"keep":true`: how far it had got stays. The headset's session log has the
seconds from the asking: `usable`, and for each turn `played` (`first`, `built`, `usable`, `seconds`, and what was `wanting`).

### Whether it is all there

When a build is written, and again with every later request, what they asked for outright is held against what stands
(`imagine/delivered.py`): how many of what, who is to be there, what they want to drive or talk to, what there is to be none of, what
was to stay. There are three answers. It is there when the headset has said so. It is missing when the headset said that it failed, fell
short or never came, or when nothing here could be it by any name: a boat that can only be looked at is none that they can drive. All
else is not known, which is all that an older headset ever leaves. What is missing they are told once, in the last words of the turn in
which that is known. No model is asked, the check that the game can be won (`imagine/playable.py`) is another matter, and nothing is said
of what is a matter of taste. What was there once and went, they took away: it is not missed again. The log has all three with their ids
(`of what they asked for`).

Of what can be put right by adding something they are told how to have it: "add what is missing". Only when they say so (or "yes", straight
after) is one writer asked for that and nothing else (`imagine/rest.py`). What is missing is worked out anew from the place as it is by then,
and every statement is held to it: as many more as are missing, under new ids, and no change to anything that stands, wherever they have put
it. No pass follows, and with no room left in the turn's allowance nobody is asked. If it does not help they are told why, and that is the
end of it. Putting a game right that cannot be won is done in the turn itself and is another matter.

A build that was stopped, or ran out of time, stays as it is until they say "continue". What they had asked for as a list, "a village, an
orchard and a market", is written one part after another, and from what stood when it was cut short it is known which parts are done
(`imagine/parts.py`): they are told once what is still to come. One writer then goes on with that, in a request with an allowance of its own.
No line of it may touch what stands, build a part that is done, model again what has been modelled, or bring back what they took away. Another
place, a load or a reset leaves nothing to go on with.

### A quick sketch, or more detail

`IMAGINE_DEPTH` is what a request gets by itself and the most any can get. Somebody who asks for "a quick sketch of a harbour" gets one
call that writes the ground, the big pieces and the whole game: no modellers, no dressing, no pictures. A client can ask for the same
beside the words (`X-Quality: sketch`; anything else, or nothing, is what the server does by itself). "Now add detail" then sets the
modellers and the detail pass to work on what stands: `imagine/policy.py` keeps every thing, id, rule and counter where and as it is,
and what was made is made finer in place. "More detail on the castle" is that one thing and no dressing. `imagine/quality.py` reads
this from the words with no model call; it is of that one request, and what is not plainly one of the two is an ordinary request.

### A world too big to show whole

Each call is shown the world as the statements that built it. When that would go over `IMAGINE_PROMPT_LETTERS`,
`imagine/focus.py` shows word for word what bears on the request: what it names and what stands round that, what is held
and near, what was changed lately, what the game is about now, and the rules, doors and counters tied to any of them. The
rest is summed up by kind and place with its ids. The world itself is not touched, so what was summed up in one turn can
be named in the next. The log line says how much each call was shown (`world`) and by how much a prompt that could not
be made to fit went over (`over`); both that and something named that there was no room for are also warnings.

## Local development

Use Python 3.13.16 to match CI:

```sh
cd openrouter-api
python -m venv .venv
# Linux/macOS: source .venv/bin/activate
# PowerShell: .venv\Scripts\Activate.ps1
python -m pip install -r requirements-dev.txt
python -m pytest -q
python -m uvicorn app.main:app --reload
```

Visit `http://127.0.0.1:8000/docs`.

## Runtime rules (new, not production activated)

The event-and-action extension adds validated `rule`/`rule_remove` commands and
authenticated `POST /v1/session/runtime` snapshots. It is negotiated through
`X-Client-Capabilities: runtime-rules-v1`; legacy clients remain scene-only.
See [the integration and acceptance guide](../specs/002-runtime-rules/README.md).
The updated Unity client requires the matching backend extension. Native Unity,
Android and headset acceptance remain a release gate; do not assume this feature
is live merely because the source is present.
