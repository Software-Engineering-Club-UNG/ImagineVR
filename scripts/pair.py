#!/usr/bin/env python3
"""Makes one pair of the Mac app and the headset app that are of one source, and only then calls it the latest: docs/desktop-service.md, "Pairing".

    scripts/check.sh pair                                    what `check.sh app` and `check.sh apk beta` have made, with the evidence
    python3 scripts/pair.py --record play play.xml           puts down what a run of tests said, for the revision that is checked out
    python3 scripts/pair.py --record server report.txt --passed 3215 --failed 0

It comes out in client/Builds/pairs/<version>-<number>-<revision>, a folder of its own: the Mac app, its zip, the APK, pair.json,
INSTALL.md, the papers of docs/play and SHA256SUMS. client/Builds/pairs/latest.json names the last one that passed, and is changed at the very end, in one step.
Nothing is published, and nothing that is there is written over. It needs the weights for speech of this Mac, and fetches nothing.
"""

from __future__ import annotations

import argparse
import contextlib
import fcntl
import hashlib
import json
import os
import re
import shutil
import struct
import sys
import tempfile
import time
import xml.etree.ElementTree as ElementTree
import zipfile
from datetime import datetime
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import pack_app  # noqa: E402
import pack_service  # noqa: E402
from pack_service import BUILDS, NAME, ROOT, Failed, about, digest, said  # noqa: E402

STAMP = "imaginevr-build.json"          # ImagineEditor writes it into StreamingAssets, for both builds
IN_APK = f"assets/{STAMP}"
IN_APP = Path("Contents") / "Resources" / "Data" / "StreamingAssets" / STAMP
MAC, QUEST = "com.Hacklanta.ImagineVR.beta", "com.hacklanta.imaginevr.beta"
LIBRARIES = ("libil2cpp.so", "libunity.so", "libopenxr_loader.so")
PERMISSIONS = ("android.permission.INTERNET", "android.permission.RECORD_AUDIO")
ANDROID = 32                            # the least a headset needs, as ImagineEditor sets it
TESTS = ("server", "scripts", "play")   # without each of these for this revision there is no pair
HARDWARE = {"quest": "On a Quest 3S", "mac": "On a Mac, by hand", "both": "The headset with the Mac"}
PAPERS = ("START-HERE.md", "TEST-CHECKLIST.md", "KNOWN-ISSUES.md", "RELEASE-NOTES.md")       # for whoever tries it, out of docs/play as they are in the revision
EARLY = 120                             # seconds by which two clocks may differ


# ---------------------------------------------------------------------------- what the source says

def git(*command) -> str:
    return said("git", *command, cwd=ROOT).strip()


def of_source(revision: str) -> dict:
    """What anything built of this revision has to say of itself. It has to be the source that is checked out, as far as that is built."""
    if not re.fullmatch(r"[0-9a-f]{40}", str(revision)):
        raise Failed(f"the Mac app: app.json names no revision: {revision!r}")
    try:
        folders = {each: git("rev-parse", f"{revision}:{each}") for each in pack_app.FOLDERS}
    except Failed:
        raise Failed(f"the Mac app: it says it is of {revision[:8]}, which is not in this checkout") from None
    if moved := [each for each, tree in folders.items() if git("rev-parse", f"HEAD:{each}") != tree]:
        raise Failed(f"both apps are stale: {', '.join(moved)} changed after {revision[:8]}, of which the Mac app is. Build both again")
    if changed := git("status", "--porcelain", "--", "openrouter-api", "shared", "scripts"):
        raise Failed("there are changes that are not committed, so nothing can be held against this source:\n" + changed)

    def shown(path: str) -> str:
        return git("show", f"{revision}:{path}")

    return {"revision": revision, "number": int(git("rev-list", "--count", revision)), "folders": folders, "committed": int(git("show", "-s", "--format=%ct", revision)),
            "catalog": shown("client/Assets/ImagineVR/Resources/CatalogVersion.txt"),
            "language": int(re.search(r"^LANGUAGE_VERSION = (\d+)$", shown("openrouter-api/imagine/version.py"), re.M)[1]),
            "protocol": int(re.search(r"^SPEAKS = \(\d+, (\d+)\)", shown("openrouter-api/imagine/pairing.py"), re.M)[1])}


# ---------------------------------------------------------------------------- the APK, read with Python alone

_NAMES = {0x01010003: "name", 0x0101000F: "debuggable", 0x0101020C: "minSdkVersion", 0x0101021B: "versionCode", 0x0101021C: "versionName", 0x01010270: "targetSdkVersion"}


def _strings(chunk: bytes) -> list[str]:
    count, _, flags, start = struct.unpack_from("<IIII", chunk, 8)
    found = []
    for offset in struct.unpack_from(f"<{count}I", chunk, 28):
        at = start + offset
        if flags & 0x100:       # UTF-8: the length in letters, then in bytes, each in one byte or two
            at += 2 if chunk[at] & 0x80 else 1
            size = chunk[at]
            if size & 0x80:
                at, size = at + 1, (size & 0x7F) << 8 | chunk[at + 1]
            found.append(chunk[at + 1:at + 1 + size].decode("utf-8", errors="replace"))
        else:
            size = struct.unpack_from("<H", chunk, at)[0]
            if size & 0x8000:
                at, size = at + 2, (size & 0x7FFF) << 16 | struct.unpack_from("<H", chunk, at + 2)[0]
            found.append(chunk[at + 2:at + 2 + size * 2].decode("utf-16-le", errors="replace"))
    return found


def elements(binary: bytes):
    """Each element of a binary AndroidManifest.xml, as its tag and what it says of itself."""
    if len(binary) < 8 or struct.unpack_from("<H", binary)[0] != 0x0003:
        raise ValueError("not a binary manifest")
    at, strings, ids = 8, [], []
    while at + 8 <= len(binary):
        kind, head, size = struct.unpack_from("<HHI", binary, at)
        if size < 8 or at + size > len(binary):
            raise ValueError("the binary manifest is cut short")
        chunk = binary[at:at + size]
        if kind == 0x0001:
            strings = _strings(chunk)
        elif kind == 0x0180:
            ids = struct.unpack_from(f"<{(size - head) // 4}I", chunk, head)
        elif kind == 0x0102:
            name, first, each, count = struct.unpack_from("<IHHH", chunk, head + 4)
            said_of = {}
            for index in range(count):
                _, key, raw, _, _, form, value = struct.unpack_from("<IIIHBBI", chunk, head + first + index * each)
                word = _NAMES.get(ids[key] if key < len(ids) else 0, strings[key])
                said_of[word] = strings[value] if form == 0x03 else strings[raw] if raw != 0xFFFFFFFF else value != 0 if form == 0x12 else value
            yield strings[name], said_of
        at += size


def signed(apk: Path) -> bool:
    """Whether it has a signing block, without which no headset installs it. Whether the signature holds is not looked at."""
    with apk.open("rb") as file:
        file.seek(max(0, apk.stat().st_size - 65557))
        tail = file.read()
        end = tail.rfind(b"PK\x05\x06")
        if end < 0:
            return False
        directory = struct.unpack_from("<I", tail, end + 16)[0]
        file.seek(max(0, directory - 16))
        return file.read(16) == b"APK Sig Block 42"


def read_apk(apk: Path) -> dict:
    try:
        with zipfile.ZipFile(apk) as archive:
            if bad := archive.testzip():
                raise Failed(f"the Quest app: checksum mismatch: {bad} in {apk.name} is damaged")
            names = archive.namelist()
            found = list(elements(archive.read("AndroidManifest.xml")))
            libraries, other = {}, []
            for name in names:
                if name.startswith("lib/") and name.endswith(".so"):
                    _, abi, library = name.split("/", 2)
                    with archive.open(name) as file:
                        head = file.read(20)
                    if abi != "arm64-v8a" or head[:5] != b"\x7fELF\x02" or struct.unpack_from("<H", head, 18)[0] != 183:
                        other.append(name)
                    else:
                        libraries[library] = archive.getinfo(name).file_size
            stamp = archive.read(IN_APK) if IN_APK in names else None
    except (OSError, zipfile.BadZipFile, KeyError, ValueError, IndexError, struct.error, EOFError) as exc:
        raise Failed(f"the Quest app: {apk} cannot be read as an APK ({type(exc).__name__}: {exc})") from None
    first = {tag: facts for tag, facts in reversed(found)}
    return {"package": first.get("manifest", {}).get("package"), "version": str(first.get("manifest", {}).get("versionName")), "code": first.get("manifest", {}).get("versionCode"),
            "minimum_android": first.get("uses-sdk", {}).get("minSdkVersion"), "target_android": first.get("uses-sdk", {}).get("targetSdkVersion"),
            "permissions": sorted(facts.get("name", "") for tag, facts in found if tag == "uses-permission"),
            "needs": sorted(facts.get("name", "") for tag, facts in found if tag == "uses-feature" and facts.get("required", True)), "libraries": sorted(libraries), "wrong_libraries": other,
            "stamp": stamp, "signed": signed(apk)}


# ---------------------------------------------------------------------------- what is wrong with the two

def stamp_faults(raw: bytes | None, of: dict, where: str) -> list[str]:
    """`raw`: what an app says of the source it was built of."""
    if raw is None:
        return [f"{where}: it does not say what it was built of ({STAMP} is not in it)"]
    try:
        stamp = json.loads(raw)
        built = datetime.fromisoformat(stamp["built"]).timestamp()
        stamp["revision"], stamp["changed"], stamp["protocol"], stamp["catalog"], stamp["language"]
    except (ValueError, KeyError, TypeError):
        return [f"{where}: {STAMP} cannot be read: it needs revision, changed, protocol, catalog, language and built"]
    faults = [f"{where}: another {word}: it was built with {stamp[word]}, and this pair is of {of[word]}" for word in ("revision", "protocol", "catalog", "language") if stamp[word] != of[word]]
    if stamp["changed"] is not False:
        faults.append(f"{where}: stale: it was built from a tree with changes")
    if built < of["committed"] - EARLY:
        faults.append(f"{where}: stale: it was built at {stamp['built']}, before the revision that it claims was committed")
    if built > time.time() + EARLY:
        faults.append(f"{where}: {STAMP} says it was built in the future: {stamp['built']}")
    return faults


def apk_faults(apk: Path, facts: dict, of: dict, version: str) -> list[str]:
    where = "the Quest app"
    faults = stamp_faults(facts["stamp"], of, where)
    if apk.stat().st_mtime < of["committed"] - EARLY:
        faults.append(f"{where}: stale: {apk.name} was written before the revision that it claims was committed")
    if facts["package"] != QUEST:
        faults.append(f"{where}: wrong package name: {facts['package']}, and not {QUEST}")
    if facts["version"] != version:
        faults.append(f"{where}: it is version {facts['version']}, and the Mac app is {version}")
    if facts["minimum_android"] != ANDROID:
        faults.append(f"{where}: it asks for Android {facts['minimum_android']} at the least, and not {ANDROID}")
    faults += [f"{where}: it does not ask for {each}" for each in PERMISSIONS if each not in facts["permissions"]]
    # Unity asks for the eyes of whoever wears it as soon as the Quest Pro is among the headsets that it builds for: a Quest 3S can't see them
    faults += [f"{where}: it cannot do without {each}, which a Quest 3S has not" for each in facts["needs"] if "eye_tracking" in each]
    faults += [f"{where}: wrong architecture: {each} is not for arm64-v8a" for each in facts["wrong_libraries"]]
    faults += [f"{where}: a dependency is missing: lib/arm64-v8a/{each}" for each in LIBRARIES if each not in facts["libraries"]]
    if not facts["signed"]:
        faults.append(f"{where}: it is not signed, and would not install")
    beside = apk.with_name(apk.name + ".sha256")
    if beside.exists() and beside.read_text().split()[:1] != [file_sum(apk)]:
        faults.append(f"{where}: checksum mismatch: {apk.name} is not what {beside.name} says")
    return faults


def app_faults(app: Path, manifest: dict, of: dict) -> list[str]:
    where, helper = "the Mac app", app / pack_app.HELPER
    if not app.is_dir():
        return [f"{where}: there is no {app}"]
    faults = []
    try:
        facts, service = about(app), manifest["service"]
        for says, have, want in (("app.json: it was packed with changes that are not committed", manifest["changed"], False), ("app.json: it was packed as a trial", manifest["trial"], False),
                                 ("wrong package name", facts.get("CFBundleIdentifier"), MAC), ("wrong package name in app.json", manifest["identifier"], MAC),
                                 ("wrong architecture in app.json", manifest["architecture"], "arm64"), ("another revision: its build number", facts.get("CFBundleVersion"), str(of["number"])),
                                 ("another version than app.json says", facts.get("CFBundleShortVersionString"), manifest["version"]),
                                 ("another revision: its folders", manifest["folders"], of["folders"]),
                                 ("another revision: the folders of its service", service["folders"], {each: of["folders"][each] for each in ("openrouter-api", "shared")}),
                                 ("its service was packed with changes", service["changed"], False), ("another catalog in its service", service["catalog"], of["catalog"]),
                                 ("another language in its service", service["language"], of["language"])):
            if have != want:
                faults.append(f"{where}: {says}" + (f": {have}, and not {want}" if isinstance(want, str | int) and not isinstance(want, bool) else ""))
        if not helper.is_dir():
            return faults + [f"{where}: a dependency is missing: {pack_app.HELPER}"]
        faults += [f"{where}: its service: {each}" for each in pack_service.file_faults(helper)]
        if digest(helper) != service["sha256"]:
            faults.append(f"{where}: checksum mismatch: its service is not the one that app.json names")
        if digest(app) != manifest["sha256"]:
            faults.append(f"{where}: checksum mismatch: it is not the app that app.json names")
        faults += stamp_faults((app / IN_APP).read_bytes() if (app / IN_APP).is_file() else None, of, where)
        said("codesign", "--verify", "--strict", helper)        # what is inside before what holds it
        pack_app.look(app)
    except Failed as exc:
        faults.append(f"{where}: {exc}")
    except (KeyError, TypeError) as exc:
        faults.append(f"{where}: app.json lacks {exc}")
    return faults


# ---------------------------------------------------------------------------- evidence

def file_sum(path: Path) -> str:
    whole = hashlib.sha256()
    with path.open("rb") as file:
        while some := file.read(1 << 20):
            whole.update(some)
    return whole.hexdigest()


def record(evidence: Path, check: str, report: Path, passed: int | None = None, failed: int | None = None) -> dict:
    """Puts down what a run of tests said. It is for the revision that is checked out: right after the run, with nothing changed."""
    if changed := git("status", "--porcelain", "--", "openrouter-api", "shared", "scripts"):
        raise Failed("there are changes that are not committed, so it cannot be said what was tested:\n" + changed)
    if report.suffix == ".xml":
        try:
            run = ElementTree.parse(report).getroot()
            passed, failed = int(run.get("passed")), int(run.get("failed"))
        except (OSError, ElementTree.ParseError, TypeError, ValueError):
            raise Failed(f"{report} is no result of a Unity test run") from None
    if passed is None or failed is None:
        raise Failed("say how many passed and failed: --passed N --failed N")
    evidence.mkdir(parents=True, exist_ok=True)
    kept = evidence / f"{check}{report.suffix or '.txt'}"
    shutil.copyfile(report, kept)
    found = {"check": check, "revision": git("rev-parse", "HEAD"), "passed": passed, "failed": failed, "report": kept.name, "sha256": file_sum(kept), "at": time.strftime("%Y-%m-%dT%H:%M:%S%z")}
    (evidence / f"{check}.json").write_text(json.dumps(found, indent=1) + "\n", encoding="utf-8")
    return found


def read_evidence(evidence: Path, of: dict) -> tuple[dict, list, list[str], list[Path]]:
    """The test runs and what was tried on hardware, for this revision, with what is missing of the runs, and the files of all that."""
    tests, hardware, faults, files = {}, [], [], []
    for check in TESTS:
        path = evidence / f"{check}.json"
        try:
            found = json.loads(path.read_text(encoding="utf-8"))
            report = evidence / Path(found["report"]).name
            if found["revision"] != of["revision"]:
                faults.append(f"required evidence is missing: the {check} tests were run at {str(found['revision'])[:8]}, and not at {of['revision'][:8]}")
            elif found["failed"] != 0 or found["passed"] < 1:
                faults.append(f"required evidence: the {check} tests have {found['failed']} failed and {found['passed']} passed")
            elif not report.is_file() or file_sum(report) != found["sha256"]:
                faults.append(f"checksum mismatch: the report of the {check} tests is not the one that was put down")
            else:
                tests[check] = found
                files += [path, report]
        except (OSError, ValueError, KeyError, TypeError):
            faults.append(f"required evidence is missing: the {check} tests ({path})")
    for path in sorted(evidence.glob("hardware*.json")):
        try:
            found = json.loads(path.read_text(encoding="utf-8"))
            if found["revision"] == of["revision"] and found["device"] in HARDWARE and found["observed"].strip() and found["at"]:
                hardware.append(found)
                files.append(path)
        except (OSError, ValueError, KeyError, TypeError, AttributeError):
            faults.append(f"{path.name} cannot be read: it needs revision, device ({', '.join(HARDWARE)}), observed and at")
    return tests, hardware, faults, files


# ---------------------------------------------------------------------------- putting the pair together

def zipped(app: Path, into: Path) -> None:
    said("ditto", "-c", "-k", "--keepParent", "--sequesterRsrc", app, into)


def unzipped(archive: Path, into: Path) -> None:
    said("ditto", "-x", "-k", archive, into)


def try_out(app: Path) -> dict:
    """The app as it comes out of the zip: whole, started as on another Mac, and its service hearing and answering a request."""
    pack_app.look(app)
    facts = {"app": pack_app.rehearse(app)}
    if not (weights := pack_service.weights_here()):
        raise Failed("required evidence is missing: this Mac has no weights for speech, so local speech cannot be tried (nothing is fetched here)")
    facts["service_with_speech"] = pack_service.rehearse(app / pack_app.HELPER, weights)
    return facts


def notes(pair: dict) -> str:
    quest, mac, files = pair["quest"], pair["mac"], pair["files"]
    hardware = []
    for device, words in HARDWARE.items():
        found = [each for each in pair["hardware"] if each["device"] == device]
        hardware += [f"- {words}: " + ("; ".join(f"{each['observed'].strip()} ({each['at']})" for each in found) if found else "**not tried** with this revision.")]
    lacking = mac["licences_missing"]
    return "\n".join([
        f"# ImagineVR beta {pair['version']}", "",
        f"Revision `{pair['revision']}`, protocol {pair['protocol']}, catalog {pair['catalog']}, language {pair['language']}. Made {pair['at']}. Not published.", "",
        "This is how to install it. Then go on with [START-HERE.md](START-HERE.md). [TEST-CHECKLIST.md](TEST-CHECKLIST.md) says what to look at, and",
        "[KNOWN-ISSUES.md](KNOWN-ISSUES.md) what is missing.", "",
        "## Install on the Mac", "",
        f"Apple silicon, macOS {mac['minimum_macos']} or later. Unpack `{files['mac']}` (double-click) and open **{mac['name']}**.",
        "It is signed ad hoc and not notarized: it is meant for the Mac that made it. Do not turn off the protection of macOS to open it elsewhere.",
        "It asks to find devices on your network: that is how the headset is found.", "",
        "## Install on the Quest 3S", "",
        f"Developer mode on the headset, and a cable to the Mac: `adb install -r {files['quest']}`. It installs as `{quest['package']}`, beside any other",
        "ImagineVR, whose saves it does not touch. It is under Unknown Sources.",
        f"It asks for: {', '.join(each.rsplit('.', 1)[-1] for each in quest['permissions'])}.", "",
        "## What was tried, and what was not", "",
        *[f"- {name} tests: {each['passed']} passed, {each['failed']} failed ({each['at']})." for name, each in pair["tests"].items()],
        "- The app out of the zip, on the Mac that made it: started with no network and nothing of a developer's, its service up and gone again; speech loaded,",
        "  a spoken request heard. No model was asked: building with a model is **not tried** in this package.",
        "- The APK was read, not run: package, version, permissions, libraries and what it was built of. Its signature is there and was not verified.",
        *hardware, "",
        "## Not known yet", "",
        "- How it looks, sounds and performs in the headset, and anything that needs a camera, hands or a microphone on a Quest, unless said above.",
        "- A Mac other than the one that made it, a clean user account there, and the prompts that macOS shows on the first start.",
        *([f"- Licences that are still to be found before this is given to anyone: {', '.join(lacking)}."] if lacking else []), "",
        "## Checksums", "",
        "`shasum -a 256 -c SHA256SUMS` in this folder.", "",
        *[f"    {value}  {name}" for name, value in pair["sha256"].items()],
        f"    {mac['app_sha256']}  {mac['name']}.app (all that is in it: scripts/pack_service.py, digest)", ""])


def _write_pointer(path: Path, what: dict) -> None:
    """In one step: it is the new one or still the old one."""
    made = path.with_name(path.name + ".new")
    with made.open("w", encoding="utf-8") as file:
        file.write(json.dumps(what, indent=1) + "\n")
        file.flush()
        os.fsync(file.fileno())
    os.replace(made, path)


@contextlib.contextmanager
def alone(place: Path):
    """One pairing at a time there, so that what a killed one has left is known to be nobody's, and can go."""
    place.mkdir(parents=True, exist_ok=True)
    with (place / ".lock").open("w") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            raise Failed(f"another pairing is under way in {place}") from None
        for left in place.glob(".staging-*"):
            shutil.rmtree(left, ignore_errors=True)
        (place / "latest.json.new").unlink(missing_ok=True)
        yield


def pair(mac: Path, apk: Path, evidence: Path, place: Path) -> dict:
    with alone(place):
        try:
            manifest = json.loads((mac / "app.json").read_text(encoding="utf-8"))
            app = mac / f"{manifest['name']}.app"
            version = str(manifest["version"])
        except (OSError, ValueError, KeyError, TypeError):
            raise Failed(f"the Mac app: there is no app.json of a packed app in {mac}: scripts/check.sh app") from None
        if not apk.is_file():
            raise Failed(f"the Quest app: there is no {apk}: scripts/check.sh apk beta")
        of = of_source(manifest.get("revision"))
        name = f"{version}-{of['number']}-{of['revision'][:8]}"
        if not re.fullmatch(r"[0-9A-Za-z.+_-]+", name) or name.startswith("."):
            raise Failed(f"the Mac app: {version!r} is no version that can name a folder")
        final = place / name
        if os.path.lexists(final):
            raise Failed(f"{final} is there already, and nothing is written over. If it is not the one that latest.json names, look at it and remove it yourself")

        work = Path(tempfile.mkdtemp(prefix=".staging-", dir=place))
        try:
            staged = work / name
            staged.mkdir()
            names = {"mac": f"ImagineVR-mac-{name}.zip", "quest": f"ImagineVR-quest-{name}.apk"}
            # what is looked at is the copy that is handed over, and the source of it may change meanwhile
            if app.is_dir():
                said("cp", "-cRp", app, staged / app.name)
            shutil.copy2(apk, staged / names["quest"])          # its date too, which tells a stale one
            for each in PAPERS:
                (staged / each).write_text(said("git", "show", f"{of['revision']}:docs/play/{each}", cwd=ROOT), encoding="utf-8")
            if (beside := apk.with_name(apk.name + ".sha256")).exists():
                shutil.copy2(beside, staged / (names["quest"] + ".sha256"))

            print("looking at the two", flush=True)
            tests, hardware, faults, files = read_evidence(evidence, of)
            quest = read_apk(staged / names["quest"])
            faults = app_faults(staged / app.name, manifest, of) + apk_faults(staged / names["quest"], quest, of, version) + faults
            if faults:
                raise Failed("\n".join(faults[:40]))
            (staged / (names["quest"] + ".sha256")).unlink(missing_ok=True)

            print("making the zip, unpacking it elsewhere, and trying what comes out", flush=True)
            zipped(staged / app.name, staged / names["mac"])
            unzipped(staged / names["mac"], work / "unpacked")
            out = work / "unpacked" / app.name
            if not out.is_dir() or digest(out) != manifest["sha256"]:
                raise Failed("the zip: what comes out of it is not the app that went in (a file, a right to run one, or a link)")
            tried = try_out(out)
            if digest(out) != manifest["sha256"] or digest(staged / app.name) != manifest["sha256"]:
                raise Failed("the Mac app: it was changed while it was tried")

            (staged / "evidence").mkdir()
            for each in files:
                shutil.copyfile(each, staged / "evidence" / each.name)
            quest.pop("stamp")
            quest.pop("wrong_libraries")
            made = {
                "version": name, "at": time.strftime("%Y-%m-%dT%H:%M:%S%z"), **{word: of[word] for word in ("revision", "number", "protocol", "catalog", "language", "folders")},
                "files": names, "mac": {"name": manifest["name"], "identifier": MAC, "minimum_macos": manifest["minimum_macos"], "app_sha256": manifest["sha256"], "signed": "ad hoc",
                                        "licences_missing": manifest["service"].get("licences_missing", [])},
                "quest": quest, "tests": tests, "hardware": hardware, "tried": tried, "published": False,
            }
            made["sha256"] = {each: file_sum(staged / each) for each in [*names.values(), *(f"evidence/{one.name}" for one in files)]}
            (staged / "pair.json").write_text(json.dumps(made, indent=1) + "\n", encoding="utf-8")
            (staged / "INSTALL.md").write_text(notes(made), encoding="utf-8")
            sums = made["sha256"] | {each: file_sum(staged / each) for each in ("pair.json", "INSTALL.md", *PAPERS)}
            (staged / "SHA256SUMS").write_text("".join(f"{value}  {each}\n" for each, value in sums.items()), encoding="utf-8")
            if any(file_sum(staged / each) != value for each, value in sums.items()):
                raise Failed("checksum mismatch: a file of the pair is not what was just written")

            os.rename(staged, final)
            try:
                _write_pointer(place / "latest.json", {"version": name, "revision": of["revision"], "pair_sha256": sums["pair.json"], "at": made["at"]})
            except BaseException:
                shutil.rmtree(final, ignore_errors=True)
                raise
            return made
        except OSError as exc:
            raise Failed(f"it could not be put together: {exc}") from None
        finally:
            shutil.rmtree(work, ignore_errors=True)
            (place / "latest.json.new").unlink(missing_ok=True)


def main() -> int:
    asks = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    asks.add_argument("--mac", type=Path, default=BUILDS / "mac", help="what pack_app.py made")
    asks.add_argument("--apk", type=Path, default=BUILDS / "ImagineVR-beta.apk")
    asks.add_argument("--evidence", type=Path, default=BUILDS / "evidence")
    asks.add_argument("--out", type=Path, default=BUILDS / "pairs")
    asks.add_argument("--record", nargs=2, metavar=("CHECK", "REPORT"), help=f"puts down a run of tests: {', '.join(TESTS)}")
    asks.add_argument("--passed", type=int)
    asks.add_argument("--failed", type=int)
    given = asks.parse_args()
    try:
        if given.record:
            check, report = given.record
            if check not in TESTS:
                asks.error(f"there is no check called {check}: {', '.join(TESTS)}")
            print(json.dumps(record(given.evidence.resolve(), check, Path(report).resolve(), given.passed, given.failed), indent=1))
            return 0
        made = pair(given.mac.resolve(), given.apk.resolve(), given.evidence.resolve(), given.out.resolve())
    except (Failed, OSError) as exc:
        print(f"NOT PAIRED: {exc}", file=sys.stderr)
        return 1
    print((given.out / made["version"] / "INSTALL.md").read_text(encoding="utf-8"))
    print(given.out / made["version"])
    return 0


if __name__ == "__main__":
    sys.exit(main())
