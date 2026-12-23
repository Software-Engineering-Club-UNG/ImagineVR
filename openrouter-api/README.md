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

Development and CI use Python 3.13.16 and local faster-whisper `base.en` on CPU with int8
inference, four CPU threads and a beam of 5 (`IMAGINE_STT_BEAM`), primed with the names of what
is in the speaker's world. No speech provider key or per-transcription charge is required. Audio
stays on the machine running the server; only the resulting text goes to OpenRouter. Whisper
startup failures are explicit, never a hosted fallback.

## Running it

There is no hosted server and nothing deploys this. Run it locally (below) and point Unity at it
with a matching token and catalog. Keep the committed Unity `AppToken` as `dev-token`; never put a
real token in Git or a PR. An application token in a shipped client is a demo access control, not a
substitute for individual-user authentication. Configure provider spending limits.
Sessions are in memory and are lost on restart. Audio is not intentionally persisted. Turn diagnostics include bounded transcript/request
text; headset session logs also include what the user said. Tokens are not logged.

From `openrouter-api`, run `python scripts/smoke.py` with `IMAGINE_URL` and
`IMAGINE_APP_TOKEN` set. It is the acceptance check for the model and the prompt together
(depth of a first build, a city to drive, made things, rules, controls, characters, story
events). It sends the shipping app's capability header (`modern`) and, for a few cases, an
older app's (`legacy`), checks every turn and names the one that failed; live execution incurs
model usage, and it exits 1 if the server has no key. Test a real audio upload
and the Unity/headset path separately; the smoke script tests text turns.

For local development, copy `.env.example` to `.env` and set provider keys.
Without a key every turn answers that no model is connected: there is no offline director.
Production fails startup if the OpenRouter key/client token are missing or local
Whisper cannot load. OpenRouter errors before any output are retried once;
errors after partial output preserve the world already built and finish failed.
Streams with `[DONE]` accept missing/provider-specific finish reasons; `length`,
`error`, `content_filter`, and disconnection before `[DONE]` still fail explicitly.
Provider-error diagnostics include a bounded, credential-redacted message.
Local transcription permits one recording at a time across sessions to avoid CPU
oversubscription; turns within a session also remain serialized. Empty-line
heartbeats keep Unity's connection alive while waiting or transcribing.

`IMAGINE_STT_MODEL` picks the Whisper model (`small.en` is more accurate than `base.en` and roughly
three times slower per spoken turn on CPU).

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
