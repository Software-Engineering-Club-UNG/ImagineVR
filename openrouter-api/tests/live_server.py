"""The app as it is served, on a real port, with only the model, the ears, the voice and the painter replaced: what
client/Assets/ImagineVR/Tests/LiveTurnTests.cs talks to (#268).

    python tests/live_server.py --script script.json --heard heard.ndjson [--port 0] [--max-seconds 600]

It says {"port": .., "pid": ..} on its first line once it is serving, and goes when its input is closed (so it goes with
whoever started it, however that happens), or after --max-seconds whatever else.

The stand-ins are put in here, by this file being run, and nowhere else: nothing the server imports knows of them and no
environment variable switches them on. It will not start where IMAGINE_ENV says production.

The script is read again at every call, so whoever wrote it may change it while the server runs:
    {"director": [{"when": "part of what was said", "lines": ["..."], "delay": 0}], "heard": "what a recording says"}
Every call of the model is added to --heard, one a line: who was asked, and all it was told.
"""

from __future__ import annotations

import argparse
import asyncio
import json
import os
import socket
import sys
import threading
import time
from pathlib import Path

TOKEN = "live-test"
HERE = Path(__file__).resolve().parent


def configure() -> None:
    """Nothing of this machine's settings reaches the server: not its environment, not openrouter-api/.env."""
    import dotenv

    if os.environ.get("IMAGINE_ENV") == "production":
        sys.exit("live_server.py is a test: it does not run where IMAGINE_ENV is production")
    for name in [n for n in os.environ if n.startswith(("IMAGINE_", "OPENROUTER_", "ELEVENLABS_"))]:
        del os.environ[name]
    dotenv.load_dotenv = lambda *args, **kwargs: False
    os.environ.update({
        "OPENROUTER_API_KEY": "scripted",                       # not a key: the server only asks that there be one
        "OPENROUTER_URL": "http://127.0.0.1:9/chat/completions",  # and whatever got past the stand-ins would find nobody
        "IMAGINE_MODEL": "scripted/model",
        "IMAGINE_APP_TOKEN": TOKEN,
    })


def stand_in(script: Path, heard: Path) -> None:
    from imagine import gen, llm, stt, tts
    from test_fanout import who_is_asked

    def read() -> dict:
        return json.loads(script.read_text(encoding="utf-8"))

    async def stream_lines(system_prompt, content, model=None):
        who = who_is_asked(content)
        with heard.open("a", encoding="utf-8") as out:
            out.write(json.dumps({"who": who, "content": content}) + "\n")
        if who != "director":
            return
        said = content.rsplit('USER SAYS: "', 1)[-1].split("\n", 1)[0]
        for reply in read().get("director", []):
            if reply["when"] in said:
                await asyncio.sleep(reply.get("delay", 0))
                for line in reply["lines"]:
                    yield line
                return

    async def transcribe(wav, hint="", replying=False):
        return read().get("heard", "")

    def no_client():
        raise llm.LLMError("live_server.py calls no provider")

    llm.stream_lines = stream_lines
    llm.client = no_client
    stt.transcribe = transcribe
    stt.warm_up = lambda: None
    tts.enabled = lambda: False
    gen.enabled = lambda: False


def leave_with_parent(seconds: float) -> None:
    def watch():
        while sys.stdin.buffer.read(4096):
            pass
        os._exit(0)

    threading.Thread(target=watch, daemon=True).start()
    timer = threading.Timer(seconds, os._exit, (3,))
    timer.daemon = True
    timer.start()


def main() -> None:
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("--script", type=Path, required=True)
    args.add_argument("--heard", type=Path, required=True)
    args.add_argument("--port", type=int, default=0)
    args.add_argument("--max-seconds", type=float, default=600)
    options = args.parse_args()

    configure()
    leave_with_parent(options.max_seconds)
    sys.path[:0] = [str(HERE.parent), str(HERE)]
    import uvicorn

    stand_in(options.script, options.heard)
    from app.main import app

    listener = socket.socket()
    if sys.platform != "win32":      # so that one started again after another takes its port
        listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind(("127.0.0.1", options.port))
    server = uvicorn.Server(uvicorn.Config(app, log_level="info"))

    def say():
        while not server.started:
            time.sleep(0.02)
        print(json.dumps({"port": listener.getsockname()[1], "pid": os.getpid()}), flush=True)

    threading.Thread(target=say, daemon=True).start()
    server.run(sockets=[listener])


if __name__ == "__main__":
    main()
