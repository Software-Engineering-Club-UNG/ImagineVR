using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The snapshot runner: what the final picture and census are of, that one script cannot reach
    /// the next, and that nobody's saved worlds are touched. The "player's" folder here is a
    /// temporary one full of stand-in saves; the real one is never looked at.
    /// </summary>
    public sealed class SnapshotTests
    {
        string _root, _player, _out, _dataBefore;
        Dictionary<string, string> _before;
        GameObject _runner;
        int? _exit;

        const string Sky = "{\"op\":\"sky\",\"preset\":\"morning\",\"t\":0.3}\n{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.3}\n";

        [SetUp]
        public void SetUp()
        {
            _dataBefore = ImagineApp.DataFolder;
            _root = Path.Combine(Path.GetTempPath(), "imaginevr-snapshot-tests-" + System.Guid.NewGuid().ToString("N"));
            _player = Path.Combine(_root, "player");
            _out = Path.Combine(_root, "out");
            Directory.CreateDirectory(Path.Combine(_player, "worlds"));
            foreach (string name in new[] { "_auto", "_last", "w-castle" })
                File.WriteAllText(Path.Combine(_player, "worlds", name + ".ndjson"), "{\"imagine_save\":1,\"name\":\"" + name + "\"}\n{\"op\":\"sky\",\"preset\":\"night\"}\n");
            _before = Contents(_player);
            _exit = null;
            // Kept outside any app. The first one built would otherwise own the sounds, and every
            // later test that plays one would find them destroyed with it.
            Sfx.Init(null);
            ImagineApp.Quiet = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (_runner != null) Object.DestroyImmediate(_runner);
            while (ImagineApp.Instance != null) Object.DestroyImmediate(ImagineApp.Instance.gameObject);
            Library.ForgetMade();
            Physics.gravity = new Vector3(0f, -9.81f, 0f);
            ImagineApp.DataFolder = _dataBefore;
            ImagineApp.Quiet = false;
            Directory.Delete(_root, true);
        }

        static Dictionary<string, string> Contents(string folder)
        {
            var found = new Dictionary<string, string>();
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                found[file.Substring(folder.Length)] = System.Convert.ToBase64String(File.ReadAllBytes(file));
            return found;
        }

        string Script(string name, string text)
        {
            string path = Path.Combine(_root, name + ".ndjson");
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>A sky, a floor and then this many cubes, one paced statement each.</summary>
        string Cubes(string name, int count)
        {
            var text = new StringBuilder(Sky);
            for (int i = 0; i < count; i++)
                text.Append("{\"op\":\"spawn\",\"id\":\"c" + i + "\",\"asset\":\"cube\",\"at\":[" + (i % 7 * 2 - 6) + ",1," + (8 + i / 7 * 2) + "]}\n");
            return Script(name, text.ToString());
        }

        /// <summary>Starts as the built player does: storage is set aside first, then the app, then the runner.</summary>
        SnapshotRunner Start(params string[] scripts)
        {
            // what a player would have had: everything the app writes before this is moved lands here
            ImagineApp.DataFolder = _player;
            SnapshotRunner.Isolate(_out, "test");
            new GameObject("ImagineVR").AddComponent<ImagineApp>();
            StringAssert.StartsWith(_root, SessionLog.Path, "the app was started on a player's own folder");
            _runner = new GameObject("SnapshotRunner");
            SnapshotRunner r = _runner.AddComponent<SnapshotRunner>();
            r.ScriptFiles = scripts;
            r.OutputDir = _out;
            r.RunId = "test";
            r.Times = new[] { 1f };
            r.Width = 320;
            r.Height = 180;
            r.Exit = code => _exit = code;
            return r;
        }

        IEnumerator Finished()
        {
            float give = Time.realtimeSinceStartup + 120f;
            while (_exit == null && Time.realtimeSinceStartup < give) yield return null;
            Assert.IsNotNull(_exit, "the runner never ended its run");
        }

        void Stop()
        {
            Object.DestroyImmediate(_runner);
            Object.DestroyImmediate(ImagineApp.Instance.gameObject);
            Library.ForgetMade();
            _exit = null;
        }

        List<Dictionary<string, object>> Lines(string file)
        {
            var lines = new List<Dictionary<string, object>>();
            foreach (string line in File.ReadAllLines(Path.Combine(_out, file))) lines.Add(MiniJson.ParseObject(line));
            return lines;
        }

        Dictionary<string, string> Census()
        {
            var scenes = new Dictionary<string, string>();
            string[] lines = File.ReadAllLines(Path.Combine(_out, "census.ndjson"));
            foreach (string line in lines) scenes[(string)MiniJson.ParseObject(line)["scene"]] = line;
            return scenes;
        }

        bool Settled(string script)
        {
            foreach (var line in Lines("manifest.ndjson"))
                if (line.ContainsKey("census") && (string)line["script"] == script) return (bool)line["settled"];
            Assert.Fail("no census line for " + script);
            return false;
        }

        [UnityTest]
        public IEnumerator TheFinalPictureAndCensusWaitForTheLastCommand()
        {
            string late = Cubes("late", 28);    // the last lands about ten seconds in
            Start(late).Times = new[] { 8f };
            yield return Finished();
            Assert.AreEqual(0, _exit);
            Assert.AreEqual(28.0, MiniJson.ParseObject(Census()["late"])["groups"]);
            Assert.IsTrue(Settled(late));
            Assert.IsTrue(File.Exists(Path.Combine(_out, "late_t8_y0.png")), "the timed picture is still taken");
            Assert.IsTrue(File.Exists(Path.Combine(_out, "late_final_y0.png")));
        }

        [UnityTest]
        public IEnumerator TheGroundIsFinishedBeforeTheFinalPicture()
        {
            bool busyAtEnd = true, ground = false;
            SnapshotRunner r = Start(Script("hills", Sky.Replace("\"flat\"", "\"hills\"").Replace("\"t\":0.3}\n", "\"t\":6}\n")));
            r.Times = new[] { 0.1f };
            r.Exit = code =>
            {
                _exit = code;
                busyAtEnd = ImagineApp.Instance.World.Terrain.Busy;
                ground = ImagineApp.Instance.World.Terrain.HasGround;
            };
            yield return Finished();
            Assert.AreEqual(0, _exit);
            Assert.IsTrue(ground);
            Assert.IsFalse(busyAtEnd);
        }

        [UnityTest]
        public IEnumerator ScenesComeOutTheSameAloneAndInEitherOrder()
        {
            // the first leaves behind all it can: commands still queued, a made thing, gravity, a save
            string first = Cubes("first", 12);
            File.AppendAllText(first, "{\"op\":\"make\",\"id\":\"gizmo\",\"parts\":[{\"shape\":\"sphere\",\"size\":[1,1,1]}]}\n" +
                "{\"op\":\"physics\",\"gravity\":0.2}\n{\"op\":\"saves\",\"act\":\"save\",\"name\":\"keep\"}\n");
            string second = Script("second", Sky + "{\"op\":\"spawn\",\"id\":\"g\",\"asset\":\"gizmo\",\"at\":[0,1,6]}\n{\"op\":\"saves\",\"act\":\"load\",\"name\":\"keep\"}\n");

            var alone = new Dictionary<string, string>();
            foreach (string script in new[] { first, second })
            {
                Start(script);
                yield return Finished();
                Assert.AreEqual(0, _exit);
                foreach (var scene in Census()) alone[scene.Key] = scene.Value;
                Stop();
            }
            foreach (string[] order in new[] { new[] { first, second }, new[] { second, first } })
            {
                Start(order);
                yield return Finished();
                Assert.AreEqual(0, _exit);
                Dictionary<string, string> together = Census();
                Assert.AreEqual(alone["first"], together["first"]);
                Assert.AreEqual(alone["second"], together["second"]);
                Stop();
            }
        }

        [UnityTest]
        public IEnumerator ScriptsAndNumbersThatWouldBeNamedAlikeEachGetTheirOwnPicture()
        {
            string Under(string folder, int cubes)
            {
                Directory.CreateDirectory(Path.Combine(_root, folder));
                string path = Path.Combine(_root, folder, "scene.ndjson");
                File.Move(Cubes("unplaced", cubes), path);
                return path;
            }
            string before = Under("before", 1), after = Under("after", 3), lone = Cubes("lone", 1);

            var runs = new List<List<string>>();
            foreach (string[] order in new[] { new[] { before, after, lone }, new[] { lone, after, before, after } })
            {
                SnapshotRunner r = Start(order);
                r.Times = new[] { 1.02f, 1.01f, 1.02f };
                r.Yaws = new[] { 10.1f, 10.2f, 90f };
                yield return Finished();
                Assert.AreEqual(0, _exit);

                var made = new List<string>();
                foreach (var line in Lines("manifest.ndjson"))
                    if (line.ContainsKey("time"))
                    {
                        string file = (string)line["file"];
                        Assert.IsTrue(File.Exists(Path.Combine(_out, file)), file);
                        made.Add(line["script"] + " " + line["time"] + " " + line["yaw"] + " " + file);
                    }
                Assert.AreEqual(3 * 3 * 3, made.Count, "each script, at both times and at the end, each way");
                made.Sort(System.StringComparer.Ordinal);
                runs.Add(made);
                CollectionAssert.Contains(made, before + " 1.01 10.1 scene-before_t1.01_y10.1.png");
                CollectionAssert.Contains(made, after + " 1.02 10.2 scene-after_t1.02_y10.2.png");
                CollectionAssert.Contains(made, lone + " final 90 lone_final_y90.png");
                Dictionary<string, string> census = Census();
                Assert.AreEqual(1.0, MiniJson.ParseObject(census["scene-before"])["groups"]);
                Assert.AreEqual(3.0, MiniJson.ParseObject(census["scene-after"])["groups"]);
                Stop();
            }
            CollectionAssert.AreEqual(runs[0], runs[1], "the order of the asking changed what things are called");
        }

        [UnityTest]
        public IEnumerator AStalledScriptTimesOutAndTheNextStartsClean()
        {
            string stalled = Cubes("stalled", 3), next = Cubes("next", 1);
            SnapshotRunner r = Start(stalled, next);
            r.PlaybackLimit = 3f;
            ImagineApp.Instance.Conductor.Pace = 100f;     // the second statement never comes
            LogAssert.Expect(LogType.Error, new Regex("stalled timed out waiting for the script"));
            yield return Finished();
            Assert.AreEqual(2, _exit);
            Assert.IsFalse(Settled(stalled));
            Assert.IsTrue(File.Exists(Path.Combine(_out, "stalled_final_y0.png")), "what there was is kept");
            Assert.IsTrue(Settled(next));
            Assert.AreEqual(1.0, MiniJson.ParseObject(Census()["next"])["groups"]);
        }

        [UnityTest]
        public IEnumerator AWorldStillChangingAtTheLimitFails()
        {
            SnapshotRunner r = Start(Script("slow", "{\"op\":\"sky\",\"preset\":\"morning\",\"t\":60}\n"));
            r.SettleLimit = 2f;
            LogAssert.Expect(LogType.Error, new Regex("slow timed out waiting for the sky"));
            yield return Finished();
            Assert.AreEqual(2, _exit);
        }

        [UnityTest]
        public IEnumerator PlayersSavesAreUntouchedEvenWhenTheRunFails()
        {
            string saving = Script("saving", Sky + "{\"op\":\"spawn\",\"id\":\"a\",\"asset\":\"cube\",\"at\":[0,1,6]}\n" +
                "{\"op\":\"saves\",\"act\":\"save\",\"name\":\"castle\"}\n{\"op\":\"saves\",\"act\":\"delete\",\"name\":\"castle\"}\n" +
                "{\"op\":\"saves\",\"act\":\"save\",\"name\":\"castle\"}\n");
            LogAssert.Expect(LogType.Error, new Regex("missing script"));
            Start(Path.Combine(_root, "gone.ndjson"), saving);
            yield return Finished();
            Assert.AreEqual(1, _exit);
            Assert.IsTrue(File.Exists(Path.Combine(_out, "saving_final_y0.png")));
            Stop();

            CollectionAssert.AreEquivalent(_before, Contents(_player));
            Assert.IsNotEmpty(Directory.GetFiles(Path.Combine(_out, "profile"), "w-castle.ndjson", SearchOption.AllDirectories), "the script's save went to the run's own folder");
        }
    }
}
