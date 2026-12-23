using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Keeping a world: what goes into a save, names and files, and that loading puts it back.</summary>
    public class SavesTests
    {
        GameObject _head, _root;
        World _world;
        Saves _saves;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _folder = Path.Combine(Application.temporaryCachePath, "saves-test-" + System.Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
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

        static Statement Parse(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            return s;
        }

        void Play(string line)
        {
            Statement s = Parse(line);
            _world.Apply(s);
            _saves.Record(s);
        }

        void Build()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            Play("{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"rock\",\"at\":[0,0,8]}");
        }

        [Test]
        public void TheStyleOfAPlaceIsKeptWithItAndPaintsNothing()
        {
            const string brass = "{\"op\":\"style\",\"look\":\"riveted brass\",\"palette\":{\"main\":\"#B08D57\",\"second\":\"#1F6F78\"},\"finishes\":[\"metal\"]}";
            Assert.IsTrue(Parse(brass).IsWorld);
            Assert.AreEqual("style(riveted brass, palette: main #B08D57 second #1F6F78)", Parse(brass).ToToolCall(90));
            Play(brass);
            Assert.IsFalse(_saves.Ledger.HasPlace, "colours are not yet a place");
            Assert.IsTrue(_world.Unbuilt);
            Build();
            Color was = _world.Objects.Get("tower").Tint;
            Play("{\"op\":\"style\",\"palette\":{\"main\":\"#B87333\"}}");
            Assert.AreEqual(was, _world.Objects.Get("tower").Tint);
            List<string> styles = _saves.Ledger.Lines(true).FindAll(line => line.Contains("\"style\""));
            Assert.AreEqual(1, styles.Count, "what the server says it is now takes the place of what it was");
            StringAssert.Contains("#B87333", styles[0]);
            StringAssert.DoesNotContain("#B08D57", styles[0]);
            Play("{\"op\":\"clear\",\"keep\":[\"sky\",\"terrain\"]}");
            Assert.IsEmpty(_saves.Ledger.Lines().FindAll(line => line.Contains("\"style\"")), "another place has its own");
        }

        [Test]
        public void OnlyWhatStillStandsIsKept()
        {
            var ledger = new Ledger();
            foreach (string line in new[]
            {
                "{\"op\":\"spawn\",\"id\":\"a\",\"asset\":\"rock\"}", "{\"op\":\"spawn\",\"id\":\"b\",\"asset\":\"rock\"}",
                "{\"op\":\"modify\",\"id\":\"a\",\"tint\":\"#FF0000\"}", "{\"op\":\"remove\",\"id\":\"a\"}",
                "{\"op\":\"say\",\"text\":\"done\"}", "{\"op\":\"speak\",\"text\":\"hi\"}", "{\"op\":\"hud\",\"banner\":\"Go\"}",
                "{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":3}",
            }) ledger.Record(Parse(line));
            var lines = ledger.Lines();
            Assert.AreEqual(2, lines.Count, string.Join("\n", lines));
            StringAssert.Contains("\"sky\"", lines[0]);
            StringAssert.DoesNotContain("\"t\"", lines[0]);
            StringAssert.Contains("\"b\"", lines[1]);
        }

        [Test]
        public void NamesAreSafeAndDoNotRunIntoOneAnother()
        {
            Assert.AreEqual("castle", Saves.Key("My Castle!"));
            Assert.AreEqual("w-castle", Saves.FileName("castle"));
            string nasty = Saves.FileName(Saves.Key("../../etc/passwd"));
            StringAssert.DoesNotContain("/", nasty);
            StringAssert.DoesNotContain(".", nasty);
            Assert.AreNotEqual(Saves.FileName("\u57ce"), Saves.FileName("\u5bb6"));
        }

        [Test]
        public void SaveListAndDeleteTouchOnlyTheNameGiven()
        {
            Assert.IsFalse(_saves.Save("castle"), "nothing to save in the dark room");
            Build();
            Assert.IsTrue(_saves.Save("castle"));
            Assert.IsTrue(_saves.Save("castle town"));
            Assert.IsTrue(_saves.Save("My Castle"), "the same name again updates it");
            _saves.Flush();     // it is on the list once it is on the disk
            CollectionAssert.AreEquivalent(new[] { "castle", "castle town" }, _saves.Names());
            Assert.IsFalse(_saves.Delete("town"), "a near miss deletes nothing");
            Assert.IsTrue(_saves.Delete("castle"));
            CollectionAssert.AreEquivalent(new[] { "castle town" }, _saves.Names());
        }

        [UnityTest]
        public IEnumerator LoadingPutsThePlaceBack()
        {
            Build();
            Assert.IsTrue(_saves.Save("castle"));
            int objects = _world.Objects.Count;
            _world.ResetEverything(0.2f);
            yield return null;
            Assert.IsTrue(_saves.Load("my castle"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            Assert.AreEqual(objects, _world.Objects.Count);
            Assert.AreEqual(3, _saves.Ledger.Count);
        }

        [UnityTest]
        public IEnumerator SavingWhatWasBuiltAfterAClearDoesNotWriteOverTheSaveBefore([Values(false, true)] bool still)
        {
            Build();
            Assert.IsTrue(_saves.Save("castle"));
            if (!still) _saves.Flush();         // or the castle is still being written when it is cleared away
            string path = Path.Combine(_folder, "w-castle.ndjson");
            Play("{\"op\":\"clear\",\"keep\":[\"sky\"]}");
            Play("{\"op\":\"spawn\",\"id\":\"hut\",\"asset\":\"rock\",\"at\":[0,0,5]}");
            _saves.Flush();
            string castle = File.ReadAllText(path);
            StringAssert.Contains("tower", castle);
            Assert.IsNull(_saves.Current, "this is somewhere else");
            _saves.Handle(Parse("{\"op\":\"saves\",\"act\":\"delete\",\"name\":\"it\"}"));
            _saves.Handle(Parse("{\"op\":\"saves\",\"act\":\"save\",\"name\":\"it\"}"));
            _saves.Flush();
            Assert.AreEqual(castle, File.ReadAllText(path), "the castle");
            CollectionAssert.AreEquivalent(new[] { "castle", "world" }, _saves.Names());
            Assert.AreEqual("world", _saves.Current);

            // and from then on "it" is this one
            Play("{\"op\":\"spawn\",\"id\":\"well\",\"asset\":\"rock\",\"at\":[2,0,5]}");
            _saves.Handle(Parse("{\"op\":\"saves\",\"act\":\"save\"}"));
            _saves.Flush();
            CollectionAssert.AreEquivalent(new[] { "castle", "world" }, _saves.Names());
            Assert.IsTrue(_saves.Load("castle"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.IsNotNull(_world.Objects.Get("tower"));
            Assert.IsNull(_world.Objects.Get("hut"));
        }

        [UnityTest]
        public IEnumerator ADamagedFileGivesWhatCanStillBeRead()
        {
            Build();
            Assert.IsTrue(_saves.Save("castle"));
            _saves.Flush();
            string path = Path.Combine(_folder, "w-castle.ndjson");
            string text = File.ReadAllText(path);
            File.WriteAllText(path, text.Substring(0, text.IndexOf("\"rock\"", System.StringComparison.Ordinal)));
            Assert.IsTrue(_saves.Load("castle"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            _saves.Flush();
            Assert.AreEqual(2, _saves.Ledger.Count);

            File.WriteAllText(path, "\0\0\0 not a save");
            Assert.IsFalse(_saves.Load("castle"), "and one that cannot be read leaves the world alone");
            Assert.AreEqual(2, _saves.Ledger.Count);
        }

        [UnityTest]
        public IEnumerator ThePlaceIsOfferedAfterARestartAndNotLoaded()
        {
            Build();
            _saves.TurnEnded();
            _world.ResetEverything(0.2f);
            Object.DestroyImmediate(_saves);
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
            yield return null;
            Assert.AreEqual(0, _world.Objects.Count, "nothing comes back uninvited");
            Assert.IsTrue(_saves.Load("last"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.AreEqual(3, _saves.Ledger.Count);
        }
    }
}
