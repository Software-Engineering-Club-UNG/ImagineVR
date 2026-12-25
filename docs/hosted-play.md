# Hosted play

The contract between the three processes of a hosted game, protocol version **1**. One headset plays, a Mac does the rest.

| | Process | Has |
|---|---|---|
| **H** | the app on the Quest | tracking, the picture, the wearer's hands as they see them, their saves and preferences |
| **S** | the service on the Mac (`docs/desktop-service.md`) | pairing, the seat, every deadline, the order of what was accepted, speech, all that asks a provider |
| **W** | the Mac's Unity app | the one world: its clock, physics, rules, creatures, score, who holds what |

H talks to S only, over the local network, always inside TLS. W talks to S only, on the loopback address. H and W never talk to each other: S passes on what this page says it passes on.
What each may never do is in `docs/beta/hosted-simulation.md`; the numbers here are the ones that hold.

The service and the headset transport have been exercised on a Mac. The Mac and Quest lobbies open, pair and close the room. The Mac app runs the world and the Quest app shows it (#280); what the wearer does in it with their hands and feet is separate work under #281. The Quest app, tracking and LAN pairing still need verification on hardware. "Later" marks what an issue still has to add to version 1 before the first build is handed over.

## Names of things

| Name | Form | Made by, and when there is another | Secret | In a trace |
|---|---|---|---|---|
| `host` | SHA-256 of the Mac's certificate (DER), base32 | S, once for an installation. Another one is another Mac | no | **never** |
| `alias` | "ImagineVR K7Q2" | S, once; the user may change it | no | never |
| `instance` | 16 hex | S, every start of the service | no | yes |
| `room` | 16 hex | S, every return to `waiting` | no | yes |
| `device` | 16 hex | S, every pairing | no | **never** |
| `participant` | 16 hex | S, when a device gets the seat; the same until the room ends | no | yes |
| `e`, epoch | 1, 2, 3 … | S, counted through one `instance`: one more at every admission, and at an `enter` that ends a suspension on the same connection | no | yes |
| `g`, generation | 1, 2, 3 … | W, one more whenever the world is replaced (load, reset, history). 1 when a room opens | no | yes |
| `rev`, revision | 0, 1, 2 … | W, one more with every commit; 0 in a new generation | no | yes |
| `i`, instance of a thing | 1 to 2³¹−1 | W; never used twice in a generation | no | yes |
| `a`, action | 1, 2, 3 … | H, counted through one `participant`, over reconnects and generations | no | yes |
| `request` | 16 hex | H, one for each thing said or typed, the same when it is sent again (as today, #272) | no | yes |
| `id` of a save | 16 hex | whoever begins it: H what the wearer wants saved or brought, W one of its own, S the last one. One for each, never used again. Only H knows what it stands for | no | never |
| builder session | 32 hex | as today (`X-Session-Id`). It may change at any time and says nothing about who is here | no | never |
| `trace` | 16 hex | S, with `participant`: the diagnostic session. It lets nobody in | no | yes |
| `code`, `proof` | 6 digits; 16 bytes | S, for one pairing | **yes** | never |
| `secret` | 32 bytes | S, for one `device` | **yes** | never |
| `pass` | 32 bytes | S, for one epoch | **yes** | never |

`base32` is RFC 4648, upper case, without `=`. `secret`, `pass` and `random` are base64url without `=`. Hex is lower case. An epoch belongs to one room, one participant and one connection of one instance, so `e` stands for all of them.

## The room

S keeps it. Every deadline is measured on S's clock, which goes on while the Mac sleeps: `CLOCK_MONOTONIC` on a Mac. (`time.monotonic()` stands still in sleep there, and so does Unity's clock.) At a deadline it is over: 5.000 seconds is too late for a beat, 60.000 for a return.

| `state` | The seat | The world |
|---|---|---|
| `closed` | the door is shut, nothing is advertised | stands |
| `waiting` | free. A remembered device may take it | stands |
| `pairing` | free, and there is a code and a QR to take it with | stands |
| `connected` | taken. The wearer is in the lobby and has not entered | stands |
| `active` | taken | **goes**, as long as W has a lease |
| `suspended` | kept for the same device | stands |
| `recovering` | taken: H is being brought into step | stands |
| `ending` | nobody else's yet | stands |

"Stands" means: no step, no timer, no rule, no creature thinks, nothing is asked of a provider, nothing is watched. That a device is paired, connected or lately active changes nothing about it.

| From | To | Because | Not later than |
|---|---|---|---|
| `closed` | `waiting` | the app opens the room | |
| `waiting` | `pairing` | the app shows the pairing panel | |
| `pairing` | `waiting` | the panel is closed, or nobody came | 30 min |
| `waiting`, `pairing` | `connected` | a device was admitted. The code and the QR are void from then on | |
| `connected` | `active` | `enter`, and H and W are in step | 30 s after `enter`, else it stays `connected` and H gets `no` `too_slow` |
| `connected`, `active`, `recovering` | `suspended` | the connection closed; no fresh beat for **5 s** | at once |
| `active`, `recovering` | `suspended` | a beat says `ready: false`; W is gone; the Mac slept | at once |
| `suspended` | `recovering` | the same device is admitted again, or sends `enter` on the connection it still has | **60 s** after it was suspended |
| `suspended` | `connected` | instead, if the wearer had never entered | the same 60 s |
| `recovering` | `active` | H has what W has (`applied`) | the same 60 s: they are not begun anew |
| `active` | `recovering` | a new generation, or `resync` | 60 s |
| any with the seat taken | `ending` | `leave`; the app ends it; the device is forgotten; the 60 s are over; the service stops; the wearer had entered, and W is gone for 5 s | |
| `ending` | `waiting` | the last save has been handed over, or there is none ("Saves", "The end") | 10 s |

- **Beats.** H sends one a second, whatever else is said or done. It is fresh if its `e` is the current one and its `n` is greater than the last. Any other is ignored and extends nothing. What counts is when S read it. S reads everything that has arrived before it looks at a deadline: when it was late itself, it reads for half a second first. After 5 s of silence S also closes the connection (`silent`); H does the same after 5 s without an answer to its beats, and connects again.
- **Suspended** counts from the loss, and for a silence from the last fresh beat + 5 s, also when S notices later: after ten minutes of sleep the seat is free at once. **The Mac slept** if the clock that goes on in sleep has moved over 2 s further, since S last looked, than the one that stands still in it (`CLOCK_UPTIME_RAW`). Then a room that is `active` is `suspended`. If both have moved on alike S was only busy, and that is nobody's loss.
- **Coming back** is a new admission, or, if the connection held (the headset was taken off, the Mac slept), an `enter` on it. Then `room` `recovering` is the first message of the new epoch, with a new `pass`; the old one is void and `n` begins anew.
- **One seat.** The device that has it and connects again gets the same `participant` and a new epoch, and its old connection is closed with `replaced`; in `active` that is a loss and a return. Any other device is told `occupied`.
- Reset, undo, load, silence of the voice and a new builder session are none of them reasons to leave.
- After `ending` there is a new `room`, no code, no permission to watch, nothing of the wearer's world, and a device that was not remembered is unknown.

Example: last beat at 0 s. `suspended` at 5 s, with 2 s left on a door's timer. Admitted at 35 s, in step at 37 s: `active`, and the door opens at 39 s. Not in step by 65 s: `ending`.

## The lease

W may step the world only while it holds a lease, and S gives one only while the room is `active`.

- W sends `{"k":"renew","n":812,"t":90412}` every **250 ms**; `t` is its own clock in ms. S answers `{"k":"lease","n":812,"t":90412,"at":5512300,"for_ms":1000,"e":7,"g":3,"rev":42}`, or not at all. `rev` is the last commit that S took: W keeps every later one until it reads here, or in `room`, that S has it.
- It holds until `for_ms` after W **sent** that `renew`, on W's clock. So W always thinks it is over before S does. An answer to an older `renew` than the last one answered changes nothing.
- W asks before every fixed step, every start of something and every commit whether it still holds. `room` with any state but `active` ends it at once.
- Unity's clock stands still while the Mac sleeps. If the time of day has moved on by over 1 s more than that clock since the last frame, the lease is over.

When it is over, by a message or by itself:

- **W** begins no further step. A step that is under way is finished, since half a step is no state of the world. What it changed is real, as the lease held when it began. It is put into commits with the next numbers, and these wait in W.
- **S** takes no commit (until `prepare`, below), starts no request to a provider and passes on no action, from the moment the room is not `active`, whatever lease W may still believe in. A commit that comes then is answered `no` `not_now`, and W keeps it. What a provider was asked before goes on, and the answer waits in W ("When the world stands").
- When the room comes back, W sends the commits it kept, in order and with nothing changed but `e` and `n`, before anything new. So nothing is lost, nothing is done twice, and H never sees a result that was later taken back.
- Time that went by is never made up. The clock of the world is its `tick`, which counts steps really taken, 90 a second at normal speed.

A missing lease never needs a reason: a service that hangs stops the world within a second.

So S must not be late because it is busy. The room, the pairing and both doors have a thread and a loop of their own, apart from the one that builds and transcribes, and W has a port of its own.

## The headset's door

`wss://<address>:<port>/v1/hosted`, a WebSocket (RFC 6455) over TLS 1.2 or later, with ECDHE and AES-GCM or ChaCha20 only. No extensions, no compression, no WebSocket pings: beats do that. The Mac's certificate is its own, P-256, signed by itself, and the only thing about it that H looks at is `host`.
The door listens on one address of the Mac, never on all of them. There is nothing on it without TLS, and besides the WebSocket only this, all with `X-Imagine-Pass: <pass>`:

| Request | |
|---|---|
| `GET /v1/hosted/snapshot/<id>` | a snapshot that was announced |
| `POST /v1/hosted/wish/<participant>/<request>` | what was said or typed: "Saying and building" |
| `POST /v1/hosted/feedback` | a feedback marker or note (`event_id`, optional `marker_id`, `category`, `rating`, `note`, `request_id`, `revision`): durable, idempotent, zero turns or world changes (#308) |
| `POST /v1/hosted/feedback/transcribe` | local-only Whisper dictation for a feedback note (`audio/wav`, never persisted, no cloud fallback, 503 `speech_not_ready` if local STT is unavailable) (#308) |
| `POST /v1/speak` | the voice for a line that a rule speaks, as at a developer's server: `{"text":"…","voice":"warm"}`, answered with `{"audio":"…/v1/audio/<name>"}`, or null where nothing can speak. 409 `not_now` while the room is not `active`; 429 `too_often`; 400 `nothing_said`, 413 `wish_too_long` (over 4 KB), 500 `broke`: the words are there to read |
| `GET /v1/audio/<name>`, `GET /v1/gen/<key>` | a voice or a picture that a statement names. 404: there is none. 202: the picture is still being made, ask again |
| `POST /v1/hosted/save/<participant>/<id>` | a world that the wearer brings: "Saves". What is saved is fetched as a snapshot |

Whatever is long goes by a request of its own, so that nothing on the WebSocket waits behind it. Without the right `pass` everything is a 401 with no body, before anything is read or looked up; a wrong path is a 404. **Of what is sent up, a wish, a world or a line to speak, S reads nothing before it has looked at the `pass`**, and with a 401 it closes the connection: who is still sending may find it broken and never see the 401. H takes both for the same and sends again with the `pass` that it has by then. With the right `pass` S reads all of it, within 30 s, before it says anything, so that a refusal arrives too.

### Why this carrier

- **WebSocket over TLS**, because it goes both ways at once on one connection, uvicorn serves it with one more library, and Unity's own class library has all it takes.
- **Not UnityWebRequest with streamed lines both ways.** It works on the Quest today and stays as the spare, below. A pose would be a request each time: at 150 ms there and back that is 6 a second and not 30.
- **Not UDP** (QUIC, DTLS): neither Unity nor Python brings it, so a native library for two systems would have to be packed and looked after.

What a bad network does then. Everything goes through one TCP connection, so a lost packet holds up what is behind it until it has been sent again.

- **Actions, commits, consent** arrive once and in order, later. Nothing has to be sent again by hand, and nothing is reordered. At 75 ms and 2 %, now and then one waits for one more round trip or two; at 150 ms and 5 % a wait of a second has to be expected.
- **Poses and motion** stop for that long and then jump to the newest: only one of each ever waits to be sent, and a newer one takes its place. What the system has already taken for sending does arrive, and is passed over by its number.
- **Beats** may be held up in the same way. Five in a row have to be late before the room is suspended.

The server pressure exercise uses real loopback connections and simulated peers. Run it from `openrouter-api` with `PYTHONPATH=. uv run --no-project --python 3.13 --with-requirements requirements-dev.txt python tests/hosted_pressure.py`. Use `--profile poor --seed 314` to rerun a profile and `IMAGINE_TEST_SPARE=1` for the spare. Each profile reports the one-way delay and jitter applied in both directions, retry stalls that model TCP loss, and the four-message flight window. It holds the snapshot on its separate HTTP response while beats continue, then runs ordered commits, motion and grip/release through a dense build. The interrupted case cuts the carrier after an accepted release and retries its action ID after rejoining. The report includes queue peaks, synthetic input and confirmation times, reconnect time and convergence. Unity frame timing, real packet loss and consent withdrawal need their own runs (#281, #286, #314).

### What Unity has to be able to do

On a Quest 3S with IL2CPP. Nobody has tried it there: the first whole build is the first trial, which is why the headset goes over to the spare by itself, and why it says which of these failed (`Trouble` in the client, `link` in its trace).

1. `TcpClient` (`NoDelay`), then `SslStream` with a `RemoteCertificateValidationCallback`, `SslProtocols.Tls12`. In the callback `SHA256(certificate.GetRawCertData())` is the `host` that the server printed. When the callback says no, no byte is sent.
2. The upgrade written by hand over that stream, then `WebSocket.CreateFromStream(stream, false, null, Timeout.InfiniteTimeSpan)`. Text and binary, one reader and one writer at the same time, off the main thread.
3. Ten minutes of 30 binary messages a second each way and 64 KB of text now and then: what it costs in garbage and in frame time.
4. How soon a read ends when Wi-Fi goes, the headset is taken off, the server is killed.
5. `HMACSHA256`, `SHA256` and `RandomNumberGenerator`.
6. Finding `_imaginevr._tcp`: address, port and text. The headset asks for it itself, by mDNS from a port of its own, and is answered to that port. So it needs no `NsdManager`, no lock for multicast and no permission but `INTERNET`, and a Mac finds it by the same code. An app that targets Android 17 (API 37) needs a permission for the local network, so the project's target is fixed at 34.
7. The spare: `UnityWebRequest` with a `CertificateHandler` that compares the same hash, for the snapshot too.
8. `UnityWebRequest` with the same handler and a header: 1 MB up, and `GetAudioClip` for a sound.
9. On the Mac: `ClientWebSocket` to `ws://127.0.0.1` with the header `X-App-Token`.

Do **not** use `ClientWebSocket` on the headset: in 6000.3 its `RemoteCertificateValidationCallback` is stored and never handed to TLS. 6000.3 has no TLS 1.3 either. All but 3 and 4 work in the Mono that Unity 6000.3.26 brings, on a Mac: 1, 2, 5, 6 and 8 against the service (`scripts/check.sh hosted`), 7 against a stand-in. IL2CPP is what is not known. What a build might leave out of the class library because only its name is used is kept by `client/Assets/ImagineVR/link.xml`.

### The spare

The same messages, if the WebSocket cannot be had. Nothing else on this page changes. Both ends have it (`imagine/spare.py`, `SpareCarrier` in the client); on a headset nobody has tried it.

- `POST /v1/hosted/line`, body: H's `hello`. The answer is streamed, one message a line; the first line is `{"line":"<64 lower case hex>"}`, then S's `hello`. A binary message is `{"b":"<base64>"}`, and an empty line is nothing.
- `POST /v1/hosted/line/up` with `X-Imagine-Line` and `X-Imagine-Part: 1, 2, 3 …`, body: messages, one a line. One request at a time. If its answer is lost it is sent again under the same number, and taken once.
- What `/up` answers: 204, it is taken or was before; 409, a part before it is missing; 401, there is no such line, or it is over; 400, that is no number; 413, too much: 16 KB before admission and 512 KB after. What is wrong with a message itself is said by the line, with `bye`.
- The name of the line is what lets `/up` in. It is in no log. Before admission a connection for `/up` is one of the few at the door like any other ("Attempts"); after it, it is known as soon as its head is read.
- Unity opens a connection for each request that looks at a certificate (6000.3.26 on a Mac), so by the spare each `/up` costs a handshake, and there are fewer poses. The connection of `/line` is not used again.
- Closing either side closes the connection.

## Messages

Text messages are one JSON object in UTF-8 with `k`, its kind. Two kinds, `pose` and `motion`, are binary. After admission every message has the epoch `e` and a number `n`, and what is about the world has `g`.

- Fields that are not known are passed over, and so are kinds, after admission. Numbers are finite, and whole ones below 2³². At most 8 levels deep, from W 16.
- A message with another `e` than the connection's is dropped unread. One with another `g` than the current is dropped, but for `act`, which is answered `old_world`. `world` and `played` are read whatever their `e` is: W may not know yet who has just come. In `played` and `turn`, `g` only says where `rev` belongs, and they are read whatever it is.
- **Ordered** kinds share one count `n` for each direction, 1, 2, 3 …, begun anew with each epoch. On W's connection it is counted through the connection, and `e` is the epoch of the last `room`, 0 while the seat is free. One that was had already is dropped. If one is missing the carrier is at fault: `bye` `out_of_order`.
- **Latest** kinds count for themselves, and H counts its beats and poses on through every epoch. Only the newest matters: it takes the place of one that still waits, and one that is not newer than the last is dropped.

| Kind | Way | | Fields besides `k`, `e`, `n` |
|---|---|---|---|
| `hello`, `pair`, `pass`, `admitted` | H↔S | before admission | see Pairing. No `e` and no `n` |
| `bye` | S→H, S→W | last | `code`, `message`, and what the code brings. Then the connection is closed |
| `no` | S→H, S→W | ordered | `of` (the `n` that was refused), `code`, `message`. The connection goes on |
| `beat` | H→S | latest | `ready`, `focus`, `t`, `rev` |
| `beat` | S→H | latest | the same `n` and `t`, `at`, `state` |
| `room` | S→H, S→W | ordered | `state`, `why`, `left_ms` (of the 60 s, or null), `g`, `rev`, `tick`; to H `pass`, if the epoch is new; to W also `room`, `participant`, `trace` |
| `enter` | H→S | ordered | `g`, `rev`, `holding` |
| `leave` | H→S | ordered | |
| `remember`, `forget` | H→S | ordered | answered by `remembered`, `forgotten` |
| `pose` | H→S→W | latest | binary |
| `act` | H→S→W | ordered | see Actions |
| `outcome` | W→S→H | ordered | see Actions |
| `commit` | W→S→H | ordered | see Commits |
| `motion` | W→S→H | latest | binary |
| `want` | H→S | ordered | `g`, `from` |
| `resync` | S→H | ordered | `why` |
| `snapshot` | S→H | ordered | see Snapshot |
| `applied` | H→S | ordered | `g`, `rev` |
| `renew`, `lease` | W↔S | latest | see above |
| `prepare`, `ready`, `world` | S→W, W→S and S→H, W→S→H | ordered | see Coming into step |
| `wish` | S→W | ordered | `request`, `to`. For this and the next four see Saying and building |
| `played` | W→S | ordered | `request`, `line`, `landed`, `usable`, `over`, `code`, `g`, `rev` |
| `turn`, `told` | S→H | ordered | how it is with a wish, and a line of the answer |
| `ask` | H→S | ordered | `request`, `had` |
| `stop` | H→S→W | ordered | `request`, or null for all |
| `save` | H→S, S→W | ordered | `id`, `g`. For this and the next five see Saves |
| `saving` | W→S, S→H | ordered | `id`, `g`, `rev`, `tick`, `snapshot`, `begun`; to H also `bytes`, `sha256` |
| `saved` | H→S | ordered | `id`, `g`, `rev`, `sha256`, `code` |
| `safe` | S→H, S→W | ordered | `id`, `code`, `message`, `g`, `rev` |
| `load` | S→W | ordered | `id`, `bytes`, `sha256`, `request` |
| `cannot` | W→S | ordered | `id`, `code` |
| `watch` | H→S | ordered | `watch`, `help`, `mischief`, `rover` booleans set by the current wearer only (`watch: false` clears all four; without `rover` that one is off) |
| `watch_state` | S→H, S→W | ordered | `watch`, `help`, `mischief`, `rover`, `version`, `g` for the current seat |
| `effect` | W→S, S→H and W | ordered | a thing to see from the friend at the Mac: see Play along. For this and the next four |
| `effect_no` | S→W | ordered | `id`, `code`, and `wait_ms` when the code is `cooldown` |
| `effect_end` | W→S | ordered | `id`, `why` |
| `effect_over` | S→H and W | ordered | `id`, `why` |
| `dismiss` | H→S | ordered | no fields. All effects are over |
| `rover` | W→S, S→H and W | ordered | a toy car that the friend at the Mac drives: see The rover. For this and the next three |
| `rover_no` | S→W | ordered | `id`, `code` |
| `rover_end` | W→S | ordered | `id`, `why` |
| `rover_over` | S→H and W | ordered | `id`, `why` |
| `keep` | S→H and W | ordered | no fields: write what you hold, see Traces |
| `research` | H→S | ordered | `enabled` boolean, an explicit choice by the current wearer |
| `research_state` | S→H, S→W | ordered | `enabled`, `version` for the current seat |
| `research_delete` | H→S | ordered | no fields. Deletes service research for the current seat only |
| `research_deleted` | S→H | ordered | `ok` boolean. Also sent to the current headset after deletion from the Mac |

`ready` in a beat: the headset is worn and the app is in front. `focus` is false while the system's menu is over it: then nothing the hands do counts, and the room goes on. `t` and `at` are the sender's own clock in ms, from its start: not from when the machine was switched on, which after 50 days is more than 2³².

When several wait, a beat goes first, then what is ordered, then the latest pose or motion.

### Bounds

They belong to version 1; none of them is negotiated.

| | At most | Beyond it |
|---|---|---|
| a message before admission | 4 KB, and 64 of them | `bye` `too_long`, `too_many` |
| a message after it | 64 KB; `pose` 128 bytes; `motion` 16 KB | `bye` `too_long` |
| poses | 30 a second (S and W work with the newest) | the older are dropped |
| `motion` | 30 a second, at least 20 while something moves | the older are dropped |
| commits | one a tick; W gathers for up to 33 ms unless one answers an action | |
| actions | 100 a second, with all else that is ordered | `bye` `too_fast` |
| actions without an outcome | 32 | H does nothing more until one has come. `bye` `too_fast` |
| ordered messages that wait for H | 256, or 1 MB | S throws away the commits, outcomes, `turn` and `told` among them and sends `resync` |
| ordered messages that wait for W, or for S from W | 256 | no lease: the world stands until they are through |
| commits that S keeps to repair a gap | 1024, or 4 MB, of this generation. At most 128, or 512 KB, are sent at once | a snapshot instead |
| outcomes that W keeps | 256 of the participant | `too_old` |
| the words of a wish | a recording of 30 s and 1 100 000 bytes, 4 KB if typed; there within 30 s | 413 `wish_too_long`; the connection is closed |
| wishes that are not over | 8 | 409 `full` |
| wishes of one participant | 20 begun in a minute; 10 000 in all | `too_often`; `full` |
| new voices for the lines of rules | 20 in a minute for one participant | 429 `too_often`. The words are there to read |
| turns of a story | 6 begun in a minute, and 4 s from one to the next | 429 to W, which drops it. Nobody is told |
| a snapshot | 4 MB, 20 000 lines | 413 to W, `no` `too_big` to H, and it does not get in |
| a save | the same | 413 to W, which says `cannot` `too_big` |
| a world that is brought | the same; there within 30 s; one at a time | 413 `too_big`; 408; 409 `not_now` |
| saves that are not over | 4 that H asked for, and one of W's own | `safe` `full` |
| saves that S remembers | the last 64 of the participant | `unknown` |

The queue and commit-history byte limits count UTF-8 payload bytes before numbering or framing. Presence goes ahead of waiting ordered messages, and each replaceable pose or motion keeps one slot. When the headset queue crosses its message or byte limit, `resync` requires a contiguous replay or a snapshot before play resumes. The world keeps action outcomes by ID so a release with a missing acknowledgment can be retried without applying it twice. If the remaining queue is still over the limit, the service closes with `too_fast`.

## The one frame

Metres, seconds, degrees where a field says yaw. Unity's axes: left-handed, y up, z forward; yaw is clockwise seen from above. Rotations are x, y, z, w. The world's frame is the one `Statement.Frame()` turns everything into.

- **The rig** is where the wearer's floor and play space stand in the world, `Rig.transform`: a place and a yaw. **Head and hands** are measured in the rig, as the headset tracks them.
- **H owns the rig on foot.** Walking, climbing and snap turns are done in the headset at once, and W learns of them by the poses. W never answers with a correction of where the wearer is.
- **In or on something**, the rig is measured in *that* thing: `in` is its `i`. W moves the thing, H draws itself on the thing as it draws it, so a delay never makes the wearer slide on their seat. On foot `in` is 0, the world.
- **W moves the wearer** only by the change `player` (a rule's teleport, getting up again, the middle of a new place) or `ride`. H does it at the next frame, with its fade.
- **`jump`** counts every place where the poses do not go on from the one before: a snap turn, recentring, a teleport, getting on or off, tracking that was lost. Nobody interpolates or takes a speed across a change of it. After `player` W has them there at once, and counts no pose with the old `jump`; nor, for a second, one with another that is over 2 m from there: that is a turn they made on the spot before they heard of it.
- **Recentring** by the system moves head and hands in the rig all at once. H either moves the rig against it, so that the wearer stays where they were in the world, or counts `jump`.
- **Here** is the wearer for W only while the newest pose has a tracked head and is not older than 1 s. Else nobody is in the world: nothing is entered or left, and nobody is chased or hurt.
- **Between two poses** W takes the hands from the one to the next in the time that lay between them on H's clock, 0.1 s at most.
- A hand or head that is not tracked has no pose: W takes no target from it, not the last one, not the rig, and not 0,0,0. A tracked player at 0,0,0 is one.

### `pose`, 128 bytes, little-endian

| At | | |
|---|---|---|
| 0 | u8, u8 | 1 (`pose`), 1 (its version) |
| 2 | u16 | bits: 0 head tracked, 1 left, 2 right, 3 `focus`. The rest are 0 |
| 4 | u32 × 5 | `e`, `g`, `n`, `t`, `in` |
| 24 | u16, u16 | `jump`, 0 |
| 28 | f32 × 4 | rig: x, y, z, yaw |
| 44 | f32 × 3, i16 × 4 | head: place, rotation × 32767 |
| 64 | f32 × 3, i16 × 4, i16 × 4 | left hand: place, rotation, and which way the controller points |
| 92 | the same | right hand |
| 120 | u8 × 4 | grip left, right, trigger left, right: 0 to 255 |
| 124 | i8 × 4 | stick left x, y, right x, y: −127 to 127 |

H sends them from admission on. S passes them to W only while the room is `active`, and else looks only whether the head is tracked. Sticks and triggers here are for what goes on by degrees: steering, a stroke of paint. What happens *once* is an action.

### `motion`, 28 bytes and 32 for each thing

| At | | |
|---|---|---|
| 0 | u8, u8, u16 | 2 (`motion`), 1, how many things (up to 511) |
| 4 | u32 × 5 | `e`, `g`, `n`, `tick`, `rev` |
| 24 | u16, u16 | how fast the world goes × 1000 (1000, 300 in slow motion), 0 |
| 28 | u32, f32 × 3, i16 × 4, i16 × 3, u16 | `i`; place; rotation × 32767; speed in cm/s; what it is doing: 0, or for a creature 1 walking, 2 striking, 3 falling, 4 down, 5 out of sight until it comes back |

It holds everything that moves just then and is in nobody's hand. H draws about 100 ms behind the newest, goes on by the speed for up to 100 ms more, then holds. It leaves out things it does not know, and any whose `at` was set by a commit of a later tick. Where something comes to rest is a commit.

While the world goes on and nothing moves, W sends an empty one about 15 times a second: its `tick` is what H's clocks go by (counters that run, the time in a stage, the hour), and its `rev` says that all there was to tell up to there is in the commits up to that one.

`tick` counts steps really taken, each 1/90 s of the world's own time. In slow motion a step takes longer on the wall and is as long for the world.

## Commits

A commit is everything that changed for good in one tick. W numbers them, S takes them only in order, keeps them and passes them on, H plays them only in order.

```json
{"k":"commit","e":7,"n":112,"g":3,"prev":41,"rev":42,"tick":90431,"acts":[13],"changes":[{"c":"set","i":1007,"held":null,"v":[0.2,3.1,4.8]}],"events":[{"act":"sound","name":"release","at":[1.5,1.2,-3]}]}
```

`rev` is `prev` + 1. S takes it if `g` is the current one and `prev` is the last it took, and answers a wrong one with `no` `out_of_order`; the same `rev` again is dropped. H applies all `changes` in one frame. **H runs no rules, no physics that counts and no creature's mind**: what a rule did arrives as changes.

| `c` | Fields | |
|---|---|---|
| `put` | `s`, `by` | a statement of the language as it was accepted, as the ledger keeps it: resolved, with its `_id`, with `seed` always written. `by`: `[request, line]`, or null for a rule's. `speak`, `narrate` and `sculpt` are none: the first two are events, the last is `ground` |
| `ends` | | the wish is at its end: ground and sky that a `clear` took away and nothing replaced go now |
| `made` | `list` of things | what is loose, alive or travels |
| `scenery` | `of`, `asset`, `first`, `list` of `[x,y,z,yaw,size]`; `tint`, `scale`, `motion` of the whole group | what stands still. The first has the `i` `first`, the next one more. H puts each exactly there and looks for no place itself. `y` is above the ground for what stands on it. One that is tilted or stretched has twelve numbers, `[x,y,z,yaw,size,qx,qy,qz,qw,sx,sy,sz]`. `list` may be empty: then only the group looks different. What grows on the ground by itself (`ground.…`) is told of nowhere, and in neither world's state |
| `set` | `i`, and what changed of a thing | for one that stands still only `hp` |
| `gone` | `list` of `i` | |
| `door` | `id`, `open`, `locked` | |
| `joint` | `id`, `holds` | which links still hold, as `Joints.Holds` |
| `press` | `rules` | which of the rules about a `press` would not fire now, and why: `{"gate":"locked","bell":null}`. `locked`: what it needs is not so; `soon`: it has just gone off, and its `cooldown` is not over; `used`: it has gone off as often as it may; `off`: a rule has switched it off, and it is as if it weren't there. Null: it would fire again, or is gone. Only what has changed. Of a rule that was told of nothing H says that it would fire: a baseline without the line says that all would. What is left to chance (`rand`) is open until it is pressed, and counts as one that would fire. A change is told once it has been so for 18 ticks, or at once with something new that is built: a condition near its limit (`dist`, `speed`, `time`) can change many times a second. With this H says what a press would come to before anybody presses (#261); it never says what is missing |
| `ground` | `edits` | as in a save |
| `game` | what changed of `vars` (null: gone), `stage`, `elapsed`, `objective`, `mark`, `goal`, `hp`, `max`, `down`, `checkpoint`, `feet`, `hour` | as in a save's `game`; `hour` is the sky's. What runs by itself (a counter with a `rate`, `elapsed`, `down`, `hour`) is told only when it is not where it would have got to: H counts too |
| `ride` | `i` or null, `seat`, `guns`, `drive`, `flies`, `rails`, `gauge` | what the wearer is in or on, and where in it the rig is. `drive`, `flies`, `rails`: what H says of how to drive it. `gauge`: its dashboard, told again at most twice a second. An older W sends none of these four, and H then shows neither. `guns`: what fires those that it has. `b`: an act for each press, on what drives. `trigger`: W reads it from the poses, on what flies. Null: nothing does |
| `player` | `at`, `yaw` | the wearer is put there |

**A thing**: `i`; `as`: `prop`, `creature`, `mover`; `of`, the id of the statement that made it; `asset`; `at`; `q`; `size` `[x,y,z]`; `v`; `tint` `#RRGGBB`; `flags` (1 given, 2 floating, 4 asleep); `does`, as in `motion`; `held` (null, `l`, `r`); `hp` `[left, most]`; `role`. What is left out is nothing, white, 1 or null. Two balls of one asset and one name differ by `i`, and by nothing else that anybody may rely on.

`events` are what is seen or heard once: the action of a rule as `do` writes it (`sound`, `burst`, `speak`, `banner`, `shake` …) with `at` and its texts filled in, and `{"act":"haptic","hand":"r","strength":0.5,"seconds":0.05}`. They are played with their commit and are not in a snapshot, so nothing is told twice. H makes no sound and no sparks of its own when it plays a change. A `sound` has `volume` and `pitch`; what flies about is `particles` (`from`, `to`, `count`, `speed`, `size`, `life`, `gravity`, `additive`) or `confetti`; and there are `fade`, `hurt` (with the place that it came from) and `note`.

Somebody who speaks is `{"act":"speak","id":"rosa","text":"…","voice":"warm","audio":"…/v1/audio/<name>"}`, `audio` only if the voice was made with the answer. What W itself has to tell the wearer ("no room for the tree") is `{"act":"note","text":"…"}`. With `"news":true` it is news of the world ("3 down"), which H marks and knocks in both hands; an older H shows it as any note. A commit may have events and no changes.

A camera that is used is `{"act":"photo","hand":"r"}`, and nothing else is said of it. **H takes the picture**, of what the camera in that hand sees and without anything that the app puts before the wearer's eyes, and keeps the newest five among its own files. If it holds no camera there any more, there is no photo. W and S take none and write none, and a file's place is in no note, no event and no log, in solo play either: it has the name of whoever owns the computer in it.

A commit has to fit into a message. What does not goes on in the next one, with the same `tick`: a wood is a `put` and as many `scenery` as it takes.

### A gap

H has 41 and gets 43. It keeps 43 (up to 64 of them) and sends `{"k":"want","g":3,"from":42}` once. S sends 42 again, as a new message with the old `rev`, and everything after it that H may lack; H applies 42, 43, and drops what it has. If S has 42 no more it sends `resync`; H asks for that itself, with `"from":0`, if 42 has not come within 2 s. Until the gap is closed H sends no action but `release`.

### Coming into step

The one way for entering, for coming back, after `resync` and for a new world:

1. H sends `enter` with the `g` and `rev` it has (0, 0 for nothing, or if it wants a snapshot) and `holding`: `{"l":null,"r":1007}`, what each hand still squeezes. The first `enter` is the wearer's own choice. The others H sends when the head is tracked again.
2. S looks: the connection is the current one, the last beat is fresh and `ready`, a pose with a tracked head came in the last second, W is there. Else `no` with `not_ready`, `not_tracked` or `world_not_ready`.
3. S sends W `{"k":"prepare","holding":{…},"snapshot":true}`; `snapshot` is false if S has every commit since H's `rev` in this `g`. **This allows commits, and no step.** W sends the commits it kept, then puts down, and never throws, what H does not hold any more (what H says it holds and W knows nothing of, it does not get), and sends `{"k":"ready","g":3,"rev":43,"tick":90431,"snapshot":"<id>"}`, or null for the last.
4. H gets `snapshot`; or the commits it lacks and after them `{"k":"ready","g":3,"rev":43,"tick":90431}`, also when it lacks none. When it has that revision it answers `{"k":"applied","g":3,"rev":43}`.
5. S sends `room` `active` to both. W asks for a lease and goes on at that tick. Then H asks after the actions that never got an outcome: it sends each once more, in order, as it was, with `"again":true`. W answers with the outcome it kept. One that never came it does not do any more: `given_up`, and its number is used.

A new world: W sends `{"k":"world","g":4,"why":"load"}` (`load`, `reset`, `history`), with `g` one more than before, and with `request` if a wish brought it. The room is `recovering`, everything of `g` 3 is void, and H answers with `enter`.

### Snapshot

W puts it to `PUT /control/world/snapshot/<id>`; S says `{"k":"snapshot","id":"…","g":3,"rev":43,"tick":90431,"bytes":81233,"sha256":"…"}` and H fetches it. H builds it aside, holds length and digest against that, and only then puts it in the place of what it shows. If it breaks off or is not whole, H fetches it again, three times at most, and what is shown stays.
W speaks of each right after it is put, by `ready` or `saving`: of those that nobody has spoken of S keeps the last three, and none when the seat is free.

It is NDJSON, all of one tick, in this order:

1. `{"op":"snapshot","v":1,"g":3,"rev":43,"tick":90431,"catalog":"…","language":3,"lines":214}`
2. the statements, as `Ledger.Lines()` writes them, with `seed`;
3. what the statements do not say, as state lines: `{"op":"state","k":"thing","id":…,"src":{…}}` with the statement that made it for each thing or group that is in no line of 2 (a rule's, a stage's); then one each of `game` (the fields of the change, and `spent`, `off` and `fired` of a save, with which H does nothing), `player` with `at` and `yaw` as in the change, where the wearer stands (H goes there if it has not been in this room's world yet, as after its app was closed; or with `put` true, when W has put them there and they have not come: else it stays where it is), `joints` with `holds`, `doors` with `open` and `locked`, `press` with `rules` as in the change, of all that would not fire now (W looks for itself when it loads this, and does nothing with it), `ride` with `i`, `seat` and `guns` when the wearer is riding, and `ground` with `edits`;
4. `{"op":"state","k":"scenery",…}` with the fields of the change for what stands, `{"op":"state","k":"hurt","list":[[i,left,most],…]}` for what of that is hurt, and `{"op":"state","k":"now","list":[…]}` with every thing as in `made`, where it is **now**. Where these and the lines of 3 say something different about a thing, these hold.

Two worlds are the same when they have the same `i`, and for each the same `asset`, `held` and `flags`, `hp` to a thousandth, places within 1 cm, turns within 1°, and the same doors, joints, ground and `game` (`elapsed`, and what else runs by itself, within three ticks of what it is at the same `tick`).

### What the code has, and what it lacks

| There is | Missing |
|---|---|
| `Rules.NextNumber()`: `Prop`, `Creature`, `Mover`, `Placement`, `Hittable` have a number that no other has, and take the one they are given | whoever makes a thing still draws a number for it first, so H has to give it that of W |
| `Statement.Seed`: a scatter, a row or a road without `seed` takes `id.GetHashCode()` and writes it down, so `Ledger.Lines()` has it | only what W has played says it. S is not told a seed that it could not have given itself (`Ledger.ForServer`) |
| `Saves.State.cs`: loose and living things, doors, joints, damage, ground, score, what is put off | things are told apart by their **row** in a line, which moves when one goes. A creature is saved at `Home`, not where it is. No speeds, no `tick`, no hour of a moving sky; `later` and `elapsed` are seconds |
| the flags `Held` and `InLeft` | whose hand: enough for one wearer |
| `World.Outcomes`, `Outcomes.Header` | that is what became of *statements*, for the builder. The outcome of an *action* is something else and is new |
| `Statement.Turn`, `Line`, `Turn.Request` | `by` is made of them |

## Actions

What a wearer does once. H sends it at once, shows its own hand doing it, and waits for the outcome before it believes it.

```json
{"k":"act","e":7,"n":58,"g":3,"a":13,"do":"release","hand":"r","i":1007,"rev":41,"t":5512,"in":0,"at":[1.5,1.2,-3,0,0.707,0,0.707],"jump":4,"thrown":true,"v":[0.2,3.1,4.8],"spin":[0,2,0]}
{"k":"outcome","e":7,"n":113,"g":3,"a":13,"code":"done","rev":42}
```

`at` is the hand in the frame `in` at that moment, since the pose of that moment may never have been sent. `rev` is what H had applied. `v` and `spin` (radians a second) are in the world, and measured by the headset: W sees too few poses for a throw.

| `do` | Besides `hand` | W looks whether |
|---|---|---|
| `grab` | `i`, `how`: `touch`, `point` | it is in nobody's hand and within 0.16 m, or pointed at within 9 m |
| `release` | `i`, `thrown`, `v`, `spin` | that hand holds it. `v` is cut to 30 m/s |
| `use` | `i`, `on` | that hand holds it. `on: false` is the trigger let go |
| `colour` | `i` | that hand holds a brush |
| `press` | `i` | it is pointed at within 3.5 m and a rule is about it. One that is locked, not ready again or used up is `done` as well: it has been pressed. It gives a dull sound instead of a click, and a short pulse in that hand, and nothing else happens. What can be ridden, and has no rule that would fire now, is not pressed: that is for `board` |
| `door` | `id` | it is pointed at within 2 m |
| `board` | `i` | it is within 3.5 m and can be ridden. `i` null: get off |
| `fire` | no hand, `i` | the wearer rides it, and its `guns` are `b`. It shoots the way W has them pointing by the poses |
| `undo`, `redo`, `reset` | no hand | |

For example, a ride with `{"c":"ride","i":1007,"seat":[0,1.5,0],"guns":"b"}` can be fired with `{"k":"act","e":1,"n":7,"g":1,"a":1,"do":"fire","i":1007,"rev":41,"t":5512}`. `shared/hosted-wire.json` has this exchange. `guns:"trigger"` uses the tracked right trigger in the pose. With no `guns` field the ride uses neither firing control.

To the reach W adds 0.25 m for what moved meanwhile. The hand has to be tracked, and `at` within 1 m of where the newest pose has it. Across a new `jump`, W checks the hand against the wearer's feet within 2.5 m. A release can put down what an untracked hand owns. Optional `lost: true` puts it down without a throw or a tool's deliberate-release effect. A use edge may include `amount` from 0 to 1. The headset's `t` spaces distinct trigger pulls, and presses of `fire`, that reach the Mac together. A `fire` before the gun can shoot again, or while it is being loaded, is `done` and does nothing. H plays nothing for it by itself: the shot, its sound and the pulse in the hand come from W.

- **Once.** W does each `a` once, in order, when its turn comes, and looks again at everything at that moment. The outcome is kept. The same `a` with the same content (all but `e`, `n` and `again`), on any connection, gets the same outcome with `"again":true` and does nothing. With another content: `reused`. No longer kept: `too_old`. If one is missing before it: `missing` with `from`, and it is not done.
- `rev` in the outcome is the commit it is in; H gets that commit first. Without a commit `rev` is null. An outcome that comes to S while the world stands is dropped there: H asks after it when it is back.
- **Refused**: H puts the thing back where the last commit has it, says why, and moves neither hand nor head.
- **Tracking or focus lost**: H sends a `release` with `thrown: false` for what the hand holds, and takes the next squeeze only after the grip has been let go of.
- **Connection lost**: H guesses nothing. `holding` in the next `enter` settles it.

| `code` | |
|---|---|
| `done` | |
| `held` | somebody has it already |
| `too_far`, `not_tracked` | |
| `not_yours` | that hand does not hold it |
| `no_such` | it is gone, or is none that this can be done with |
| `locked` | the door is |
| `aloft` | the ride must land before the wearer can get off |
| `old_world` | another generation |
| `not_now` | the room is not `active`. S says so itself, and the number is not used |
| `given_up` | it was asked after, and had never come |
| `reused`, `too_old`, `missing` | above |

Example, from the specification. The wearer grips ball B (1007), which lies beside ball A (1006), at revision 40. `a` 12, `grab`: commit 41, and its outcome is lost with the connection. H is back within the 60 s, has 41, sends 12 again: `done`, `rev` 41, `again`. `a` 13, `release`: 42. The goal fires: 43, with `vars` `score` 1. If 43 comes first, H wants 42 and plays both. The score went up once.

## Saying and building

What the wearer says or types is a **wish**. One wish is one turn of the builder and is paid for once, whatever the network does. (Inside a turn a provider may be asked for several things, as today.) #282, #302.

W goes on asking for turns as it does today: `POST /v1/turn` at the app's door, with all that it knows of the world, and it plays the answer. New is only where the words come from, and who hears what.

```
H ── the words ──────────▶ S  claims them    ── wish ───────────────▶ W  puts it in its queue
                           S ◀─ POST /v1/turn {"wish":true} ───────── W  when its turn has come
                           S  makes out what was said, asks the provider
                           S ── the answer, line by line ───────────▶ W  plays it: commits, as ever
H ◀── turn, told ───────── S ◀─ played: so far, or to the end ─────── W
```

What was said stays with S. H gets it back in words, the provider gets the words, and W gets neither.

### The words

`POST /v1/hosted/wish/<participant>/<request>` at the headset's door, with a body that is all there is to it, and a `Content-Length`.

| Header | |
|---|---|
| `X-Imagine-Pass` | as for everything at this door |
| `Content-Type` | `audio/wav`: as today, 16 kHz, mono, 16 bits, 30 s at most. Or `application/json`: `{"text":"…"}`, of which 600 characters count |
| `X-Talk-To` | the `id` of the character that it was said to, by what H showed when it was said; left out for the builder |
| `X-Preferences` | as today. It goes to the builder, and W never sees it |

| Answer | | H |
|---|---|---|
| 200 | the fields of `turn`, below: how it is with this wish now | |
| 401 | the pass is not that of the current epoch | sends it again with the new one |
| 408 | not all of it came within 30 s. Nothing was kept | sends it again |
| 409 `not_now` | the room is not `active`. Nothing was kept | sends it again when it is |
| 409 `full` | eight are not over yet, those on their way counted | "Wait until something is built, or take one back." |
| 409 `not_empty`, `begun`, `lacks` | only for the workshop, below | shows `message` |
| 409 `reused` | that `request` had other words, or was said to somebody else | a fault of ours |
| 409 `unknown` | the participant in the address is not the one of the pass | never sends that wish again: see "Not known" |
| 400 `nothing_said`, `bad_sound`; 413 `wish_too_long` | nothing was kept | says so |

- **S claims a wish in one step**, when all of the body is there: it looks at the pass and the room once more, writes down `request` with the SHA-256 of type, body and `X-Talk-To`, and tells W. What breaks off before that has never been. The same again gets the state that it is in, however often and by whatever connection it comes, also twice at the same moment.
- So H sends a wish again, a second apart, until it has an answer, for as long as it has the same `participant`. It sends the next one only after that, so that they are in the order in which they were said.
- Whether there is a key, speech or money makes no difference here. That is found out in the turn, and told as its end.

### Words that are shown first (#185)

A headset may have what was said made out and shown before anything is asked or changed. `admitted` has `"can":["check-v1"]` on a Mac that can do this; on an older one the headset shows no switch, and everything is as above.

| Header of the wish | | |
|---|---|---|
| `X-Check: always` | a recording | "Check my words first", which is off as it comes |
| `X-Check: unsure` | a recording | with the switch off: show it only when the recogniser is unsure of it |
| `X-Checked: <request>` | typed words | **Build it**: the words that were shown in the wish `<request>` |

- Such a wish goes as every wish, up to where the words are there: `told` has `transcript`, and then the turn ends as `stopped` with `code` `check` or `unsure`, `asked` 0 and `landed` 0. No provider is asked, and nothing changes in the world, its history or undo. A review does not count it as a wish.
- **Build it** is a new wish with its own `request`: the words as `{"text":"…"}` (they may be put right first), with `X-Talk-To` again if they were for a character, and `X-Checked`. It is sent again until answered, like every wish, so pressed twice is once. **Say it again** and **Never mind** send nothing about the old one.
- S builds what was shown **once**, and only while what it was said to is still there: the same world (`g`), the same epoch (a line that was lost in between voids it) and not more than 600 s later. Else 409 `stale`, and `message` says to say it again. H drops the draft by itself when it sees another world or a new epoch, or after the same time, and says the words of `stale` once.
- H keeps the switch, for every Mac (`check_words` in its own file of what it remembers), and the words nowhere: not in a file, a log or a trace. What waits for a yes is shown one at a time, the oldest first. **Say it again** is also just to talk, once that is sent; a press too short to be sent leaves the draft where it is.
- It costs one of the wishes of a minute, not two.
- **Trying the microphone (#186)** is such a wish as well: H sends what it recorded once with `always` when somebody asks what the Mac heard, shows the transcript and never builds it. It isn't sent again, and H says `stop` when nobody waits for it any more. So words of `always` are not recorded for research, also where that is on; what is built of them is.

**Where the recogniser is unsure.** It gives for each part of what it made out the mean log probability of its words; a wish is unsure when the lowest is under **−0.5** (`stt.UNSURE`). Measured on 2026-12-25 with `base.en` on 160 recordings (16 sayings of the game, two of the Mac's `say` voices each, clean, with noise at 10 and at 0 dB, faint, and cut short at both ends): 47 had a word wrong, and 8 of those were under the line; of the 113 that were right, 2. At −0.3 it would be 16 and 10, at −0.8 2 and 0. So it asks seldom without need, and it **misses most mistakes**: "fifty" heard as "fifteen" is made out as surely as anything (−0.04), and only the switch catches that. The voices are made ones and the noise is even, so what a person in a room gets is not measured.

### The turn

S tells W `{"k":"wish","request":"…","to":"rosa"}`, `to` null for the builder. W puts it into the queue that it has, and asks for it when its turn has come and it holds a lease: `POST /v1/turn` with the headers of today, `X-Request-Id` the `request`, and `{"wish":true}` for a body. S puts the words, the preferences and what both H and W can play in their places.

The Mac supplies the same context as solo play. `shared/hosted-context.json` gives an example of a request made away from the middle of the world.

| Header | What the Mac knows |
|---|---|
| `X-User-Pose` | The last tracked position and facing when W receives the wish, as `x,z,yaw` in world coordinates. `home` is the unbuilt room. |
| `X-User-State` | What the wearer holds and rides at sending, plus the room of the selected pose and the current doors. |
| `X-Play-State` | The counters, stage and player condition at sending. |
| `X-History` | How many changes can be undone and redone. W applies a `history` answer after finishing its wish. The resulting `world` message includes the request so the wishes still waiting can go on. They wait for the first pose from that generation, for at most half a second after the Mac regains its lease. |
| `X-Outcomes` | What landed or changed from earlier numbered requests. After Stop or an answer that W had to filter against locks, W sends this with `X-Continues-Session` on restore so the builder keeps the conversation and learns how much of its answer was played. |
| `X-Session-Expected` | `yes` when the Mac has statements the builder should know. |

For **Build it** and **Tell**, S includes `checked` in `wish`, with the original request ID. W keeps the original place where it heard the words. If the world was replaced, the wearer was repositioned, or their ride changed, W takes the current tracked pose when it asks. A lost pose is omitted. The headset sends poses separately, so at the time a wish reaches W it can use the newest sample it has received. The context is for the turn and stays out of ordinary logs.

- **It has begun when the answer is a 200**, and it begins once. Before that S looks: the wish is of the wearer who is here, it has not begun, it is not over, and the room is `active`. Else a 403 with `not_now` (W asks again when it holds a lease), `begun` or `unknown` (W lets go of it).
- If W closes the answer or loses it before its `done`, S breaks off what is out, as today, and W says how it ended.
- **No wish hangs.** When it is W's move (the wish is the oldest, none is in hand and W has not asked for it; or its answer is over and W has not said `over`), S waits for a word from W about it: `/v1/turn`, `/v1/session/restore` with its `X-Request-Id`, or `played`. After 30 s without one, counted only while the room is `active`, S ends it as `failed`, `broke`, and tells W `stop`. S also says `stop` when W speaks of one as going on that is over, or that S does not know.
- **409**, the builder has forgotten the place: as today. W sends `X-Session-Expected: yes` when it has world statements and starts a new builder session when it replaces that world. A loaded character can speak as soon as that session is restored. W restores it and asks once more, with `X-Request-Attempt: 2`. Nothing had been asked of a provider, and it is the same wish. A second 409 is its end, `lost_place`; so is a 429, `too_often`.
- W gets every line of the answer, so that lines are counted as today. Those that are for the wearer have only their `op`: `transcript`, `think`, `note`, `say`, `error`, `prefs`, `saves`. `ready` comes whole.
- A line with `"private":true` says that the wearer may be telling what they prefer everywhere: from it on W's log has only the kind and the length of each line of this turn, as today of a `Private` one. S puts it on the first line after it knows the words, and on a `prefs` that changes something. W could not know it by itself any more.
- **`played`** is how far W is: `{"k":"played","request":"…","line":23,"landed":9,"usable":false,"over":null,"g":3,"rev":57}`. All of the answer up to `line` has been played, `landed` of its lines have changed the world, the last of them in `rev`; `usable`: all that `ready` names stands. W sends it after each line without words, at the first that lands, when `usable` changes, at the end, and at least every 10 s for the wish whose turn it is, also before it has asked for it; always behind the commits that it speaks of: if those have to wait in W, it waits with them. Every one says all of it, so the last is enough. S takes it in every state of the room.
- `over` is `done` when the last line has been played, `stopped`, or `failed` with a `code`, when W could not go on: `nobody_there` (whom it was said to has gone), `lost_place`, `broke`.
- When W's connection has been away, S says every `wish` that is not over again, and W its last `played` of each that it has.

**What no wearer asked for** costs money too and goes the same way. A story that calls back is `{"event":"…"}` as today, with a `request` that W makes, and H hears of it as of a wish. What is modelled, dressed or put right after the first look belongs to its turn. For the voice of a line that a rule speaks **H** asks, when it hears the line: `POST /v1/speak` at its own door, as today. So nobody pays for what nobody hears, and W never asks for one. The same line in the same voice is made once, also when it is asked for twice at the same moment or again after a `resync`: S has it for five minutes after it was last asked for, and who asks for it again gets the same address, at no cost and against no limit.

`shared/hosted-story.json` gives the story request and its receipt. W gives each event a 16-digit hexadecimal request ID. It can queue one story event while the room is active and it holds a lease; what happens while that one waits or runs is left out. Any wearer wish waiting to run goes first, including one that comes in after the event. An event that is refused with 403, 409 or 429 is dropped: W says nothing of it and restores nothing for it, and S keeps nothing of it. While Claude is the builder an event is refused unless Claude is listening. A story already sent to the service uses the same Stop and Spending as a wearer wish; one that still waits in W is dropped with whatever is stopped.

H knows a story by `"by":"world"`. While it goes on the status line says "The story goes on…", whatever its `state`. When it fails, H says so once in a quiet note of its own ("The story pauses here.") and not with `message`: nobody asked for it, so nobody can say it again. The board stays folded if it was.

`shared/hosted-voice.json` shows the speech event, the payload H posts and an example clip path. H fetches that path from the Mac it joined. If an event already carries `audio`, H fetches it without posting a speech request. `passing` lets a short call play when its clip arrives, independently of queued conversation. When the service has no voice for a line, H keeps its bubble and uses the game's babble. In the Mac app the voices are those of macOS (`docs/desktop-service.md`, "Character voices"), as WAV; with that switched off there are none.

Once a world has said `hello` in this `instance`, nothing but this gets through `/v1/turn` at the app's door, and `/v1/speak` there is shut. Before that it is as `docs/desktop-service.md` says.

### What the wearer hears of it

```json
{"k":"turn","e":7,"n":140,"request":"9f2c…","by":"wearer","state":"building","code":null,"message":null,"told":5,"landed":3,"asked":2,"g":3,"rev":57}
{"k":"told","e":7,"n":141,"request":"9f2c…","i":6,"s":{"op":"say","text":"There's your lighthouse.","audio":"…/v1/audio/<name>"}}
```

| `state` | |
|---|---|
| `heard` | S has the words. It waits for its turn |
| `transcribing` | what was said is being made out |
| `waiting` | the builder is Claude (`docs/desktop-service.md`, "Who builds") and it has not taken the job yet: H says that Claude is being waited for |
| `asking` | the words are there (`told` has them, if they were spoken), and the builder is at work |
| `building` | the first of it has landed |
| `done` | all of it has been played. `landed` may be 0: a question was answered |
| `stopped` | by the wearer, or with `old_world` |
| `failed` | `code` and `message` say why and what to do. What has landed stays |
| `unknown` | only as an answer to `ask`: S has nothing about it |

- While the room is `active` H gets a `turn` whenever `state` changes; `heard` is already the answer to the words. `done`, `stopped` and `failed` are ends: nothing that comes later changes them.
- `by` is `wearer` or `world`. `asked` is how many requests a provider has taken for it, or may have: one that is asked again counts as another, and one that was certainly turned away does not count. **0: it has cost nothing. Else, if it did not end as `done`, H says that it may have cost something.**
- `told` is a line for the wearer, as a statement of the language, counted by `i` for each request: 1, 2, 3 … S lets go of it when W has played up to it, so that nobody hears "There's your lighthouse" before it stands; only `transcript`, what S made out, goes at once. `ready` is told when W says `usable`, without its `text` if nothing more is to be built: the last words say as much. `error` is not among them, nor a `say` with a `kind`, which takes the place of an answer: that is `message`. `prefs` is H's to do, and `saves` too, by what "Saves" says.
- What lands comes as commits and in no other way. Whose it is says `by` in `put`.
- **`{"k":"ask","request":"…","had":4}`**: how is it with that one, and I have been told up to 4. S answers with the later `told`, as they were, 16 at most, and with `turn`, whatever state the room is in. If its `told` is more than H has then, H asks once more. The answer to an upload is no answer to `ask`, though both may be on their way at once: it brings no lines, so H goes on waiting for those. An `i` that is missing in an answer is not kept any more. H asks after each wish of which it has had no end, once the room is `active` again and it has asked after its actions, and when an `i` is missing. What it had already it passes over.
- Of an address in a statement H uses only the end, as today for pictures: `/v1/audio/<name>`, `/v1/gen/<key>`. It asks for that at its own door, with the pass, and for nothing else.

### When the world stands

S asks the room before **every** request to a provider, not only the first of a turn; before one for a voice or a picture as well, and before one that `provider.py` asks again: that is a new request, and it waits like any other. (A network that falls silent is noticed after 5 s: until then game and turn go on.) While the room is not `active`:

- **What has not been asked yet waits**, and costs nothing. It is asked when the room is back.
- **What has been asked goes on**, for the minute that the seat is kept. A part of it is paid for already, and to break it off would lose all of it. Its lines go to W and wait there.
- W plays no line without a lease, and none between `prepare` and `active`.
- **The 70 s of a turn stand still with the world.** S sends W an empty line every 3 s all the while, so W gives an answer up only when nothing has come for 15 s, and by no other limit.
- Back within the minute, W goes on with the next line. H has the commits it lacked before it asks after the words.
- When the seat is free, S breaks everything off, W drops what it has not played, and nothing of it is left: no words, no sound, no answers, no `request`, no conversation with the builder. W finds that out by the `participant` in `room`, which is another than the one it plays for, or none: it closes the answer, plays no further line of any turn, a story's too, and says and restores nothing. If it goes on all the same, S answers its `played` with `stop`.

| The line breaks | What there is | Back within the minute | Later, or S was started anew |
|---|---|---|---|
| before all the words are there | nothing: S throws the piece away | H sends them again | H says that it was not sent, if the last of them never left it. Else not known |
| when S has them, and H does not know | `heard`. The turn does not begin | H sends them again, and is told | not known |
| when W knows, and no provider was asked | it is made out what was said, and the first request waits | it is asked, for the first time | not known |
| when a provider was asked, and nothing has landed | the answer, in W | it is played from its first line on, and the rest is asked | not known. It is broken off |
| when a part has landed | that, in the world; the answer so far, in W | it goes on with the next line | not known. What landed is in the last save (#283) |
| when all is written, and not all played | the same, and nothing more is asked | the same | the same |
| when all has landed, before H has the last word | the end, and the words of the answer | `ask` brings both | the same |

**Not known**: H finds this out by itself, by another `participant` or `instance` than the wish was sent to, or by `unknown`. It says "I don't know what became of that. It may have cost something. Say it again if you still want it." Only what the wearer then says or presses asks again, as a new `request`. Nobody else ever does.

A provider that breaks off is another matter: `provider.py` asks again only what was certainly never begun, inside the same turn.

### Stop, and another world

`{"k":"stop","request":"…"}` stops one; without `request` everything that is in hand or waits, a story's too, as the menu button does today. S takes it whatever state the room is in.

1. S asks nothing more for it, breaks off what is out, and ends the answer to W there. What still comes from a provider is nobody's.
2. It passes `stop` on. W plays no further line, keeps what has landed, says `played` with `over: "stopped"`, and tells the builder what stands (`/v1/session/restore`), as today.
3. H gets `turn` `stopped` with `landed`: "Stopped. What is built stays", or "Nothing was changed".

One that had not begun is over with 1, and H is told at once. If its words are still on their way they are not taken when they come. One that is over stays as it was, and H is told that again.

**A new generation**: `world` from W may have a `request`, the wish that it came of ("undo that"). That one goes on in the new world, and so do those that wait. Without it, all are over: `stopped`, `old_world`. W ends the turn in hand before it changes `g`, and what S still had for it goes nowhere.

### What is kept

In memory and nowhere else, for one participant: every `request` with its hash, state, `g` and `rev`; the words of the last 32 (of each the last 128 lines, or 64 KB); a recording until it has been made out. No receipt outlives its participant.

### Why it did not work

`message` can be shown as it is. Whether it may have cost something says `asked`, and not the `code`.

| `code` | Offer |
|---|---|
| `not_heard`, `not_made_out` | "Hold the button and say it again." No provider was asked |
| `speech_not_ready` | set up speech on the Mac. What is typed works. No provider was asked |
| `no_key`, `key_rejected`, `out_of_credit`, `model_unavailable`, `spending_limit`, `price_unknown` | what to change on the Mac. Until then another wish is no help |
| `busy`, `provider_down`, `no_network`, `too_often` | say it again in a while |
| `refused` | ask for something else |
| `too_slow`, `broke_off`, `broke`, `nobody_there`, `lost_place` | say it again |

Without a key, without speech and at the limit of spending the game goes on: hands, rules, doors, score, undo and redo, also in words, and saving.

### On the headset

Nothing of this has been tried on a Quest. The words and the sounds therefore go by `UnityWebRequest`, as recordings do today, with a `CertificateHandler` that compares `host`, as for the snapshot; and `turn` and `told` are ordinary messages, which the spare carries too. If the handler should fail there: the same request written by hand, `HTTP/1.1` and `Connection: close`, over an `SslStream` as the WebSocket has it. If a sound cannot be loaded, the words are there to read. The system may send a request twice by itself; S takes it once.

### The workshop

A place to practise in before anything is asked of a model (#311): a ball on a stand, a goal, a button that brings the ball back, a light switch, and a button that skips. It is a script of ordinary statements in the service (`imagine/workshop.ndjson`), and it comes the way a wish comes, so order, stopping, a lost line and "once" are as for every wish.

**H asks** by the wish's own request, `Content-Type: application/json`, with exactly `{"workshop":true}` for a body. (A Mac from before this answers 400 `nothing_said`.) W hears `wish` and asks for its turn as ever. **Nothing is asked of any provider**, of speech or of the network: it works with no key, at the spending limit and offline, `asked` is 0, and it costs nothing. A wish of words that fails or is refused is never answered with the workshop.

**It takes nobody's world**, since it begins by clearing the place (also when it is played again: then the goals are 0 again). S says 409:

| `code` | When |
|---|---|
| `not_empty` | something of theirs stands, or a wish of theirs is open or on its way |
| `begun` | a workshop is already open |
| `lacks` | H cannot play it (`play-v1`) |

S knows whose the world is by this. A new world of W's that it has not seen being made is nobody's only at `g` 1, `rev` 0; else it is theirs. A workshop whose answer begins makes it "the workshop". It is theirs from then on once a wish of their own has `landed` anything, or a `world` comes with `why` `load` or `history`; a `reset` makes it nobody's. A question that built nothing changes nothing. A world that became theirs while the workshop waited for its turn is not cleared: the wish ends as `failed`, `not_empty`, and W gets 403 `unknown`.

**How H and W know it**, so that nothing has to be guessed. A field `"workshop":true` is in the `wish` that W gets, in every `turn` of that wish, and in `room` (to both) as long as what stands is only the workshop. Where it is not said, it is not. So:

- H shows a label that cannot be missed from the first `turn` with `workshop`, or a `room` with it, until a `turn` of another wish has `landed` above 0, or a `room` or `world` comes without it.
- While it is so, H makes no save of it under "the last world" and does not move the point to return to. S helps: a save that W begins by itself is answered `safe` `not_now`, no last save is made in `ending`, and `unsaved` is false. What the wearer asks for by `save` is saved as any world is.
- After it, H sends no wish of its own and offers none as made already. It shows the way to a first request of the wearer's own, and what that costs.
- How far they are is in the world's counters, as every game's: `step` is 1 to begin, 2 with the ball taken, 3 with a goal, 4 with the ball brought back, 5 with the light changed, and 6 with it turned back, or when they skip. `goals` counts each time the ball goes in. A missed grab or throw changes neither. Nothing in it is locked until its step.

`shared/workshop-play.json` says how it is played through, and what comes of each thing done: the server plays it by the rules, and Unity by hands and physics.

## Where the goal is

`at` in `hud`, `stage` and the rule action `objective` names the thing or zone that the objective is about (`openrouter-api/README.md`, "Where the goal is"; `shared/goal-cases.json`). The builder is sent it only when both the headset (`caps`) and the Mac's app (`X-Client-Capabilities`) say `goal-v1`.

**What is told is the name and no place.** `game` has `mark` beside `objective`: the name that the objective in view is about, or null. It is in the change, in the snapshot's line and in a save's `game`. Both apps have the same things and zones, so each looks for that name in the world that it shows: the mark goes with a thing as smoothly as the thing does there, no message is spent on it, and a headset that has just joined knows it with everything else. What both look for is one piece of code (`Play/Goal.cs`): the thing of that id, else the zone of that id, else the nearest of what is named after it (`coins_1`, `robot.head`) or, for what a rule made without giving it a name, of what is that (`zombie`). That is narrower than what a rule means by a name: when the key has been taken, the mark does not go over to the cellar's key. What the wearer holds or rides is not marked, nor what is nowhere; the words stay as they are.

How it is shown (`App/GoalMark.cs`): over what is meant, with the metres to it, as long as that is in view, and before whatever hides it; an arrow at that edge of the view when it is not. Neither when they are there. The Mac's live view has the same in its picture, with the metres from the wearer, and the words of the objective under it. An app that doesn't know `mark` shows the words alone.

## Saves

The headset has every save, and nobody else has one. The Mac has the world in memory for as long as the seat is taken: neither S nor W writes anything of it to the Mac's disk, not aside either. What goes between them is a snapshot as above, the same lines by the same door. #283, #284, #300.

```
H ── save ──────────────▶ S ── save ────▶ W  goes on until the world can be taken as it is,
                          S ◀─ saving ─── W  and puts a snapshot down
H ◀── saving ──────────── S
H ── GET the snapshot ──▶ S
H    looks whether it is whole, writes it, reads it again, puts it in its place
H ── saved ─────────────▶ S                  nobody else can say that
H ◀── safe ────────────── S ── safe ────▶ W
```

```json
{"k":"save","e":7,"n":61,"id":"5c1f…","g":3}
{"k":"saving","e":7,"n":140,"id":"5c1f…","g":3,"rev":57,"tick":90431,"snapshot":"08aa…","begun":false,"bytes":81233,"sha256":"…"}
{"k":"saved","e":7,"n":62,"id":"5c1f…","g":3,"rev":57,"sha256":"…","code":null}
{"k":"safe","e":7,"n":141,"id":"5c1f…","code":null,"message":null,"g":3,"rev":57}
```

- **An `id` is one state of the world on its way to one place on the headset.** H writes down for itself which place that is, under what name, and whether something is to be replaced there. S and W get the `id`, never a name, nor that there are other saves. (What the wearer says aloud goes through S as the words of a wish, like all they say.)
- **Only H says that something is safe**, and that is `saved` with `code` null: the file is written out, was read again, has that length and that digest, and is in its place. That all of it was sent says nothing.
- **Who can.** H says so by `hosted-saves-v1` among the `caps` of its `hello`, W by `"saves":true` in its `hello`. Without either of them S begins nothing by itself and waits for nothing in `ending`, and `save` is answered with `safe` `lacks`. All else goes on as before.
- `g` and `rev` in `safe` are the newest that is safe, whatever `id` it speaks of; null as long as there is none. `code` is null when it went as it was meant to go, else why not. S says every `safe` to both. H and W pass over one with an `id` that they do not know, but for `g` and `rev`.

### A save, step by step

1. **It is begun** by H with `save`, when the wearer wants one, while the room is `active`. By W, which goes on with 2 under an `id` of its own. Or by S in `ending`.
2. **W takes the world between two ticks**, with no line of an answer half played. If a wish is in hand it waits for its end, and for 5 s at most: then it takes what stands, with `"begun":true`. While the world stands it waits for nothing. It says all commits up to there that S takes at that moment, puts the snapshot down (`PUT`, as in "Snapshot"), and says `saving`. If it cannot: `cannot` with `too_big` or `broke`.
3. **S** compares `g`, `rev` and `tick` with the first line of what was put down, makes the digest and tells H.
4. **H** fetches it with its `pass`, by the id in `snapshot` and not by the save's own, looks at length and digest, fetches again if it is not whole, three times at most, and writes. Then `saved`, with `g`, `rev` and `sha256` as they were in `saving`. If it does not, `saved` with a `code`: `no_space`, `not_whole`, `cannot_write`, or `old_world` for one that H throws away ("On the headset"). Then its files are as they were.
5. **S** notes it and says `safe`. H lets go of the `id` with that, and with nothing else.

What S does with `saved`, in every state in which somebody has the seat:

| `saved` | S | `safe` says |
|---|---|---|
| for what it has announced, the first time | that save is over. It is the newest from now on if `g` is that of the world there is, `rev` is greater than that of the newest, and it was not `begun` | null |
| the same once more | nothing, also not the time | null |
| for an older `g`, or a `rev` that is not greater than that of the newest | that save is over. The newest stays what it was, with its time, and so does "unsaved" | null, with the newest, which is another |
| with another `g`, `rev` or digest than was announced under this `id` | nothing. The save is as it was | `reused` |
| with a `code` | that save is over, and the newest stays. After it was safe a `code` changes nothing | that `code`; or null |
| with an `id` that this participant never had | nothing | `unknown` |

`code` in `safe`, besides those of H:

| `code` | | H |
|---|---|---|
| `not_now` | the room is not `active` | says `save` again when it is |
| `old_world` | `save` was for another `g`, or another world came before W had put this one down | asks the wearer |
| `full` | four are not over | waits for one |
| `lacks` | the app at the other end cannot | |
| `too_slow` | W put nothing down for 10 s, or had not loaded within 30 s; or H had `saving` for 60 s and said nothing | the wearer may try again, as another `id`. If H has it on its disk after all it says `saved` all the same, and that counts |
| `too_big`, `broke` | W could not put it down | |
| `cannot_load` | W could not make a world of what was brought | "This world can't be opened on the Mac." |
| `reused`, `unknown` | above | a fault of ours; and whoever comes too late |

### When W saves by itself

When something has changed since the newest that is safe, nothing is half done and no wish is in hand: 30 s after the last one it put down at the earliest, as in playing alone. And just before the first line of a wish lands, at once, so that there is a whole world to go back to while it is built. It begins none while any save, whoever's, still waits for its `safe`; and after one of its own that failed none for a minute. After `lacks` it begins none until there is another participant.
S takes it while H is connected and the room is `active` or `suspended`; else W hears `not_now`, and H nothing.

**Something has changed** when there is a commit with `changes` after the newest `rev` that is safe. A `game` with nothing but `elapsed`, `down` and `hour` is a clock that goes on, and none. A new generation is unchanged after `load` (H has it) and `reset` (there is nothing in it), and changed after `history`. H, W and S all go by this, so that both screens say the same.

### On the headset

- **Before it joins**, H puts the wearer's own place away as when the app is left. If that cannot be written H joins nothing, says so and stays where it is. `_auto`, `_last` and all else of playing alone are not touched while it is with a Mac.
- **A save by name** (the wearer asked, so H knows the `id`) goes under a new name, or over an old one after the wearer has said yes to that. Just before it is put in its place H looks whether what is there is still what the wearer said yes to. If not, it goes beside it under a name of its own, and the wearer is told. One that was `begun` never replaces a save: it goes beside, and is called unfinished.
- **Any other** goes into one file for the way back, which has nothing to do with the saves by name. One that was `begun` goes beside that, not over it. One of another `g` than the world there is by the time it would be put in its place is thrown away: `saved` with `old_world`.
- **The point to return to** is a record of which file has the newest: with `instance`, `participant`, `g`, `rev`, digest and the time. It is moved in one step, after the file is in its place, by the rule by which S calls something the newest: this `participant`, this `g`, a greater `rev`, not `begun`. Never by the `safe` for a save, and never back. After a `load` it is the save that was brought, with `rev` 0 and the `g` of its `safe` or of the answer that said `over`: in `connected` H knows no other. It takes the place of one with a smaller `g`.
- A save by name that is written over is first put among its older versions (`worlds/older/`, at most 5 of each and 24 MB of all), which only H knows of. The wearer may open one there as a copy under a new name, which is then brought like any save. The file for the way back has none.
- One file is written after the other, beside the old one, which stays as the one before it. An `id` that is written already is not written again, however often `saving` comes: H says `saved` again.
- H shows "Saved" with the time of that record, never one that S names.

### Bringing a world

The wearer chooses one save. H brings no second one before it knows what became of the first. H reads it as it does when they play alone, so that an old one is mended and a damaged one is found out before anything is sent, and writes it as a snapshot: a first line with `g`, `rev` 0, `tick` as it was saved or 0, `catalog` and `language` of this H, and in `lines` how many come after it; then the statements and the state. `scenery` and `now` come along if it was saved from a hosted game. Not in it: its name, when it was saved, what other saves there are, preferences.

`POST /v1/hosted/save/<participant>/<id>`, in `connected` (before `enter`: that is how to begin in one's own world) or in `active`, with `X-Imagine-Pass`, `Content-Type: application/x-ndjson`, a `Content-Length`, `X-Imagine-Sha256` (64 hex, of the body), and `X-Imagine-Request`, if a wish brought it.

| Answer | | H |
|---|---|---|
| 200 | `{"id","over","code","message","g","rev"}`: S has all of it. `over` false: W is at it, and `safe` will come. Else as `safe` said | |
| 401, 408, 409 `not_now` | as for a wish. Nothing was kept. `not_now` also while another one is on its way | sends it again: with the new pass; at once; when the room is `active` or `connected` |
| 400 `not_whole` | length, digest or `lines` do not fit, or a line cannot be read | reads its file again, and sends it once more |
| 409 `wrong_catalog` | of another catalog or language than the Mac's | a fault of ours: H writes its own |
| 409 `reused` | that `id` had another digest | a fault of ours |
| 409 `unknown`, `lacks`, `world_not_ready`; 413 `too_big` | another participant; W cannot, or is not there; over the bounds | says so |

Then S tells W `load`. W fetches it at its own port, looks at length and digest, reads every line as a save is read (what does not belong into a place is passed over), and looks at all of it, what refers to what included, **before** it takes anything down.

- It can: `{"k":"world","g":4,"why":"load","id":"…","request":null}`, and from there on as for every new world. `request` is what `load` said. S calls `g` 4, `rev` 0 safe, since H has that on its disk, and says `safe` for the `id`. In `connected` that is all H hears; it says `enter` when the wearer does.
- It cannot: `cannot` `cannot_load`. The world that was there has not been touched and goes on; nothing about what is safe has changed.
- W gives new `i`. What was in a hand lies where it was. Delays and `elapsed` go on from what they were; nothing that is done once at a beginning (a stage's `do`, a reward) is done again.
- Saves that S has already announced are of a finished world, and go on to their own places. Those that W has not put down yet are over: `old_world`.

Load, undo and reset leave the seat, `participant` and `a` as they are. What is shown to those who watch, and what is only an event, is in no snapshot, no save and no undo.

### When the line breaks

A save for which H is told of nothing more is **interrupted**, and what was safe before stays so. It begins again from its start under the same `id`.

| The line breaks | Back within the minute | Later, or S was started anew |
|---|---|---|
| before S has `save` | H says it again: S has never heard of it | H says it was not saved. The place is as it was |
| before W has put it down | the same `save` again changes nothing. W goes on with it meanwhile, and `saving` comes when the room is `active` | the same |
| when a part is on the headset | S says `saving` again, and H throws the part away and begins anew | the part goes, at the latest when H is started next. The place is as it was |
| when it is on H's disk, and S does not know | H says `saved` again, writes nothing, and S notes it then | it is safe: H knows that by itself, and its point to return to is this one. It says nothing of it to anybody else |
| before H has `safe` | the same | the same |
| while a world is brought | H sends all of it again. If W has it meanwhile, the answer says `over`, and `room` has the new `g` | the save is where it always was |

- When the room is `active` again, and it has asked after its actions and wishes, **H says again, once, whatever had no end**: each `save` that no `saving` came to, each `saved` that no `safe` came to, each world that it brought. S says each `saving` again that it has no `saved` for.
- To another `participant` or `instance` H says none of it. An `id` belongs to one participant, and a service that was started again knows none.
- When W's connection was away S says each `save` and `load` again that W has not answered, and W does each `id` once.
- If W is gone for good, what it had put down still goes to H while the room is `ending`.

### The end

`ending` waits, with the seat still taken, if H is connected and either a save is on its way to it, or something has changed since the newest that is safe or on its way, and W is there. Then S says one last `save` to W, which waits for no wish. It waits for 10 s at most; for 2 s when the service is `stopping`, so an app that is about to quit says `room/end` first and lets `ending` pass; and not at all when the device was `forgotten`. Nothing else goes on meanwhile: no step, no action, no request to a provider.

- H, on `room` `ending`: shows that it saves, goes on with its beats, fetches and says `saved` as ever. It may close the connection at any time, and that is the end too.
- Another headset is told `occupied`. The same one, by another connection, is told why it is over (`left`, `ended`, `too_late` …), and then it is.
- The `safe` for the last save comes just before `bye`, with the `e` of the game that is over.
- `bye` with `left`, `ended`, `too_late`, `world_gone`, `stopping` or `forgotten` has besides `safe`: `{"g":3,"rev":57}` or null, the newest; `last`: `{"g":3,"rev":60}`, the last commit that S took; and `unsaved`: whether something has changed in between. They are left out if the wearer has never been in the world.
- **H does not depend on that**, since mostly it is away when it is over. It has its point to return to, and the last `rev` that it has shown: "Saved at 14:32. What changed in the 40 seconds after that may be missing." It offers that world to play alone, the wearer's own place as it was, and pairing or connecting again. Never a reset as a way back.
- What comes from a Mac whose room is over is of another `participant`, and nothing in it changes a file, a point to return to or what is shown. A service that was started again has no room, no pass and no world of before, and nobody gets into the old one by it.

**Nothing stays on the Mac.** When the seat is free S lets go of every snapshot, `id` and digest. W finds by the `participant` in `room` that its wearer is gone, also when its connection was away then, lets go of that world with its undo, and makes another, an empty one with another `authority`. S does not rely on that: until W is there with another `authority`, or has said `world` with `why` `reset`, `enter` of anybody else is answered with `no` `world_not_ready`. As nothing was ever written, a start after a crash finds nothing to clear away.

### What the Mac shows of it

`save` in `GET /control/room`:

| `state` | |
|---|---|
| `none` | nothing has changed yet, or nobody is here |
| `pending` | a save of this world is on its way |
| `interrupted` | it was on its way when the headset was lost |
| `unsaved` | something has changed since the newest that is safe |
| `saved` | nothing has |

`g`, `rev`, `ago_ms`: the newest that is safe, and how long ago H said so; null if there is none. `code`: why the last save of this world came to nothing, until one succeeds. `no_space`, `cannot_write` and `not_whole` speak of the **headset**, and the app says so. There is no name in it and no list, and the app has no way to ask for one.

## Pairing

Three ways to the same admission. H tries one at a time; S admits one at a time, and the first that is complete gets the seat, also when two are complete in the same moment.

1. H connects and sends `hello`; S answers with its own or with `bye`. These two and `bye` keep their form in every version to come.

```json
{"k":"hello","v":[1,1],"build":"1.0.0-70f2c0e","catalog":"1.416.1f600467","language":3,"caps":["play-v1","edits-v1","structures-v2"],"label":"M4T9","random":"…32 bytes…"}
{"k":"hello","v":1,"build":"1.0.0-70f2c0e","alias":"ImagineVR K7Q2","random":"…32 bytes…"}
```

2. H sends `pair`: `{"k":"pair","way":"qr","proof":"…"}`, `{"k":"pair","way":"device","device":"…","secret":"…"}` or `{"k":"pair","way":"code"}`, and for the last come the rounds below.
3. S sends `admitted`, and from then on every message has `e` and `n`:

```json
{"k":"admitted","e":7,"instance":"…","room":"…","participant":"…","trace":"…","pass":"…","state":"connected","can":["check-v1"],"device":"…","secret":"…"}
```

`can` is what a headset may ask of this Mac that an older one has not ("Words that are shown first"); one that is not known is passed over. `device` and `secret` are there only after `qr` and `code`. `label` is four of `23456789ABCDEFGHJKMNPQRSTVWXYZ`, made once by the headset's app: S shows "Headset M4T9" on the Mac, and the headset shows the Mac's `alias`, so that both screens name both. That is for the eyes and proves nothing.

**Before `qr` and `device` H has compared the certificate with the `host` it knows, in the TLS handshake, and closed if it is another one.** Only then may the proof or the secret be sent. With `code` it knows no `host` yet: it accepts any certificate, sends nothing but `hello`, `pair` and the rounds, and keeps the `host` only after the last round.

Versions: S takes the highest that both have. `caps` is what `X-Client-Capabilities` says today. `catalog` and `language` have to be equal, and `caps` have to hold `play-v1`, `edits-v1` and `structures-v2`. If not, H is told so before any code is typed: `bye` with `wrong_version`, `wrong_catalog` or `lacks`, `build` of the Mac, and `update`: `headset`, `mac`, or null when two catalogs differ and nobody can tell which is newer. H shows both builds and stays where it is.

### By QR

The text is `IVR1:<address>:<port>:<host>:<proof>`, for example `IVR1:192.168.1.20:53792:GKBVHO…TCSYQ:…26 letters…`. It has 106 characters at most and only those of a QR code's alphanumeric mode: **version 5 at level M**. S makes the pattern, the app draws it black on white with a border of four modules.

H takes a text only if it matches `IVR1:[0-9.]{7,15}:[0-9]{4,5}:[A-Z2-7]{52}:[A-Z2-7]{26}` as a whole and the address is a private or link-local one. Nothing in it is ever opened. The same text seen again in the next frames is one attempt. H connects, compares `host`, shows the `alias` from `hello` for the wearer to confirm, and only then sends `pair`.

### By the list of nearby computers

The Mac shows six digits. The wearer reads them, puts on the headset, chooses the Mac by its `alias`, and types them with the controller. Nobody clicks anything on the Mac.

A code that is only compared lets in whoever's headset is there, and a short code that is sent, or its hash, can be tried out at leisure by a machine in the middle. So this follows Bluetooth's **Passkey Entry**, Core Specification 6.0, Vol 2, Part H. The Mac shows the passkey and the headset enters it; the headset is the side that begins (A).

| There | Here |
|---|---|
| 7.2.3: a random passkey of 6 digits for one pairing, never used again; 20 rounds, one for each bit; each side commits to the bit with a fresh nonce of 128 bits, then they reveal in turn; at the first commitment that is wrong, stop | the same. Bit 0 in round 1. S draws the code evenly from 000000 to 999999 |
| 7.7.1: f1(U, V, X, Z) = the first 16 bytes of HMAC-SHA-256 with the key X over U ‖ V ‖ Z, with 32 bytes for U and V, 16 for X; Z is 0x80 for a bit 0 and 0x81 for a bit 1 | the same |
| 7.2.3: Ca = f1(PKa, PKb, Na, ra), Cb = f1(PKb, PKa, Nb, rb) | Ca = f1(**U**, **V**, Na, r), Cb = f1(**V**, **U**, Nb, r) |
| 7.1: stop if both public keys have the same x | stop if U = V, or if a nonce or a commitment comes back that one sent oneself in these rounds |
| 7.1, 7.3: the keys make a shared secret, and check values prove that both have it | TLS has done that: whoever answers has the key of the certificate in V |

The public keys stand there for the two ends of the connection. Here these are:

- **V** = SHA-256 of the certificate's DER, as each side has it: H what it was shown, S its own (the binding `tls-server-end-point`, RFC 5929). With a machine in the middle these are two different ones.
- **U** = SHA-256( SHA-256(H's `hello`) ‖ SHA-256(S's `hello`) ), each over the bytes of the message as sent. Both have 32 random bytes in them, so it is this connection and no other, and nobody has changed what versions were offered.

That replacement is the only thing here that is not in the specification.

```
H → S  {"k":"pass","i":1,"c":"<Ca, 32 hex>"}
S → H  {"k":"pass","i":1,"c":"<Cb>"}
H → S  {"k":"pass","i":1,"x":"<Na>"}      S: f1(U,V,Na,r) = Ca, or it stops and reveals nothing
S → H  {"k":"pass","i":1,"x":"<Nb>"}      H: f1(V,U,Nb,r) = Cb, or it stops
```

After round 20 S sends `admitted`; H believes it only if its own twenty checks were right. The wearer types the whole code before round 1. In all three ways: if S has closed a connection that waited for the wearer, H opens a new one and says nothing.

For the code `042137`, whose bits 1, 2 and 3 are 1, 0, 0, and

```
U  f7f09ee47b32c34a35569a717dffbe73698246100fcfd86591f23da42865b41e
V  328353bb6dafd637ddff094ef4ad819f74f61f9eec89482cba78e65059b314b1
```

| Round | Na | Ca | Nb | Cb |
|---|---|---|---|---|
| 1 (0x81) | `9b6332920f7435018c0db5a9c7c4b3a7` | `103dc01afe6823e80e6ae5d5a6fe2e14` | `b229031ff6d2a549a452bcd22b0db180` | `7f5447408a71b449d50e6f689695587a` |
| 2 (0x80) | `a3860d63e09ae08b96d90226d2a26e19` | `2e6780d227ca2b70d97bb66a7760c4c3` | `071b7c816af398a54b0164bac83f4b41` | `df0e969dd48fc7c4be46ff45ba84c69f` |

V is the SHA-256 of the 25 bytes `a certificate stands here`, in place of a certificate. U is made of these two, byte for byte:

```
{"k":"hello","v":[1,1],"build":"1.0.0","random":"AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8"}
{"k":"hello","v":1,"build":"1.0.0","random":"ICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj8"}
```

We computed these ourselves, and OpenSSL gives the same. The specification has a sample for inputs of 192 bits, which our f1 gives too; it is in the fixture. (Written down from memory. It should be in Vol 2, Part G, Sample Data, but the text that we could get breaks off before it, so we have no section to cite.)

### Attempts

- A code and a proof hold for **5 minutes**, and one new pair takes their place by itself while the panel is open. A code whose rounds have begun may finish them.
- **A code is used up with the first message of round 1**, whatever comes of it, because each round gives away a bit. Then there is another code on the screen; the proof in the QR stays. A guess is right once in a million.
- **H never begins the rounds twice with the same code**, whatever Mac it is for: it says "That code wasn't right" and wants another. A false Mac gets about two bits out of each try, and after ten tries with one code it would have the code. The real Mac knows nothing of such a try and still shows the old code, so H tells it.
- **`"spent": true`** in `{"k":"pair","way":"code","spent":true}` says so. H sends it when its own check failed or the connection ended in the middle of the rounds: at once, so that the Mac shows another code before the wearer looks. And when the wearer types a code that H has used already. S puts another code in the place of the one it shows, counts a failed attempt, with the waits that belong to that, and answers `wrong_code`. Rounds that another connection has under way go on with the code they began with. Anybody can send this, and anybody can use up a code by beginning round 1: it gives nothing away. The panel has a button "New code" too (`pairing/open` again), which nobody has to press.
- After the 3rd attempt that failed since the panel was opened, S takes no code for 10 s, then 20, 40 … up to 5 minutes. Whoever comes meanwhile gets `wait`, with `wait_ms`, which counts for nothing, also with `spent`. Another code by the button changes nothing about it. **The QR is not affected**, and neither are remembered devices, so nobody can lock the owner out.
- A proof is used up when it is taken. A wrong one uses up nothing, but closes the connection.
- One at a time goes through the rounds: another is told `busy` and tries again after a second. Rounds may take 30 s in all, one message 5 s.
- Before admission S does nothing but this. `hello` has to come within 5 s of the connection, the TLS handshake and all. 8 connections may wait, for 3 minutes, and those whose handshake is not over count too. A ninth closes one without a word: the oldest, not in its rounds, of the address that has the most of them, so that one address cannot shut out another. Time that is over is told as `silent`. S takes at most 50 connections a second, because each handshake costs the thread that the game runs in. A request without the right pass gets 401, and its connection is closed.

### Remembering and forgetting

- By itself nothing is remembered: `device` and `secret` hold until the room ends, for coming back within the 60 s. When the wearer says so, H sends `remember`, S writes the device down and answers `remembered`, and only then does H keep it. If it cannot be written, `no` with `not_saved`: H keeps nothing, and may ask again. A headset that is not remembered and comes when its minute is over is told `too_late`, and later `unknown_device`.
- **H keeps** `host`, `alias`, the last address and port, `device`, `secret`, in the app's own private folder (`Context.getNoBackupFilesDir()`). Not in `Application.persistentDataPath`: on a Quest anyone with a cable can read that. (Of a *development build* the private folder can be read too, with `adb shell run-as`: such a build is for testers who know it.) Not in `imagine.json`, which pairing never touches.
- **S keeps** in `data/hosted/`, a folder with mode 0700: `devices.json` (0600) with `device`, `label`, the day it was paired and last seen, and the **SHA-256** of `secret`: whoever reads it cannot come in with it. At most 16; the one not seen for longest goes. And `host.pem` (0600), the Mac's key and certificate. Whoever reads *that* can pass for this Mac, as with the key of an SSH server. Later: the Keychain. Neither goes into a report or a trace.
- If `host.pem` is gone or damaged, S makes another and empties `devices.json`.
- **Another `host` at a known alias or address**: H closes before it has said anything, tells the wearer, and pairs anew if they want to. It never takes the new one by itself.
- **Forgetting**, on the Mac or by `forget` from H: the record goes first, then the connection gets `bye` `forgotten`, its `pass` is void and the room ends. That holds within a second, also in the middle of a game, and for every later attempt: `unknown_device`.
- To be paired or remembered allows nothing but to take the seat. Watching is asked for each time (#286).

## Being found

While the door is open, S registers `_imaginevr._tcp` in `local.` with the system (`DNSServiceRegister`):

| | |
|---|---|
| name | `alias`. By itself "ImagineVR" and four characters. The user may choose another: letters of any script, digits, spaces and hyphens, 24 at most. **Never the computer's name**, which is mostly its owner's |
| host | `imaginevr-k7q2.local.`, an address record of our own for the one address, made with the first `alias` and kept. The Mac's own `.local` name would tell the computer's name |
| port, text | the door's; `v=1`, the versions it speaks (`v=1-2`) |

Nothing else: no state, no label, no fingerprint. It is shown on the one interface that has the address. If another Mac there has the same name the system makes it "ImagineVR K7Q2 (2)", and that is the `alias` for as long as it holds, in `hello` and on the Mac's screen. If another has the same host name S takes another, and keeps it. Nothing found by this is believed until it has shown its `host`.

S looks every two seconds whether the address is still there. If the interface has another by then, S opens the door on that one, with the same port if it can, registers it, and the QR says so; the room and the seat stay as they were. If it has none S waits for it. A headset that is away finds the new address by the alias and checks `host`.

macOS asks the user once whether ImagineVR may find devices on the local network, in the name of the app, also when the service does it. Listening needs no permission, registering does. The app's `Info.plist` needs `NSLocalNetworkUsageDescription` and `NSBonjourServices` with `_imaginevr._tcp`. If it is refused, `advertised` is `denied` and the QR works all the same. `pairing/open` tries again.

## What the app asks

All behind the app's own door (`docs/desktop-service.md`), on the loopback address, with `X-App-Token`. That door is never opened to the network. These routes take the place of `/control/hosting/open` and `/control/hosting/close`, and `room` the place of `hosting` in the status: contract version 2 of that page, and an app that says 1 gets `wrong_contract`. No client uses the old ones yet, and they are plain HTTP.

| Route | |
|---|---|
| `POST /control/room/open` | `{"address": "192.168.1.20", "port": 0}`, both may be left out: the address of the network that the Mac uses, any port. Answers as `GET /control/room`. 409: `already_open` (with `port`), `port_in_use` (another program has it: offer another), `cannot_listen` (no address of this computer), `no_network` (there is none that a headset could reach), `stopping`. 422 `bad_address`: not a private one, or no port from 1024 to 65535. 127.0.0.1 may be named, for a headset on a cable; that is told to nobody |
| `POST /control/room/close` | ends what goes on and shuts the door. The same answer, also if it was shut |
| `POST /control/room/end` | ends what goes on; the door stays open. The same answer |
| `GET /control/room` | below |
| `POST /control/room/alias` | `{"alias": "…"}`; 422 `bad_alias`. The same answer |
| `POST /control/pairing/open`, `/close` | shows and hides the panel. `open` answers as `GET /control/pairing`, and while it is open it makes a new code and a new proof. 409 `occupied` while the seat is taken, `closed` while the door is shut |
| `GET /control/pairing` | `{"code": "042137", "qr": ["1111111011…", …37 rows], "left_ms": 211000, "asking": ["M4T9"]}`, or 409 `not_pairing`. **Both are secrets**: never in a window's title, a log, an event or a picture for a report |
| `GET /control/devices` | `[{"device", "label", "paired", "seen", "here"}]` |
| `POST /control/devices/forget` | `{"device": "…"}`. Answers as `GET /control/devices`, also if there was no such. 500 `not_saved`: it is forgotten until the next start only, and the user has to know that |
| `POST /control/research/delete` | No body. Revokes research and removes the service's file for the current seat. `{"ok":true}` when that file is absent after the request, `{"ok":false}` when there is no seat or deletion fails |
| `GET /control/feedback`, `POST /control/feedback` | Lists or records feedback markers and optional notes for the current seat (optional `?session_id=`), with zero provider or world changes (#308) |
| `GET /control/export/preview`, `POST /control/export`, `POST /control/export/delete` | Previews, atomically builds (redacted by default) and deletes local diagnostic ZIP archives under `exports/`; returns 507 `no_space` when disk space is insufficient (#309) |

```json
{"state": "suspended", "why": "silent", "left_ms": 41200, "alias": "ImagineVR K7Q2", "address": "192.168.1.20", "port": 53792, "label": "M4T9",
 "addresses": [{"address": "192.168.1.20", "interface": "en0"}], "advertised": "on", "world": true, "trace": "…", "research": {"enabled": false, "version": 2},
 "save": {"state": "unsaved", "g": 3, "rev": 57, "ago_ms": 42000, "code": null}}
```

`advertised`: `off` until the system has said yes, `on`, `denied`, `failed`. `world`: W is there. `why` as in `room`: `silent`, `closed`, `not_ready`, `slept`, `world_lost`, `resync`, `new_world`; and for the last end `left`, `ended`, `forgotten`, `too_late`, `world_gone`, `stopping`. `save`: "What the Mac shows of it".
`room/close` and `room/end` answer at once, and `state` may be `ending` then, for up to 10 s. The door of a room that is being closed shuts after that: ask until it says `closed`. `room/open` is `already_open` until then.

**W** connects to `ws://127.0.0.1:<world>/control/world`, where `world` is the port in the `listening` line, with `X-App-Token` too, and sends `{"k":"hello","authority":"<16 hex>","g":1,"rev":0}`; S answers with `{"k":"hello","instance":"…","g":1,"rev":0}`, the last it has of this `authority` (0, 0 for none), and a `room`. `rev` from W is the last it made. `authority` is made with the world, in memory. One W at a time: another is told `busy`. That port has nothing else but `PUT /control/world/snapshot/<id>`, for the snapshot that W is about to announce: 204, or 413 if it is too big, or 422 if its first line is not that of a snapshot; and `GET /control/world/snapshot/<id>`, for the world that a `load` speaks of: 200, or 404 if nobody waits for that any more.
If W's connection breaks while the wearer is in the world, the room is suspended. The same `authority` with the same `g` within 5 s goes on, if W still has every commit after the `rev` that S has: H is sent `resync`, and W sends them after `prepare`. Anything else is another world, and the room ends. A wearer in the lobby notices nothing of either.

### Pairing screens

On the Mac, **Pair a headset** displays the current invitation, nearby discovery status and any pending headset label. **New code** replaces the invitation. Leaving the pairing screen closes it. A headset must choose **Remember this Mac** to be saved. The Mac can revoke access under **Remembered headsets**.

On Quest, the beta app opens the lobby before creating a standalone world or microphone client; there it listens only while **Try the microphone** is open. The six-digit route uses the controller. The scanner uses Unity's OpenXR marker tracking support, requests spatial data access when scanning starts and reads only decoded QR text. It cancels the pending tracker work on success, back, timeout or suspension. Nearby computers remains available after permission denial. For the native contract, see [OpenXR marker tracking](https://registry.khronos.org/OpenXR/specs/1.1/html/xrspec.html#XR_EXT_spatial_marker_tracking).

### The world in the two apps

The Mac app has a world (`HostWorld`) as long as the service runs and the room is not `closed`. It stands until somebody is in it. When their seat is given up it makes another, with another `authority`, for whoever comes next; also when the service was started again.

On Quest the world takes the lobby's place once it stands (`HostedPlay`), with the terminal in front of the wearer. Holding A sends what is said as a wish; at a desk, so does the text box. A nearby character in view can be addressed by looking at them when sending. A checked draft keeps that recipient and shows **Tell** in place of **Build it**. The left menu button stops all that is asked for, Y folds the terminal, and X opens and closes the lobby's panel, where one can disconnect. While the panel is there, or the room is not `active`, the buttons are the panel's. `told` lines are printed as they come. Reading `audio` aloud remains pending.

Grip shows an item in the hand as soon as it is taken. Release drops it or throws it using the movement of that hand. Pull the trigger to use a held tool or to interact with a door or a switch. The Mac checks reach and ownership and confirms shared effects once. If it refuses a grab, the item returns to its committed position and the headset explains why. The wearer walks, climbs and snap turns locally. Hold the stop control to undo, or use its redo chord. **Start over** in the connection panel asks before clearing the world and its history. Undo, redo and reset bring the headset into a new world generation. Point at a ride with an empty hand and pull the trigger to get on. The Mac drives it from the headset’s controls. On a cart, the right trigger accelerates and the left stick steers. The headset follows the displayed seat and keeps head and hand tracking local. Press the right thumbstick to get off when the vehicle is near the ground.

## Codes

`message` can be shown as it is. "Ends" means that the connection is closed.

| `code` | | Say, and offer |
|---|---|---|
| `wrong_version`, `wrong_catalog`, `lacks` | ends | "Install the matching app and headset build." Both builds |
| `not_pairing` | ends | "Open pairing on the Mac." |
| `wrong_code` | ends | "That code wasn't right. Look at the Mac for a new one." |
| `wrong_proof`, `expired` | ends | "Show a new code on the Mac." For one that was used, replaced or too old |
| `wait` (`wait_ms`), `busy` | ends | wait and try again by itself; offer the QR |
| `unknown_device` | ends | "This Mac doesn't know this headset any more. Pair again." H throws away what it kept |
| `occupied` | ends | "Someone else is playing on this Mac." |
| `forgotten` | ends | the same as `unknown_device` |
| `replaced` | ends | nothing: this headset has a newer connection |
| `left`, `ended`, `world_gone`, `stopping` | ends | the way back to their own place |
| `too_late` | ends | "The Mac waited a minute and closed the room." Pair, or connect again if remembered |
| `silent` | ends | S heard no beat, or before admission not what it waited for: connect again |
| `too_long`, `too_many`, `too_fast`, `out_of_order`, `not_understood` | ends | a fault of ours: connect again, and log it |
| `not_ready`, `not_tracked`, `world_not_ready`, `too_slow`, `too_big`, `not_now`, `not_saved` | goes on | try again when it has changed |
| those of a wish | goes on | "Saying and building" has them |
| those of a save | goes on | "Saves" has them |

What H finds out by itself: another `host` ("This computer's identity has changed. Pair again to continue."), and an address from a QR that does not answer within 5 s ("The code worked. Your headset can't reach this Mac.").

A connection that breaks is opened again by H after 0.5, 1, 2, 2 … s for as long as the seat is kept, with the wearer told "Reconnecting. Your world is paused." and the seconds that are left; H counts them from the last beat that was answered, and S has the last word. After any `bye` H does not try again by itself, but for `wait`, `busy`, `silent` and the faults, once.

## Who might attack, and what stops them

| Somebody on the same Wi-Fi who | |
|---|---|
| listens | TLS from the first byte. What is advertised has nobody's name in it |
| answers in the Mac's place | `host` is known from the QR or from before. With a code, they have to guess each bit before it is revealed, and the wearer sees that it failed. Who first poses as the Mac and then goes to the real one with what they learnt gets in with 1 in 50 000 |
| sits in the middle | the same: they show another certificate, so V differs, and no commitment can be passed on |
| guesses codes | one guess for each code, then longer and longer waits; the panel closes after 30 minutes. About a dozen guesses in that time |
| replays | TLS; `random` in U; codes and proofs for one use; `e`, `n` and `a` |
| pairs their own headset with somebody's Mac | they have to see its screen while the panel is open. Then the label on the screen is not the wearer's, the wearer's is told `occupied`, and the app ends it |
| wants the Mac to work | nothing before admission reaches turns, sound, worlds or files, and the bounds above hold |

What this does **not** stop: somebody on the network can use up every code as it is shown. That keeps the code from working, not the QR. Somebody can also fill the network or cut the Wi-Fi. A program that runs as the same user on the Mac can read `host.pem`. And whoever owns the Mac can see what is played on it: pairing says so.

## Traces

Beside the session log that there is, each of the three writes a trace of its own: one event a line, NDJSON, the fields of `docs/beta/feedback.md`. S and W write to `data/trace/`, H to its folder of logs; the file is `trace-<trace>-<role>-<process>.ndjson`. Old headset logs stay as they are, and `scripts/headset_log.py` goes on reading them.

| Field | |
|---|---|
| `schema_version`, `build_id` | 2, and the build. 1 is what was written before "What is written" (#323); it is still read |
| `session_id` | `trace`. The same on all three, over reconnects, new builder sessions and new worlds; another for another participant |
| `device_role` | `headset`, `host` (W), `service` |
| `process_id`, `sequence` | 16 hex, new with every start of the process (S: `instance`); 1, 2, 3 … in this file, given as the line is written, so that what is missing can be counted. A line that was held back and thrown away never had one; one that was written and lost had. So lines are not in the order of their numbers: inside one process the order is that of `monotonic_ms`, and of `sequence` for two of the same |
| `event_id` | `<trace>-<process_id>-<sequence>`. The same event twice is one |
| `timestamp_utc`, `monotonic_ms` | the time of day, for showing only; and ms with one decimal, for every duration, by **the clock whose time the process sends as `t` or `at`** |
| `epoch`, `world_generation`, `revision`, `action`, `request_id`, `attempt`, `object_id` | where there is one |
| `category`, `event`, `severity`, `details` | `severity` is `warning` for `dropped`, and for what has a `why` or a `code` other than `done`; else `info`. `details` has the fields named here for each event, and no others |

| `event` | By | `details` |
|---|---|---|
| `room` | S | `state`, `why` |
| `link` | H, S | `what`: `open`, `closed`; `code` of the `bye`, or null when it just broke. From H also `websocket` or `spare`, whichever carries it, with why it is the spare |
| `paired` | S | `way`. Whoever is turned away has no game and so no trace |
| `effect` | S | `what`: the kind, when one is taken. One that is refused is written only if W should have known not to ask (`code`: `wrong_scope`, `stale_grant`, `replayed`, `bad_effect`), with `times` when it stands for more than one. No places and no seed |
| `clock` | H, W | `low_ms`, `high_ms`, `to`: the `process_id` of S |
| `input`, `confirmed` | H | `do`, `code`: an action sent, its outcome seen. `times` on a `confirmed` that stands for more than one |
| `acted` | W | `do`, `code`, `times` |
| `committed`, `applied` | W, H | `changes`, `bytes`. `committed` has the `action` too, if it was one |
| `asked` | H | the wearer has said it all, or typed it |
| `transcribed` | S | `seconds`, `outcome`: `heard`, or `not_heard`; why it was not says the `code` of `turn_over` |
| `dispatched`, `first_token` | S | `call`: which request to a provider this is for this wish, 1, 2, 3 …; `who`: `director`, `talk`, `event`, `missing`, `craft`, `detail`, `play`, `repair`, `voice`, `picture` |
| `turn_over` | S | `seconds`, `outcome`: how it ended, `code`, `calls`: how many there were; and what they cost: `requests`, `confirmed`, `calculated`, `estimated`, `unpriced`, `beside` |
| `spent` | S | `requests`, `confirmed`, `calculated`, `estimated`, `unpriced`, `beside`: what a turn cost that was not over when its `turn_over` was written |
| `first_placed`, `first_shown`, `usable` | W, H, H | |
| `saved` | H, S | `what`: `begun`, `durable`, `failed`; with the last two `ms`, how long after `begun`. From S, for which it has begun when H is told of it and is durable when H has said so, also the `code` of why not |
| `sample` | all, once a second | of that second: `frames`; `slow_frames`, those that took longer than one that was not missed (H, which draws 72 a second or more: over 16.7 ms; W, which makes 60: over 25 ms); `poses` and `motions` (how many, never where), `commits`, `acts`; `waiting` in the queue to the other end and `waited_ms`, the longest that one did; `late_ms`, the latest that the process was itself. The service records `headset_queue` and `world_queue` with UTF-8 payload bytes and oldest queued age in ms for ordered, presence and motion traffic. Transport buffers are outside these counts. What a process does not know it leaves out |
| `health` | all, once a minute | the `sample` lines of that minute as one. `seconds`: how many there were; the sums `frames`, `slow_frames`, `poses`, `motions`, `commits`, `acts`; the middle one of `waiting`, `waited_ms`, `late_ms`, and the worst as `waiting_worst`, `waited_ms_worst`, `late_ms_worst`; of `headset_queue` and `world_queue` the worst of each number. From H (of `input`) and W (of `acted`) also `did`: how many of each `do`. From H also `answered_ms` and `answered_ms_worst`: the middle and the worst of the time from an `input` to its `confirmed`, over every one answered in that time |
| `sparing` | all | `lines`: the budget, which is spent. From here on this game's file tells less of what came before trouble |
| `dropped` | all | `count`, `why`: `unknown_event`, `unknown_field`, `bad_value`, `busy` (the disk did not keep up; samples go first), `storage`, `full` |

`code`, `do`, `outcome`, `state`, `way`, `what`, `who` and `why` are codes: 1 to 24 of `a-z 0-9 _`. `to` is 16 hex and all others are numbers. Anything else is left out and counted, also when the other end has sent it. `events` in `shared/hosted-trace.json` is this table.

### What is written (#323)

A line is written only if it helps to say what broke, for whom, how badly, or what came just before. Each writer does this inside itself: whoever writes a trace goes on telling its writer all of the above, and the writer decides. All times are the line's `monotonic_ms`.

**At once:** `room`, `link`, `paired`, `effect`, `asked`, `transcribed`, `turn_over`, `spent`, `first_placed`, `first_shown`, `usable`, `dropped`, and `saved` that is `durable` or `failed`. Besides:

- `input` whose `do` is `undo`, `redo` or `reset`, and the first `input` of a game;
- `dispatched`: the first of each `who` in a wish, each further one of a `who` other than `craft`, `voice` and `picture` (that is asking again), and each that has no request;
- `first_token`: the first of a wish.

**Held,** for 60 s, and written only around trouble: `sample`, `input`, `acted`, `confirmed`, `committed`, `applied`, `saved` that is `begun`, and the rest of `dispatched` and `first_token`.

**Trouble** is one list, that of review:

| errors | slow |
|---|---|
| `turn_over` `failed`; `transcribed` `not_heard` | `turn_over` over 30 s |
| `acted` or `confirmed` with a `code` but `done` | `first_token` over 5 s after its `dispatched` |
| `saved` `failed`; a process that ended without closing (`unclosed`, made by whoever reads) | `first_shown` over 10 s, or `usable` over 30 s, after `asked` |
| `link` `closed` without a `code` | `confirmed` over 250 ms after its `input`; none for 5 s |
| `room` `suspended`, but not for `not_ready` | a save over 2 s, or one that has not ended after 10 s |
| `effect` with a `code`; `dropped` | `sample` with `late_ms` 100, `waited_ms` 250 or `slow_frames` 8, or more |

At trouble, and at a mark, what is held of the last 60 s is written, the oldest first and before the line that was the trouble, and for 15 s from then nothing is held. S also tells the other two, `{"k":"keep"}` (at most once in 5 s), and they do the same from when they hear it: S hears of refused actions and lost lines, and of the marks that are made at the Mac.

**The budget.** Trouble every minute would bring everything out again, so each writer has, for each game, 600 held lines that trouble brings out in full: those from before it and those of its 15 s. One trouble takes a third at most: the newest 150 from before it, and 200 with those after it; what comes beyond that is held as if there had been none, and a trouble line of a held kind is then written once in 10 s for each event, `do` and `code`. Trouble that comes while the 15 s still run is the same trouble: the 15 s begin again, the 200 do not. When a trouble would take more than is left of the 600, the newest that fit are written; when they are spent, or too many are asked for at once, a `sparing` line is written (its `monotonic_ms` is that moment) and the writer is sparing for the rest of the game:

- trouble brings out what is held of the 5 s before it, the newest 20 at most, and nothing after it (the rest stays held);
- that is written at once if the last time something was brought out is a minute old or more; else it is put by, the newest 20, and written when the writer is closed, so that the first trouble and the last are both told;
- the line of a trouble of a held kind (a bad `sample`, a late `confirmed`, an `input` without an answer) is written once in 10 s for each event, `do` and `code`; further ones are put by with the rest.

Lines that are written at once are written as ever.

**Memory.** A writer holds at most 600 lines and 500,000 bytes (each as long as it would be written); the oldest goes first. It remembers at most 256 inputs without an answer, saves without an end and requests, the oldest forgotten.

**When time is looked at.** Before anything a writer is told (a line, a mark, `keep`, a tick, closing) it does what is due at that moment's `monotonic_ms`, in this order: the refusals whose 10 s are over, the inputs without an answer for 5 s, the saves not ended for 10 s, the `health` whose first sample is 60 s old. A writer also gets a tick about once a second, so that a silent game is looked at too. Of two middle values, the lower is the middle.

**The same refusal again.** `acted`, `confirmed` or `effect` with the same `do` or `what` and the same `code` within 10 s of one that was written is counted and not written. When the 10 s are over (or the writer is closed) the last of them is written once, with `times`: how many it stands for.

**`health`.** The samples of a game are added up and written when 60 s have passed since the first of them, and when the writer is closed; its `monotonic_ms` and the rest of the line are those of the last sample. `did` counts every `input` or `acted`, written or not.

**`clock`** is written when the last one written is 60 s old, or its `low_ms` or `high_ms` differ from it by 20 ms or more; and the latest one just before an `asked`, `first_placed`, `first_shown` or `usable` if the last written is over 10 s old.

A calm half hour is at most 500 lines and 200 KB for all three together. The cases that each writer is tested against are `keeping` in `shared/hosted-trace.json`.
`asked` to `usable` have the `request_id`, and S's the `attempt` too: the one that began, and there is only ever one. So they are joined by the request alone, and H and W need not know the `attempt`. They come with the turns (#282), `saved` with the saves (#283). Where H and S both tell of a save, H's lines count: only H knows when it was on its disk. `revision` in `turn_over` is that of the last commit that came of it.

**What a wish cost.** From the turn's own record, numbers only. `requests` is how many a provider took or may have; `confirmed` is what the provider said they cost, `calculated` what follows from its count of tokens and its prices, `estimated` what was worked out because nobody counted, all in US dollars; `unpriced` is how many of the `requests` have no known price. `beside` is how many pictures and voices the turn had made, of which no cost is written (speech is made out on this Mac). A wish for which nothing was asked has all six at 0. Where the turn is still out when the wish ends (it was stopped, or whoever it was for has gone), `turn_over` has none of them, and S writes `spent` when the turn is over. A wish with neither, as in an older trace, cost an unknown sum, not nothing.

**Keeping them.** Writing waits for a thread of its own and never for the game. When S begins a trace it keeps the 19 games before it, or fewer if they have more than 200 MB, and deletes the older ones whole, W's files too. One file ends at 50 MB. H does the same with its own.

**If a process ends without closing.** What a writer holds is gone with the process, and a crash is when it is wanted most. So while a game runs, all that a writer is told is also on its disk, for a minute or two:

- Two files beside its trace, `held-<game>-<role>-<process>-a.ndjson` and `-b`. Every line that the writer is **told** goes to the current one, written or not, as `{"h": n, "line": {…}}`: the line without `sequence` and `event_id`, and `h` counting 1, 2, 3 … through both files. `a` is the first.
- When a line is told and the first line of the current file is 60 s older than it, or the file has reached 1,000,000 bytes, the other file is emptied and is the current one.
- When the writer makes a `health` line, `{"h": n, "summed": true}` is added first: what was told before it is counted.
- What is added reaches the disk within 5 s, and the current file's time of change is made new at least that often, also when there is nothing to add. It is only added to, and no more is done to have it on the disk than handing it to the system.
- A writer that is put away and may never be woken (the headset's app paused) adds `{"h": n, "away": true}`.
- Closed, the writer removes both, after all that it had to write. It removes none but its own: a writer that starts again has another process id, and what an earlier one left stays until its game is removed with the others.

Writing them is never waited for and a failure costs only them. The cases that each writer is tested against are `held` in `shared/hosted-trace.json`.

**Reading them.** Held files whose newest was changed over 30 s ago were left behind: the process ended without closing. Review, the archive and the script then take in every line of them that is not in the trace already (the same event, `monotonic_ms`, `action`, `request_id` and details, `times` and `ms` apart), number them after the process's last, make one `health` of what was told after the last `summed`, and add one line, `unclosed` with the role, at the time of the last line: an error, unless the last thing in the files is `away`. Files that are still being changed are left alone.

**Joining them.** `scripts/hosted_trace.py` does it. Nobody's time of day is believed.

- Inside one process, order and time are `monotonic_ms` (in the old version the order is `sequence`). A duration is only ever taken from one process. A stage that nobody wrote is *unknown*, not 0.
- Between two, order comes from what cannot be otherwise: `input`, `acted`, `committed`, `applied`, `confirmed` have the same `action` or `revision`, and what was sent is before what was received.
- For the clocks, each beat answered is a bound. H sent it at `t`, S read it at `at`, H had the answer at `r`: S's clock less H's is between `at − r` and `at − t`, whichever way was the slower one. H keeps the narrowest that all beats of the last minute allow, wider by 1 ms because all three are rounded and by 0.1 ms for each second of age, and writes it as `clock` every 10 s and when it changes by more than 5 ms. W does the same with `renew` and `lease`.
- What is said about two devices is therefore a range: "the Mac did it 18 ms later, ± 6". It is cut off at 0 where one caused the other. With no `clock` for that process it is unknown.
- `timestamp_utc` less `monotonic_ms` stays the same in one process. Where it moves by over 1 s the clock was set or the device slept, and that is shown.

**Never written in ordinary traces**, by any of the three: sound, words that were said or written, prompts; names of saves and places; where a head or a hand is; everything marked "never" under Names of things; `Ca`, `Cb`, `Na`, `Nb`; addresses, paths, headers; the text of an exception. What has no field above is left out and counted. A trace may be read by whoever helps the tester, and lets nobody in anywhere.

### Research consent (#306)

Research starts off on every seat. The wearer can turn it on from the lobby or during play. The Mac reads the service's `research` state from `/control/room` and can delete the service's records for the current seat. A wearer waits for `research_state` before treating an enrollment as accepted. Older peers can ignore these optional message kinds and continue playing. This choice only controls research recording. Watching, feedback and diagnostic transfer each require their own permission.

`version` begins at zero for a new seat and increases on a grant or revocation. Suspension, a new connection epoch or loss of the seat revokes consent. A world replacement or resync on the same epoch keeps the grant, with recording paused while the room is inactive. The service assigns each turn its grant when it accepts the wish or starts a story turn. On revocation it clears old queued records, and an old turn cannot add research under a newer grant. A file that already contains approved records remains available for deletion or retention. The service scopes deletion to the trace of the seat when it receives the command. It does not take a filename, another seat's trace or a destination from the requester.

The service records bounded typed requests, recognized speech and user-facing `say` and `note` text in `research/research-<trace>.ndjson`. The record includes the grant version and logical request ID for joining to routine traces. It omits preference changes, raw audio, headers and arbitrary structured payloads. Key, invitation and path patterns are redacted before anything enters the writer queue. The diagnostic log of the managed service does not enable the standalone developer server's content logging. Headset recording, cross-device deletion and archive selection are separate verification work.

## Watching and play along (#286 #287 #315)

Every fresh session starts in Host only (`watch: false, help: false, mischief: false, rover: false, version: 0`). Only the paired headset connection (`H`) may send `watch` while `connected`, `recovering`, or `active`. Setting `watch: false` clears `help`, `mischief` and `rover` in one action. Help, Mischief and Rover may be revoked separately while leaving Watch on. What they allow is under "Play along" and "The rover"; the headset shows a switch for each while watching is on. The Mac's `/control/*` door has no route that grants or changes these permissions; `GET /control/room` reports the read-only `watch` object (`watch`, `help`, `mischief`, `rover`, `version`, `g`).

Any revocation, disconnect, identity change, world replacement (`world`), or session end immediately clears `watch`, `help`, `mischief` and `rover`, bumps `version`, drops queued spectator actions/frames, and broadcasts `watch_state` to both `H` and `W`. When `watch` is `true`, the Mac may render its own local copy of the world using a dedicated spectator camera with no collider, trigger, audio listener, player slot, or simulation writes — never a headset video feed, private terminal text, microphone audio, saves, or credentials. A hidden desktop view controls app UI only and does not make a computer controlled by another person a trusted environment.

### Local spectator camera contract

**Through their eyes** uses the existing authoritative wearer transforms. The camera looks from the tracked head with a wide field of view and a level horizon. Its local smoothing settles after a small shake or continuous turn. A change of `jump`, a move by the world, boarding or leaving a ride, and reacquiring tracking start from the new pose. During a pause the camera holds its framing. A lost head leaves the last framing, with the wearer figure hidden until tracking returns.

Follow, Free flight and Tabletop can show the wearer's head, body and tracked hands. Through their eyes hides the head and body and shows the tracked hands in the same world frame as held props, drawn as the wearer’s own headset draws them (`Rig.HandShape`). From above a person is a speck, so Tabletop puts a pin over them that takes the same part of the picture at every distance. Live view reads the game’s labelled counters, the objective and where the goal is from the local world. Watching adds no field, message, render pass on the headset or provider request. The existing `pose` fixture in `shared/hosted-wire.json` is the wire reference for tracked parts, the ride frame and `jump`. World replacement still clears the grant before the Mac can show the new world.

## Play along (#288)

The friend at the Mac sends the wearer something to see (and, of the ducks and the hat, a little to hear, in the headset, by the same seed): a trail of fireflies (leave: `help`), a row of ducks or a silly hat (`mischief`). No model is asked, nothing costs anything, nothing is in a save, a commit, a rule or the score, and everything is over by itself.

**Who decides what.** W knows the place: what is clear ground, where a safe way leads, what may wear a hat, that nothing is put on the wearer, on what they hold, on a control or a panel. It asks only for what is good by that. S holds the leave, the wait and the count. H shows what S says.

```
W ─ effect ─────▶ S ─ effect ──────▶ H and W      or S ─ effect_no ─▶ W
H ─ dismiss ────▶ S ─ effect_over ─▶ H and W
W ─ effect_end ─▶ S ─ effect_over ─▶ H and W
```

W asks:

```json
{"k":"effect","e":7,"n":90,"id":"c41f…","g":3,"v":2,"kind":"fireflies","points":[[0,0.2,1],[1,0.2,3]],"seed":81321,"ms":12000}
```

`e`, `g` and `v` are the epoch, the generation and the `version` of the `watch_state` that W acts on. `id` is 16 hex, new for every click. `seed` is a whole number up to 2³²-1. `ms` is how long it lasts: more than 15 000 is taken for 15 000.

| `kind` | What says where, in the world's frame |
|---|---|
| `fireflies` | `points`, 1 to 16: the way, from near the wearer to the spot. One point alone: there is no safe way, show a light over that spot |
| `ducks` | `points`, 2: from where to where they walk |
| `hat` | `i`, the thing that wears it. It goes where the thing goes |

S says the same to both, without `v` (each message has its own `e` and `n`, as all have), and with `start`: S's clock in ms, the one of `at` in `beat` and `lease`. W starts at once. H, which knows that clock from its beats, may start as far in as it is late.

```json
{"k":"effect","id":"c41f…","g":3,"kind":"fireflies","points":[[0,0.2,1],[1,0.2,3]],"seed":81321,"start":4021500,"ms":12000}
```

H and W draw it from these fields alone, so that both see the same: what moves by chance is by `seed`.

**Refused** (`effect_no`), looked at in this order. Nothing is kept to be tried later.

| `code` | |
|---|---|
| `not_playing` | the room is not `active` |
| `watch_off`, `help_off`, `mischief_off` | no leave for it |
| `wrong_scope` | `e` or `g` is not that of the room |
| `stale_grant` | `v` is not the version of the leave as it is |
| `replayed` | this `id` has been taken already |
| `bad_effect` | a kind that there is none of, or a place that does not fit it |
| `cooldown` | the last one that was taken began less than 5 s ago: `wait_ms` says how long still |
| `too_many` | two are on show already |

**Over** (`effect_over`), by the `why`:

| `why` | |
|---|---|
| `expired` | its time is up. H and W also let go of it by themselves after `ms` |
| `dismissed` | the wearer pressed them all away |
| `revoked` | the leave for it was taken back. Taking back one of the two leaves what the other allows |
| `new_world` | a load, a reset |
| `not_playing` | paused, the line lost, the headset off, leaving, the end |
| `gone`, `held`, `blocked` | said by W in `effect_end`: the thing is not there any more (also after undo or redo), somebody has it in a hand, something is in the way |

H and W let go of everything as soon as `room` says any state but `active`, whether or not `effect_over` has come, and pass over an `effect_over` for an `id` that they do not have. A headset or Mac from before this never sends and never gets any of these, and an older service passes over them.

The cases that both halves are tested against are in `shared/hosted-play-along.json`.

## The rover (#289)

One toy car, 25 cm long, that the friend at the Mac drives about the wearer's feet (leave: `rover`, a switch of its own). The wearer may take it in a hand, look at it, and set it down on a roof. It is there to be laughed about.

**It is no thing of the world.** It has no line in the ledger, in a commit, a save, a checkpoint or the undo; no rule, zone, count or `held` knows of it, and the builder is told nothing of it. It pushes nothing and nobody, and nothing pushes it. A world goes exactly the same with it and without it.

**Who decides what.** S holds the leave, and that there is one at a time. W owns it: where it stands, how it moves, who has it. What the friend presses goes straight to W, which is the same app, and is no message. H shows it, and takes hold of it as of any other thing.

```
W ─ rover ─────▶ S ─ rover ──────▶ H and W      or S ─ rover_no ─▶ W
W ─ motion, act answered by outcome: as for all things
W ─ rover_end ─▶ S ─ rover_over ─▶ H and W
```

W asks to set it down, and S says the same to both without `v`:

```json
{"k":"rover","e":7,"n":93,"id":"77b0…","g":3,"v":4,"at":[1.5,0,2],"yaw":30,"seed":7}
```

`at` is where its wheels stand, `yaw` where it looks, in degrees. `seed` is for what moves by chance. It lasts until something ends it.

**Refused** (`rover_no`), looked at in this order: `not_playing`, `watch_off`, `rover_off`, `wrong_scope`, `stale_grant`, `replayed`, `bad_rover` (`at`, `yaw` or `seed` is none), `too_many` (there is one already).

**Where it is** goes with everything else that moves. While it is out, every `motion` holds it, at rest too, as `i` 2147483647: a number that W gives to no thing, so that a headset from before the rover passes over it. Its place is that of its middle at the height of the ground under its wheels, also while it is held. The 16 bits of what it is doing:

| Bits | |
|---|---|
| 0-1 | whose hand has it: 0 nobody's, 1 the left, 2 the right |
| 2 | its flag waves |
| 3 | its wheels turn though it does not move: the friend steps on it while it is held |
| 4 | it falls or tumbles |
| 5-7 | how often it has been put back with a puff, modulo 8 |
| 8-11 | how often it has honked, modulo 16. H begins to count with the first `motion` it has of it |
| 12-15 | how many acts with it W has taken, modulo 16. H counts those that were answered `done` |

**In a hand.** `grab` and `release` name `i` 2147483647, and are checked as for any other thing: the hand tracked and empty, the reach, `held`, `no_such`. The outcome is `done` with `rev` null, for nothing is committed. From that moment nobody drives it. `motion` is about 100 ms behind an outcome: until the bits 12-15 have come up with the number of acts that were `done`, H goes by the outcome. It takes no other act: a trigger pulled with it in the hand is none. A hand that has it is full for everything else.

Let go of, it falls, is thrown, comes to stand and drives on from there, wherever it can stand. Where it can't (deep water, too steep, over the edge) it is back at its last safe place, with a puff.

**Over** (`rover_over`), by the `why`: `called_back` and `gone` (said by W in `rover_end`), `revoked`, `new_world`, `not_playing`. H and W let go of it as soon as `room` says any state but `active`, as of the effects, and a hand that had it is simply empty. A `release` that comes after it is `done`.

The cases are in `shared/hosted-rover.json`.

## What stays as it is

- **A headset with a developer's server**: `uvicorn imagine.main:app`, `imagine.json`, `X-App-Token`, all of `/v1/`. `main.py` learns nothing of rooms, and nothing here is needed for it.
- **Playing alone**: one world in the headset, its own rules, its own saves. The app decides whether it hosts, joins or plays alone before it makes a player. Joining leaves the wearer's own place where it was.
- **The app's door** for setup, keys, speech and settings.

A headset that is told `wrong_version` goes on playing in all the old ways.

## Libraries

| | For | Why not something else |
|---|---|---|
| `websockets==17.4` (BSD) | uvicorn's WebSocket, `ws="websockets-sansio"` | `wsproto` would do; uvicorn itself prefers this one |
| `cryptography==51.0.1` (Apache/BSD, 4 MB) | makes the certificate, once | Python's `ssl` can use a certificate and not make one |
| `segno==1.6.6` (BSD, no dependencies) | the pattern of the QR | Unity has none either |
| none | being found: `DNSServiceRegister` and `DNSServiceRegisterRecord` in libSystem, by `ctypes` | `zeroconf` is LGPL, which is awkward inside one signed app, and runs a second responder beside the system's |

## Fixtures

Played by `openrouter-api/tests` and by Unity's tests, both from the same files. Times are on a clock that the test moves.

| `shared/` | |
|---|---|
| `hosted-room.json` | what happens at which second, and the state, codes and lease after it: every transition and refusal above, 4.999 and 5.000 s, 59.999 and 60.000 s, old and repeated beats, two devices, sleep, 31 minutes without speech, a step under way as the lease ends |
| `hosted-pairing.json` | f1; the two `hello` and all 80 messages of the 20 rounds byte for byte; for each side a wrong bit in rounds 1 and 20, another certificate, a commitment and a nonce sent back; texts of QR codes, good and bad; version answers. What only S has to know (a code used twice and by two at once, waits, limits) is in the Python tests |
| `hosted-wire.json` | `pose` and `motion` as hex and as fields; messages and what becomes of them: dropped, repeated, late, too long; commits with gaps; the ball example; actions again, reused, too old, missing |
| `hosted-turns.json` | what becomes of a wish. `service`: step by step what H, W, a provider and the line do, and after each what S says to H and to W and how many requests a provider has had: every row of the table of broken lines, stop before, while and after, a new world, a forgotten builder, a story, a wish that hangs. `world`, for W alone: lines, a lease that comes and goes, statuses, and which `played` it sends. `headset`, for H alone: answers and none, `turn` and `told` with gaps and repeats, and what it shows |
| `hosted-play-along.json`, `hosted-rover.json` | what the friend at the Mac asks for, the leave given and taken back, and every way in which it is over |
| `hosted-check.json` | words that are shown first (#185): the headers, the codes and their sentences, how long what was shown can be built. `service`: as in `hosted-turns.json` |
| `hosted-saves.json` | what becomes of a save and of a world that is brought. `service`: step by step what H, W, the app and the line do, and after each what S says to both, what it calls safe and what the Mac shows. `headset`, for H alone: what it is told, what its disk does, and what it says, which files it has and which is the point to return to. `world`, for W alone: when it puts a snapshot down, and what it does with one that is brought |
| `hosted-trace.json` | three traces 90 s apart, one clock set anew, events twice and missing, a reload; and what they join to |
| `hosted-review.json` | one session of three traces, its markers and what was recorded of it, and every figure of its review counted by hand (`docs/desktop-service.md`, "Reviewing a session") |

One `motion` with a ball at (1.5, 0.25, −3), a quarter turn to the right, falling at 1.25 m/s and moving at 2.5 m/s along z, `e` 7, `g` 3, `n` 512, `tick` 90210, `rev` 41:

```
02010100 07000000 03000000 00020000 62600100 29000000 e8030000
ef030000 0000c03f 0000803e 000040c0 0000825a 0000825a 000083ff fa000000
```
