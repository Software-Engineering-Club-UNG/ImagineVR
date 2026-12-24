"""The carrier between a headset and this Mac (#278): who the Mac is, TLS and nothing without it, and the tool that Unity tries it with."""

import asyncio
import contextlib
import hashlib
import json
import socket
import ssl
import stat
import subprocess
import sys
from pathlib import Path

import pytest

from headset import AnotherMac, carrier, says, trusting
from hosting import Moved
from imagine import doors, hosted, identity, wire
from imagine.gate import Strangers


@contextlib.asynccontextmanager
async def door(tmp_path, app):
    who = identity.own(tmp_path)
    opened = hosted.HeadsetDoor(doors.listen("127.0.0.1", 0), who, app, Strangers(Moved()))
    await opened.open()
    try:
        yield opened, who
    finally:
        await opened.shut()


async def echo(scope, receive, send):
    await receive()
    await send({"type": "websocket.accept"})
    while (got := await receive())["type"] == "websocket.receive":
        await send({"type": "websocket.send", **{k: got[k] for k in ("text", "bytes") if got.get(k) is not None}})


def test_a_mac_is_the_same_one_after_a_restart_and_only_its_user_can_read_why(tmp_path):
    first, path = identity.own(tmp_path), tmp_path / "hosted" / "host.pem"
    assert stat.S_IMODE(path.stat().st_mode) == 0o600 and stat.S_IMODE(path.parent.stat().st_mode) == 0o700
    again = identity.own(tmp_path)
    assert first.new and not again.new and first.pin == again.pin and len(first.host) == 52
    path.chmod(0o644)
    path.parent.chmod(0o755)
    identity.own(tmp_path)
    assert stat.S_IMODE(path.stat().st_mode) == 0o600 and stat.S_IMODE(path.parent.stat().st_mode) == 0o700
    assert [each.name for each in path.parent.iterdir()] == ["host.pem"]


@pytest.mark.parametrize("spoil", [lambda said: said[:200], lambda said: b"", lambda said: said.replace(b"CERTIFICATE", b"CERTIFICAT"), lambda said: b"\xff" + said])
def test_a_key_that_is_damaged_makes_it_another_mac(tmp_path, spoil):
    first, path = identity.own(tmp_path), tmp_path / "hosted" / "host.pem"
    path.write_bytes(spoil(path.read_bytes()))
    after = identity.own(tmp_path)
    assert after.new and after.pin != first.pin and not identity.own(tmp_path).new


def test_the_key_of_one_mac_with_the_certificate_of_another_is_none(tmp_path):
    a, b = (identity.own(tmp_path / each) and (tmp_path / each / "hosted" / "host.pem") for each in "ab")
    head = "-----BEGIN CERTIFICATE-----"
    a.write_text(a.read_text().split(head)[0] + head + b.read_text().split(head)[1])
    assert identity.own(tmp_path / "a").new


def test_the_certificate_tells_nobodys_name(tmp_path):
    from cryptography import x509
    from cryptography.hazmat.primitives.asymmetric import ec
    who = identity.own(tmp_path)
    made = x509.load_pem_x509_certificate((tmp_path / "hosted" / "host.pem").read_bytes().split(b"-----END PRIVATE KEY-----\n")[1])
    assert made.subject.rfc4514_string() == made.issuer.rfc4514_string() == "CN=ImagineVR" and not list(made.extensions)
    assert isinstance(made.public_key(), ec.EllipticCurvePublicKey) and made.public_key().curve.name == "secp256r1"
    from cryptography.hazmat.primitives import hashes
    assert made.fingerprint(hashes.SHA256()) == who.pin


def test_what_is_said_comes_back_and_a_headset_says_nothing_to_another_mac(tmp_path):
    asked = []

    async def app(scope, receive, send):
        asked.append(scope["path"])
        await echo(scope, receive, send)

    async def run():
        async with door(tmp_path, app) as (opened, who):
            line = await carrier(opened.port, who.pin, compression="deflate")
            await line.send('{"k":"hello"}')
            await line.send(bytes(range(128)))
            assert await says(line) == {"k": "hello"} and await says(line) == bytes(range(128))
            assert line.response.headers.get("Sec-WebSocket-Extensions") is None        # asked to, it compresses nothing beside a secret
            long = "x" * wire.LONGEST
            await line.send(json.dumps(long))
            assert await says(line) == long
            await line.close()
            with pytest.raises(AnotherMac):
                await carrier(opened.port, hashlib.sha256(b"somebody else").digest())
            assert asked == ["/v1/hosted"]
    asyncio.run(run())


def test_what_is_far_too_long_is_not_read(tmp_path):
    async def run():
        async with door(tmp_path, echo) as (opened, who):
            line = await carrier(opened.port, who.pin)
            await line.send("x" * (3 * wire.LONGEST))
            await asyncio.wait_for(line.wait_closed(), 5)
            assert line.close_code == 1009
    asyncio.run(run())


def _greets(port: int, context: ssl.SSLContext) -> str:
    with socket.create_connection(("127.0.0.1", port), timeout=5) as raw, context.wrap_socket(raw) as line:
        return line.cipher()[0]


def test_there_is_nothing_without_tls_and_no_old_tls(tmp_path):
    async def run():
        async with door(tmp_path, echo) as (opened, _who):
            def plainly():
                with socket.create_connection(("127.0.0.1", opened.port), timeout=5) as raw:
                    raw.sendall(b"GET /v1/hosted HTTP/1.1\r\nHost: x\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: AAAAAAAAAAAAAAAAAAAAAA==\r\n\r\n")
                    with contextlib.suppress(ConnectionResetError):
                        return raw.recv(1000)
                    return b""
            assert b"HTTP" not in await asyncio.to_thread(plainly)
            unity = trusting()      # as Unity 6000.3 has it
            unity.maximum_version = ssl.TLSVersion.TLSv1_2
            assert (await asyncio.to_thread(_greets, opened.port, unity)).startswith("ECDHE-ECDSA-")
            weak = trusting()
            weak.maximum_version = ssl.TLSVersion.TLSv1_2
            weak.set_ciphers("ECDHE-ECDSA-AES128-SHA256")       # no AEAD
            with pytest.raises(ssl.SSLError):
                await asyncio.to_thread(_greets, opened.port, weak)
            assert opened._server.config.ssl.minimum_version == ssl.TLSVersion.TLSv1_2
    asyncio.run(run())


def test_little_waits_on_our_side_when_a_headset_reads_nothing(tmp_path):
    """Or what is newest would come after a megabyte of what is old. (Some 300 KB of what is counted here lie on the headset's side.)"""
    sent = []

    async def app(_scope, receive, send):
        await receive()
        await send({"type": "websocket.accept"})
        while True:
            await send({"type": "websocket.send", "bytes": bytes(4096)})
            sent.append(4096)

    async def run():
        async with door(tmp_path, app) as (opened, _who):
            raw = socket.socket()
            raw.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 16_384)
            raw.connect(("127.0.0.1", opened.port))
            line = await asyncio.to_thread(trusting().wrap_socket, raw)
            line.sendall(b"GET /v1/hosted HTTP/1.1\r\nHost: x\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: AAAAAAAAAAAAAAAAAAAAAA==\r\n\r\n")
            before = -1
            while before != len(sent):
                before = len(sent)
                await asyncio.sleep(0.1)
            assert 0 < sum(sent) < 800_000
            line.close()
    asyncio.run(run())


def test_the_tool_that_unity_tries_the_carrier_with(tmp_path):
    process = subprocess.Popen([sys.executable, "-m", "tests.hosted_echo", "--data", str(tmp_path), "--seconds", "30"], cwd=Path(__file__).resolve().parents[1], stdout=subprocess.PIPE)
    try:
        said = json.loads(process.stdout.readline())
        assert said["address"] == "127.0.0.1" and len(said["qr"]) <= 106

        async def run():
            line = await carrier(said["port"], bytes.fromhex(said["sha256"]))
            await line.send('{"k":"flow","seconds":0.2}')
            assert [int.from_bytes((await says(line))[:4], "little") for _ in range(6)] == [1, 2, 3, 4, 5, 6]
            await line.send('{"k":"long"}')
            assert len(await line.recv()) == wire.LONGEST
            await line.send('{"k":"bye"}')
            assert (await says(line))["code"] == "ended"
            await asyncio.wait_for(line.wait_closed(), 5)
        asyncio.run(run())
    finally:
        process.terminate()
        process.wait(5)
        process.stdout.close()
