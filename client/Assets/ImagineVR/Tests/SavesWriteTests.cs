using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What is said about a save is what became of its file, and a whole file is never written over with part of a place.</summary>
    public class SavesWriteTests
    {
        GameObject _head, _root;
        World _world;
        Saves _saves;
        string _folder;
        readonly List<string> _notes = new List<string>();

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _folder = Path.Combine(Application.temporaryCachePath, "write-test-" + System.Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _notes.Clear();
            _world.Noted += _notes.Add;
            Start();
        }

        void Start()
        {
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        void Build()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            Play("{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"rock\",\"at\":[0,0,8]}");
        }

        string PathOf(string file) => Path.Combine(_folder, file + ".ndjson");
        int Said(string what) => _notes.Count(n => n.Contains(what));
        int Announced => _notes.Count(n => n.StartsWith("saved as"));

        IEnumerator Loaded()
        {
            for (int i = 0; i < 3000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
        }

        // ------------------------------------------------------------------ #59: what became of the file

        [UnityTest]
        public IEnumerator AWriteThatFailsIsNotCalledASave()
        {
            Build();
            Assert.IsTrue(_saves.Save("castle"));
            _saves.Flush();
            string good = File.ReadAllText(PathOf("w-castle"));

            // nothing can be written beside either file: something that is not a file is in the way
            Directory.CreateDirectory(PathOf("w-castle") + ".tmp");
            Directory.CreateDirectory(PathOf("w-village") + ".tmp");
            Play("{\"op\":\"spawn\",\"id\":\"well\",\"asset\":\"rock\",\"at\":[4,0,8]}");
            _notes.Clear();
            _saves.Save("castle");
            _saves.Flush();
            yield return null;
            Assert.AreEqual(0, Announced, string.Join("\n", _notes));
            Assert.AreEqual(1, Said("could not save"), string.Join("\n", _notes));
            Assert.AreEqual("castle", _saves.Current);
            Assert.AreEqual(good, File.ReadAllText(PathOf("w-castle")));

            _notes.Clear();
            _saves.Save("village");
            _saves.Flush();
            yield return null;
            Assert.AreEqual(0, Announced, string.Join("\n", _notes));
            Assert.AreEqual(1, Said("could not save"), string.Join("\n", _notes));
            Assert.AreEqual("castle", _saves.Current, "still the save it was");
            CollectionAssert.AreEquivalent(new[] { "castle" }, _saves.Names());
        }

        IEnumerator Over()
        {
            // well short of real seconds: only a write that is stuck gets this far
            for (float until = Time.realtimeSinceStartup + 10f; _over < _asked && Time.realtimeSinceStartup < until;) yield return null;
            Assert.AreEqual(_asked, _over, "every write has an end");
        }
        int _asked, _over;

        void Follow() { _asked = _over = 0; _saves.Written += _ => _over++; }
        void Ask(string name) { Assert.IsTrue(_saves.Save(name)); _asked++; }

        /// <summary>The disk refuses at one step of a write; at the end of it everything is as it was, one line says so, and asking again works.</summary>
        [UnityTest]
        public IEnumerator AFailureAtAnyStepLeavesTheLastGoodSave([Values("create", "write", "flush", "replace")] string bad)
        {
            Follow();
            Build();
            Ask("castle");
            yield return Over();
            Assert.AreEqual("castle", _saves.Current);
            string good = File.ReadAllText(PathOf("w-castle"));

            Play("{\"op\":\"spawn\",\"id\":\"well\",\"asset\":\"rock\",\"at\":[4,0,8]}");
            _saves.Step = (step, path) => { if (step == bad) throw new IOException("no room"); };
            _notes.Clear();
            Ask("castle");
            yield return Over();
            Assert.AreEqual(1, _notes.Count, string.Join("\n", _notes));
            StringAssert.Contains("could not save \"castle\"", _notes[0]);
            StringAssert.Contains("still there", _notes[0]);
            Assert.AreEqual("castle", _saves.Current);
            Assert.AreEqual(good, File.ReadAllText(PathOf("w-castle")));

            _notes.Clear();
            Ask("village");
            yield return Over();
            Assert.AreEqual(1, _notes.Count, string.Join("\n", _notes));
            StringAssert.Contains("Nothing is kept", _notes[0]);
            Assert.AreEqual("castle", _saves.Current, "still the save it was");
            CollectionAssert.AreEquivalent(new[] { "castle" }, _saves.Names());
            Assert.AreEqual("saved worlds: castle", _saves.Summary);
            Assert.AreEqual(0, Directory.GetFiles(_folder, "*.tmp").Length, "nothing half written is left lying about");

            // "try again", with no name: the one that did not work, and not over the castle
            _saves.Step = null;
            _notes.Clear();
            _saves.Handle(Statement.Make("saves", "act", "save", "name", "it"));
            _asked++;
            yield return Over();
            CollectionAssert.AreEqual(new[] { "saved as \"village\"" }, _notes);
            Assert.AreEqual("village", _saves.Current);
            Assert.AreEqual(good, File.ReadAllText(PathOf("w-castle")));
            CollectionAssert.AreEquivalent(new[] { "castle", "village" }, _saves.Names());

            Assert.IsTrue(_saves.Load("castle"));
            yield return Loaded();
            Assert.IsNull(_world.Objects.Get("well"));
            Assert.IsTrue(_saves.Load("village"));
            yield return Loaded();
            Assert.IsNotNull(_world.Objects.Get("well"));
        }

        [UnityTest]
        public IEnumerator NothingIsSaidOrListedOrWaitedForUntilTheFileIsInItsPlace()
        {
            Follow();
            Build();
            using (var gate = new System.Threading.ManualResetEventSlim())
            {
                _saves.Step = (step, path) => { if (step == "replace") gate.Wait(8000); };
                float started = Time.realtimeSinceStartup;
                Ask("castle");
                Ask("My Castle");       // the same one, though there is no file to know it by yet
                for (int i = 0; i < 20; i++)
                {
                    CollectionAssert.IsEmpty(_saves.Names());
                    _saves.Handle(Statement.Make("saves", "act", "list"));
                    yield return null;
                }
                Assert.Less(Time.realtimeSinceStartup - started, 4f, "nobody waited for the disk");
                Assert.AreEqual(0, _over);
                Assert.IsNull(_saves.Current);
                Assert.IsNull(_saves.Summary);
                Assert.AreEqual(0, Said("saved as"));
                gate.Set();
                yield return Over();
            }
            Assert.AreEqual(2, Said("saved as \"castle\""), string.Join("\n", _notes));
            Assert.AreEqual("castle", _saves.Current);
            Assert.AreEqual("saved worlds: castle", _saves.Summary);
            CollectionAssert.AreEqual(new[] { "castle" }, _saves.Names());
        }

        [UnityTest]
        public IEnumerator ASaveThatLandsAfterStartingOverIsNotTheNameOfWhatComesNext()
        {
            Follow();
            Build();
            using (var gate = new System.Threading.ManualResetEventSlim())
            {
                _saves.Step = (step, path) => { if (step == "replace") gate.Wait(8000); };
                Ask("castle");
                _world.ResetEverything(0.2f);
                yield return null;
                gate.Set();
                yield return Over();
            }
            Assert.IsNull(_saves.Current);
            CollectionAssert.AreEqual(new[] { "castle" }, _saves.Names(), "it was kept all the same");
        }

        [UnityTest]
        public IEnumerator APlaceThatCannotBeKeptIsNotTakenDownByALoadUnlessAskedTwice()
        {
            Build();
            Assert.IsTrue(_saves.Save("castle"));
            _saves.Flush();
            Play("{\"op\":\"spawn\",\"id\":\"well\",\"asset\":\"rock\",\"at\":[4,0,8]}");
            _saves.Step = (step, path) => { if (path.Contains("_last")) throw new IOException("no room"); };
            Assert.IsTrue(_saves.Load("castle"));
            yield return Loaded();
            Assert.IsNotNull(_world.Objects.Get("well"), "it is all still here");
            Assert.AreEqual("castle", _saves.Current);
            Assert.AreEqual(1, Said("was not loaded"), string.Join("\n", _notes));
            Assert.IsTrue(_saves.Load("castle"));
            yield return Loaded();
            Assert.IsNull(_world.Objects.Get("well"));
            Assert.AreEqual(1, Said("is back"), string.Join("\n", _notes));
        }

        [UnityTest]
        public IEnumerator TheHeadsetsOwnCopyIsTriedAgainAndItsFailureToldOnce()
        {
            Build();
            _saves.Step = (step, path) => { if (step == "flush") throw new IOException("no room"); };
            for (int i = 0; i < 3; i++) { _saves.TurnEnded(); _saves.Flush(); yield return null; }
            Assert.AreEqual(1, Said("could not keep"), string.Join("\n", _notes));
            Assert.IsFalse(File.Exists(PathOf("_auto")));
            _saves.Step = null;
            _saves.TurnEnded();         // nothing has changed since, and it is still owed
            _saves.Flush();
            StringAssert.Contains("tower", File.ReadAllText(PathOf("_auto")));
        }

        // ------------------------------------------------------------------ #60: a place too big to be kept whole

        static Statement Zone(int n, string note) => Statement.Make("zone", "id", "z" + n, "note", note);

        [UnityTest]
        public IEnumerator APlaceOfTooManyPartsDoesNotGoOverTheWholeSave()
        {
            Build();
            for (int i = _saves.Ledger.Count; i < Ledger.MaxEntries; i++) _saves.Record(Zone(i, "\u57ce"));
            Assert.IsTrue(_saves.Save("castle"), "exactly as many as a save holds");
            _saves.TurnEnded();
            _saves.Flush();
            string whole = File.ReadAllText(PathOf("w-castle")), auto = File.ReadAllText(PathOf("_auto"));
            Assert.Greater(whole.Split('\n').Length, Ledger.MaxEntries);

            _saves.Record(Zone(9999, "one too many"));
            _notes.Clear();
            Assert.IsFalse(_saves.Save("castle"));
            _saves.TurnEnded();
            _saves.Flush();
            yield return null;
            Assert.AreEqual(0, Announced, string.Join("\n", _notes));
            Assert.AreEqual(1, _notes.Count(n => n.Contains("601") && n.Contains("600")), string.Join("\n", _notes));
            Assert.AreEqual(whole, File.ReadAllText(PathOf("w-castle")));
            Assert.AreEqual(auto, File.ReadAllText(PathOf("_auto")), "nor by itself, at the end of a turn");

            // one taken away again, and it is whole: nothing was forgotten while there were too many
            _saves.Record(Statement.Make("remove", "id", "z10"));
            Assert.IsTrue(_saves.Save("castle"));
            _saves.Flush();
            StringAssert.Contains("one too many", File.ReadAllText(PathOf("w-castle")));
        }

        [UnityTest]
        public IEnumerator APlaceOfTooManyWordsDoesNotGoOverTheWholeSave()
        {
            Build();
            Assert.IsTrue(_saves.Save("castle"));
            _saves.TurnEnded();
            _saves.Flush();
            string whole = File.ReadAllText(PathOf("w-castle")), auto = File.ReadAllText(PathOf("_auto"));
            string filler = new string('\u57ce', 1000);      // three bytes each on the disk
            for (int i = 0; i < 200; i++) _saves.Record(Zone(i, filler));
            _notes.Clear();
            Assert.IsFalse(_saves.Save("castle"));
            _saves.TurnEnded();
            _saves.Flush();
            yield return null;
            Assert.AreEqual(0, Announced, string.Join("\n", _notes));
            Assert.AreEqual(1, Said("not saved"), string.Join("\n", _notes));
            Assert.AreEqual(whole, File.ReadAllText(PathOf("w-castle")));
            Assert.AreEqual(auto, File.ReadAllText(PathOf("_auto")));
        }

        /// <summary>A place that comes to exactly this many bytes, under this name, give or take none.</summary>
        void Fill(string name, int bytes)
        {
            _saves.Record(Zone(1, new string('x', 1000)));
            Assert.IsTrue(_saves.Save(name));
            _saves.Flush();
            int more = bytes - (int)new FileInfo(PathOf(Saves.FileName(Saves.Key(name)))).Length;
            // most of it in letters of three bytes, the rest in ones of one
            _saves.Record(Zone(1, new string('x', 1000 + more % 3) + new string('\u57ce', more / 3)));
        }

        [Test]
        public void ASaveHoldsExactlyAsManyBytesAsItMay()
        {
            // no frame goes by in here: the clock of the place, which is in the file, stands still
            const string name = "\u57ce\u306e\u5bb6";
            string path = PathOf(Saves.FileName(Saves.Key(name)));
            Build();
            Play("{\"op\":\"var\",\"name\":\"coins\",\"value\":0}");
            var deeds = new List<object>();
            for (int i = 0; i < 400; i++) deeds.Add(new Dictionary<string, object> { ["act"] = "banner", ["text"] = "rule " + i });
            _saves.Record(Statement.Make("when", "id", "long", "event", "start", "do", deeds));
            foreach (int spare in new[] { 1, 0 })
            {
                Fill(name, Saves.MaxBytes - spare);
                Assert.IsTrue(_saves.Save(name), spare + " to spare");
                _saves.Flush();
                Assert.AreEqual(Saves.MaxBytes - spare, new FileInfo(path).Length);
            }
            byte[] full = File.ReadAllBytes(path);
            // one more digit of what has happened, and nothing else
            _world.Play.Set("coins", 10.0);
            _notes.Clear();
            Assert.IsFalse(_saves.Save(name));
            _saves.Flush();
            CollectionAssert.AreEqual(full, File.ReadAllBytes(path));
            Assert.AreEqual(1, _notes.Count);
            StringAssert.Contains("513 KB", _notes[0]);
            StringAssert.Contains("Take something away", _notes[0]);
            _world.Play.Set("coins", 7.0);
            Assert.IsTrue(_saves.Save(name));
        }

        [UnityTest]
        public IEnumerator AFullSaveComesBackWhole()
        {
            Build();
            for (int i = _saves.Ledger.Count; i < Ledger.MaxEntries; i++) _saves.Record(Zone(i, "\u57ce"));
            Assert.IsTrue(_saves.Save("castle"));
            yield return null;
            _saves.Flush();
            _notes.Clear();
            string before = string.Join("\n", _saves.Ledger.Lines());
            Assert.IsTrue(_saves.Load("castle"));
            yield return Loaded();
            Assert.AreEqual(0, Said("damaged"), string.Join("\n", _notes));
            Assert.AreEqual(Ledger.MaxEntries, _saves.Ledger.Count);
            foreach (string line in before.Split('\n')) if (line.Contains("\"zone\"")) CollectionAssert.Contains(_saves.Ledger.Lines(), line);
        }

        [UnityTest]
        public IEnumerator WhatFitsOfAPlaceTooBigIsKeptBesideTheWholeOneAndSaysThatItIsAPart()
        {
            Build();
            _saves.TurnEnded();
            _saves.Flush();
            for (int i = 0; i < Ledger.MaxEntries; i++) _saves.Record(Zone(i, "note"));
            _notes.Clear();
            for (int i = 0; i < 3; i++) { _saves.Record(Zone(0, "again " + i)); _saves.TurnEnded(); }
            _saves.Flush();
            Assert.AreEqual(1, Said("too big to keep whole"), string.Join("\n", _notes));
            string part = File.ReadAllText(PathOf("_auto_part"));
            Dictionary<string, object> header = MiniJson.ParseObject(part.Substring(0, part.IndexOf('\n')));
            Assert.AreEqual(true, header["partial"]);
            Assert.AreEqual(3.0, header["omitted"]);
            StringAssert.Contains("again 2", part);
            StringAssert.Contains("tower", part);
            StringAssert.DoesNotContain("zone", File.ReadAllText(PathOf("_auto")));

            // after a restart both are there, and are told apart
            Object.DestroyImmediate(_saves);
            _world.ResetEverything(0.2f);
            Start();
            _notes.Clear();
            _saves.Offer();
            Assert.AreEqual(1, Said("part of where you were"), string.Join("\n", _notes));
            Assert.IsTrue(_saves.Load("last"));
            yield return Loaded();
            Assert.AreEqual(1, Said("3 of its parts are missing"), string.Join("\n", _notes));
            Assert.AreEqual(1, Said("my last whole world"));
            Assert.AreEqual(Ledger.MaxEntries, _saves.Ledger.Count);
            _saves.Flush();
            Assert.IsNull(_saves.Current, "a part is not the save it came from");

            _world.ResetEverything(0.2f);
            yield return null;
            _notes.Clear();
            Assert.IsTrue(_saves.Load("my last whole world"));
            yield return Loaded();
            Assert.AreEqual(3, _saves.Ledger.Count);
            Assert.AreEqual(0, Said("missing"), string.Join("\n", _notes));
            _saves.Flush();
            Assert.IsFalse(File.Exists(PathOf("_auto_part")), "a whole copy has been made since");
        }

        [UnityTest]
        public IEnumerator APlaceTooBigToKeepIsNotLostToALoadUnlessAskedTwice()
        {
            Build();
            Assert.IsTrue(_saves.Save("world"));
            for (int i = 0; i < Ledger.MaxEntries; i++) _saves.Record(Zone(i, "note"));
            _notes.Clear();
            Assert.IsFalse(_saves.Load("world"));
            Assert.AreEqual(1, Said("was not loaded"), string.Join("\n", _notes));
            Assert.AreEqual(Ledger.MaxEntries + 3, _saves.Ledger.Count);
            Assert.IsTrue(_saves.Load("world"));
            yield return Loaded();
            Assert.AreEqual(3, _saves.Ledger.Count);
            Assert.IsFalse(File.Exists(PathOf("_last")));
            StringAssert.Contains("\"partial\":true", File.ReadAllText(PathOf("_last_part")));
            // "last world" is where they were, though something is saved as "world"
            Assert.IsTrue(_saves.Load("my last world"));
            yield return Loaded();
            Assert.AreEqual(Ledger.MaxEntries, _saves.Ledger.Count);
        }
    }
}
