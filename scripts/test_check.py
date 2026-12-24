#!/usr/bin/env python3
"""check.sh against a stand-in for Unity that crashes, hangs or leaves things out. No Unity needed:

    python3 scripts/test_check.py
"""

from __future__ import annotations

import os
import shutil
import struct
import subprocess
import sys
import tempfile
import time
import unittest
import zlib
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parent
sys.path.insert(0, str(SCRIPTS))
from snapshots import _fault  # noqa: E402

# Plays both the editor and the player it "builds": what it does is chosen by $FAKE.
FAKE = r'''#!/usr/bin/env python3
import json, os, signal, struct, subprocess, sys, time, zlib
args = sys.argv[1:]
def arg(name, fallback=""):
    return args[args.index(name) + 1] if name in args else fallback
mode = os.environ.get("FAKE", "ok")
log = arg("-logFile")
open(log, "w").write("fake %s\n" % mode)
def wait_to_be_released():
    """Holds the run open, its results written and not yet read, so that another can be run across it."""
    if "READY" in os.environ:
        open(os.environ["READY"], "w").close()
        until = time.time() + 30
        while not os.path.exists(os.environ["RELEASE"]) and time.time() < until:
            time.sleep(0.02)
if "ImagineVR.EditorTools.Catalog.Export" in args:
    if mode != "silent":
        open(log, "a").write("ImagineVR: exported catalog 1.0.fake\n")
        if mode == "drift":
            open("shared/catalog.json", "a").write("more\n")
    sys.exit(0)
if "-runTests" in args:
    open(log, "a").write("only %s, offline %s\n" % (arg("-testFilter", "none"), os.environ.get("UV_OFFLINE")))
    open(arg("-testResults"), "w").write(os.environ.get("REPORT", '<test-run result="Passed" total="1" passed="1" failed="0" skipped="0" inconclusive="0"/>'))
    left = os.path.join(os.environ["CHECK_OUT"], "playbooks")
    os.makedirs(left, exist_ok=True)
    open(os.path.join(left, "report.txt"), "w").write(mode)
    wait_to_be_released()
    sys.exit(3 if mode == "crash" else 0)
if "ImagineVR.EditorTools.Builder.BuildAndroid" in args:
    open(log, "a").write("ImagineVR build: Succeeded, edition %s, of %s, changed %s\n" % (arg("-imagineEdition", "none"), arg("-imagineOf"), arg("-imagineChanged")))
    sys.exit(0)
if "ImagineVR.EditorTools.Builder.BuildMacCheck" in args:
    if mode == "build-fails":
        sys.exit(1)
    if mode != "no-player":
        folder = os.path.join(arg("-projectPath"), "Builds", "ImagineVRCheck.app", "Contents", "MacOS")
        os.makedirs(folder, exist_ok=True)
        import shutil
        shutil.copy(__file__, os.path.join(folder, "ImagineVR Check"))
    sys.exit(0)
if mode == "silent":
    sys.exit(0)
out, run = arg("-snapOut"), arg("-snapRun")
def note(**line):
    with open(os.path.join(out, "manifest.ndjson"), "a") as manifest:
        manifest.write(json.dumps(dict(run=run, **line)) + "\n")
def chunk(kind, body):
    return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))
def picture(file, stage):
    """A PNG of 4 by 3 pixels, or the damage $DAMAGE names done to those of one stage."""
    damage = os.environ.get("DAMAGE", "") if stage == os.environ.get("STAGE") else ""
    rows = (b"\0" + bytes(12)) * 3
    if damage == "missing-rows":
        rows = rows[:13]
    if damage == "bad-filter":
        rows = b"\x09" + rows[1:]
    packed = zlib.compress(rows)
    if damage == "bad-stream":
        packed = packed[:2] + b"\xff\xff" + packed[4:]
    whole = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 4, 3, 8, 2, 0, 0, 0)) + chunk(b"IDAT", packed) + chunk(b"IEND", b"")
    if damage == "signature":
        whole = whole[:8]
    if damage == "cut-short":
        whole = whole[:-20]
    if damage == "bad-crc":
        whole = whole.replace(struct.pack(">I", zlib.crc32(b"IDAT" + packed)), b"\0\0\0\0")
    open(os.path.join(out, file), "wb").write(whole)
failed, used = 0, set()
if arg("-snapHost") == "1":
    for name in () if mode == "no-screens" else ("home", "home") if mode == "one-name" else ("opening", "home"):
        picture(name + ".png", name)
        note(host=name, file=name + ".png")
        if mode == "partial":
            os.kill(os.getpid(), signal.SIGKILL)
    note(done=True, code=0)
    sys.exit(0)
for script in arg("-snapScripts").split(";"):
    if not os.path.isfile(script):
        failed = 1
        continue
    name = os.path.splitext(os.path.basename(script))[0]
    moments = [float(t) for t in arg("-snapTimes").split(",")] + ["final"]
    for t in moments:
        for yaw in arg("-snapYaws").split(","):
            file = "%s_%s_y%s.png" % (name, t, yaw)
            if mode != "one-name" and file in used:     # as the runner does for two scripts of one name
                file = "%s-%s" % (os.path.basename(os.path.dirname(script)), file)
            used.add(file)
            picture(file, "final" if t == "final" else "timed")
            note(script=script, time=t, yaw=float(yaw), file=file)
            if mode == "hang":
                # something of its own, holding the same output, as Unity's workers do
                subprocess.run(["sleep", "60"])
            if mode == "partial":
                os.kill(os.getpid(), signal.SIGKILL)
    beside = os.path.splitext(script)[0] + ".see.json"
    if os.path.isfile(beside) and os.environ.get("SEE"):     # as SnapshotRunner.See does
        for i, one in enumerate(json.load(open(beside))):
            note(script=script, see=i, id=one["id"], verdict=os.environ["SEE"])
    note(script=script, census=True, settled=mode != "unsettled")
    open(os.path.join(out, "census.ndjson"), "a").write('{"scene":"%s"}\n' % name)
if arg("-snapProbe") == "1":
    picture("probe.png", "probe")
    note(probe=True, file="probe.png")
note(done=True, code=failed)
wait_to_be_released()
sys.exit(133 if mode == "crash" else failed)
'''


class CheckTest(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp(prefix="check-test-")).resolve()
        self.addCleanup(shutil.rmtree, self.root)
        (self.root / "scripts").mkdir()
        for name in ("check.sh", "snapshots.py"):
            shutil.copy(SCRIPTS / name, self.root / "scripts" / name)
        settings = self.root / "client" / "ProjectSettings"
        settings.mkdir(parents=True)
        (settings / "ProjectVersion.txt").write_text("m_EditorVersion: 6000.0.0f0\n")
        self.unity = self.root / "unity"
        self.unity.write_text(FAKE)
        self.unity.chmod(0o755)
        self.a = self.script("a")
        self.b = self.script("b")

    def script(self, name):
        path = self.root / (name + ".ndjson")
        path.write_text('{"op":"sky","preset":"morning"}\n')
        return str(path)

    def command(self, args, fake, env):
        return dict(args=["/bin/bash", str(self.root / "scripts" / "check.sh"), *args],
                    env={**os.environ, "UNITY": str(self.unity), "FAKE": fake, "CHECK_OUT": str(self.root / "out"), **env})

    def check(self, *args, fake="ok", **env):
        done = subprocess.run(**self.command(args, fake, env), capture_output=True, text=True, timeout=50)
        return done.returncode, done.stdout + done.stderr

    def start(self, *args, fake="ok", **env):
        """A check held open after its stand-in has written everything, until `finish`."""
        ready, release = self.root / ("ready%d" % len(list(self.root.glob("ready*")))), self.root / "release"
        run = subprocess.Popen(**self.command(args, fake, {"READY": str(ready), "RELEASE": str(release), **env}),
                               stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        self.addCleanup(run.kill)
        until = time.time() + 30
        while not ready.exists() and run.poll() is None and time.time() < until:
            time.sleep(0.02)
        self.assertTrue(ready.exists(), "the run never got as far as Unity")
        return run

    def finish(self, run):
        (self.root / "release").touch()
        said = run.communicate(timeout=50)[0]
        return run.returncode, said

    def test_runs_at_once_with_no_folder_given_each_get_their_own(self):
        tmp = self.root / "tmp"
        tmp.mkdir()
        own = dict(CHECK_OUT="", TMPDIR=str(tmp) + "/")
        for kind, scripts, made in (("play", ([], []), ("play.xml", "play.log", "playbooks/report.txt")),
                                    ("look", ([self.a], [self.b]), ("look.log", "look/manifest.ndjson", "look/census.ndjson", "look/profile"))):
            first = self.start(kind, *scripts[0], **own)
            code, said = self.check(kind, *scripts[1], fake="crash", **own)
            self.assertNotEqual(0, code, said)
            other = Path(said.split("results: ", 1)[1].splitlines()[0])
            code, said = self.finish(first)
            self.assertEqual(0, code, said)
            mine = Path(said.split("results: ", 1)[1].splitlines()[0])
            self.assertNotEqual(mine, other)
            for folder in (mine, other):
                self.assertEqual(tmp, folder.parent)
                for name in made:
                    if name != "look/profile":      # the stand-in makes no profile
                        self.assertTrue((folder / name).exists(), folder / name)
            self.assertIn("fake ok", (mine / (kind + ".log")).read_text())
            self.assertIn("fake crash", (other / (kind + ".log")).read_text())
            (self.root / "release").unlink()

    def test_a_folder_that_is_in_use_is_refused_and_left_alone(self):
        for kind, scripts, made in (("play", [], "play.xml"), ("look", [self.a], "look/manifest.ndjson")):
            first = self.start(kind, *scripts)
            before = (self.root / "out" / made).read_bytes()
            code, said = self.check(kind, *scripts, fake="crash")
            self.assertNotEqual(0, code, said)
            self.assertIn("another check is using " + str(self.root / "out"), said)
            self.assertEqual(before, (self.root / "out" / made).read_bytes())
            code, said = self.finish(first)
            self.assertEqual(0, code, said)
            (self.root / "release").unlink()
            code, said = self.check(kind, *scripts)
            self.assertEqual(0, code, said)

    def test_one_player_is_not_built_over_while_another_run_has_it(self):
        first = self.start("build", self.a)
        code, said = self.check("build", self.b, CHECK_OUT=str(self.root / "other"))
        self.assertNotEqual(0, code, said)
        self.assertIn("another check is using", said)
        code, said = self.finish(first)
        self.assertEqual(0, code, said)

    def test_a_run_that_was_killed_does_not_keep_the_folder(self):
        run = self.start("play")
        run.kill()
        (self.root / "release").touch()
        run.communicate(timeout=50)
        code, said = self.check("play")
        self.assertEqual(0, code, said)

    def test_a_good_run_of_two_scripts_passes_and_names_what_it_made(self):
        for kind in ("look", "build"):
            code, said = self.check(kind, self.a, self.b, SNAP_YAWS="0,90", SNAP_TIMES="2,8")
            self.assertEqual(0, code, said)
            for name in ("a_2.0_y0.png", "a_final_y90.png", "b_8.0_y90.png", "census.ndjson"):
                self.assertIn(str(self.root / "out" / kind / name), said)

    def test_pictures_of_the_hosts_screens_pass_only_if_all_were_made(self):
        for kind in ("look", "build"):
            code, said = self.check(kind, "host")
            self.assertEqual(0, code, said)
            for name in ("opening.png", "home.png"):
                self.assertIn(str(self.root / "out" / kind / name), said)
            for fake, why in (("no-screens", "no picture of the host's screens"), ("one-name", "it is given for two"), ("partial", "the run did not finish"), ("silent", "the run did not finish")):
                code, said = self.check(kind, "host", fake=fake)
                self.assertNotEqual(0, code, fake + said)
                self.assertIn(why, said)
            code, said = self.check(kind, "host", DAMAGE="cut-short", STAGE="home")
            self.assertNotEqual(0, code, said)
            self.assertIn("no picture of home: ", said)

    def test_a_run_with_the_real_service_is_its_own_tests_and_fetches_nothing(self):
        for asked, tests in (("service", "ServiceRunTests"), ("hosted", "HostedRunTests")):
            code, said = self.check(asked)
            self.assertEqual(code, 0, said)
            self.assertIn(f"only {tests}, offline 1", (self.root / "out" / "play.log").read_text())
        self.check("play")
        self.assertIn("only none, offline None", (self.root / "out" / "play.log").read_text())

    def test_the_headset_build_is_of_the_app_unless_a_beta_is_asked_for(self):
        for asked, edition in (([], "none"), (["beta"], "beta")):
            code, said = self.check("apk", *asked)
            self.assertEqual(0, code, said)
            self.assertIn(f"edition {edition}", said)
        code, said = self.check("apk", "betta")
        self.assertEqual(2, code)
        self.assertIn("no edition called betta", said)
        self.assertNotIn("Succeeded", said)

    def test_the_headset_build_is_told_the_revision_and_whether_anything_was_changed(self):
        def git(*command):
            return subprocess.run(["git", "-c", "user.name=T", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", *command], cwd=self.root, check=True, capture_output=True, text=True).stdout.strip()
        git("init", "-q")
        git("add", "scripts", "client")
        git("commit", "-q", "-m", "all there is")
        code, said = self.check("apk", "beta")
        self.assertEqual(0, code, said)
        self.assertIn(f"edition beta, of {git('rev-parse', 'HEAD')}, changed false", said)
        (self.root / "client" / "ProjectSettings" / "ProjectVersion.txt").write_text("m_EditorVersion: 6000.0.0f0\n\n")
        code, said = self.check("apk", "beta")
        self.assertEqual(0, code, said)
        self.assertIn(f"of {git('rev-parse', 'HEAD')}, changed true", said)

    def profile(self, name, run=None):
        """A folder in the profiles of the pictures, as a run named so marks it; with no run, as nobody has."""
        folder = self.root / "out" / "look" / "profile" / name
        (folder / "scene0" / "worlds").mkdir(parents=True)
        (folder / "scene0" / "worlds" / "_auto.ndjson").write_text(name)
        if run is not None:
            (folder / ".imaginevr-run").write_text(run + "\n")
        return folder

    def test_what_earlier_runs_marked_as_theirs_is_cleared_and_what_it_led_to_stays(self):
        own = self.root / "own"
        (own / "worlds").mkdir(parents=True)
        (own / "worlds" / "castle.ndjson").write_text("mine")
        for name in ("run1", "run2"):
            folder = self.profile(name, name)
            (folder / "scene0" / "more").symlink_to(own / "worlds")
            (folder / "all").symlink_to(own)
            (folder / "one.ndjson").symlink_to(own / "worlds" / "castle.ndjson")
        (self.root / "out" / "look" / "profile" / ".DS_Store").write_text("")
        code, said = self.check("look", self.a)
        self.assertEqual(0, code, said)
        self.assertFalse((self.root / "out" / "look" / "profile").exists())
        self.assertEqual("mine", (own / "worlds" / "castle.ndjson").read_text())

    def test_what_no_run_marked_is_not_cleared_and_nothing_is_started(self):
        own = self.root / "own"
        (own / "run3").mkdir(parents=True)
        (own / "run3" / "castle.ndjson").write_text("mine")
        (own / "run3" / ".imaginevr-run").write_text("run3\n")
        profiles = self.root / "out" / "look" / "profile"

        def a_link():
            profiles.mkdir(parents=True)
            (profiles / "run3").symlink_to(own / "run3")

        def all_a_link():
            profiles.parent.mkdir(parents=True)
            profiles.symlink_to(own)

        def a_marker_that_is_a_link():
            (self.profile("run3") / ".imaginevr-run").symlink_to(own / "run3" / ".imaginevr-run")

        def a_file():
            profiles.mkdir(parents=True)
            (profiles / "castle.ndjson").write_text("mine")

        for name, make in (("unmarked", lambda: self.profile("run3")), ("another run's", lambda: self.profile("run3", "run4")), ("a link", a_link),
                           ("all a link", all_a_link), ("a marker that is a link", a_marker_that_is_a_link), ("a file", a_file)):
            with self.subTest(name):
                shutil.rmtree(self.root / "out" / "look", ignore_errors=True)
                make()
                before = {path: path.is_symlink() or path.is_dir() or path.read_text() for path in self.root.rglob("*") if "look" in path.parts or "own" in path.parts}
                code, said = self.check("look", self.a)
                self.assertNotEqual(0, code, said)
                self.assertIn("refusing to clear", said)
                after = {path: path.is_symlink() or path.is_dir() or path.read_text() for path in self.root.rglob("*") if "look" in path.parts or "own" in path.parts}
                self.assertEqual(before, after)

    def test_old_pictures_do_not_cover_for_a_run_that_made_none(self):
        for kind in ("look", "build"):
            self.assertEqual(0, self.check(kind, self.a)[0])
            code, said = self.check(kind, self.a, fake="silent")
            self.assertNotEqual(0, code, said)
            self.assertIn("did not finish", said)
            self.assertIn("no picture of " + self.a, said)
            self.assertTrue((self.root / "out" / kind / "a_final_y0.png").is_file())

    def test_a_crash_after_everything_was_written_still_fails(self):
        for kind in ("look", "build"):
            code, said = self.check(kind, self.a, fake="crash")
            self.assertNotEqual(0, code, said)
            self.assertIn("exited with code 133", said)

    def test_a_crash_part_way_keeps_what_was_made(self):
        code, said = self.check("look", self.a, fake="partial")
        self.assertNotEqual(0, code, said)
        self.assertIn(str(self.root / "out" / "look" / "a_8.0_y0.png"), said)
        self.assertIn("at final", said)

    def test_a_hang_is_stopped_with_all_it_started(self):
        start = time.time()
        code, said = self.check("look", self.a, fake="hang", CHECK_TIMEOUT="3")
        self.assertNotEqual(0, code, said)
        self.assertIn("TIMED OUT", said)
        self.assertLess(time.time() - start, 30, "the child of the hung process was left holding the output")

    def test_a_missing_script_fails_and_the_others_are_still_shot(self):
        gone = str(self.root / "gone.ndjson")
        code, said = self.check("look", gone, self.a)
        self.assertNotEqual(0, code, said)
        self.assertIn("missing script " + gone, said)
        self.assertIn(str(self.root / "out" / "look" / "a_final_y0.png"), said)

    def test_what_a_fixture_says_is_to_be_seen_must_have_been_seen(self):
        beside = Path(self.a).with_suffix(".see.json")
        beside.write_text('[{"id": "lighthouse"}]', encoding="utf-8")
        code, said = self.check("look", self.a, self.b, SEE="Seen")
        self.assertEqual(code, 0, said)
        for seen, why in (("Occluded", "lighthouse is Occluded"), ("Absent", "lighthouse is Absent"), ("", "was never measured")):
            code, said = self.check("look", self.a, self.b, SEE=seen)
            self.assertNotEqual(code, 0, seen)
            self.assertIn(why, said)
        for broken in ("[]", "not json", '[{"name": "x"}]'):
            beside.write_text(broken, encoding="utf-8")
            code, said = self.check("look", self.a, SEE="")
            self.assertNotEqual(code, 0, broken)
            self.assertIn("is not a list of things to see", said)

    def test_a_world_that_never_settled_fails(self):
        code, said = self.check("look", self.a, fake="unsettled")
        self.assertNotEqual(0, code, said)
        self.assertIn("never settled", said)

    def test_a_player_from_an_earlier_build_is_not_run(self):
        self.assertEqual(0, self.check("build", self.a)[0])
        for fake in ("no-player", "build-fails"):
            code, said = self.check("build", self.a, fake=fake)
            self.assertNotEqual(0, code, said)
            self.assertNotIn("made by this run", said)

    def test_passing_tests_do_not_excuse_a_crash(self):
        self.assertEqual(0, self.check("play")[0])
        code, said = self.check("play", fake="crash")
        self.assertNotEqual(0, code, said)
        self.assertIn("exited with code 3", said)

    @staticmethod
    def report(result="Passed", passed=0, failed=0, skipped=0, inconclusive=0):
        return '<test-run result="%s" total="%d" passed="%d" failed="%d" skipped="%d" inconclusive="%d"/>' % (
            result, passed + failed + skipped + inconclusive, passed, failed, skipped, inconclusive)

    def test_a_run_in_which_nothing_passed_fails(self):
        for report in (self.report("Skipped:Ignored", skipped=10), self.report("Inconclusive", inconclusive=3),
                       self.report("Passed", skipped=2, inconclusive=1), self.report("Passed")):
            code, said = self.check("play", REPORT=report)
            self.assertNotEqual(0, code, report + said)
            self.assertIn("no test passed", said)
            self.assertIn(str(self.root / "out" / "play.xml"), said)

    def test_skips_among_passes_are_counted_and_allowed(self):
        for result in ("Passed", "Skipped:Ignored", "Skipped(Child)"):
            code, said = self.check("play", REPORT=self.report(result, passed=4, skipped=2, inconclusive=1))
            self.assertEqual(0, code, said)
            self.assertIn("4 of 7 passed, 2 skipped, 1 inconclusive", said)

    def test_a_report_that_is_broken_or_says_it_failed_fails(self):
        good = self.report(passed=1)
        broken = ["", good[:-10], "<test-suite/>", good.replace(' result="Passed"', ""), good.replace("Passed", "Failed(Child)", 1)]
        broken += [good.replace(' %s="%d"' % (name, count), "") for name, count in
                   (("total", 1), ("passed", 1), ("failed", 0), ("skipped", 0), ("inconclusive", 0))]
        broken.append(good.replace('passed="1"', 'passed="many"'))
        for report in broken:
            code, said = self.check("play", REPORT=report)
            self.assertNotEqual(0, code, report + said)
            self.assertIn(str(self.root / "out" / "play.xml"), said)
            self.assertNotIn("Traceback", said)

    def test_what_is_found_when_the_tests_are_over_fails_and_is_named(self):
        report = ('<test-run result="Failed(Child)" total="1" passed="1" failed="0" skipped="0" inconclusive="0"><test-suite type="Assembly" fullname="All" result="Failed">'
                  '<failure><message>One or more child tests had errors</message></failure><test-suite type="SetUpFixture" fullname="ImagineVR.Tests" result="Failed">'
                  '<failure><message>One or more child tests had errors\nTearDown : AssertionException :   a test wrote in the player\'s own folder: logs</message></failure>'
                  '<test-case fullname="A.b" result="Passed"/></test-suite></test-suite></test-run>')
        code, said = self.check("play", REPORT=report)
        self.assertNotEqual(0, code, said)
        self.assertIn("FAILED after ImagineVR.Tests | TearDown : AssertionException : a test wrote in the player's own folder: logs", said)
        self.assertNotIn("FAILED after All", said)

    def test_a_failed_test_fails_and_is_named(self):
        report = self.report("Failed(Child)", passed=2, failed=1).replace("/>", '><test-case fullname="A.B" result="Failed"/></test-run>')
        code, said = self.check("play", REPORT=report)
        self.assertNotEqual(0, code, said)
        self.assertIn("FAILED A.B", said)

    def test_a_picture_that_cannot_be_decoded_fails_and_is_named(self):
        for damage in ("signature", "cut-short", "bad-crc", "bad-stream", "missing-rows", "bad-filter"):
            for kind, stage, named in (("look", "timed", "t=2, yaw 90: "), ("look", "final", "at final, yaw 0: "),
                                       ("build", "probe", "no instancing probe: ")):
                code, said = self.check(kind, self.a, DAMAGE=damage, STAGE=stage, SNAP_TIMES="2", SNAP_YAWS="0,90")
                self.assertNotEqual(0, code, damage + said)
                self.assertIn(named, said)
                out = self.root / "out" / kind
                self.assertIn(str(out / ("probe.png" if stage == "probe" else "a_%s_y" % ("final" if stage == "final" else "2.0"))), said)
                for kept in ("manifest.ndjson", "census.ndjson"):
                    self.assertIn(str(out / kept), said)

    def test_every_kind_of_png_and_one_the_size_of_a_capture_is_accepted(self):
        def chunk(kind, body):
            return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))

        def png(width, height, depth, colour, interlace, rows):
            palette = chunk(b"PLTE", bytes(6)) if colour == 3 else b""
            packed = zlib.compress(rows)
            path = self.root / "picture.png"
            path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, depth, colour, 0, 0, interlace))
                             + palette + chunk(b"IDAT", packed[:5]) + chunk(b"IDAT", packed[5:]) + chunk(b"IEND", b""))
            return path

        for colour, samples, depths in ((0, 1, (1, 2, 4, 8, 16)), (2, 3, (8, 16)), (3, 1, (1, 2, 4, 8)), (4, 2, (8, 16)), (6, 4, (8, 16))):
            for depth in depths:
                self.assertIsNone(_fault(png(5, 3, depth, colour, 0, (bytes(1 + (5 * samples * depth + 7) // 8)) * 3)), (colour, depth))
        # the seven passes of a 3 by 3 picture: two of them are empty
        self.assertIsNone(_fault(png(3, 3, 8, 0, 1, bytes(2 + 2 + 3 + 2 + 2 + 4))))
        for colour, samples in ((2, 3), (6, 4)):
            path = png(1280, 720, 8, colour, 0, (b"\x04" + os.urandom(1280 * samples)) * 720)
            start = time.time()
            self.assertIsNone(_fault(path))
            self.assertLess(time.time() - start, 2)

    def test_two_captures_given_one_file_fail(self):
        other = self.root / "other"
        other.mkdir()
        same_named = self.script("other/a")
        code, said = self.check("look", self.a, same_named)
        self.assertEqual(0, code, said)
        code, said = self.check("look", self.a, same_named, fake="one-name")
        self.assertNotEqual(0, code, said)
        self.assertIn("for another capture", said)

    def test_values_that_round_alike_are_each_looked_for(self):
        code, said = self.check("look", self.a, SNAP_TIMES="2.01,2.02,2.02", SNAP_YAWS="10.1,10.2")
        self.assertEqual(0, code, said)
        self.assertIn("made by this run (6 pictures)", said)

    def test_a_catalog_that_differs_from_the_library_fails(self):
        for name in ("shared/catalog.json", "client/Assets/ImagineVR/Resources/CatalogVersion.txt"):
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("as committed\n")
        for command in (["init", "-q"], ["add", "shared", "client"],
                        ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-qm", "as committed"]):
            subprocess.run(["git", "-C", str(self.root), *command], check=True)
        self.assertEqual(0, self.check("catalog")[0])
        for fake in ("silent", "drift"):
            code, said = self.check("catalog", fake=fake)
            self.assertNotEqual(0, code, said)

    def test_a_unity_that_is_not_there_fails(self):
        for kind in (["play"], ["look", self.a], ["build", self.a]):
            code, said = self.check(*kind, UNITY=str(self.root / "nothing"))
            self.assertNotEqual(0, code, said)


if __name__ == "__main__":
    unittest.main(verbosity=2 if "-v" in sys.argv else 1)
