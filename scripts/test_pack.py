#!/usr/bin/env python3
"""pack_service.py against services that are not as they should be. Nothing is fetched or packed, and it is for a Mac:

    python3 scripts/test_pack.py
"""

from __future__ import annotations

import contextlib
import io
import os
import plistlib
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))

import pack_service as packing  # noqa: E402

# Perl, because every Mac has it, and the walls of the rehearsal keep out whatever Python a developer has
PLAYED = r"""#!/usr/bin/perl
use strict; use IO::Socket::INET; use FindBin; $| = 1;
my $how = '%s';
if (@ARGV and $ARGV[0] eq 'mcp') {           # the other way it is started
  exit 1 if $how eq 'no mcp';
  $| = 1;
  while (my $ask = <STDIN>) {
    my ($id) = $ask =~ /"id": *(\d+)/ or next;
    my $result = '{}';
    $result = '{"tools":[' . join(',', map { qq({"name":"t$_"}) } 1..6) . ']}' if $id == 2;
    $result = '{"content":[{"type":"text","text":"Part 1 of 2, version a.\\n# Rules of the format"}]}' if $id == 3;
    print qq({"jsonrpc":"2.0","id":$id,"result":$result}\n);
  }
  exit 0;
}
my $hello = <STDIN>;
if ($how eq 'silent') { exit 3 }
if ($how eq 'hangs') { sleep 60 }
if ($how eq 'reads the source') { open(my $f, '<', '%s') or do { print "{\"event\":\"failed\",\"code\":\"damaged_installation\"}\n"; exit 1 } }
if ($how eq 'needs the network') { IO::Socket::INET->new(PeerAddr => '192.0.2.1', PeerPort => 443, Timeout => 2) or do { print "{\"event\":\"failed\",\"code\":\"no_network $!\"}\n"; exit 1 } }
if ($how eq 'writes') { chmod 0755, $FindBin::Bin; open(my $f, '>', "$FindBin::Bin/cache") or die; close $f; chmod 0555, $FindBin::Bin }
my $door = IO::Socket::INET->new(LocalAddr => '127.0.0.1', Listen => 5) or die;
printf "{\"event\":\"listening\",\"port\":%%d,\"pid\":%%d}\n", $door->sockport, $$;
my $child = fork; 
if (!$child) {
  close STDIN;
  while (my $one = $door->accept) {
    my $asked = <$one>; my $length = 0;
    while (my $line = <$one>) { $length = $1 if $line =~ /^content-length:\s*(\d+)/i; last if $line =~ /^\r?\n$/ }
    read($one, my $sent, $length) if $length;
    my $said = '{"state":"%s","speech":{"state":"%s"}}';
    $said = '{"ok":true,"filename":"a.zip"}' if $asked =~ m{/control/(export|research|feedback|reviews)};
    $said = '{"watch":{"watch":false,"help":false,"mischief":false,"version":0,"g":0}}' if $asked =~ m{/control/room};
    $said = '' if $how eq 'cannot pack diagnostics' and $asked =~ m{/control/export };
    $said = qq({"op":"transcript","text":"Ask not what your country can do for you."}\n{"op":"done"}\n) if $asked =~ m{/v1/turn};
    $said = qq({"op":"transcript","text":""}\n{"op":"done"}\n) if $asked =~ m{/v1/turn} and $how eq 'deaf';
    print $one "HTTP/1.0 200 OK\r\nContent-Length: " . length($said) . "\r\n\r\n$said"; close $one;
  }
  exit;
}
1 while <STDIN>;
sleep 60 if $how eq 'stays';
if ($how eq 'lingers') { if (!fork) { sleep 1; exit } }
kill 'KILL', $child if $how ne 'leaves one behind';
exit($how eq 'ends badly' ? 4 : 0);
"""


@unittest.skipUnless(sys.platform == "darwin", "it packs for a Mac, on one")
class PackTest(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="pack-test-")).resolve()
        self.addCleanup(shutil.rmtree, self.root, True)
        (self.root / "tmp").mkdir()         # so that no other run of these tests is taken for this one
        own = mock.patch.object(tempfile, "tempdir", str(self.root / "tmp"))
        own.start()
        self.addCleanup(own.stop)
        self.app = self.make(self.root / f"{packing.NAME}.app")

    def make(self, app: Path, how: str = "", state: str = "degraded", speech: str = "missing") -> Path:
        inside = app / "Contents" / "Resources"
        shutil.copytree(packing.SERVER / "imagine" / "prompts", inside / "imagine" / "prompts", ignore=lambda _, names: [name for name in names if not name.endswith(".md")])
        for name in ("prompt.md", "known.pcm", "workshop.ndjson"):
            shutil.copy(packing.SERVER / "imagine" / name, inside / "imagine" / name)
        shutil.copytree(packing.SHARED / "playbook", inside / "shared" / "playbook")
        shutil.copy(packing.SHARED / "catalog.json", inside / "shared" / "catalog.json")
        for name in ("NOTICES.txt", "certifi/cacert.pem", "faster_whisper/assets/silero_vad_v6.onnx"):
            (inside / name).parent.mkdir(parents=True, exist_ok=True)
            (inside / name).write_text("there")
        (app / "Contents" / "Info.plist").write_bytes(plistlib.dumps({"LSMinimumSystemVersion": "14.0"}))
        program = app / "Contents" / "MacOS" / packing.NAME
        program.parent.mkdir()
        program.write_text(PLAYED % (how, packing.SERVER / "desktop_service.py" if how == "reads the source" else "", state, speech))
        program.chmod(0o755)
        return app

    # ---- looking at it

    def test_one_that_is_whole_has_no_faults(self):
        self.assertEqual(packing.file_faults(self.app), [])
        self.assertEqual(packing.native_faults(self.app, "14.0"), [])

    def test_what_is_missing_of_another_version_or_has_no_business_there_is_named(self):
        inside = self.app / "Contents" / "Resources"
        (inside / "imagine" / "known.pcm").unlink()
        (inside / "imagine" / "workshop.ndjson").unlink()
        (inside / "NOTICES.txt").unlink()
        shutil.rmtree(inside / "faster_whisper")
        (inside / "shared" / "catalog.json").write_text("{}")
        (inside / ".env").write_text("OPENROUTER_API_KEY=")
        (inside / "tests").mkdir()
        (inside / "away").symlink_to("/opt/homebrew")
        (inside / "up").symlink_to("../../../..")
        (inside / "nowhere").symlink_to("not-there")
        (inside / "inside").symlink_to("shared")
        (inside / "here").symlink_to(inside / "shared")       # it leads there only as long as nobody moves the app
        (inside / "log.txt").write_text(f"opened {Path.home()}/x")
        (self.app / "Contents" / "MacOS" / packing.NAME).chmod(0o644)
        faults = "\n".join(packing.file_faults(self.app))
        for says in ("imagine/known.pcm is missing", "imagine/workshop.ndjson is missing", "NOTICES.txt is missing", "voice detector", "shared/catalog.json is not the one", "/.env has no business", "/tests has no business",
                     "/away is a link", "/up is a link", "/nowhere is a link", "/here is a link", "/log.txt has the folder", "may not be run"):
            self.assertIn(says, faults)
        self.assertEqual(len(faults.splitlines()), 13, faults)

    def test_what_runs_on_no_other_mac_is_named(self):
        libraries = self.app / "Contents" / "Frameworks"
        libraries.mkdir()
        shutil.copy("/usr/bin/true", libraries / "both")            # Intel as well
        self.assertIn("both is for", "\n".join(packing.native_faults(self.app, "99.0")))
        (libraries / "both").unlink()
        if subprocess.run(["xcode-select", "-p"], capture_output=True).returncode:
            self.skipTest("no compiler here")
        code = self.root / "one.c"
        code.write_text("int one(void) { return 1; }\n")
        packing.said("clang", "-arch", "arm64", "-dynamiclib", "-mmacosx-version-min=15.0", "-install_name", "/opt/homebrew/lib/libone.dylib", code, "-o", self.root / "libone.dylib")
        code.write_text("int one(void); int main(void) { return one(); }\n")
        packing.said("clang", "-arch", "arm64", "-mmacosx-version-min=13.0", code, self.root / "libone.dylib", "-o", libraries / "needs")
        self.assertEqual(packing.native_faults(self.app, "14.0"), ["Contents/Frameworks/needs needs /opt/homebrew/lib/libone.dylib, which another Mac has not"])
        self.assertIn("Contents/Frameworks/needs needs macOS 13.0, and the app says 12.0", packing.native_faults(self.app, "12.0"))

    def test_one_that_was_changed_after_it_was_signed_is_no_good(self):
        packing.said("codesign", "--force", "--sign", "-", self.app)
        packing.look(self.app)
        with (self.app / "Contents" / "Resources" / "NOTICES.txt").open("a") as file:
            file.write("and more")
        with self.assertRaisesRegex(packing.Failed, "codesign"):
            packing.look(self.app)

    # ---- running it

    def test_one_that_does_as_it_should_is_run_and_leaves_nothing(self):
        facts = packing.rehearse(self.app)
        self.assertEqual((facts["state"], facts["speech"]), ("degraded", "missing"))
        self.assertEqual(list((self.root / "tmp").iterdir()), [])

    def test_what_the_app_asks_of_it_is_asked_and_with_speech_a_request_is_spoken(self):
        facts = packing.rehearse(self.make(self.root / "spoken.app", "", "ready", "ready"), weights=packing.SHARED / "playbook")
        self.assertEqual((facts["diagnostics"], facts["spoken_request"]), ("packed", "heard and answered, without a model"))
        with self.assertRaisesRegex(packing.Failed, "not heard and answered"):
            packing.rehearse(self.make(self.root / "deaf.app", "deaf", "ready", "ready"), weights=packing.SHARED / "playbook")
        with self.assertRaisesRegex(packing.Failed, "/control/export:"):
            packing.rehearse(self.make(self.root / "unpacked.app", "cannot pack diagnostics"))

    def test_one_that_cannot_be_started_as_an_mcp_server_is_not_taken(self):
        with self.assertRaisesRegex(packing.Failed, "its MCP server"):
            packing.rehearse(self.make(self.root / "mute.app", "no mcp"))

    def test_one_that_takes_a_moment_to_leave_nothing_is_waited_for(self):
        app = self.make(self.root / "lingers.app", "lingers")
        self.assertEqual(packing.rehearse(app)["state"], "degraded")
        with mock.patch.object(packing, "LINGERS", 0), self.assertRaisesRegex(packing.Failed, "still there"):
            packing.rehearse(app)

    def test_every_way_of_not_doing_so_is_found(self):
        for how, says in (("silent", "did not come up"), ("reads the source", "damaged_installation"), ("needs the network", "no_network Operation not permitted"), ("writes", "wrote into the app: Contents/MacOS"),
                          ("leaves one behind", "still there"), ("ends badly", "ended with 4")):
            with self.subTest(how), self.assertRaisesRegex(packing.Failed, says):
                packing.rehearse(self.make(self.root / f"{how}.app", how))
        with self.subTest("it hangs"), self.assertRaisesRegex(packing.Failed, "did not come up"):
            packing.rehearse(self.make(self.root / "hangs.app", "hangs"), seconds=1)
        with self.subTest("speech is there without files"), self.assertRaisesRegex(packing.Failed, "it is ready"):
            packing.rehearse(self.make(self.root / "ready.app", "", "ready", "ready"))
        with self.subTest("and is not with them"), self.assertRaisesRegex(packing.Failed, "it is degraded"):
            packing.rehearse(self.app, weights=packing.SHARED / "playbook")
        self.assertEqual(subprocess.run(["pgrep", "-f", f"{self.root.name}/tmp/.+/Contents/"], capture_output=True, text=True).stdout, "")

    # ---- putting it in place

    def pack(self, place: Path, **found):
        """All but what is fetched and packed."""
        def packs(*command, **how):
            if "PyInstaller" in command:
                self.make(Path(command[command.index("--distpath") + 1]) / f"{packing.NAME}.app")
            return "/usr\n"

        def uv(*command, **how):
            if command[0] == "venv":
                (command[-1] / "lib" / "python3.13" / "site-packages").mkdir(parents=True)

        with contextlib.redirect_stdout(io.StringIO()), mock.patch.multiple(packing, uv=uv, said=packs, source=lambda: {"revision": "a" * 40, "number": 7, "changed": False, "folders": {"shared": "b"}}, tried=mock.Mock(**found)):
            return packing.pack(place, "0.1.0", "x.y")

    def test_a_good_one_takes_the_place_of_the_last_and_a_bad_one_does_not(self):
        place = self.root / "out" / "service"
        made = self.pack(place, return_value={"fine": True})
        self.assertEqual(made["sha256"], packing.digest(place / f"{packing.NAME}.app"))
        before = (place / "service.json").read_bytes()
        with self.assertRaises(packing.Failed):
            self.pack(place, side_effect=packing.Failed("no good"))
        self.assertEqual((place / "service.json").read_bytes(), before)
        self.assertEqual([each.name for each in place.parent.iterdir()], ["service"], "and nothing is left lying about")
        self.pack(place, return_value={"fine": "again"})
        self.assertNotEqual((place / "service.json").read_bytes(), before)
        self.assertEqual([each.name for each in place.parent.iterdir()], ["service"])

    def test_the_last_one_comes_back_if_the_new_one_cannot_be_put_there(self):
        place = self.root / "service"
        place.mkdir()
        (place / "old").touch()
        with self.assertRaises(OSError):
            packing.replace(self.root / "not-there", place)
        self.assertTrue((place / "old").exists())

    def test_the_number_of_an_app_tells_every_change_in_it(self):
        seen = {packing.digest(self.app)}
        program = self.app / "Contents" / "MacOS" / packing.NAME
        for change in (lambda: program.chmod(0o644), lambda: program.write_text("else"), lambda: program.rename(program.with_name("other")), lambda: os.symlink("other", program)):
            change()
            seen.add(packing.digest(self.app))
        self.assertEqual(len(seen), 5)


class LockTest(unittest.TestCase):
    def test_what_is_packed_is_what_the_server_is_tested_with(self):
        """When this fails: python3 scripts/pack_service.py --lock"""
        have = packing.pinned((packing.PACKING / "requirements.txt").read_text())
        for name, version in packing.pinned((packing.SERVER / "requirements.txt").read_text()).items():
            self.assertEqual(have.get(name), version, name)
        self.assertNotIn("av", have, "instead/av stands in for it")
        self.assertEqual((packing.PACKING / "requirements.txt").read_text().count("--hash=") >= len(have), True)


if __name__ == "__main__":
    unittest.main()
