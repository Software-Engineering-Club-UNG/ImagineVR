"""
What this Mac is called, where on the network it is, and that a headset can find it: docs/hosted-play.md, "Being found".

The system's own responder does the finding (DNSServiceRegister in libSystem). It is told a name and a host name of our own: the
computer's name is mostly its owner's.
"""

from __future__ import annotations

import asyncio
import contextlib
import ctypes as C
import ipaddress
import json
import logging
import re
import secrets
import socket
import sys
import unicodedata
from pathlib import Path
from typing import NamedTuple

from .identity import folder, write

log = logging.getLogger("imagine.hosted")

SERVICE, SPEAKS = b"_imaginevr._tcp", b"v=1"
LETTERS = "23456789ABCDEFGHJKMNPQRSTVWXYZ"
_HOST = re.compile(r"imaginevr-[0-9a-z]{4}")
PRIVATE = [ipaddress.IPv4Network(each) for each in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16")]


# ---------------------------------------------------------------------------- the name

def fits(alias: str) -> bool:
    """Letters of any script, digits, spaces and hyphens; and short enough for the network."""
    return (0 < len(alias) <= 24 and len(alias.encode()) <= 63 and alias == alias.strip() and all(each.isalnum() or each in " -" for each in alias)
            and any(each.isalnum() for each in alias))


class Name:
    """`alias` is for people, `host` for the network. Both are made up once and kept, and neither says whose Mac it is."""

    def __init__(self, data: Path):
        self._path = folder(data) / "name.json"
        try:
            said = json.loads(self._path.read_bytes())
            self.alias, self.host = said["alias"], said["host"]
            if not (isinstance(self.alias, str) and fits(self.alias) and isinstance(self.host, str) and _HOST.fullmatch(self.host)):
                raise ValueError
        except (OSError, ValueError, KeyError, TypeError):
            four = self._four()
            self.alias, self.host = f"ImagineVR {four}", f"imaginevr-{four.lower()}"
            self._keep()

    @staticmethod
    def _four() -> str:
        return "".join(secrets.choice(LETTERS) for _ in range(4))

    def _keep(self) -> None:
        write(self._path, json.dumps({"alias": self.alias, "host": self.host}).encode())

    def call(self, alias: str) -> bool:
        """Whether that is a name. An OSError if it cannot be written down."""
        alias = unicodedata.normalize("NFC", alias)
        if not fits(alias):
            return False
        self.alias = alias
        self._keep()
        return True

    def another_host(self) -> None:
        self.host = f"imaginevr-{self._four().lower()}"
        self._keep()


# ---------------------------------------------------------------------------- the addresses

class _Address(C.Structure):
    _fields_ = [("head", C.c_uint8 * 2), ("port", C.c_uint16), ("address", C.c_uint8 * 4)]


class _Interface(C.Structure):
    pass


_Interface._fields_ = [("next", C.POINTER(_Interface)), ("name", C.c_char_p), ("flags", C.c_uint), ("address", C.POINTER(_Address)), ("netmask", C.c_void_p), ("other", C.c_void_p), ("data", C.c_void_p)]
_UP, _LOOPBACK, _TO_ONE = 0x1, 0x8, 0x10        # the same on macOS and Linux. The last is a tunnel


def private(address: str) -> bool:
    return any(ipaddress.IPv4Address(address) in each for each in PRIVATE)


def _all() -> list[tuple[str, str]]:
    """What this computer has, with the interface."""
    system, first, found = C.CDLL(None), C.POINTER(_Interface)(), []
    if system.getifaddrs(C.byref(first)):
        return []
    each = first
    while each:
        one = each.contents
        if one.address and one.flags & _UP and not one.flags & (_LOOPBACK | _TO_ONE):
            family = one.address.contents.head[1] if sys.platform == "darwin" else one.address.contents.head[0]
            if family == socket.AF_INET:
                found.append((".".join(map(str, one.address.contents.address)), one.name.decode()))
        each = one.next
    system.freeifaddrs.argtypes = [C.c_void_p]
    system.freeifaddrs(first)
    return found


def _preferred() -> str | None:
    """The address that this computer speaks to the rest of the world from. Nothing is sent for that."""
    with contextlib.suppress(OSError), socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as ask:
        ask.connect(("192.0.2.1", 9))
        return ask.getsockname()[0]
    return None


def addresses() -> list[tuple[str, str]]:
    """Those by which a headset at home can reach this computer, the best one first."""
    try:
        there = _all()
    except (OSError, TypeError, AttributeError):        # Windows has no such
        there = [(mine, "")] if (mine := _preferred()) else []
    best = _preferred()
    return sorted((each for each in there if private(each[0])), key=lambda each: (each[0] != best, each[0].startswith("169.254."), not each[1].startswith("en"), each[1]))


# ---------------------------------------------------------------------------- being found

_Reply = C.CFUNCTYPE(None, C.c_void_p, C.c_uint32, C.c_int32, C.c_char_p, C.c_char_p, C.c_char_p, C.c_void_p)
_RecordReply = C.CFUNCTYPE(None, C.c_void_p, C.c_void_p, C.c_uint32, C.c_int32, C.c_void_p)
_UNIQUE, _CONFLICT, _DENIED = 0x20, -65548, -65570


def system():
    """The library, or None where there is none."""
    if sys.platform != "darwin":
        return None
    lib = C.CDLL("/usr/lib/libSystem.B.dylib")
    ref = C.POINTER(C.c_void_p)
    lib.DNSServiceCreateConnection.argtypes = [ref]
    lib.DNSServiceRegister.argtypes = [ref, C.c_uint32, C.c_uint32, C.c_char_p, C.c_char_p, C.c_char_p, C.c_char_p, C.c_uint16, C.c_uint16, C.c_char_p, _Reply, C.c_void_p]
    lib.DNSServiceRegisterRecord.argtypes = [C.c_void_p, ref, C.c_uint32, C.c_uint32, C.c_char_p, C.c_uint16, C.c_uint16, C.c_uint16, C.c_char_p, C.c_uint32, _RecordReply, C.c_void_p]
    lib.DNSServiceRefSockFD.argtypes = lib.DNSServiceProcessResult.argtypes = lib.DNSServiceRefDeallocate.argtypes = [C.c_void_p]
    lib.DNSServiceRefDeallocate.restype = None
    return lib


class Shown(NamedTuple):
    name: str
    host: str
    address: str
    index: int          # of the interface
    port: int


class Nearby:
    """`state`: "off" until the system has said yes; "on", "denied" if the user has not allowed it, "failed". All in one loop."""

    def __init__(self, library=system, clash=lambda: None):
        """`clash`: another computer has the host name. Then it is to be shown with another."""
        self.state, self.name = "off", None     # what it is called on the network: "ImagineVR K7Q2 (2)" if there is another one
        self._library, self._lib, self._clash = library, None, clash
        self._refs: list[C.c_void_p] = []
        self._yes: set[str] = set()
        self._kept: tuple = ()                  # what the library calls back must not go away

    def show(self, shown: Shown) -> None:
        self.hide()
        try:
            self._lib = self._lib or self._library()
        except OSError:
            self._lib = None
        if self._lib is None:
            self.state = "failed"
            return
        lib, host = self._lib, shown.host.encode() + b".local."
        found = _Reply(lambda _ref, _flags, error, name, _kind, _domain, _context: self._said("service", error, name))
        record = _RecordReply(lambda _ref, _record, _flags, error, _context: self._said("address", error))
        self._kept = found, record
        text = bytes((len(SPEAKS),)) + SPEAKS
        connection, one, service = C.c_void_p(), C.c_void_p(), C.c_void_p()
        for ref, asks in ((connection, lambda: lib.DNSServiceCreateConnection(C.byref(connection))),
                          (None, lambda: lib.DNSServiceRegisterRecord(connection, C.byref(one), _UNIQUE, shown.index, host, 1, 1, 4, socket.inet_aton(shown.address), 120, record, None)),
                          (service, lambda: lib.DNSServiceRegister(C.byref(service), 0, shown.index, shown.name.encode(), SERVICE, None, host, socket.htons(shown.port), len(text), text, found, None))):
            if error := asks():
                return self._no(error)
            if ref is not None:
                self._refs.append(ref)
                asyncio.get_running_loop().add_reader(lib.DNSServiceRefSockFD(ref), self._hears, ref)

    def _hears(self, ref) -> None:
        if ref in self._refs and (error := self._lib.DNSServiceProcessResult(ref)):
            self._no(error)

    def _said(self, what: str, error: int, name: bytes | None = None) -> None:
        """From inside the library, where nothing may be let go of."""
        if error:
            asyncio.get_running_loop().call_soon(self._no, error)
            return
        self._yes.add(what)
        if name is not None:
            self.name = name.decode("utf-8", "replace")
        if len(self._yes) == 2:
            self.state = "on"

    def _no(self, error: int) -> None:
        if not self._refs and self.state != "off":
            return
        self.hide()
        self.state = "denied" if error == _DENIED else "failed"
        log.warning("this computer cannot be found by headsets: %d", error)
        if error == _CONFLICT:
            self._clash()

    def hide(self) -> None:
        for ref in self._refs:
            asyncio.get_running_loop().remove_reader(self._lib.DNSServiceRefSockFD(ref))
            self._lib.DNSServiceRefDeallocate(ref)
        self._refs.clear()
        self._yes.clear()
        self.state, self.name = "off", None
