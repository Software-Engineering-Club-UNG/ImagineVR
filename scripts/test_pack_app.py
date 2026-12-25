#!/usr/bin/env python3
"""pack_app.py against apps that are not as they should be. Nothing is built, and it is for a Mac:

    python3 scripts/test_pack_app.py
"""

from __future__ import annotations

import contextlib
import io
import json
import os
import plistlib
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
import zipfile
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))

import pack_app as packing  # noqa: E402

# Perl, because every Mac has it, and the walls keep out whatever a developer has. The app and its service, one starting the other.
APP = r"""#!/usr/bin/perl
use strict; use FindBin; $| = 1;
my $how = '%s'; my $log; for (0 .. $#ARGV) { $log = $ARGV[$_ + 1] if $ARGV[$_] eq '-logFile' }
open(my $says, '>', $log); $says->autoflush(1);
exit 7 if $how eq 'falls over';
print $says "The service: wrong_catalog\n" if $how eq 'other catalog';
if ($how eq 'writes') { chmod 0755, $FindBin::Bin; open(my $f, '>', "$FindBin::Bin/cache"); close $f; chmod 0555, $FindBin::Bin }
unless ($how eq 'no service') { (my $helpers = $FindBin::Bin) =~ s/MacOS$/Helpers/; $helpers =~ s/\xC3\x9C/U\xCC\x88/g; open(my $service, '|-', "$helpers/ImagineVR Service.app/Contents/MacOS/ImagineVR Service", "-") or die; $service->autoflush(1); sleep 60; print $service ''; }
sleep 60;
"""
SERVICE = r"""#!/usr/bin/perl
use strict; use IO::Socket::INET;
my $how = '%s';
my @doors = map { IO::Socket::INET->new(LocalAddr => $_, Listen => 5) or die } '127.0.0.1', $how eq 'open to all' ? '0.0.0.0' : '127.0.0.1';
if ($how eq 'does not stay') { sleep 1; exit }
1 while <STDIN>;
sleep 60 if $how eq 'outlives the app';
"""


@unittest.skipUnless(sys.platform == "darwin", "it packs for a Mac, on one")
class AppTest(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="app-test-")).resolve()
        self.addCleanup(shutil.rmtree, self.root, True)
        (self.root / "tmp").mkdir()         # so that no other run of these tests is taken for this one
        own = mock.patch.object(tempfile, "tempdir", str(self.root / "tmp"))
        own.start()
        self.addCleanup(own.stop)
        self.built = self.unity(self.root / "built.app")
        self.services = self.root / "services"
        self.serve(self.services / f"{packing.NAME}.app")
        (self.services / "service.json").write_text("{}")

    def unity(self, app: Path, how: str = "", identifier: str = "com.Hacklanta.Test.beta") -> Path:
        (app / "Contents" / "Resources").mkdir(parents=True)
        (app / "Contents" / "MacOS").mkdir()
        (app / "Contents" / "Info.plist").write_bytes(plistlib.dumps({"CFBundleExecutable": "Test", "CFBundleName": "Test Beta", "CFBundleIdentifier": identifier, "LSMinimumSystemVersion": "12.0",
                                                                      "CFBundleShortVersionString": "1.0", "CFBundleGetInfoString": "Unity Player version 6000.0"}))
        program = app / "Contents" / "MacOS" / "Test"
        program.write_text(APP % how)
        program.chmod(0o755)
        return app

    def serve(self, app: Path, how: str = "", needs: str = "14.0") -> Path:
        shared = app / "Contents" / "Resources" / "shared"
        shared.mkdir(parents=True)
        shutil.copy(packing.SHARED / "catalog.json", shared)
        (app / "Contents" / "MacOS").mkdir()
        (app / "Contents" / "Info.plist").write_bytes(plistlib.dumps({"CFBundleExecutable": packing.NAME, "CFBundleIdentifier": "x.service", "LSMinimumSystemVersion": needs}))
        program = app / "Contents" / "MacOS" / packing.NAME
        program.write_text(SERVICE % how)
        program.chmod(0o755)
        packing.sign(app)
        return app

    def whole(self, name: str, app: str = "", service: str = "", **how) -> Path:
        work = self.root / f"{name} work"
        work.mkdir()
        made = self.root / f"{name}.app"
        packing.assemble(self.unity(self.root / f"{name} built.app", app, **how), self.serve(self.root / f"{name} service.app", service), made, work, 41)
        return made

    def test_the_app_is_put_together_and_says_what_it_is(self):
        app = self.whole("good")
        packing.look(app)
        facts = packing.about(app)
        self.assertEqual((facts["CFBundleVersion"], facts["LSMinimumSystemVersion"], facts["NSBonjourServices"]), ("41", "14.0", ["_imaginevr._tcp"]))
        self.assertIn("your headset", facts["NSLocalNetworkUsageDescription"])
        self.assertGreater((app / "Contents" / "Resources" / facts["CFBundleIconFile"]).stat().st_size, 100_000)
        self.assertTrue(os.access(app / packing.HELPER / "Contents" / "MacOS" / packing.NAME, os.X_OK))

    def test_the_bundle_for_claude_starts_the_program_of_the_app_in_applications(self):
        app = "ImagineVR Nowhere.app"       # of a name that no Mac has in /Applications
        packing.bundle(self.root / "one.mcpb", app, "1.2")
        with zipfile.ZipFile(self.root / "one.mcpb") as bundle:
            manifest = json.loads(bundle.read("manifest.json"))
            bundle.extractall(self.root / "out")
        self.assertEqual((manifest["name"], manifest["version"], manifest["server"]["type"]), ("imaginevr", "1.2.0", "binary"))
        command = [manifest["server"]["mcp_config"]["command"], *(each.replace("${__dirname}", str(self.root / "out")) for each in manifest["server"]["mcp_config"]["args"])]
        home = self.root / "home"

        def run():
            return subprocess.run(command, env={"HOME": str(home), "PATH": "/usr/bin:/bin"}, capture_output=True, text=True, timeout=10)

        self.assertEqual((run().returncode, "Applications" in run().stderr), (1, True))
        program = home / "Applications" / app / packing.HELPER / "Contents" / "MacOS" / packing.NAME
        program.parent.mkdir(parents=True)
        program.write_text('#!/bin/sh\necho "$0|$*"\n')
        program.chmod(0o755)
        self.assertEqual(run().stdout, f"{program}|mcp\n")

    def test_what_is_wrong_with_it_is_named(self):
        with self.assertRaisesRegex(packing.Failed, "would be taken for the app that somebody has"):
            packing.look(self.whole("theirs", identifier="com.Hacklanta.Test"))
        app = self.whole("bad")
        inside = app / "Contents" / "Resources"
        (inside / "log.txt").write_text(str(Path.home()))
        (inside / "a.pdb").touch()
        (inside / "away").symlink_to("/opt")
        (app / packing.HELPER / "Contents" / "Resources" / "shared" / "catalog.json").write_text('{"catalog_version": "0"}')
        with self.assertRaises(packing.Failed) as bad:
            packing.look(app)
        for says in ("log.txt has the folder", "a.pdb has no business", "away is a link", "another catalog", "codesign"):
            self.assertIn(says, str(bad.exception))
        late = self.root / "late"
        late.mkdir()
        packing.assemble(self.built, self.serve(self.root / "late service.app", needs="26.0"), self.root / "late.app", late, 1)
        with self.assertRaisesRegex(packing.Failed, "later macOS"):
            packing.look(self.root / "late.app")

    def test_one_that_does_as_it_should_is_opened_and_leaves_nothing_also_of_its_preferences(self):
        said = []
        real = subprocess.run
        with mock.patch.object(packing.subprocess, "run", side_effect=lambda command, **how: said.append(command) or real(command, **how)):
            facts = packing.rehearse(self.whole("good"), steady=0.5)
        self.assertEqual(facts["doors"], 2)
        self.assertIn(["defaults", "delete", "com.Hacklanta.Test.beta.rehearsal"], said)
        self.assertEqual(list((self.root / "tmp").iterdir()), [])

    def test_every_way_of_not_doing_so_is_found(self):
        for app, service, says in (("falls over", "", "the app ended with 7"), ("no service", "", "did not come up"), ("other catalog", "", "wrong_catalog"), ("writes", "", "wrote into the app: Contents/MacOS"),
                                   ("", "open to all", "from outside"), ("", "does not stay", "did not stay up"), ("", "outlives the app", "still there")):
            with self.subTest(app or service), mock.patch.object(packing, "LINGERS", 1), self.assertRaisesRegex(packing.Failed, says):
                packing.rehearse(self.whole(app or service, app, service), seconds=4, steady=1.5)
        for _ in range(20):         # what was ended takes a moment to be gone
            if not (left := subprocess.run(["pgrep", "-fl", f"{self.root.name}/tmp/.+/Contents/"], capture_output=True, text=True).stdout):
                break
            time.sleep(0.1)
        self.assertEqual(left, "")

    def test_what_is_only_true_where_it_was_built_is_taken_out(self):
        inside = self.built / "Contents" / "Resources"
        path = f"{Path.home()}/client/Library/Bee/One.pdb".encode()
        dll = b"MZ" + bytes(50) + b"RSDS" + bytes(range(20)) + path + b"\0\0rest"
        (inside / "One.dll").write_bytes(dll)
        if subprocess.run(["xcode-select", "-p"], capture_output=True).returncode:
            self.skipTest("no compiler here")
        code = self.root / "one.c"
        code.write_text("int one(void) { return 1; }\n")
        packing.said("clang", "-arch", "arm64", "-arch", "x86_64", "-dynamiclib", "-install_name", Path.home() / "Temp" / "one.bundle", code, "-o", inside / "one.bundle")
        packing.tidy(self.built)
        now = (inside / "One.dll").read_bytes()
        self.assertEqual((len(now), now[:76], now[76:82], now[-4:]), (len(dll), dll[:76], b"One.pd", b"rest"))
        self.assertNotIn(b"/", now)
        self.assertEqual(packing.said("lipo", "-archs", inside / "one.bundle").split(), ["arm64"])
        self.assertEqual(packing.said("otool", "-D", inside / "one.bundle").splitlines()[1:], ["@rpath/one.bundle"])
        packing.said("codesign", "--verify", "--strict", inside / "one.bundle")

    # ---- putting it in place

    def pack(self, trial=False, changed=False, fits=True, clean=None, **found):
        of = {"revision": "a" * 40, "number": 9, "changed": changed, "folders": {}}
        with contextlib.redirect_stdout(io.StringIO()), mock.patch.multiple(packing, source=lambda *_: of, is_of=lambda *_: fits, look=mock.Mock(), rehearse=mock.Mock(**found)):
            return packing.pack(self.built, self.services, self.root / "out" / "mac", trial, clean)

    def test_only_one_of_this_source_that_passes_takes_the_place_of_the_last(self):
        place = self.root / "out" / "mac"
        self.pack(return_value={})
        before = (place / "app.json").read_bytes()
        self.assertEqual(json.loads(before)["sha256"], packing.digest(place / "Test Beta.app"))
        for how, says in (({"changed": True}, "not committed"), ({"fits": False}, "not of this source"), ({"side_effect": packing.Failed("no good")}, "no good")):
            with self.subTest(says), self.assertRaisesRegex(packing.Failed, says):
                self.pack(**how)
            self.assertEqual((place / "app.json").read_bytes(), before)
            with self.assertRaisesRegex(packing.Failed, "not committed"):
                self.pack(changed=True, clean="b" * 40)
        self.assertFalse(self.pack(changed=True, clean="a" * 40, return_value={})["changed"], "that was Unity, as it built")
        self.assertTrue(self.pack(trial=True, changed=True, return_value={})["trial"], "which is said in what is written beside it")
        self.assertEqual([each.name for each in place.parent.iterdir()], ["mac"])


if __name__ == "__main__":
    unittest.main()
