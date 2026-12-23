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
    /// <summary>What is said about a save is what became of its file.</summary>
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
            Assert.AreEqual(0, Said("saved as"), string.Join("\n", _notes));
            Assert.AreEqual(1, Said("could not save"), string.Join("\n", _notes));
            Assert.AreEqual("castle", _saves.Current);
            Assert.AreEqual(good, File.ReadAllText(PathOf("w-castle")));

            _notes.Clear();
            _saves.Save("village");
            _saves.Flush();
            yield return null;
            Assert.AreEqual(0, Said("saved as"), string.Join("\n", _notes));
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
    }
}
