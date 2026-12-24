"""Who this Mac is to a headset: one key and one certificate, made once and kept. docs/hosted-play.md says who may see what of it."""

from __future__ import annotations

import base64
import contextlib
import hashlib
import os
import ssl
from pathlib import Path
from typing import NamedTuple


def text(data: bytes) -> str:
    """Base32 as a QR code and the contract have it."""
    return base64.b32encode(data).decode().rstrip("=")


def folder(data: Path) -> Path:
    """Where the key and the devices are: for this user only, also if it was there before."""
    path = data / "hosted"
    path.mkdir(parents=True, exist_ok=True, mode=0o700)
    path.chmod(0o700)
    return path


def write(path: Path, data: bytes) -> None:
    """All of it or none, and nobody but this user can ever read it, not for a moment either."""
    made = path.with_name(path.name + ".new")
    with contextlib.suppress(FileNotFoundError):
        made.unlink()
    try:
        with os.fdopen(os.open(made, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb") as file:
            file.write(data)
            file.flush()
            os.fsync(file.fileno())
        made.replace(path)
    except BaseException:
        with contextlib.suppress(OSError):
            made.unlink()
        raise


class Identity(NamedTuple):
    pin: bytes                  # SHA-256 of the certificate's DER: what a headset holds it to
    context: ssl.SSLContext
    new: bool                   # it was made just now, and no device can know it

    @property
    def host(self) -> str:
        return text(self.pin)


def _make() -> bytes:
    import datetime

    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import ec

    key = ec.generate_private_key(ec.SECP256R1())
    name = x509.Name([x509.NameAttribute(x509.NameOID.COMMON_NAME, "ImagineVR")])       # everybody on the network can read it
    made = (x509.CertificateBuilder().subject_name(name).issuer_name(name).public_key(key.public_key()).serial_number(x509.random_serial_number())
            .not_valid_before(datetime.datetime(2025, 1, 1)).not_valid_after(datetime.datetime(2125, 1, 1)).sign(key, hashes.SHA256()))
    return (key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
            + made.public_bytes(serialization.Encoding.PEM))


def _read(path: Path) -> tuple[bytes, ssl.SSLContext]:
    """What is in the file, or an OSError (that of ssl is one) or ValueError: then it is of no use."""
    said = path.read_text(encoding="ascii")
    pin = hashlib.sha256(ssl.PEM_cert_to_DER_cert(said[said.index("-----BEGIN CERTIFICATE-----"):])).digest()
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.minimum_version = ssl.TLSVersion.TLSv1_2        # Unity 6000.3 has nothing later
    context.set_ciphers("ECDHE+AESGCM:ECDHE+CHACHA20")
    context.options |= ssl.OP_NO_TICKET | ssl.OP_NO_RENEGOTIATION
    context.num_tickets = 0         # every connection shows the certificate anew
    context.load_cert_chain(path)
    return pin, context


def own(data: Path) -> Identity:
    """The one that is kept in that folder. If there is none, or it cannot be used, another."""
    path = folder(data) / "host.pem"
    with contextlib.suppress(OSError, ValueError):
        pin, context = _read(path)
        path.chmod(0o600)
        return Identity(pin, context, False)
    write(path, _make())
    return Identity(*_read(path), True)
