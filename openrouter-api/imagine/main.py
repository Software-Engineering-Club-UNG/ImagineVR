"""ImagineVR server: the only thing the headset talks to.

Run locally:  uv run uvicorn imagine.main:app --port 8080
"""

from __future__ import annotations

import asyncio
import json
import logging
import threading
from contextlib import asynccontextmanager
from pathlib import Path
from typing import NamedTuple

from fastapi import FastAPI, Header, HTTPException, Request, Response
from fastapi.responses import JSONResponse, StreamingResponse

from . import LANGUAGE_VERSION, assets, budget, config, feedback, gen, guide, proposed, provider, settings, stt, tts, llm, v3, saves
from .catalog import Catalog
from .fix import name_of, pick, text_of
from .language import to_frame
from .playbook import Playbook
from .prompts import Prompts
from .session import SessionStore
from .turn import run_turn, reset_stt_slots

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(name)s %(levelname)s %(message)s")
log = logging.getLogger("imagine")


class Files(NamedTuple):
    """The catalog, the prompts and the worked examples as they were read together. A turn keeps the ones it began with."""
    catalog: Catalog
    prompts: Prompts
    playbook: Playbook


class State:
    files: Files
    seen: tuple | None = None       # the files as they were when last read, whether or not that came to anything
    sessions = SessionStore()


state = State()
_reading = threading.Lock()         # one reads at a time, and whoever waited finds it done


def _paths() -> list[Path]:
    """Every file the set is made of."""
    paths = [config.CATALOG_PATH, config.PROMPT_PATH]
    for folder, ending in ((config.PROMPTS_DIR, ".md"), (config.playbook_path(), ".ndjson")):
        if folder.is_dir():
            paths += sorted(path for path in folder.iterdir() if path.suffix == ending)
    return paths


def _fingerprint() -> tuple:
    """
    Which files there are and which version of each, so that one removed, or replaced by an older one, or
    allowed to be read again, shows as surely as one written now.
    """
    try:
        paths = _paths()
    except OSError as exc:
        return (str(exc),)
    seen = []
    for path in paths:
        try:
            at = path.stat()
            seen.append((str(path), at.st_ino, at.st_size, at.st_mtime_ns, at.st_ctime_ns))
        except OSError:
            seen.append((str(path),))
    return tuple(seen)


def _read() -> Files:
    """The whole set, or an error that names what keeps it from being one."""
    for path in _paths():
        try:
            if not path.read_text(encoding="utf-8").strip() and path.suffix == ".md":
                raise ValueError("it is empty")
        except (OSError, ValueError) as exc:
            raise ValueError(f"{path}: {exc}") from exc
    try:
        catalog = Catalog.load(config.CATALOG_PATH)
        if not catalog.ids("asset"):
            raise ValueError("there are no assets in it")
    except Exception as exc:  # noqa: BLE001 - whatever is wrong with it, it is this file
        raise ValueError(f"{config.CATALOG_PATH}: {exc}") from exc
    prompts = Prompts.load(config.PROMPT_PATH, config.PROMPTS_DIR, catalog)
    if prompts.sections and not prompts.modular:
        raise ValueError(f"{config.PROMPTS_DIR}: there are sections and no core.md")
    return Files(catalog, prompts, Playbook.load(config.playbook_path()))


def load_files(force: bool = False) -> Files:
    """
    The set to use now, read again when any of its files has changed, so none needs a restart. One that
    cannot be read whole is not used at all: the last that could be goes on, and it is said once for each
    state the files are found in. With none to go on with, or when `force`d, it is an error.
    """
    with _reading:
        seen = _fingerprint()
        if not force and seen == state.seen:
            return state.files
        spare = not force and state.seen is not None      # there is a set to go on with
        try:
            files, failure = _read(), None
        except Exception as exc:  # noqa: BLE001
            if not spare:
                raise
            files, failure = state.files, exc
        if spare and _fingerprint() != seen:
            return state.files      # caught halfway through being written: the next to ask looks again
        state.files, state.seen = files, seen
        if failure is not None:
            log.error("the catalog, prompts and examples cannot be read, so those read before stay in use until the files change: %s", failure)
        else:
            log.info(
                "catalog %s loaded: %d assets; prompt sections %s; %d worked examples",
                files.catalog.version, len(files.catalog.ids("asset")), files.prompts.sizes(), len(files.playbook.examples),
            )
        return files


async def current_files() -> Files:
    """As `load_files`, for a request: looking is quick, and reading is done beside the event loop, which goes on serving."""
    if _fingerprint() != state.seen:
        return await asyncio.to_thread(load_files)
    return state.files


@asynccontextmanager
async def lifespan(_app: FastAPI):
    if config.PRODUCTION and (config.OFFLINE or not config.APP_TOKEN or config.APP_TOKEN == "dev-token"):
        raise RuntimeError("Production requires OPENROUTER_API_KEY and a non-development IMAGINE_APP_TOKEN")
    if config.STT != "local":
        raise RuntimeError("Speech-to-text runs locally only; set IMAGINE_STT=local")
    if not config.CATALOG_PATH.exists():
        raise RuntimeError(
            f"Catalog not found at {config.CATALOG_PATH}. Export it from Unity (ImagineVR > Export Catalog) "
            "or set IMAGINE_CATALOG."
        )
    load_files(force=True)
    reset_stt_slots()
    if config.LOG_CONTENT:
        log.warning("IMAGINE_LOG_CONTENT is on: this log quotes what players say and what is written for them")
    if config.OFFLINE:
        log.warning("no OPENROUTER_API_KEY: every turn will answer that no model is connected")
    else:
        log.info("model: %s", config.MODEL)
        for model in budget.unpriced():
            log.warning("IMAGINE_TURN_COST is set and IMAGINE_PRICES has no price for %s: it is asked only for the answer itself, nothing optional", model)
    await asyncio.to_thread(stt.warm_up)
    try:
        yield
    finally:
        if llm._client is not None:
            await llm._client.aclose()
            llm._client = None


app = FastAPI(title="ImagineVR", lifespan=lifespan)


def check_token(token: str | None) -> None:
    if config.APP_TOKEN and token != config.APP_TOKEN:
        raise HTTPException(status_code=401, detail="bad app token")


@app.exception_handler(HTTPException)
async def http_error(_request: Request, exc: HTTPException):
    return JSONResponse(status_code=exc.status_code, content={"message": str(exc.detail)})


@app.get("/v1/health")
async def health():
    chosen = settings.now()
    return {
        "ok": True,
        "language_version": LANGUAGE_VERSION,
        "catalog_version": state.files.catalog.version,
        "model": "offline" if config.OFFLINE else chosen.model,
        "stt": f"local:{config.STT_MODEL}" if config.STT == "local" else config.STT,
        "tts": tts.enabled(),
        "voice": tts.mode(),
        "images": gen.enabled(),
        "depth": chosen.depth,
        "capabilities": [v3.CAPABILITY, v3.GENERATED],
        # from the last answers, whenever they came: looking here asks nobody anything
        "provider": provider.known.tell(chosen.model, not config.OFFLINE),
    }


class Lines(StreamingResponse):
    """
    An answer that closes what writes it, whatever ends it. Whoever hangs up may do that while a line is being handed over, and then
    nobody else would: a provider would go on writing, and be paid for it, until somebody collected the garbage.
    """

    async def __call__(self, scope, receive, send) -> None:
        try:
            await super().__call__(scope, receive, send)
        finally:
            await self.body_iterator.aclose()


@app.post("/v1/turn")
async def turn(
    request: Request,
    x_app_token: str | None = Header(default=None),
    x_session_id: str | None = Header(default=None),
    x_catalog_version: str | None = Header(default=None),
    x_user_pose: str | None = Header(default=None),
    x_user_state: str | None = Header(default=None),
    x_client_capabilities: str | None = Header(default=None),
    x_play_state: str | None = Header(default=None),
    x_talk_to: str | None = Header(default=None),
    x_session_expected: str | None = Header(default=None),
    x_outcomes: str | None = Header(default=None),
    x_preferences: str | None = Header(default=None),
    x_quality: str | None = Header(default=None),
    x_history: str | None = Header(default=None),
    x_request_id: str | None = Header(default=None),
    x_request_attempt: str | None = Header(default=None),
    x_check: str | None = Header(default=None),
):
    check_token(x_app_token)
    if not x_session_id:
        raise HTTPException(status_code=400, detail="missing X-Session-Id")
    files = await current_files()
    if x_catalog_version and x_catalog_version != files.catalog.version:
        log.warning("app catalog %s differs from server catalog %s", x_catalog_version, files.catalog.version)

    content_type = (request.headers.get("content-type") or "").split(";")[0].strip().lower()
    body = bytearray()
    async for chunk in request.stream():
        body.extend(chunk)
        if len(body) > 1_100_000:
            raise HTTPException(status_code=413, detail="request too large")
    body = bytes(body)
    text: str | None = None
    audio: bytes | None = None
    event = ""
    if content_type in ("audio/wav", "audio/x-wav", "audio/wave"):
        seconds = stt.wav_seconds(body)
        if seconds <= 0:
            raise HTTPException(status_code=400, detail="unreadable audio")
        if seconds > config.MAX_AUDIO_SECONDS:
            raise HTTPException(status_code=413, detail="audio longer than 30 seconds")
        audio = body
    elif content_type == "application/json":
        try:
            payload = json.loads(body or b"{}")
        except (json.JSONDecodeError, UnicodeDecodeError) as exc:
            raise HTTPException(status_code=400, detail="body is not JSON") from exc
        text = str(payload.get("text", "")).strip() if isinstance(payload, dict) else ""
        # a world calling the director back: something happened in its story, and it asks what comes next
        event = (text_of(payload.get("event"), 300) or "") if isinstance(payload, dict) else ""
        if not text and not event:
            raise HTTPException(status_code=400, detail="empty request")
    else:
        raise HTTPException(status_code=415, detail="expected audio/wav or application/json")

    asked = budget.traced(x_request_id, x_request_attempt)
    session = state.sessions.find(x_session_id)
    if session is None:
        if x_session_expected:
            # Something stands before the user that this server would answer about as if the world were empty. The headset
            # (one new enough to say so) tells it what does, in /v1/session/restore, and sends the same turn once more.
            log.info("turn for %.8s turned away: its place is not known here (request %s attempt %d)", x_session_id, asked[0] or "-", asked[1])
            raise HTTPException(status_code=409, detail="this server does not know the place you are in: restore it, then ask again")
        session = state.sessions.create(x_session_id)
    if event:
        if not session.allow_event():
            raise HTTPException(status_code=429, detail="the story is being told as fast as it can be")
    elif not session.allow_turn():
        raise HTTPException(status_code=429, detail="too many requests, slow down")

    base_url = config.PUBLIC_URL or str(request.base_url).rstrip("/")

    async def stream():
        statements = run_turn(
            session, files.catalog, files.prompts, text=text, audio=audio, base_url=base_url,
            frame=to_frame(x_user_pose), user_state=" ".join((x_user_state or "").split())[:1800],
            capabilities=(x_client_capabilities or "")[:200],
            play_state=" ".join((x_play_state or "").split())[:900], talk_to=name_of(x_talk_to),
            event=event, playbook=files.playbook, request=asked, outcomes=x_outcomes or "", preferences=x_preferences or "", wanted=x_quality or "", history_kept=x_history or "",
            check=x_check if x_check in ("always", "unsure") else "",
        )
        pending = None
        try:
            while True:
                pending = asyncio.create_task(anext(statements))
                while not pending.done():
                    await asyncio.wait({pending}, timeout=3)
                    if not pending.done():
                        yield "\n"  # Unity ignores empty lines; keeps its eight-second watchdog alive.
                try:
                    stmt = pending.result()
                except StopAsyncIteration:
                    break
                yield json.dumps(stmt, separators=(",", ":"), ensure_ascii=False) + "\n"
        finally:
            if pending is not None and not pending.done():
                pending.cancel()
                await asyncio.gather(pending, return_exceptions=True)
            await statements.aclose()

    return Lines(
        stream(),
        media_type="application/x-ndjson",
        headers={"Cache-Control": "no-cache, no-transform", "X-Accel-Buffering": "no"},
    )


@app.post("/v1/session/reset", status_code=204)
async def reset(x_app_token: str | None = Header(default=None), x_session_id: str | None = Header(default=None)):
    check_token(x_app_token)
    if x_session_id:
        await state.sessions.reset(x_session_id)
    return Response(status_code=204)


@app.post("/v1/session/restore", status_code=204)
async def restore(request: Request, x_app_token: str | None = Header(default=None), x_session_id: str | None = Header(default=None),
                  x_continues_session: str | None = Header(default=None), x_outcomes: str | None = Header(default=None),
                  x_request_id: str | None = Header(default=None)):
    """
    The headset has put up a place by itself, or stopped a turn partway: remember what it says there is as this
    session's world, once any turn in hand is over. `X-Continues-Session` names the conversation this one goes on from.
    """
    check_token(x_app_token)
    if not x_session_id:
        raise HTTPException(status_code=400, detail="missing X-Session-Id")
    body = bytearray()
    async for chunk in request.stream():
        body.extend(chunk)
        if len(body) > saves.MAX_BYTES:
            raise HTTPException(status_code=413, detail="saved place too large")
    session = state.sessions.get(x_session_id)
    async with session.lock:
        saves.restore(session, bytes(body), state.files.catalog, state.sessions.find(x_continues_session), feedback.read(x_outcomes))
    if asked := budget.traced(x_request_id, None)[0]:
        log.info("place restored for request %s", asked)
    return Response(status_code=204)


@app.post("/v1/session/runtime")
async def runtime_from_an_old_app(x_app_token: str | None = Header(default=None)):
    """
    The first version of the app posts its rule state here before every turn and refuses to send
    the turn if this fails. Nothing is done with it now; answering keeps a headset that has not
    been updated yet talking, though it will not understand `make` or `when`. Delete this once
    no old build is in use.
    """
    check_token(x_app_token)
    return {"ok": True}


@app.get("/v1/agent/guide")
async def agent_guide(x_app_token: str | None = Header(default=None), x_client_capabilities: str | None = Header(default=None), if_none_match: str | None = Header(default=None)):
    """
    What can be written for the player whose capabilities those are, or the whole language when none are sent (guide.py).
    Its tag is another as soon as the language, the library or what this server can do is.
    """
    check_token(x_app_token)
    catalog = (await current_files()).catalog
    body, tag = guide.kept(catalog, x_client_capabilities) or await asyncio.get_running_loop().run_in_executor(guide.MAKER, guide.make, catalog, x_client_capabilities)
    headers = {"ETag": tag, "Cache-Control": "private, no-cache", "Vary": "X-Client-Capabilities, X-App-Token"}
    if if_none_match and tag in [each.strip().removeprefix("W/") for each in if_none_match.split(",")]:
        return Response(status_code=304, headers=headers)
    return Response(content=body, media_type="application/json", headers=headers)


@app.get("/v1/agent/assets")
async def agent_assets(q: str = "", category: str = "", limit: str = "", page: str = "", x_app_token: str | None = Header(default=None),
                       x_client_capabilities: str | None = Header(default=None)):
    """What the library has by that name, and what is like it, for the player whose capabilities those are (assets.py)."""
    check_token(x_app_token)
    try:
        return assets.search((await current_files()).catalog, x_client_capabilities, q, category, limit, page)
    except assets.Refused as exc:
        raise HTTPException(status_code=exc.status, detail=str(exc)) from exc


@app.get("/v1/agent/assets/{asset}")
async def agent_asset(asset: str, x_app_token: str | None = Header(default=None), x_client_capabilities: str | None = Header(default=None)):
    """The asset with that id and no other. 404 when that player's library has none, with why."""
    check_token(x_app_token)
    try:
        found = assets.lookup((await current_files()).catalog, x_client_capabilities, asset)
    except assets.Refused as exc:
        raise HTTPException(status_code=exc.status, detail=str(exc)) from exc
    return found if found["exact"] else JSONResponse(status_code=404, content={"message": "no asset has that id", **found})


@app.post("/v1/agent/check")
async def agent_check(request: Request, x_app_token: str | None = Header(default=None), x_client_capabilities: str | None = Header(default=None)):
    """What would become of each line of a script if it were sent to the player whose capabilities those are. Nobody is sent it (proposed.py)."""
    check_token(x_app_token)
    body = bytearray()
    async for chunk in request.stream():
        body.extend(chunk)
        if len(body) > proposed.MOST_BYTES:
            raise HTTPException(status_code=413, detail=f"a script and its scene have at most {proposed.MOST_BYTES} bytes")
    try:
        said = await proposed.answered((await current_files()).catalog, x_client_capabilities, bytes(body))
    except proposed.Refused as exc:
        raise HTTPException(status_code=exc.status, detail=str(exc)) from exc
    return Response(content=said, media_type="application/json", headers={"Cache-Control": "no-store"})


@app.get("/v1/audio/{clip_id}")
async def audio(clip_id: str):
    data = await tts.fetch(clip_id)
    if data is None:
        raise HTTPException(status_code=404, detail="no such clip")
    return Response(content=data, media_type=tts.media_type(clip_id))


@app.post("/v1/speak")
async def speak(request: Request, x_app_token: str | None = Header(default=None), x_session_id: str | None = Header(default=None)):
    """
    A line spoken by a rule in the headset (a character's bark, a narrator's cue) long after the
    turn that wrote it: the headset asks for its voice when it is needed. Answers with where the
    clip will be, or with no address when nothing here can speak.
    """
    check_token(x_app_token)
    try:
        payload = json.loads(await request.body() or b"{}")
    except (json.JSONDecodeError, UnicodeDecodeError) as exc:
        raise HTTPException(status_code=400, detail="body is not JSON") from exc
    line = text_of(payload.get("text") if isinstance(payload, dict) else None, 300)
    if not line:
        raise HTTPException(status_code=400, detail="nothing to say")
    if not tts.enabled() or tts.paid() and settings.now().ceiling:       # what a line costs is not known beforehand
        return {"audio": None}
    voice = pick(payload.get("voice"), v3.VOICES)

    def admit() -> bool:
        # a session begun only for this has a name of its own, or a turn would find it and take it for one that knows the place
        asking = x_session_id and state.sessions.find(x_session_id) or state.sessions.get(f"speech {x_session_id or ''}")
        return asking.allow_turn()

    # a line said before costs nothing, and does not use up what the user may ask
    clip = tts.start(line, voice, admit)
    if clip is None:
        raise HTTPException(status_code=429, detail="too many requests, slow down")
    base_url = config.PUBLIC_URL or str(request.base_url).rstrip("/")
    return {"audio": f"{base_url}/v1/audio/{clip}"}


@app.get("/v1/gen/{key}")
async def generated(key: str):
    """A picture made for a statement. 202 while it is still being made: ask again."""
    if not key.isalnum() or len(key) > 40:
        raise HTTPException(status_code=404, detail="no such picture")
    data = await gen.fetch(key)
    if data is gen.PENDING:
        return Response(status_code=202, headers={"Retry-After": "2"})
    if data is None:
        raise HTTPException(status_code=404, detail="no such picture")
    return Response(content=data, media_type="image/jpeg", headers={"Cache-Control": "public, max-age=86400"})
