using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Whose folder the app is in (#299). Two stand-in homes, of the app people have and of a beta beside it, each with a
    /// secret, a server that counts who asks, saves, photos and logs: a run of ours reads and changes nothing in either.
    /// The real one is never looked at (see OwnProfile).
    /// </summary>
    public sealed class ProfileTests
    {
        sealed class Home
        {
            public string Folder, Secret;
            public FakeServer Server;
            public Dictionary<string, string> Before;
        }

        string _root, _out, _dataBefore, _personalBefore;
        Home _app, _beta;
        GameObject _runner;
        int? _exit;

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);
            ImagineApp.Quiet = true;
            _dataBefore = ImagineApp.DataFolder;
            _personalBefore = Profile.Personal;
            _root = Path.Combine(Path.GetTempPath(), "imaginevr-profile-tests-" + Guid.NewGuid().ToString("N"));
            _out = Path.Combine(_root, "out");
            _app = Furnished("ImagineVR");
            _beta = Furnished("ImagineVR Beta");
            _exit = null;
        }

        [TearDown]
        public void TearDown()
        {
            Stop();
            ImagineApp.DataFolder = _dataBefore;
            Profile.Personal = _personalBefore;
            ImagineApp.Quiet = false;
            _app.Server.Dispose();
            _beta.Server.Dispose();
            Directory.Delete(_root, true);
        }

        Home Furnished(string name)
        {
            var home = new Home { Folder = Path.Combine(_root, "home of " + name, name), Secret = "secret-of-" + Guid.NewGuid().ToString("N"), Server = new FakeServer { Auto = r => r.Answer(204) } };
            void Put(string file, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(home.Folder, file)));
                File.WriteAllText(Path.Combine(home.Folder, file), text);
            }
            Put("imagine.json", "{\"server_url\":\"" + home.Server.Url + "\",\"app_token\":\"" + home.Secret + "\"}");
            Put("preferences.json", "{\"preferences\":[{\"text\":\"" + home.Secret + "\",\"on\":true}]}");
            foreach (string world in new[] { "_auto", "_last", "w-castle" }) Put("worlds/" + world + ".ndjson", "{\"imagine_save\":1,\"name\":\"" + world + "\"}\n{\"op\":\"sky\",\"preset\":\"night\"}\n");
            for (int i = 0; i < 5; i++) Put("ImagineVR-photo-" + i + ".png", "a photo of the family, " + i);
            for (int i = 0; i < 25; i++) Put("logs/session-20250101-0000" + i.ToString("00") + ".ndjson", "{}\n");      // more than are kept: an app at home here would clear some
            home.Before = Contents(home.Folder);
            return home;
        }

        static Dictionary<string, string> Contents(string folder)
        {
            var found = new Dictionary<string, string>();
            using (var hash = System.Security.Cryptography.SHA256.Create())
                foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                    found[file.Substring(folder.Length)] = Convert.ToBase64String(hash.ComputeHash(File.ReadAllBytes(file)));
            return found;
        }

        static void Untouched(Home home, string when)
        {
            CollectionAssert.AreEquivalent(home.Before, Contents(home.Folder), when);
            Assert.AreEqual(0, home.Server.All.Count, when + ": it was asked for " + string.Join(", ", home.Server.All.Select(r => r.Path)));
        }

        void Stop()
        {
            if (_runner != null) Object.DestroyImmediate(_runner);
            while (ImagineApp.Instance != null) Object.DestroyImmediate(ImagineApp.Instance.gameObject);
            Library.ForgetMade();
            Physics.gravity = new Vector3(0f, -9.81f, 0f);
        }

        // ------------------------------------------------------------------ a run of ours

        SnapshotRunner Pictures(params string[] scripts)
        {
            _exit = null;
            ImagineApp.DataFolder = null;       // as it is when the app is started
            Assert.IsTrue(SnapshotRunner.SetAside(_out, "run"));
            new GameObject("ImagineVR").AddComponent<ImagineApp>();
            _runner = new GameObject("SnapshotRunner");
            SnapshotRunner r = _runner.AddComponent<SnapshotRunner>();
            r.ScriptFiles = scripts;
            r.OutputDir = _out;
            r.RunId = "run";
            r.Times = new[] { 1f };
            r.Width = 320;
            r.Height = 180;
            r.Exit = code => _exit = code;
            return r;
        }

        IEnumerator Until(Func<bool> met, string what, float seconds = 60f)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!met())
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what);
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator PicturesPhotosAndLogsOfARunAreInItsOwnFolderAndNobodyIsAsked()
        {
            Profile.Personal = _app.Folder;
            string script = Path.Combine(_root, "scene.ndjson");
            File.WriteAllText(script, "{\"op\":\"sky\",\"preset\":\"morning\"}\n{\"op\":\"terrain\",\"type\":\"flat\"}\n{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[0,1,6],\"image_url\":\"http://s/v1/gen/k1\"}\n{\"op\":\"give\",\"id\":\"cam\",\"asset\":\"camera\"}\n{\"op\":\"saves\",\"act\":\"save\",\"name\":\"castle\"}\n");
            for (int time = 0; time < 3; time++)
            {
                // the first is cut off in the middle, the second is short of a script, and the third goes well
                if (time == 1) LogAssert.Expect(LogType.Error, new Regex("missing script"));
                Pictures(time == 1 ? new[] { Path.Combine(_root, "gone.ndjson"), script } : new[] { script }).Times = new[] { time == 0 ? 60f : 1f };
                string profile = Path.Combine(_out, "profile", "run");
                StringAssert.StartsWith(profile, SessionLog.Path);
                Assert.IsFalse(File.Exists(Path.Combine(profile, "left")), "it begins with nothing");
                File.WriteAllText(Path.Combine(profile, "left"), "");
                Assert.AreEqual("none", ImagineApp.Instance.Client.Settings.Source);
                Assert.AreEqual(Profile.NoServer, ImagineApp.Instance.Client.Settings.ServerUrl);

                World world = ImagineApp.Instance.World;
                ImagineApp.Instance.StartCoroutine(ImagineApp.Instance.WatchServer());      // as one that is not quiet does
                Prop camera = null;
                yield return Until(() => (camera = world.Props.All.FirstOrDefault(p => p != null && p.GroupId == "cam")) != null, "the camera");
                var said = new List<string>();
                world.Happened += said.Add;
                world.Noted += said.Add;
                for (int i = 0; i < 6; i++)
                {
                    typeof(Grabber).GetMethod("Grab", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(ImagineApp.Instance.Rig.RightGrabber, new object[] { camera, "test" });
                    camera.GetComponent<HeldItemRuntime>().Use(true, true, camera.transform.position, Vector3.forward);
                    yield return new WaitForSeconds(0.4f);
                }
                yield return Until(() => Directory.GetFiles(profile, "ImagineVR-photo-*.png", SearchOption.AllDirectories).Length == 5, "the newest five photos");
                foreach (string each in said) StringAssert.DoesNotContain("photo", each);
                if (time == 0) Assert.IsNull(_exit, "it is still under way");
                else
                {
                    yield return Until(() => _exit != null, "the end of the run");
                    Assert.AreEqual(time == 1 ? 1 : 0, _exit);
                    Assert.IsNotEmpty(Directory.GetFiles(profile, "w-castle.ndjson", SearchOption.AllDirectories), "the script's save");
                }
                string log = SessionLog.Path;
                Stop();
                string written = File.ReadAllText(log);
                StringAssert.Contains("\"kind\":\"photo\"", written);
                StringAssert.DoesNotContain("ImagineVR-photo", written, "where the photos are is no line of a log");
                Untouched(_app, "after run " + time);
            }
            foreach (string file in Directory.GetFiles(_out, "*", SearchOption.AllDirectories)) StringAssert.DoesNotContain(_app.Secret, File.ReadAllText(file), file);
        }

        /// <summary>Where the run's folder cannot be had, the app does not start at the player's instead.</summary>
        [Test]
        public void ARunThatCannotBeSetAsideStartsNowhereNearThePlayer()
        {
            Profile.Personal = _app.Folder;
            ImagineApp.DataFolder = null;
            string taken = Path.Combine(_out, "profile", "run");
            Directory.CreateDirectory(taken);
            File.WriteAllText(Path.Combine(taken, "somebody's.txt"), "kept");
            LogAssert.Expect(LogType.Error, new Regex("^Snapshot: refusing to run: .*no run called run has marked it"));
            Assert.IsFalse(SnapshotRunner.SetAside(_out, "run"));
            Assert.IsTrue(Profile.Disposable);
            StringAssert.DoesNotContain(_root, ImagineApp.Data);
            Assert.AreEqual(Profile.NoServer, ImagineSettings.Load().ServerUrl);
            Assert.AreEqual("kept", File.ReadAllText(Path.Combine(taken, "somebody's.txt")));
            Untouched(_app, "refused");
        }

        /// <summary>A server that is meant is named in the run's own folder, and only there.</summary>
        [Test]
        public void ARunMayBeGivenAServerOfItsOwn()
        {
            Profile.Personal = _app.Folder;
            SnapshotRunner.Isolate(_out, "run");
            Directory.CreateDirectory(ImagineApp.Data);
            File.WriteAllText(Path.Combine(ImagineApp.Data, "imagine.json"), "{\"server_url\":\"http://127.0.0.1:4/\"}");
            ImagineSettings s = ImagineSettings.Load();
            Assert.AreEqual("http://127.0.0.1:4", s.ServerUrl);
            Assert.AreEqual("none", s.AppToken);
        }

        // ------------------------------------------------------------------ a beta beside the app

        [UnityTest]
        public IEnumerator ABetaIsAtHomeInItsOwnAndLeavesTheAppsAlone()
        {
            Profile.Personal = _beta.Folder;
            ImagineApp.DataFolder = null;
            ImagineApp app = new GameObject("ImagineVR").AddComponent<ImagineApp>();
            StringAssert.StartsWith(_beta.Folder, SessionLog.Path);
            app.StartCoroutine(app.WatchServer());      // (a quiet app does not by itself)
            yield return Until(() => _beta.Server.All.Count > 0, "the beta to ask its own server");
            Assert.AreEqual(_beta.Secret, app.Client.Settings.AppToken);
            Stop();
            Untouched(_app, "beside the beta");

            // and one that is new has nothing in it, wherever the app's is
            Profile.Personal = Path.Combine(_root, "home of a new beta", "ImagineVR Beta");
            Directory.CreateDirectory(Profile.Personal);
            File.WriteAllText(Path.Combine(Profile.Personal, "imagine.json"), "{\"server_url\":\"" + Profile.NoServer + "\"}");
            app = new GameObject("ImagineVR").AddComponent<ImagineApp>();
            yield return null;
            Assert.AreNotEqual(_app.Secret, app.Client.Settings.AppToken);
            Stop();
            Assert.IsEmpty(Directory.GetFiles(Profile.Personal, "*.png", SearchOption.AllDirectories));
            Assert.IsEmpty(Directory.Exists(Path.Combine(Profile.Personal, "worlds")) ? Directory.GetFiles(Path.Combine(Profile.Personal, "worlds")) : new string[0], "nothing was brought over");
            Untouched(_app, "beside the new beta");
        }

#if UNITY_EDITOR
        static Exception Built(string edition, Action build)
        {
            Type builder = Type.GetType("ImagineVR.EditorTools.Builder, Assembly-CSharp-Editor", true);
            try { builder.GetMethod("As", BindingFlags.Static | BindingFlags.Public).Invoke(null, new object[] { edition, UnityEditor.BuildTargetGroup.Android, build }); return null; }
            catch (TargetInvocationException e) { return e.InnerException; }
        }

        [Test]
        public void ABetaIsBuiltAsAnAppOfItsOwnAndTheAppAsItWas()
        {
            string file = Path.Combine(Application.dataPath, "..", "ProjectSettings", "ProjectSettings.asset"), was = File.ReadAllText(file);
            string Named() => UnityEditor.PlayerSettings.productName + "|" + UnityEditor.PlayerSettings.GetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android);
            string app = Named(), built = null;
            Assert.AreEqual("ImagineVR|com.hacklanta.imaginevr", app, "the app people have");
            foreach (string none in new[] { null, "" })
            {
                Assert.IsNull(Built(none, () => built = Named()));
                Assert.AreEqual(app, built);
            }
            Assert.IsNull(Built("beta", () => built = Named()));
            Assert.AreEqual("ImagineVR Beta|com.hacklanta.imaginevr.beta", built);
            Assert.IsNull(Built("check", () => built = Named()));
            Assert.AreEqual("ImagineVR Check|com.hacklanta.imaginevr.check", built, "what is built to be tried keeps nothing where the app does");
            Assert.AreEqual(app, Named());
            Assert.AreEqual(was, File.ReadAllText(file));

            Assert.IsInstanceOf<IOException>(Built("beta", () => throw new IOException("no room")));
            Assert.AreEqual(app, Named(), "however it went");
            Assert.AreEqual(was, File.ReadAllText(file));

            built = null;
            Assert.IsInstanceOf<ArgumentException>(Built("betta", () => built = Named()));
            Assert.IsNull(built, "nothing is built as what nobody meant");
        }
#endif

        // ------------------------------------------------------------------ clearing away

        static void LinkTo(string target, string link)
        {
            using (Process ln = Process.Start(new ProcessStartInfo("/bin/ln", "-s \"" + target + "\" \"" + link + "\"") { UseShellExecute = false })) { ln.WaitForExit(); Assert.AreEqual(0, ln.ExitCode); }
        }

        [Test]
        public void OnlyWhatARunMarkedAsItsOwnIsClearedAway()
        {
            string runs = Path.Combine(_root, "runs"), mine = Profile.Make(runs, "mine"), other = Profile.Make(runs, "other");
            File.WriteAllText(Path.Combine(other, "kept"), "kept");
            Directory.CreateDirectory(Path.Combine(runs, "bare"));
            File.WriteAllText(Path.Combine(runs, "bare", "kept"), "kept");
            Directory.CreateDirectory(Path.Combine(runs, "strange"));
            File.WriteAllText(Path.Combine(runs, "strange", Profile.Marker), "other\n");
            File.WriteAllText(Path.Combine(runs, Profile.Marker), "..\n");
            LinkTo(other, Path.Combine(runs, "link"));
            Directory.CreateDirectory(Path.Combine(runs, "borrowed"));
            LinkTo(Path.Combine(other, Profile.Marker), Path.Combine(runs, "borrowed", Profile.Marker));
            File.WriteAllText(Path.Combine(runs, "file"), "kept");
            LinkTo(runs, Path.Combine(_root, "runs elsewhere"));
            Dictionary<string, string> before = Contents(_root);

            foreach (string run in new[] { "..", ".", "...", "", " ", null, "../runs", "../home of ImagineVR", "mine/..", "mine/../other", other, "/", "\\", "bare", "strange", "link", "borrowed", "file" })
            {
                Assert.Throws<InvalidOperationException>(() => Profile.Clear(runs, run), "\"" + run + "\"");
                Assert.Throws<InvalidOperationException>(() => Profile.Make(runs, run), "\"" + run + "\"");
            }
            Assert.Throws<InvalidOperationException>(() => Profile.Clear(Path.Combine(_root, "runs elsewhere"), "mine"));
            Assert.Throws<InvalidOperationException>(() => Profile.Clear("", "mine"));
            CollectionAssert.AreEquivalent(before, Contents(_root), "and nothing was touched");

            // what it linked to is not its own, and stays when it goes
            Directory.CreateDirectory(Path.Combine(mine, "scene0", "worlds"));
            File.WriteAllText(Path.Combine(mine, "scene0", "worlds", "_auto.ndjson"), "");
            LinkTo(_app.Folder, Path.Combine(mine, "scene0", "home"));
            LinkTo(Path.Combine(_app.Folder, "imagine.json"), Path.Combine(mine, "imagine.json"));
            LinkTo(Path.Combine(_root, "nowhere"), Path.Combine(mine, "scene0", "lost"));
            Profile.Clear(runs, "mine");
            Assert.IsFalse(Directory.Exists(mine));
            Profile.Clear(runs, "mine");       // there is none: nothing to do
            CollectionAssert.AreEquivalent(before.Where(f => !f.Key.Contains("/mine/")), Contents(_root));
            Untouched(_app, "what it led to");
        }

        /// <summary>One place says where the player's own is. Whatever asks the system by itself is not set aside with the rest.</summary>
        [Test]
        public void NothingElseAsksTheSystemForThePlayersFolder()
        {
            var found = new List<string>();
            foreach (string file in Directory.GetFiles(Path.Combine(Application.dataPath, "ImagineVR", "Scripts"), "*.cs", SearchOption.AllDirectories))
                if (Path.GetFileName(file) != "Profile.cs" && Regex.IsMatch(File.ReadAllText(file), @"persistentDataPath|PlayerPrefs|SpecialFolder")) found.Add(Path.GetFileName(file));
            CollectionAssert.IsEmpty(found);
        }
    }
}
