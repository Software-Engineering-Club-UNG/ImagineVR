#!/usr/bin/env python3
"""pair.py with stand-ins for both apps: a good pair, and then one bad thing at a time. Nothing is built, and it is for a Mac:

    python3 scripts/test_pair.py
"""

from __future__ import annotations

import contextlib
import hashlib
import io
import json
import os
import plistlib
import re
import shutil
import signal
import struct
import subprocess
import sys
import tempfile
import time
import unittest
import zipfile
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

import pair as pairing  # noqa: E402
import pack_app  # noqa: E402
import pack_service  # noqa: E402
import test_pack  # noqa: E402
import test_pack_app  # noqa: E402

CATALOG = (pack_service.ROOT / "client" / "Assets" / "ImagineVR" / "Resources" / "CatalogVersion.txt").read_text().strip()
# the service as pack_app.py opens it (by the app's stand-in, with two doors) and as pack_service.py does (with a hello on its input)
SERVICE = test_pack.PLAYED.replace("#!/usr/bin/perl\n", "#!/usr/bin/perl\nif (@ARGV and $ARGV[0] ne 'mcp') { require IO::Socket::INET; my @doors = map { IO::Socket::INET->new(LocalAddr => '127.0.0.1', Listen => 5) or die } 1, 2; 1 while <STDIN>; exit }\n")
ANDROID_NS = "http://schemas.android.com/apk/res/android"


def manifest(package=pairing.QUEST, version="1.0", least=32, permissions=pairing.PERMISSIONS, utf8=True, features=()) -> bytes:
    """A binary AndroidManifest.xml, as aapt2 writes one."""
    words = ["versionCode", "versionName", "minSdkVersion", "name", "manifest", "uses-sdk", "uses-permission", "package", ANDROID_NS]
    ids = [0x0101021B, 0x0101021C, 0x0101020C, 0x01010003]

    def at(word: str) -> int:
        if word not in words:
            words.append(word)
        return words.index(word)

    def element(tag: str, *said) -> bytes:
        each = b""
        for name, value in said:
            text = isinstance(value, str)
            each += struct.pack("<IIIHBBI", 0xFFFFFFFF, at(name), at(value) if text else 0xFFFFFFFF, 8, 0, 0x03 if text else 0x10, at(value) if text else value)
        body = struct.pack("<IIIIHHHHHH", 1, 0xFFFFFFFF, 0xFFFFFFFF, at(tag), 20, 20, len(said), 0, 0, 0) + each
        return struct.pack("<HHI", 0x0102, 16, 8 + len(body)) + body

    found = element("manifest", ("versionCode", 1), ("versionName", version), ("package", package)) + element("uses-sdk", ("minSdkVersion", least))
    found += b"".join(element("uses-permission", ("name", each)) for each in permissions)
    found += b"".join(element("uses-feature", ("name", each), ("required", needed)) for each, needed in features)
    data, offsets = b"", []
    for word in words:
        offsets.append(len(data))
        data += bytes([len(word), len(word.encode())]) + word.encode() + b"\0" if utf8 else struct.pack("<H", len(word)) + word.encode("utf-16-le") + b"\0\0"
    data += b"\0" * (-len(data) % 4)
    start = 28 + 4 * len(words)
    pool = struct.pack("<HHIIIIII", 0x0001, 28, start + len(data), len(words), 0, 0x100 if utf8 else 0, start, 0) + struct.pack(f"<{len(words)}I", *offsets) + data
    resources = struct.pack(f"<HHI{len(ids)}I", 0x0180, 8, 8 + 4 * len(ids), *ids)
    return struct.pack("<HHI", 0x0003, 8, 8 + len(pool) + len(resources) + len(found)) + pool + resources + found


def library(machine: int = 183) -> bytes:
    return b"\x7fELF\x02\x01\x01" + bytes(11) + struct.pack("<H", machine) + bytes(200)


def apk(path: Path, stamp: dict | None, xml: bytes | None = None, libraries=pairing.LIBRARIES, abi="arm64-v8a", machine=183, sign=True) -> Path:
    with zipfile.ZipFile(path, "w") as archive:
        archive.writestr("AndroidManifest.xml", xml or manifest())
        for name in libraries:
            archive.writestr(f"lib/{abi}/{name}", library(machine))
        if stamp is not None:
            archive.writestr(pairing.IN_APK, json.dumps(stamp))
    if sign:        # a signing block where Android looks for it: just before the list of what is in the zip
        was = path.read_bytes()
        end = was.rindex(b"PK\x05\x06")
        directory = struct.unpack_from("<I", was, end + 16)[0]
        block = bytes(16) + b"APK Sig Block 42"
        path.write_bytes(was[:directory] + block + was[directory:end + 16] + struct.pack("<I", directory + len(block)) + was[end + 20:])
    return path


def tree(place: Path) -> dict:
    """All that is there, byte for byte: by the number of what is in each file."""
    return {str(each.relative_to(place)): (os.readlink(each) if each.is_symlink() else hashlib.sha256(each.read_bytes()).hexdigest() if each.is_file() else None) for each in place.rglob("*")}


@unittest.skipUnless(sys.platform == "darwin", "it packs for a Mac, on one")
class PairTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        """A checkout with what pair.py reads of it, a packed app of its revision, an APK of it, and the runs of tests."""
        cls.base = Path(tempfile.mkdtemp(prefix="pair-base-")).resolve()
        cls.addClassCleanup(shutil.rmtree, cls.base, True)
        repo = cls.base / "repo"
        for name, text in (("openrouter-api/imagine/version.py", "LANGUAGE_VERSION = 3\n"), ("openrouter-api/imagine/pairing.py", "SPEAKS = (1, 1)   # versions\n"),
                           ("client/Assets/ImagineVR/Resources/CatalogVersion.txt", CATALOG + "\n"), ("client/Packages/manifest.json", "{}"), ("client/ProjectSettings/a", "a"),
                           ("shared/a", "a"), ("scripts/a", "a"), (".gitignore", "client/Builds/\n"), *((f"docs/play/{each}", f"# {each}\n") for each in pairing.PAPERS)):
            (repo / name).parent.mkdir(parents=True, exist_ok=True)
            (repo / name).write_text(text)
        for command in (("init", "-q"), ("add", "."), ("-c", "user.name=a", "-c", "user.email=a@example.com", "-c", "commit.gpgsign=false", "commit", "-qm", "a")):
            pack_service.said("git", *command, cwd=repo)
        cls.revision = pack_service.said("git", "rev-parse", "HEAD", cwd=repo).strip()
        with mock.patch.object(pairing, "ROOT", repo):
            cls.of = pairing.of_source(cls.revision)
        cls.stamp = {"revision": cls.revision, "changed": False, "protocol": 1, "catalog": CATALOG, "language": 3, "built": time.strftime("%Y-%m-%dT%H:%M:%S%z")}
        cls.packed(cls.base / "mac", cls.stamp)
        apk(cls.base / "game.apk", cls.stamp)
        report = cls.base / "report.txt"
        report.write_text("all passed")
        with mock.patch.object(pairing, "ROOT", repo):
            for check in pairing.TESTS:
                pairing.record(cls.base / "evidence", check, report, 5, 0)

    @classmethod
    def packed(cls, place: Path, stamp: dict | None, how: str = "", service: str = "", identifier: str = pairing.MAC, intel: bool = False):
        """An app and its service that pack_app.py has put together, from stand-ins for what Unity and PyInstaller make."""
        work = Path(tempfile.mkdtemp(prefix="made-", dir=cls.base))
        built = work / "built.app"
        for folder in ("Contents/MacOS", "Contents/Resources/Data/StreamingAssets"):
            (built / folder).mkdir(parents=True)
        (built / "Contents" / "Info.plist").write_bytes(plistlib.dumps({"CFBundleExecutable": "Test", "CFBundleName": "Test Beta", "CFBundleIdentifier": identifier,
                                                                        "LSMinimumSystemVersion": "12.0", "CFBundleShortVersionString": "1.0"}))
        (built / "Contents" / "MacOS" / "Test").write_text(test_pack_app.APP % how)
        (built / "Contents" / "MacOS" / "Test").chmod(0o755)
        if stamp is not None:
            (built / pairing.IN_APP).write_text(json.dumps(stamp))
        helper = test_pack.PackTest.make(None, work / "services" / f"{pack_service.NAME}.app", service, "ready", "ready")
        # the stand-in speaks as one that has speech, and the folder that is given for the weights holds none
        shutil.copy(pack_service.SHARED / "catalog.json", helper / "Contents" / "Resources" / "shared" / "catalog.json")
        (helper / "Contents" / "MacOS" / pack_service.NAME).write_text(SERVICE % (service, "", "ready", "ready"))
        info = plistlib.loads((helper / "Contents" / "Info.plist").read_bytes()) | {"CFBundleExecutable": pack_service.NAME, "CFBundleIdentifier": "x.service"}
        (helper / "Contents" / "Info.plist").write_bytes(plistlib.dumps(info))
        if intel:       # a program of the system, which is for Intel as well
            (helper / "Contents" / "Frameworks").mkdir()
            shutil.copy("/usr/bin/true", helper / "Contents" / "Frameworks" / "both")
        pack_app.sign(helper)
        (work / "services" / "service.json").write_text(json.dumps({"changed": False, "folders": {each: cls.of["folders"][each] for each in ("openrouter-api", "shared")},
                                                                   "catalog": CATALOG, "language": 3, "sha256": pack_service.digest(helper), "licences_missing": []}))
        of = {"revision": cls.of["revision"], "number": cls.of["number"], "changed": False, "folders": cls.of["folders"]}
        with contextlib.redirect_stdout(io.StringIO()), mock.patch.multiple(pack_app, source=lambda *_: of, is_of=lambda *_: True, look=mock.Mock(), rehearse=mock.Mock(return_value={})):
            pack_app.pack(built, work / "services", place, False)
        shutil.rmtree(work)

    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="pair-test-")).resolve()
        self.addCleanup(shutil.rmtree, self.root, True)
        self.addCleanup(subprocess.run, ["pkill", "-9", "-f", f"{self.root.name}/tmp/"], capture_output=True)
        (self.root / "tmp").mkdir()
        for target, name, value in ((tempfile, "tempdir", str(self.root / "tmp")), (pairing, "ROOT", self.base / "repo")):
            own = mock.patch.object(target, name, value)
            own.start()
            self.addCleanup(own.stop)
        pack_service.said("cp", "-cRp", self.base / "mac", self.root / "mac")
        pack_service.said("cp", "-cRp", self.base / "evidence", self.root / "evidence")
        shutil.copy2(self.base / "game.apk", self.root / "game.apk")
        self.place = self.root / "pairs"
        self.app = self.root / "mac" / "Test Beta.app"

    def pair(self, weights: Path | None = pack_service.SHARED, **quick) -> dict:
        rehearse = pack_app.rehearse
        with contextlib.redirect_stdout(io.StringIO()), mock.patch.object(pack_service, "weights_here", lambda: weights), \
                mock.patch.object(pack_app, "rehearse", lambda app: rehearse(app, steady=0.3, **quick)):
            return pairing.pair(self.root / "mac", self.root / "game.apk", self.root / "evidence", self.place)

    def older(self):
        """The last good pair, as if it had been made of an earlier version, so that the next does not want its folder."""
        made = self.pair()
        last = self.place / "0.9-1-00000000"
        (self.place / made["version"]).rename(last)
        pointer = json.loads((self.place / "latest.json").read_text()) | {"version": last.name}
        (self.place / "latest.json").write_text(json.dumps(pointer))
        return tree(self.place)

    def refused(self, says: str, before: dict, **how):
        with self.assertRaises(pairing.Failed) as bad:
            self.pair(**how)
        self.assertIn(says, str(bad.exception))
        self.assertEqual(tree(self.place), before, "the last pair and what points to it are as they were, and nothing is left beside them")

    def app_json(self, **other):
        path = self.root / "mac" / "app.json"
        said = json.loads(path.read_text())
        for name, value in other.items():
            said[name] = said[name] | value if isinstance(value, dict) else value
        path.write_text(json.dumps(said))

    def test_a_good_pair_is_put_together_and_is_the_latest(self):
        made = self.pair()
        place = self.place / made["version"]
        self.assertEqual(made["version"], f"1.0-1-{self.revision[:8]}")
        latest = json.loads((self.place / "latest.json").read_text())
        self.assertEqual((latest["version"], latest["pair_sha256"]), (made["version"], pairing.file_sum(place / "pair.json")))
        self.assertEqual(sorted(each.name for each in self.place.iterdir()), [".lock", made["version"], "latest.json"])
        pack_service.said("shasum", "-a", "256", "-c", "SHA256SUMS", cwd=place)
        self.assertIn(made["files"]["quest"], (place / "SHA256SUMS").read_text())
        self.assertEqual(made["quest"]["package"], pairing.QUEST)
        self.assertEqual(made["tried"]["service_with_speech"]["spoken_request"], "heard and answered, without a model")
        self.assertEqual((made["tried"]["app"]["doors"], made["mac"]["app_sha256"]), (2, json.loads((self.root / "mac" / "app.json").read_text())["sha256"]))
        for each in pairing.PAPERS:
            self.assertEqual((place / each).read_text(), f"# {each}\n")
            self.assertIn(each, (place / "SHA256SUMS").read_text())
        told = (place / "INSTALL.md").read_text()
        for says in ("adb install -r", "(START-HERE.md)", "On a Quest 3S: **not tried**", "On a Mac, by hand: **not tried**", "server tests: 5 passed", made["sha256"][made["files"]["mac"]], made["mac"]["app_sha256"]):
            self.assertIn(says, told)
        pack_service.said("ditto", "-x", "-k", place / made["files"]["mac"], self.root / "out")
        self.assertTrue(os.access(self.root / "out" / "Test Beta.app" / "Contents" / "MacOS" / "Test", os.X_OK))
        with self.assertRaisesRegex(pairing.Failed, "nothing is written over"):
            self.pair()

    def test_the_papers_that_go_with_it_are_there_and_lead_to_each_other(self):
        """Those of this checkout: in the folder that is handed over they stand beside each other, with nothing else of the docs."""
        docs = Path(__file__).resolve().parent.parent / "docs" / "play"
        self.assertEqual(sorted(each.name for each in docs.iterdir()), sorted(pairing.PAPERS))
        for each in docs.iterdir():
            for link in re.findall(r"\]\(([^)]+)\)", each.read_text(encoding="utf-8")):
                self.assertIn(link, pairing.PAPERS, f"{each.name} leads to what is not there")

    def test_what_was_tried_on_hardware_is_said_only_of_this_revision(self):
        for name, revision, seen in (("hardware-quest", self.revision, "stood in a room for ten minutes"), ("hardware-mac", "0" * 40, "of another day")):
            (self.root / "evidence" / f"{name}.json").write_text(json.dumps({"revision": revision, "device": name.split("-")[1], "observed": seen, "at": "2026-12-24T12:00:00-0500"}))
        made = self.pair()
        told = (self.place / made["version"] / "INSTALL.md").read_text()
        self.assertIn("On a Quest 3S: stood in a room for ten minutes", told)
        self.assertIn("On a Mac, by hand: **not tried**", told)
        self.assertNotIn("of another day", told)

    def test_a_bad_quest_app_is_refused(self):
        before = self.older()
        good = self.stamp
        cases = (
            ("another revision", dict(stamp=good | {"revision": "0" * 40})),
            ("another protocol", dict(stamp=good | {"protocol": 2})),
            ("another catalog", dict(stamp=good | {"catalog": "1.1.0"})),
            ("another language", dict(stamp=good | {"language": 2})),
            ("built from a tree with changes", dict(stamp=good | {"changed": True})),
            ("before the revision that it claims", dict(stamp=good | {"built": "2020-01-01T00:00:00+0000"})),
            ("it does not say what it was built of", dict(stamp=None)),
            ("cannot be read: it needs revision", dict(stamp={"revision": self.revision})),
            ("wrong package name: com.hacklanta.imaginevr,", dict(stamp=good, xml=manifest(package="com.hacklanta.imaginevr"))),
            ("it is version 0.9", dict(stamp=good, xml=manifest(version="0.9"))),
            ("Android 29", dict(stamp=good, xml=manifest(least=29))),
            ("does not ask for android.permission.RECORD_AUDIO", dict(stamp=good, xml=manifest(permissions=pairing.PERMISSIONS[:1]))),
            ("it cannot do without oculus.software.eye_tracking", dict(stamp=good, xml=manifest(features=[("android.hardware.microphone", 0), ("oculus.software.eye_tracking", 1)]))),
            ("wrong architecture: lib/armeabi-v7a/libunity.so", dict(stamp=good, abi="armeabi-v7a")),
            ("wrong architecture: lib/arm64-v8a/libunity.so", dict(stamp=good, machine=62)),
            ("a dependency is missing: lib/arm64-v8a/libopenxr_loader.so", dict(stamp=good, libraries=pairing.LIBRARIES[:2])),
            ("it is not signed", dict(stamp=good, sign=False)),
            ("cannot be read as an APK", dict(stamp=good, xml=b"<manifest/>")),
        )
        for says, how in cases:
            with self.subTest(says):
                apk(self.root / "game.apk", **how)
                self.refused(says, before)

    def test_a_stale_damaged_or_missing_apk_is_refused(self):
        before = self.older()
        game = self.root / "game.apk"
        os.utime(game, (0, 0))
        self.refused("was written before the revision", before)
        shutil.copy(self.base / "game.apk", game)
        beside = self.root / "game.apk.sha256"
        beside.write_text("0" * 64 + "  game.apk\n")
        self.refused("checksum mismatch: ImagineVR-quest", before)
        beside.unlink()
        was = bytearray(game.read_bytes())
        was[was.index(b"\x7fELF") + 50] ^= 1
        game.write_bytes(bytes(was))
        self.refused("checksum mismatch: lib/arm64-v8a/libil2cpp.so", before)
        game.write_bytes(b"not a zip")
        self.refused("cannot be read as an APK", before)
        game.unlink()
        self.refused("there is no", before)

    def test_a_bad_mac_app_is_refused(self):
        before = self.older()
        good = (self.root / "mac" / "app.json").read_text()
        for says, other in (("another revision: its folders", {"folders": {"shared": "0" * 40}}), ("which is not in this checkout", {"revision": "0" * 40}),
                            ("packed with changes", {"changed": True}), ("packed as a trial", {"trial": True}), ("wrong architecture", {"architecture": "x86_64"}),
                            ("another catalog in its service", {"service": {"catalog": "1.1.0"}}), ("another language in its service", {"service": {"language": 2}}),
                            ("the folders of its service", {"service": {"folders": {}}}), ("its service is not the one", {"service": {"sha256": "0"}}),
                            ("it is not the app that app.json names", {"sha256": "0"})):
            with self.subTest(says):
                self.app_json(**other)
                self.refused(says, before)
                (self.root / "mac" / "app.json").write_text(good)

    def test_a_mac_app_that_something_was_done_to_is_refused(self):
        before = self.older()
        inside = self.app / "Contents" / "Helpers" / f"{pack_service.NAME}.app" / "Contents" / "Resources"
        for says, spoil in (("codesign --verify", lambda: (inside / "NOTICES.txt").write_text("changed after it was signed")),
                            ("certifi/cacert.pem is missing", lambda: (inside / "certifi" / "cacert.pem").unlink()),
                            ("a dependency is missing: Contents/Helpers", lambda: shutil.rmtree(self.app / pack_app.HELPER)),
                            ("checksum mismatch: it is not the app", lambda: (self.app / "Contents" / "MacOS" / "Test").chmod(0o644)),
                            ("does not say what it was built of", lambda: (self.app / pairing.IN_APP).unlink()),
                            ("there is no", lambda: shutil.rmtree(self.app))):
            with self.subTest(says):
                spoil()
                self.refused(says, before)
                shutil.rmtree(self.root / "mac")
                pack_service.said("cp", "-cRp", self.base / "mac", self.root / "mac")
        for says, how in (("another revision", dict(stamp=self.stamp | {"revision": "0" * 40})), ("wrong package name: com.Hacklanta.Other.beta", dict(stamp=self.stamp, identifier="com.Hacklanta.Other.beta")),
                          ("both is for x86_64", dict(stamp=self.stamp, intel=True))):
            with self.subTest("made so: " + says):
                shutil.rmtree(self.root / "mac")
                self.packed(self.root / "mac", how.pop("stamp"), **how)
                self.refused(says, before)

    def test_missing_or_failed_evidence_refuses(self):
        before = self.older()
        play = self.root / "evidence" / "play.json"
        good = json.loads(play.read_text())
        for says, other in (("the play tests were run at 00000000", {"revision": "0" * 40}), ("1 failed", {"failed": 1}), ("0 passed", {"passed": 0}),
                            ("the report of the play tests is not the one", {"sha256": "0"})):
            with self.subTest(says):
                play.write_text(json.dumps(good | other))
                self.refused("play tests", before)
                self.refused(says, before)
        play.unlink()
        self.refused("required evidence is missing: the play tests", before)
        play.write_text(json.dumps(good))
        self.refused("no weights for speech", before, weights=None)

    def test_one_that_does_not_start_or_hear_after_unpacking_is_refused(self):
        before = self.older()
        for says, how in (("the app ended with 7", dict(how="falls over")), ("not heard and answered", dict(service="deaf"))):
            with self.subTest(says):
                shutil.rmtree(self.root / "mac")
                self.packed(self.root / "mac", self.stamp, **how)
                self.refused(says, before)

    def test_a_damaged_zip_and_a_pointer_that_cannot_be_moved_leave_the_last(self):
        before = self.older()
        whole = pairing.zipped

        def cut(app, into):
            whole(app, into)
            into.write_bytes(into.read_bytes()[:500])

        def lame(app, into):
            (app / "Contents" / "MacOS" / "Test").chmod(0o644)
            whole(app, into)
            (app / "Contents" / "MacOS" / "Test").chmod(0o755)

        for says, patch in (("ditto", ("zipped", cut)), ("not the app that went in", ("zipped", lame)), ("it could not be put together", ("_write_pointer", mock.Mock(side_effect=OSError("no"))))):
            with self.subTest(says), mock.patch.object(pairing, *patch):
                self.refused(says, before)

    def test_source_that_has_moved_on_or_is_not_committed_refuses(self):
        before = self.older()
        repo = self.root / "repo"
        shutil.copytree(self.base / "repo", repo)
        with mock.patch.object(pairing, "ROOT", repo):
            (repo / "shared" / "a").write_text("b")
            self.refused("not committed", before)
            pack_service.said("git", "-c", "user.name=a", "-c", "user.email=a@example.com", "-c", "commit.gpgsign=false", "commit", "-qam", "b", cwd=repo)
            self.refused("stale: shared changed after", before)

    def test_one_that_is_killed_in_the_middle_leaves_the_last_and_the_next_one_goes_through(self):
        before = self.older()
        child = ("import os, signal, sys, time\n"
                 f"sys.path.insert(0, {str(HERE)!r})\n"
                 "import pair as p, pack_service\n"
                 "from pathlib import Path\n"
                 "p.ROOT = Path(sys.argv[1]); root = Path(sys.argv[2])\n"
                 "die = lambda *_: os.kill(os.getpid(), signal.SIGKILL)\n"
                 "if sys.argv[3] == 'trying': p.try_out = die\n"
                 "else: p.try_out = lambda app: {}; p.notes = lambda made: ''; p.os.replace = die\n"
                 "p.pair(root / 'mac', root / 'game.apk', root / 'evidence', root / 'pairs')\n")
        for when in ("trying", "moving the pointer"):
            with self.subTest(when):
                done = subprocess.run([sys.executable, "-c", child, str(self.base / "repo"), str(self.root), when], capture_output=True, text=True, timeout=60)
                self.assertEqual(done.returncode, -signal.SIGKILL, done.stderr)
                now = tree(self.place)
                self.assertEqual({name: what for name, what in now.items() if name in before}, before, "the pointer and the pair it names are byte for byte as they were")
                if when == "trying":
                    self.assertTrue(list(self.place.glob(".staging-*")))
                    self.pair()
                    self.assertEqual(list(self.place.glob(".staging-*")), [])
                    shutil.rmtree(self.place)
                    before = self.older()
                else:       # it was put under its name and never made the latest: it is left, and said
                    self.refused("nothing is written over", {name: what for name, what in now.items() if not name.startswith((".staging-", "latest.json.new"))})

    def test_only_one_pairs_at_a_time(self):
        with pairing.alone(self.place), self.assertRaisesRegex(pairing.Failed, "another pairing"):
            self.pair()


class ReadingTest(unittest.TestCase):
    def test_both_kinds_of_strings_of_a_binary_manifest_are_read(self):
        for utf8 in (True, False):
            found = dict(pairing.elements(manifest(utf8=utf8)))
            self.assertEqual((found["manifest"]["package"], found["manifest"]["versionName"], found["uses-sdk"]["minSdkVersion"]), (pairing.QUEST, "1.0", 32))

    def test_what_aapt2_writes_is_read(self):
        """The stand-in above is ours. This is the real thing, where Unity has its Android tools."""
        sdk = sorted(Path("/Applications/Unity/Hub/Editor").glob("*/PlaybackEngines/AndroidPlayer/SDK"))
        tools = sorted(sdk[-1].glob("build-tools/*/aapt2")) if sdk else []
        jars = sorted(sdk[-1].glob("platforms/android-34/android.jar")) if sdk else []
        if not tools or not jars:
            self.skipTest("no aapt2 here")
        with tempfile.TemporaryDirectory() as folder:
            source, made = Path(folder) / "AndroidManifest.xml", Path(folder) / "a.apk"
            source.write_text(f'<manifest xmlns:android="{ANDROID_NS}" package="{pairing.QUEST}" android:versionCode="7" android:versionName="1.0">'
                              '<uses-sdk android:minSdkVersion="32" android:targetSdkVersion="34"/><uses-permission android:name="android.permission.INTERNET"/>'
                              '<uses-permission android:name="android.permission.RECORD_AUDIO"/><application/></manifest>')
            subprocess.run([tools[-1], "link", "--manifest", source, "-I", jars[-1], "-o", made], check=True, capture_output=True)
            facts = pairing.read_apk(made)
        self.assertEqual((facts["package"], facts["version"], facts["code"], facts["minimum_android"], facts["target_android"]), (pairing.QUEST, "1.0", 7, 32, 34))
        self.assertEqual(facts["permissions"], sorted(pairing.PERMISSIONS))
        self.assertFalse(facts["signed"])


class RecordTest(unittest.TestCase):
    def test_a_unity_report_says_its_own_numbers(self):
        with tempfile.TemporaryDirectory() as folder, mock.patch.object(pairing, "git", lambda *command: "" if command[0] == "status" else "a" * 40):
            report = Path(folder) / "play.xml"
            report.write_text('<test-run total="3" passed="2" failed="1"/>')
            found = pairing.record(Path(folder) / "evidence", "play", report, 99, 0)
            self.assertEqual((found["passed"], found["failed"]), (2, 1))
            report.write_text("<nothing")
            with self.assertRaisesRegex(pairing.Failed, "no result"):
                pairing.record(Path(folder) / "evidence", "play", report)


if __name__ == "__main__":
    unittest.main()
