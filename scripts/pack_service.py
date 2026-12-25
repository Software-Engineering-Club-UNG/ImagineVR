#!/usr/bin/env python3
"""Packs the service for the Mac app, so that whoever opens that needs no Python: docs/desktop-service.md, "Packing it".

    python3 scripts/pack_service.py                       packs it, looks at it, runs it, and only then puts it where the last good one was
    python3 scripts/pack_service.py --check "…/ImagineVR Service.app"    looks at one and runs it, and changes nothing
    python3 scripts/pack_service.py --lock                resolves openrouter-api/packing/requirements.txt anew, after requirements.txt has changed

It comes out in client/Builds/service, with service.json that says what it is made of. Python and the libraries are fetched the first
time, each held to its checksum, into client/Builds/tools. It needs uv (https://docs.astral.sh/uv), and a Mac with Apple silicon.
"""

from __future__ import annotations

import argparse
import contextlib
import hashlib
import io
import json
import os
import plistlib
import re
import secrets
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
import wave
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SERVER, SHARED, BUILDS = ROOT / "openrouter-api", ROOT / "shared", ROOT / "client" / "Builds"
PACKING = SERVER / "packing"
NAME = "ImagineVR Service"
PYTHON, MINIMUM = "3.13.15", "14.0"
IDENTIFIER = "com.Hacklanta.ImagineVR.beta.service"
TOOLS = {"pyinstaller", "pyinstaller-hooks-contrib", "altgraph", "macholib", "setuptools"}        # they pack it, and are not in it
SYSTEM = ("/usr/lib/", "/System/Library/")
NEVER = re.compile(r"(^|/)(\.env[^/]*|tests|evals|test_[^/]*\.py|\.git|\.DS_Store)(/|$)")
MACHO = (b"\xcf\xfa\xed\xfe", b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf")
LINGERS = 5             # seconds that what the service has started may take to go after it
HEARD = "country can do for you"      # of what known.pcm says


class Failed(Exception):
    """What is wrong with it, for whoever packs."""


def said(*command, **how) -> str:
    """What a program says. If it fails, that is what went wrong."""
    done = subprocess.run([str(each) for each in command], capture_output=True, text=True, **how)
    if done.returncode:
        raise Failed(f"{Path(str(command[0])).name} {command[1]}: " + (done.stderr or done.stdout).strip()[-1500:])
    return done.stdout


def number(path: Path, name: str) -> int:
    return int(re.search(rf"^{name} = (\d+)$", path.read_text(encoding="utf-8"), re.M)[1])


# ---------------------------------------------------------------------------- looking at it

def _version(text: str) -> tuple:
    return tuple(int(each) for each in text.split("."))


def natives(app: Path) -> list[Path]:
    """Every file that the processor runs. A link to one is not another."""
    found = []
    for path in sorted(app.rglob("*")):
        if path.is_file() and not path.is_symlink():
            with path.open("rb") as file:
                if file.read(4) in MACHO:
                    found.append(path)
    return found


def native_faults(app: Path, minimum: str) -> list[str]:
    faults = []
    for path in natives(app):
        name = path.relative_to(app)
        if (made_for := said("lipo", "-archs", path).split()) != ["arm64"]:
            faults.append(f"{name} is for {' '.join(made_for)}, and not for arm64 alone")
        for needs in re.findall(r"^\t(\S.*?) \(compatibility", said("otool", "-L", path), re.M):
            if not needs.startswith(("@", *SYSTEM)):
                faults.append(f"{name} needs {needs}, which another Mac has not")
        least = re.search(r"^ +(?:minos|version) ([\d.]+)$", said("otool", "-l", path), re.M)
        if least and _version(least[1]) > _version(minimum):
            faults.append(f"{name} needs macOS {least[1]}, and the app says {minimum}")
    return faults


def file_faults(app: Path) -> list[str]:
    """What is missing, what is of another version, and what has no business in it."""
    faults, inside, home = [], app / "Contents" / "Resources", str(Path.home()).encode()
    there = {"imagine/" + str(each.relative_to(SERVER / "imagine")): each for each in [*(SERVER / "imagine" / "prompts").glob("*.md"), SERVER / "imagine" / "prompt.md", SERVER / "imagine" / "known.pcm", SERVER / "imagine" / "workshop.ndjson"]}
    there |= {"shared/" + str(each.relative_to(SHARED)): each for each in [SHARED / "catalog.json", *(SHARED / "playbook").glob("*.ndjson")]}
    for name, ours in there.items():
        if not (inside / name).is_file():
            faults.append(f"{name} is missing")
        elif (inside / name).read_bytes() != ours.read_bytes():
            faults.append(f"{name} is not the one of this source")
    faults += [f"{name} is missing" for name in ("NOTICES.txt", "certifi/cacert.pem") if not (inside / name).is_file()]
    if not list(inside.glob("faster_whisper/assets/silero_vad*.onnx")):
        faults.append("the voice detector of faster_whisper is missing")
    if not os.access(app / "Contents" / "MacOS" / NAME, os.X_OK):
        faults.append("the program is missing, or may not be run")
    for path in sorted(app.rglob("*")):
        name = str(path.relative_to(app))
        if NEVER.search(name):
            faults.append(f"{name} has no business in it")
        if path.is_symlink():
            if os.path.isabs(os.readlink(path)) or not path.resolve().is_relative_to(app.resolve()) or not path.exists():
                faults.append(f"{name} is a link that leads out of it, or nowhere")
        elif path.is_file() and home in path.read_bytes():
            faults.append(f"{name} has the folder of whoever packed it in it")
    return faults


def about(app: Path) -> dict:
    try:
        return plistlib.loads((app / "Contents" / "Info.plist").read_bytes())
    except (OSError, plistlib.InvalidFileException) as exc:
        raise Failed(f"{app} is no app that can be read: {type(exc).__name__}") from None


def look(app: Path) -> None:
    faults = file_faults(app) + native_faults(app, about(app).get("LSMinimumSystemVersion", "0"))
    try:
        said("codesign", "--verify", "--deep", "--strict", app)
    except Failed as exc:
        faults.append(str(exc))
    if faults:
        raise Failed("\n".join(faults[:40]))


# ---------------------------------------------------------------------------- running it

def walls(work: Path) -> str:
    """Nothing beyond this Mac can be reached, and nothing of a developer's can be read."""
    away = [ROOT, Path.home() / ".cache", Path.home() / ".local", "/opt", "/usr/local", "/Library/Frameworks/Python.framework", "/Library/Developer"]
    return "\n".join(["(version 1)", "(allow default)", "(deny network-outbound)", '(allow network-outbound (remote ip "localhost:*"))', "(allow network-outbound (remote unix-socket))",
                      *(f'(deny file-read* (subpath "{each}"))' for each in away), f'(allow file-read* (subpath "{work}"))'])


def _tree(app: Path) -> dict:
    return {str(each.relative_to(app)): (each.lstat().st_mtime_ns, each.lstat().st_size) for each in app.rglob("*")}


def rehearse(app: Path, weights: Path | None = None, seconds: float = 90) -> dict:
    """
    As on the Mac of somebody else: from a folder with a space and an accent in its name that may not be written to, for a user who has
    nothing yet, without a network. With `weights`, a Hugging Face cache, it has to understand speech; without it, to say that it cannot.
    """
    # not under /tmp or the project: the one is a link, and the other is behind the wall
    work = Path(tempfile.mkdtemp(prefix="imaginevr-pack-")).resolve()
    process, there, home = None, work / "Ünser Ordner" / app.name, work / "home"
    try:
        there.parent.mkdir()
        said("cp", "-cR", app, there)
        data = home / "Library" / "Application Support" / "ImagineVR" / "service"
        (home / ".cache" / "huggingface").mkdir(parents=True)
        if weights:
            said("cp", "-cR", weights, home / ".cache" / "huggingface" / "hub")
        said("chmod", "-R", "a-w", there)
        before, secret = _tree(there), secrets.token_urlsafe(32)
        catalog = json.loads((there / "Contents" / "Resources" / "shared" / "catalog.json").read_text(encoding="utf-8"))["catalog_version"]
        hello = {"contract": number(SERVER / "imagine" / "service.py", "CONTRACT"), "secret": secret, "data": str(data), "catalog": catalog,
                 "language": number(SERVER / "imagine" / "version.py", "LANGUAGE_VERSION"), "build": "rehearsal"}
        began = time.monotonic()
        with (work / "errors.txt").open("wb") as errors:
            process = subprocess.Popen(["/usr/bin/sandbox-exec", "-p", walls(work), str(there / "Contents" / "MacOS" / NAME)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=errors,
                                       cwd="/", env={"HOME": str(home), "PATH": "/usr/bin:/bin"}, start_new_session=True)
        late = _alarm(process, seconds)
        try:
            process.stdin.write(json.dumps(hello).encode() + b"\n")
            process.stdin.flush()
            first = process.stdout.readline()
        except BrokenPipeError:
            first = b""
        finally:
            late.cancel()
        heard = json.loads(first) if first.startswith(b"{") else {}
        if heard.get("event") != "listening":
            raise Failed("it did not come up: " + (first.decode(errors="replace").strip() or (work / "errors.txt").read_text(errors="replace")[-1500:] or "it said nothing"))
        facts = {"listening_s": round(time.monotonic() - began, 1)}
        while (status := _asked(heard["port"], secret))["state"] == "loading_speech" and time.monotonic() - began < seconds:
            time.sleep(0.2)
        facts |= {"state": status["state"], "speech": status["speech"]["state"], "speech_s": round(time.monotonic() - began, 1), "memory_mb": int(said("ps", "-o", "rss=", "-p", heard["pid"])) // 1024}
        wanted = ("ready", "ready") if weights else ("degraded", "missing")
        if (status["state"], status["speech"]["state"]) != wanted:
            raise Failed(f"it is {status['state']}, and speech is {json.dumps(status['speech'])}")
        facts |= _used(heard["port"], secret, there if weights else None)
        facts |= _built_by_claude(heard["port"], secret, [str(there / "Contents" / "MacOS" / NAME), "mcp"], walls(work), home, seconds)
        process.stdin.close()
        try:
            code = process.wait(15)
        except subprocess.TimeoutExpired:
            raise Failed("it did not go when its input was closed") from None
        if code:
            raise Failed(f"it ended with {code}")
        gone = time.monotonic()         # Python's own helper for locks ends by itself, a moment after who started it
        while (left := subprocess.run(["pgrep", "-f", str(there)], capture_output=True, text=True).stdout.split()) and time.monotonic() - gone < LINGERS:
            time.sleep(0.1)
        if left:
            raise Failed(f"{len(left)} of its processes were still there when it had gone")
        if (after := _tree(there)) != before:
            raise Failed("it wrote into the app: " + ", ".join(sorted(name for name in after if after[name] != before.get(name))[:5]))
        return facts
    finally:
        if process is not None:
            _end(process)       # also when it has gone by itself: it may have left others
            process.wait()
            process.stdin.close()
            process.stdout.close()
        subprocess.run(["chmod", "-R", "u+w", str(work)], check=False)
        shutil.rmtree(work, ignore_errors=True)


def _end(process: subprocess.Popen) -> None:
    """It and all that it started: they are a group of their own. Of one that is only waited for the system says that it may not be ended."""
    with contextlib.suppress(ProcessLookupError, PermissionError):
        os.killpg(process.pid, signal.SIGKILL)


def _alarm(process: subprocess.Popen, seconds: float) -> threading.Timer:
    late = threading.Timer(seconds, _end, [process])
    late.start()
    return late


def _asked(port: int, secret: str, path: str = "/control/status", body: bytes | None = None, kind: str = "application/json") -> dict:
    return json.loads(_answer(port, secret, path, body, kind))


def _answer(port: int, secret: str, path: str, body: bytes | None, kind: str) -> bytes:
    request = urllib.request.Request(f"http://127.0.0.1:{port}{path}", body, {"X-App-Token": secret, "Content-Type": kind, "X-Session-Id": "rehearsal"})
    with urllib.request.build_opener(urllib.request.ProxyHandler({})).open(request, timeout=60) as answer:
        return answer.read()


def _used(port: int, secret: str, app: Path | None) -> dict:
    """
    What is imported or read only when it is asked for, asked for: the diagnostics, and with `app`, which has speech, a request spoken to it.
    No model is there to answer that, so it ends by saying so.
    """
    path = ""
    try:
        for path, body in (("/control/feedback", None), ("/control/reviews", None), ("/control/research/delete", b"{}"), ("/control/export/preview?session_id=" + "0" * 16, None)):
            _asked(port, secret, path, body)
        room = _asked(port, secret, "/control/room", None)
        if not isinstance(room.get("watch"), dict) or room["watch"].get("watch") is not False:
            raise Failed("the fresh room did not report Host-only watch state")
        path = "/control/export"
        made = _asked(port, secret, path, json.dumps({"session_id": "0" * 16}).encode())
        path = "/control/export/delete"
        if _asked(port, secret, path, json.dumps({"filename": made.get("filename")}).encode()).get("ok") is not True:
            raise Failed("it could not remove the diagnostics that it had packed")
        if app is None:
            return {"diagnostics": "packed"}
        path, sound = "/v1/turn", io.BytesIO()
        with wave.open(sound, "wb") as file:
            file.setparams((1, 2, 16000, 0, "NONE", "not compressed"))
            file.writeframes((app / "Contents" / "Resources" / "imagine" / "known.pcm").read_bytes())
        said = [json.loads(line) for line in _answer(port, secret, path, sound.getvalue(), "audio/wav").splitlines() if line.strip()]
    except (OSError, ValueError) as exc:
        raise Failed(f"it does not do what the app asks of it: {path}: {exc}") from None
    heard = next((each.get("text", "") for each in said if each.get("op") == "transcript"), "")
    if HEARD not in heard.lower() or said[-1].get("op") != "done":
        raise Failed(f"a request spoken to it was not heard and answered: {json.dumps(said)[:500]}")
    return {"diagnostics": "packed", "spoken_request": "heard and answered, without a model"}


def _built_by_claude(port: int, secret: str, program: list[str], behind: str, home: Path, seconds: float) -> dict:
    """The other way it is started (#325), as a Claude does it: it has to find the service by itself and answer in the protocol."""
    for path, body in (("/control/settings", {"by": "claude"}), ("/control/claude", {"on": True})):
        _asked(port, secret, path, json.dumps(body).encode())
    asks = [{"id": 1, "method": "initialize", "params": {"protocolVersion": "2025-11-25", "capabilities": {}, "clientInfo": {"name": "rehearsal", "version": "1"}}},
            {"method": "notifications/initialized"}, {"id": 2, "method": "tools/list"}, {"id": 3, "method": "tools/call", "params": {"name": "how_to_build", "arguments": {}}}]
    process = subprocess.Popen(["/usr/bin/sandbox-exec", "-p", behind, *program], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, cwd="/",
                               env={"HOME": str(home), "PATH": "/usr/bin:/bin"}, start_new_session=True)
    late, answers = _alarm(process, seconds), {}
    try:
        for ask in asks:
            process.stdin.write(json.dumps({"jsonrpc": "2.0", **ask}).encode() + b"\n")
            process.stdin.flush()
            while "id" in ask and ask["id"] not in answers:
                if not (line := process.stdout.readline()):
                    raise Failed("its MCP server did not answer: " + process.stderr.read().decode(errors="replace")[-1500:])
                said_ = json.loads(line)
                answers[said_.get("id")] = said_
        tools = [tool["name"] for tool in answers[2]["result"]["tools"]]
        told = answers[3]["result"]["content"][0]["text"]
        if len(tools) != 6 or not told.startswith("Part 1 of ") or "# Rules of the format" not in told:
            raise Failed(f"its MCP server does not do what Claude asks of it: {tools}: {told[:500]}")
        process.stdin.close()
        process.wait(15)
    except (OSError, ValueError, KeyError, subprocess.TimeoutExpired) as exc:
        raise Failed(f"its MCP server does not do what Claude asks of it: {type(exc).__name__}: {exc}") from None
    finally:
        late.cancel()
        _end(process)
        process.wait()
        for stream in (process.stdin, process.stdout, process.stderr):
            with contextlib.suppress(OSError):
                stream.close()
    _asked(port, secret, "/control/settings", json.dumps({"by": "openrouter"}).encode())
    return {"claude": "found the service and answered"}


def weights_here() -> Path | None:
    """The files for speech, if this Mac has them. They are only copied, and never fetched."""
    hub = Path.home() / ".cache" / "huggingface" / "hub"
    return hub if (hub / "models--Systran--faster-whisper-base.en").is_dir() else None


def tried(app: Path) -> dict:
    look(app)
    facts = {"without_speech_files": rehearse(app)}
    weights = weights_here()
    facts["with_speech_files"] = rehearse(app, weights) if weights else "not tried: this Mac has none"
    return facts


# ---------------------------------------------------------------------------- packing it

def uv(*command, **how) -> str:
    return said("uv", *command, env={**os.environ, "UV_PYTHON_INSTALL_DIR": str(BUILDS / "tools" / "python")}, **how)


def lock() -> None:
    uv("pip", "compile", "packing/requirements.in", "--override", "packing/left-out.txt", "--python-version", PYTHON, "--python-platform", "aarch64-apple-darwin", "--generate-hashes",
       "--no-annotate", "--no-header", "--upgrade", "-q", "-o", "packing/requirements.txt", cwd=SERVER)


def pinned(text: str) -> dict[str, str]:
    return dict(re.findall(r"^([A-Za-z0-9._-]+)==([^\s\\;]+)", text, re.M))


def notices(packages: Path, into: Path, python: Path) -> list[str]:
    """The licences of all that is packed. Whose are not there is told, and is for somebody to look at before this is given to anyone."""
    parts, lacking = [], []
    for info in sorted(packages.glob("*.dist-info"), key=lambda each: each.name.lower()):
        name = info.name.removesuffix(".dist-info")
        what = name.rsplit("-", 1)[0].lower()
        if what.replace("_", "-") in TOOLS - {"pyinstaller"}:       # a part of that one is in the program
            continue
        # mostly beside what is said of it, now and then in the library itself, and of a few we have it from where they are made
        beside = [*info.rglob("*"), *(packages / what).glob("*"), PACKING / "licences" / f"{what}.txt"]
        texts = [each for each in sorted(beside) if each.is_file() and (re.match(r"(licen[cs]e|copying|notice|authors|thirdparty)", each.name, re.I) or each.parent.name == "licences" and each.parent.parent == PACKING)]
        licence = re.search(r"^License(?:-Expression)?: (.{1,120})$", (info / "METADATA").read_text(encoding="utf-8", errors="replace"), re.M)
        if not texts:
            lacking.append(name + (f" ({licence[1]})" if licence else ""))
        parts.append("\n\n".join([f"{'=' * 100}\n{name}" + (f"  {licence[1]}" if licence else ""), *(each.read_text(encoding="utf-8", errors="replace").strip() for each in texts)]))
    own = next(iter(sorted(python.rglob("LICENSE*"))), None)
    if own is None:
        lacking.append("Python itself")
    else:
        parts.insert(0, f"{'=' * 100}\nPython {PYTHON}\n\n{own.read_text(encoding='utf-8', errors='replace').strip()}")
    into.write_text("The service of ImagineVR is made with these, each under its own licence.\n\n" + "\n\n".join(parts) + "\n", encoding="utf-8")
    return lacking


def source(*folders: str) -> dict:
    """From what it is made: the revision, which of them it is, whether anything in these folders is not committed, and what is in each."""
    folders = folders or ("openrouter-api", "shared")
    changed = said("git", "status", "--porcelain", "--", *folders, "scripts", cwd=ROOT).strip()
    return {"revision": said("git", "rev-parse", "HEAD", cwd=ROOT).strip(), "number": int(said("git", "rev-list", "--count", "HEAD", cwd=ROOT)), "changed": bool(changed),
            "folders": {each: said("git", "rev-parse", f"HEAD:{each}", cwd=ROOT).strip() for each in folders}}


def is_of(place: Path, now: dict) -> bool:
    """Whether what is there was made of what is here now, and is still as it was made."""
    try:
        made = json.loads((place / "service.json").read_text(encoding="utf-8"))
        return not (made["changed"] or now["changed"]) and made["folders"] == now["folders"] and made["sha256"] == digest(place / f"{NAME}.app")
    except (OSError, ValueError, KeyError):
        return False


def digest(app: Path) -> str:
    """One number for all that is in it, and where, and whether it may be run."""
    whole = hashlib.sha256()
    for path in sorted(app.rglob("*"), key=lambda each: str(each.relative_to(app))):
        what = os.readlink(path).encode() if path.is_symlink() else hashlib.sha256(path.read_bytes()).digest() if path.is_file() else b""
        whole.update(json.dumps([str(path.relative_to(app)), path.is_symlink(), path.is_file() and os.access(path, os.X_OK)]).encode() + what)
    return whole.hexdigest()


def replace(new: Path, place: Path) -> None:
    """The new one is there or the old one still is, and nothing between the two is ever used."""
    old = place.with_name(place.name + ".old")
    shutil.rmtree(old, ignore_errors=True)
    if place.exists():
        place.rename(old)
    try:
        new.rename(place)
    except OSError:
        if old.exists():
            old.rename(place)
        raise
    shutil.rmtree(old, ignore_errors=True)


def pack(place: Path, version: str, identifier: str) -> dict:
    if sys.platform != "darwin" or os.uname().machine != "arm64":
        raise Failed("this packs for a Mac with Apple silicon, on one")
    asked, have = pinned((SERVER / "requirements.txt").read_text()), pinned((PACKING / "requirements.txt").read_text())
    if other := [f"{name} {version_}" for name, version_ in asked.items() if have.get(name) != version_]:
        raise Failed("openrouter-api/packing/requirements.txt is of another day than requirements.txt: " + ", ".join(other) + ". Run this with --lock, and look at what changed")
    of = source()
    place.parent.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="service-", dir=place.parent))
    try:
        print("fetching Python and the libraries", flush=True)
        uv("python", "install", "-q", PYTHON)
        uv("venv", "-q", "--managed-python", "--python", PYTHON, work / "venv")
        python = work / "venv" / "bin" / "python"
        uv("pip", "sync", "-q", "--python", python, "--require-hashes", PACKING / "requirements.txt")
        packages = next((work / "venv" / "lib").glob("python*/site-packages"))
        lacking = notices(packages, work / "NOTICES.txt", Path(said(python, "-c", "import sys; print(sys.base_prefix)").strip()))
        print("packing", flush=True)
        said(python, "-m", "PyInstaller", "--noconfirm", "--distpath", work / "new", "--workpath", work / "work", PACKING / "service.spec", cwd=SERVER,
             env={"PATH": "/usr/bin:/bin:/usr/sbin:/sbin", "HOME": str(work), "PYINSTALLER_CONFIG_DIR": str(work / "config"), "PYTHONDONTWRITEBYTECODE": "1", "PACK_VERSION": version,
                  "PACK_BUILD": str(of["number"]), "PACK_MINIMUM": MINIMUM, "PACK_ID": identifier, "PACK_NOTICES": str(work / "NOTICES.txt")})
        app = work / "new" / f"{NAME}.app"
        shutil.rmtree(work / "new" / NAME, ignore_errors=True)      # the same once more, without the app around it
        print("looking at it, and running it", flush=True)
        facts = tried(app)
        manifest = {
            **of, "version": version, "identifier": identifier, "minimum_macos": MINIMUM, "architecture": "arm64", "python": PYTHON,
            "contract": number(SERVER / "imagine" / "service.py", "CONTRACT"), "language": number(SERVER / "imagine" / "version.py", "LANGUAGE_VERSION"),
            "catalog": json.loads((SHARED / "catalog.json").read_text(encoding="utf-8"))["catalog_version"],
            "libraries": {name: version_ for name, version_ in have.items() if name not in TOOLS}, "requirements_sha256": hashlib.sha256((PACKING / "requirements.txt").read_bytes()).hexdigest(),
            "megabytes": round(sum(each.lstat().st_size for each in app.rglob("*") if not each.is_dir()) / 1e6), "sha256": digest(app), "signed": "ad hoc", "licences_missing": lacking,
            "rehearsed": facts, "at": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        }
        (work / "new" / "service.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
        replace(work / "new", place)
        return manifest
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main() -> int:
    asks = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    asks.add_argument("--check", type=Path, metavar="APP", help="looks at one that is there, and changes nothing")
    asks.add_argument("--if-needed", action="store_true", help="does nothing if the one that is there is of this source")
    asks.add_argument("--lock", action="store_true", help="resolves what is packed anew")
    asks.add_argument("--out", type=Path, default=BUILDS / "service")
    asks.add_argument("--version", default="0.1.0")
    asks.add_argument("--identifier", default=IDENTIFIER)
    given = asks.parse_args()
    try:
        if given.lock:
            lock()
        elif given.check:
            print(json.dumps(tried(given.check.resolve()), indent=1))
        elif given.if_needed and is_of(given.out.resolve(), source()):
            print(f"{given.out / NAME}.app is of this source already")
        else:
            made = pack(given.out.resolve(), given.version, given.identifier)
            print(json.dumps({name: made[name] for name in ("revision", "changed", "megabytes", "minimum_macos", "licences_missing", "rehearsed", "sha256")}, indent=1))
            print(given.out / f"{NAME}.app")
    except Failed as exc:
        print(f"NOT PACKED: {exc}" if not given.check else f"NOT GOOD: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
