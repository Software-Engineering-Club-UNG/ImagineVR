#!/usr/bin/env python3
"""Puts the service into the Mac app that Unity has built, and tries out the whole as somebody opens it: docs/desktop-service.md, "Packing it".

    scripts/check.sh app                                      builds both, and then does this
    python3 scripts/pack_app.py client/Builds/ImagineVR-beta.app       with an app and a service that are there

It comes out in client/Builds/mac, with app.json that says what it is made of. Only one that passes takes the place of the last.
What is tried is a copy with an identifier of its own, because macOS keeps preferences by that: nothing of the user's is read or written.
"""

from __future__ import annotations

import argparse
import json
import os
import plistlib
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import unicodedata
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from pack_service import BUILDS, MINIMUM, NAME, NEVER, ROOT, SHARED, Failed, _version, about, digest, is_of, native_faults, natives, replace, said, source  # noqa: E402
from pack_service import walls  # noqa: E402

FOLDERS = ("openrouter-api", "shared", "client/Assets", "client/Packages", "client/ProjectSettings")
FINDS = "ImagineVR finds your headset on your network, and lets it in when you pair it. Nothing goes further than that network."
HELPER = Path("Contents") / "Helpers" / f"{NAME}.app"
BUNDLE = Path("Contents") / "Resources" / "ImagineVR.mcpb"
SIZES = (16, 32, 128, 256, 512)
SYMBOLS = re.compile(rb"(RSDS.{20})(/[^\0]*/([^/\0]+\.pdb))(?=\0)", re.S)       # in the debug directory of an assembly
LINGERS = 15            # seconds that the service may take to go after the app


def program(app: Path) -> Path:
    return app / "Contents" / "MacOS" / about(app)["CFBundleExecutable"]


def sign(app: Path) -> None:
    """Ad hoc: enough on the Mac that made it. What is inside is signed already, and is not signed again."""
    said("codesign", "--force", "--sign", "-", app)


def icon(into: Path, work: Path) -> None:
    pictures = work / "icon.iconset"
    pictures.mkdir()
    for size in SIZES:
        for times, name in ((1, f"icon_{size}x{size}.png"), (2, f"icon_{size}x{size}@2x.png")):
            said("sips", "-z", size * times, size * times, ROOT / "scripts" / "icons" / "mac.png", "--out", pictures / name)
    said("iconutil", "--convert", "icns", "--output", into, pictures)


def tidy(app: Path) -> None:
    """
    What Unity leaves in a player that is only true where it was built: code for Intel as well, and the folders in which its compilers
    worked. In a library that is the name it calls itself by, in a .NET assembly where its debug symbols were (they are not in the app).
    """
    for path in natives(app):
        if said("lipo", "-archs", path).split() != ["arm64"]:
            said("lipo", path, "-thin", "arm64", "-output", path)
        if (own := said("otool", "-D", path).splitlines()[1:]) and own[0].startswith("/"):
            said("install_name_tool", "-id", f"@rpath/{path.name}", path)
        sign(path)
    for path in app.rglob("*.dll"):
        was = path.read_bytes()
        now = SYMBOLS.sub(lambda found: found[1] + found[3].ljust(len(found[2]), b"\0"), was)
        if now != was:
            path.write_bytes(now)


def bundle(into: Path, app: str, version: str) -> None:
    """
    For the Claude app (#325): docs/desktop-service.md, "Who builds". It holds no program, only where the one of the app lies, which
    is in Applications (run from a passing place the app says that it has to be moved there first).
    """
    start = f"""#!/bin/sh
# Starts the MCP server of the ImagineVR that is on this Mac.
for apps in "/Applications" "$HOME/Applications"; do
  program="$apps/{app}/{HELPER}/Contents/MacOS/{NAME}"
  [ -x "$program" ] && exec "$program" mcp
done
echo "ImagineVR is not in Applications. Put {app} there, then try again." >&2
exit 1
"""
    manifest = {"manifest_version": "0.3", "name": "imaginevr", "display_name": "ImagineVR", "version": ".".join((version.split(".") + ["0", "0"])[:3]),
                "description": "Build in your ImagineVR world: Claude waits for what is wished there and writes it.", "author": {"name": "ImagineVR"},
                "server": {"type": "binary", "entry_point": "server/start.sh", "mcp_config": {"command": "/bin/sh", "args": ["${__dirname}/server/start.sh"]}},
                "tools_generated": True, "prompts_generated": True, "compatibility": {"platforms": ["darwin"]}}
    with zipfile.ZipFile(into, "w", zipfile.ZIP_DEFLATED) as out:
        for name, data in (("manifest.json", json.dumps(manifest, indent=1) + "\n"), ("server/start.sh", start)):
            entry = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))       # the same bytes from the same source
            entry.external_attr, entry.compress_type = 0o100755 << 16, zipfile.ZIP_DEFLATED
            out.writestr(entry, data)


def assemble(built: Path, service: Path, app: Path, work: Path, number: int) -> None:
    said("cp", "-cR", built, app)
    tidy(app)
    (app / HELPER).parent.mkdir(exist_ok=True)
    said("cp", "-cR", service, app / HELPER)
    facts = about(app)
    icon(app / "Contents" / "Resources" / "ImagineVR.icns", work)
    least = max(MINIMUM, facts.get("LSMinimumSystemVersion", "0"), key=_version)
    facts |= {"CFBundleIconFile": "ImagineVR.icns", "CFBundleVersion": str(number), "LSMinimumSystemVersion": least, "NSLocalNetworkUsageDescription": FINDS, "NSBonjourServices": ["_imaginevr._tcp"]}
    (app / "Contents" / "Info.plist").write_bytes(plistlib.dumps(facts))
    bundle(app / BUNDLE, app.name, facts.get("CFBundleShortVersionString", "1.0"))
    sign(app)


# ---------------------------------------------------------------------------- looking at it

def look(app: Path) -> None:
    facts, faults = about(app), []
    if not facts.get("CFBundleIdentifier", "").endswith(".beta"):
        faults.append(f"it calls itself {facts.get('CFBundleIdentifier')}, and would be taken for the app that somebody has")
    if about(app / HELPER).get("LSMinimumSystemVersion") and _version(about(app / HELPER)["LSMinimumSystemVersion"]) > _version(facts["LSMinimumSystemVersion"]):
        faults.append("the service needs a later macOS than the app says")
    catalog = json.loads((SHARED / "catalog.json").read_text(encoding="utf-8"))["catalog_version"]
    if json.loads((app / HELPER / "Contents" / "Resources" / "shared" / "catalog.json").read_text(encoding="utf-8"))["catalog_version"] != catalog:
        faults.append("the service in it has another catalog")
    if not (app / BUNDLE).is_file():
        faults.append("the bundle for the Claude app is not in it")
    home = str(Path.home()).encode()
    for path in sorted(app.rglob("*")):
        name = str(path.relative_to(app))
        if NEVER.search(name) or name.endswith((".pdb", ".mdb")) or "DoNotShip" in name:
            faults.append(f"{name} has no business in it")
        if path.is_symlink():
            if os.path.isabs(os.readlink(path)) or not path.resolve().is_relative_to(app.resolve()) or not path.exists():
                faults.append(f"{name} is a link that leads out of it, or nowhere")
        elif path.is_file() and home in path.read_bytes():
            faults.append(f"{name} has the folder of whoever packed it in it")
    faults += native_faults(app, facts["LSMinimumSystemVersion"])
    try:
        said("codesign", "--verify", "--deep", "--strict", app)
    except Failed as exc:
        faults.append(str(exc))
    if faults:
        raise Failed("\n".join(faults[:40]))


# ---------------------------------------------------------------------------- opening it

def _of(app: Path) -> dict[int, str]:
    """What runs out of this app, by its number. The system may write an accent in two ways, and Unity tells its service the other."""
    listed = unicodedata.normalize("NFC", subprocess.run(["ps", "-axo", "pid=,command="], capture_output=True, text=True).stdout)
    return {int(line.split(None, 1)[0]): line.split(None, 1)[1] for line in listed.splitlines() if unicodedata.normalize("NFC", str(app)) in line and "sandbox-exec" not in line}


def rehearse(app: Path, seconds: float = 60, steady: float = 5) -> dict:
    """
    Opened on a Mac where nobody has it yet, from a folder that may not be written to, without a network or anything of a developer's: its
    service has to come up out of the app itself and listen on this Mac alone, stay, and go when the app does, however that ended.
    """
    work = Path(tempfile.mkdtemp(prefix="imaginevr-app-")).resolve()
    there, home, log = work / "Ünser Ordner" / app.name, work / "home", work / "app.log"
    identifier, process = about(app)["CFBundleIdentifier"] + ".rehearsal", None
    try:
        there.parent.mkdir()
        home.mkdir()
        said("cp", "-cR", app, there)
        (there / "Contents" / "Info.plist").write_bytes(plistlib.dumps(about(there) | {"CFBundleIdentifier": identifier}))
        sign(there)
        said("chmod", "-R", "a-w", there)
        before, began = _tree(there), time.monotonic()
        process = subprocess.Popen(["/usr/bin/sandbox-exec", "-p", walls(work), str(program(there)), "-batchmode", "-logFile", str(log)], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                   stderr=subprocess.DEVNULL, cwd="/", env={"HOME": str(home), "CFFIXED_USER_HOME": str(home), "PATH": "/usr/bin:/bin"}, start_new_session=True)
        def words() -> str:
            return log.read_text(errors="replace") if log.exists() else ""

        def broke(why: str) -> Failed:
            told = [line for line in words().splitlines() if "The service" in line or "xception" in line]
            return Failed(why + (": " + " / ".join(told[:5]) if told else ""))

        doors, service = [], None
        while len(doors) < 2:
            if process.poll() is not None:
                raise broke(f"the app ended with {process.returncode}")
            if time.monotonic() - began > seconds:
                raise broke("its service did not come up")
            time.sleep(0.1)
            service = next((number for number, command in _of(there).items() if str(HELPER) in command), None)
            if service:
                heard = subprocess.run(["lsof", "-nP", "-a", "-p", str(service), "-iTCP", "-sTCP:LISTEN", "-Fn"], capture_output=True, text=True).stdout
                doors = re.findall(r"^n(\S+)$", heard, re.M)
        facts = {"service_s": round(time.monotonic() - began, 1), "doors": len(doors)}
        if beyond := [each for each in doors if not each.startswith("127.0.0.1:")]:
            raise Failed(f"it can be reached from outside before anybody has opened it: {beyond}")
        time.sleep(steady)
        if service not in _of(there) or process.poll() is not None:
            raise broke("it did not stay up")
        if faults := [line for line in words().splitlines() if line.startswith("The service: ") or "Exception" in line]:
            raise Failed("the app's log has " + " / ".join(faults[:5]))
        if after := [name for name, what in _tree(there).items() if what != before.get(name)]:
            raise Failed("it wrote into the app: " + ", ".join(sorted(after)[:5]))
        for each, command in _of(there).items():        # the app falls over, and has no time to tell its service
            if str(HELPER) not in command:
                os.kill(each, signal.SIGKILL)
        ended = time.monotonic()
        while _of(there) and time.monotonic() - ended < LINGERS:
            time.sleep(0.1)
        if left := _of(there):
            raise Failed(f"{len(left)} of its processes were still there {LINGERS} s after the app was gone")
        return facts | {"gone_s": round(time.monotonic() - ended, 1)}
    finally:
        for each in _of(there):
            try:
                os.kill(each, signal.SIGKILL)
            except ProcessLookupError:
                pass
        if process is not None:
            process.wait()
        subprocess.run(["defaults", "delete", identifier], capture_output=True)
        (Path.home() / "Library" / "Preferences" / f"{identifier}.plist").unlink(missing_ok=True)
        subprocess.run(["chmod", "-R", "u+w", str(work)], check=False)
        shutil.rmtree(work, ignore_errors=True)


def _tree(app: Path) -> dict:
    return {str(each.relative_to(app)): (each.lstat().st_mtime_ns, each.lstat().st_size) for each in app.rglob("*")}


def pack(built: Path, services: Path, place: Path, trial: bool, clean: str | None = None) -> dict:
    """`clean`: the revision at which nothing was changed before Unity built it. What is changed since then was Unity, which writes into some of its own files as it builds."""
    of = source(*FOLDERS)
    if not trial:
        if of["changed"] and of["revision"] != clean:
            raise Failed("there are changes that are not committed, so nobody could say what it is made of. (--trial packs it all the same, and says so)")
        if not is_of(services, source()):
            raise Failed(f"the service in {services} is not of this source: python3 scripts/pack_service.py")
    place.parent.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="mac-", dir=place.parent))
    try:
        app = work / "new" / f"{about(built)['CFBundleName']}.app"
        app.parent.mkdir()
        assemble(built, services / f"{NAME}.app", app, work, of["number"])
        print("looking at it, and opening it", flush=True)
        look(app)
        facts = rehearse(app)
        what = about(app)
        manifest = {**of, "changed": trial and of["changed"], "trial": trial, "name": what["CFBundleName"], "identifier": what["CFBundleIdentifier"], "version": what["CFBundleShortVersionString"], "minimum_macos": what["LSMinimumSystemVersion"],
                    "architecture": "arm64", "unity": (re.search(r"version (\S+)", what.get("CFBundleGetInfoString", "")) or [None, None])[1], "megabytes": round(sum(each.lstat().st_size for each in app.rglob("*") if not each.is_dir()) / 1e6),
                    "sha256": digest(app), "signed": "ad hoc", "service": json.loads((services / "service.json").read_text(encoding="utf-8")), "rehearsed": facts, "at": time.strftime("%Y-%m-%dT%H:%M:%S%z")}
        (work / "new" / "app.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
        replace(work / "new", place)
        return manifest
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main() -> int:
    asks = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    asks.add_argument("built", type=Path, nargs="?", help="what Unity has built")
    asks.add_argument("--ready", action="store_true", help="before a build: says the revision, or fails if anything is not committed")
    asks.add_argument("--clean-at", metavar="REVISION", help="what --ready said")
    asks.add_argument("--service", type=Path, default=BUILDS / "service")
    asks.add_argument("--out", type=Path, default=BUILDS / "mac")
    asks.add_argument("--trial", action="store_true", help="also with changes that are not committed")
    given = asks.parse_args()
    try:
        if given.ready:
            if (of := source(*FOLDERS))["changed"]:
                raise Failed("commit what is changed first, so that it can be said what the app is made of")
            print(of["revision"])
            return 0
        if given.built is None:
            asks.error("what has Unity built?")
        made = pack(given.built.resolve(), given.service.resolve(), given.out.resolve(), given.trial, given.clean_at)
    except Failed as exc:
        print(f"NOT PACKED: {exc}", file=sys.stderr)
        return 1
    print(json.dumps({name: made[name] for name in ("revision", "number", "trial", "identifier", "version", "minimum_macos", "megabytes", "rehearsed", "sha256")}, indent=1))
    print(given.out / f"{made['name']}.app")
    return 0


if __name__ == "__main__":
    sys.exit(main())
