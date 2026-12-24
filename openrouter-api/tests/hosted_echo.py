"""The headset's door by itself, for trying the carrier from Unity: docs/hosted-play.md, "What Unity has to be able to do".

    python -m tests.hosted_echo [address] [port] [--data folder] [--seconds 3600]        (from openrouter-api)

It is the door that the service opens, with the same TLS and the same bounds, and behind it nobody who asks who you are. It listens on
127.0.0.1 unless an address of this computer is named, and there anybody on the network can reach it while it runs. (With a cable, `adb reverse
tcp:<port> tcp:<port>` lets a headset have the loopback address.) `--data` keeps the certificate from one run to the next.

On the WebSocket /v1/hosted every message comes back as it was, text or binary, but for these texts:

    {"k":"flow","seconds":600}    30 binary messages a second, 128 bytes each, numbered from 1 in the first four bytes, little-endian
    {"k":"long"}                  one text message of 64 KB
    {"k":"bye"}                   {"k":"bye","code":"ended","message":"..."}, and then the connection is closed
    {"k":"quiet"}                 nothing more is said, and nothing is read, until the connection ends

GET /v1/hosted/snapshot/trial is 4 MB, and X-Imagine-Pass has to be `trial`. What it says here is one line for each thing that happens.
"""

from __future__ import annotations

import argparse
import asyncio
import hashlib
import json
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from imagine import doors, hosted, identity, wire
from imagine.gate import Strangers
from imagine.room import Clock

SNAPSHOT = (b'{"op":"trial"}\n' * 300_000)[:4_194_304]
BEGAN = time.monotonic()
STRANGERS = Strangers(Clock())


def tell(what: str, **more) -> None:
    print(json.dumps({"at": round(time.monotonic() - BEGAN, 3), "what": what, **more}), flush=True)


async def flow(send, seconds: float) -> None:
    began = time.monotonic()
    for n in range(1, int(seconds * 30) + 1):
        await asyncio.sleep(max(0.0, began + n / 30 - time.monotonic()))
        await send({"type": "websocket.send", "bytes": n.to_bytes(4, "little") + bytes(124)})
    tell("flow is over", messages=int(seconds * 30))


async def app(scope, receive, send) -> None:
    who = f"{scope['client'][0]}:{scope['client'][1]}"
    STRANGERS.known(scope["client"])        # everybody may come in here
    if scope["type"] == "http":
        good = scope["path"] == "/v1/hosted/snapshot/trial" and (b"x-imagine-pass", b"trial") in scope["headers"]
        tell("asked for", who=who, path=scope["path"], answered=200 if good else 401)
        await send({"type": "http.response.start", "status": 200 if good else 401, "headers": [(b"content-length", str(len(SNAPSHOT) if good else 0).encode())]})
        await send({"type": "http.response.body", "body": SNAPSHOT if good else b""})
        return
    if scope["path"] != hosted.PATH:
        await send({"type": "websocket.close"})
        return
    await receive()
    await send({"type": "websocket.accept"})
    tell("open", who=who)
    flows, texts, binary = [], 0, 0
    while (got := await receive())["type"] == "websocket.receive":
        said = got.get("text")
        texts, binary = texts + (said is not None), binary + (said is None)
        if said is None:
            await send({"type": "websocket.send", "bytes": got["bytes"]})
            continue
        try:
            wish = json.loads(said)
            kind = wish.get("k")
        except (ValueError, AttributeError):
            kind = None
        if kind == "flow":
            flows.append(asyncio.create_task(flow(send, float(wish.get("seconds", 10)))))
        elif kind == "long":
            await send({"type": "websocket.send", "text": '{"k":"long","x":"' + "x" * (wire.LONGEST - 19) + '"}'})
        elif kind == "bye":
            await send({"type": "websocket.send", "text": '{"k":"bye","code":"ended","message":"This was a trial."}'})
            await send({"type": "websocket.close"})
        elif kind == "quiet":
            await asyncio.Event().wait()
        else:
            await send({"type": "websocket.send", "text": said})
    for one in flows:
        one.cancel()
    tell("closed", who=who, code=got.get("code"), texts=texts, binary=binary)


async def main() -> None:
    how = argparse.ArgumentParser(description="The headset's door by itself, for trying the carrier from Unity.")
    how.add_argument("address", nargs="?", default="127.0.0.1")
    how.add_argument("port", nargs="?", type=int, default=0)
    how.add_argument("--data", type=Path)
    how.add_argument("--seconds", type=float, default=3600)
    said = how.parse_args()
    with tempfile.TemporaryDirectory() as folder:
        who = identity.own(said.data or Path(folder))
        door = hosted.HeadsetDoor(doors.listen(said.address, said.port), who, app, STRANGERS)
        await door.open()
        tell("listening", address=said.address, port=door.port, host=who.host, sha256=who.pin.hex(), snapshot=hashlib.sha256(SNAPSHOT).hexdigest(),
             qr=f"IVR1:{said.address}:{door.port}:{who.host}:{'A' * 26}", advertise=f"dns-sd -R 'ImagineVR TEST' _imaginevr._tcp local {door.port} v=1")
        await asyncio.sleep(said.seconds)
        await door.shut()


if __name__ == "__main__":
    asyncio.run(main())
