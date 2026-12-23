using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Which save is meant, what it is called, and getting back one that was deleted.</summary>
    public class SavesShelfTests : SavesOnDisk
    {

        void Act(string act, string name = null, string to = null, string which = null)
        {
            var s = Statement.Make("saves", "act", act);
            if (name != null) s.Fields["name"] = name;
            if (to != null) s.Fields["to"] = to;
            if (which != null) s.Fields["which"] = which;
            _notes.Clear();
            _saves.Handle(s);
            _saves.Flush();
        }

        IEnumerator Loaded()
        {
            for (int i = 0; i < 3000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            _saves.Flush();
        }

        /// <summary>A save with one thing in it that no other has.</summary>
        void Keep(string name, string only)
        {
            _world.ResetEverything(0.2f);
            Build(only);
            Save(name);
        }

        /// <summary>Every file there is and what is in it, so that "untouched" can be said of all of them.</summary>
        Dictionary<string, string> Files() => Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).ToDictionary(f => f.Substring(_folder.Length), File.ReadAllText);

        // ------------------------------------------------------------------ #209: which one is meant

        [UnityTest]
        public IEnumerator SeveralThatCouldBeMeantAreListedAndNothingIsTouched()
        {
            Keep("Ice Castle", "ice");
            Keep("Sand Castle", "sand");
            _world.ResetEverything(0.2f);
            Build("here");
            _saves.TurnEnded();
            _saves.Flush();
            var files = Files();
            Act("load", "castle");
            Assert.IsFalse(_saves.Loading);
            Assert.AreEqual(1, Said("\"Ice Castle\", \"Sand Castle\""), Notes);
            Assert.AreEqual(0, Said("nothing is saved"), Notes);
            Assert.IsTrue(Here("here"));
            Assert.IsNull(_saves.Current);
            CollectionAssert.AreEquivalent(files, Files());
            Assert.AreEqual("the headset asked which world to load: Ice Castle, Sand Castle", _saves.Asking);
            _saves.BeginTurn(null);
            Assert.IsNotNull(_saves.Asking, "what the story does is no answer");
            _saves.BeginTurn("the ice one");
            Assert.IsNull(_saves.Asking);

            Act("load", "ice");
            yield return Loaded();
            Assert.IsTrue(Here("ice"), Notes);
            Act("load", "cottage");
            Assert.AreEqual(1, Said("nothing is saved as \"cottage\""), Notes);
            Act("delete", "castle");
            Assert.AreEqual(1, Said("nothing is saved as \"castle\". Say the whole name"), Notes);
            Act("delete", "ice");
            CollectionAssert.AreEquivalent(new[] { "Ice Castle", "Sand Castle" }, _saves.Names());

            Keep("Castle", "plain");
            Act("load", "castle");
            yield return Loaded();
            Assert.IsTrue(Here("plain"), "the one of exactly that name");
        }

        // ------------------------------------------------------------------ #210: "last" is not a name

        [UnityTest]
        public IEnumerator WhereTheyWereIsToldFromASaveThatIsCalledLast([Values(false, true)] bool part)
        {
            Keep("Last", "named");
            Keep("Last Whole", "named_whole");
            _world.ResetEverything(0.2f);
            Build("whole");
            _saves.TurnEnded();
            if (part)
            {
                Add("newer");
                for (int i = 0; i < Ledger.MaxEntries; i++) _saves.Record(Statement.Make("zone", "id", "z" + i, "note", "n"));
                _saves.TurnEnded();
            }
            _saves.Flush();
            Restart();

            // who does not say which is asked, and nothing happens until they have
            foreach (string name in new[] { "last", "my last world", "last whole" })
            {
                Act("load", name);
                Assert.IsFalse(_saves.Loading, name);
                Assert.AreEqual(1, Said("can mean two things"), Notes);
                StringAssert.Contains(name == "last whole" ? "called: Last Whole" : "called: Last", _saves.Asking);
            }
            Act("load", "last", null, Saves.Last);
            yield return Loaded();
            Assert.IsTrue(Here("whole") && !Here("named") && Here("newer") == part, Notes);
            Restart();
            Act("load", "last", null, Saves.ByName);
            yield return Loaded();
            Assert.IsTrue(Here("named"), Notes);
            Act("load", "last whole", null, Saves.ByName);
            yield return Loaded();
            Assert.IsTrue(Here("named_whole"), Notes);
        }

        [UnityTest]
        public IEnumerator TheLastWholeOneIsNeitherAPartNorASaveOfThatName()
        {
            Keep("Last Whole", "named_whole");
            _world.ResetEverything(0.2f);
            Build("whole");
            _saves.TurnEnded();
            Add("newer");
            for (int i = 0; i < Ledger.MaxEntries; i++) _saves.Record(Statement.Make("zone", "id", "z" + i, "note", "n"));
            _saves.TurnEnded();
            _saves.Flush();
            Restart();
            Act("load", "last whole", null, Saves.LastWhole);
            yield return Loaded();
            Assert.IsTrue(Here("whole") && !Here("newer") && !Here("named_whole"), Notes);
        }

        [UnityTest]
        public IEnumerator WithNothingToGoBackToOnlyTheSaveCanBeMeant()
        {
            Keep("Last", "named");
            Restart();
            foreach (string file in Directory.GetFiles(_folder, "_*")) File.Delete(file);
            Act("load", "last", null, Saves.Last);
            Assert.IsFalse(_saves.Loading, "that is not what they asked for");
            Assert.AreEqual(1, Said("nothing is kept of where you were"), Notes);
            Act("load", "last");
            yield return Loaded();
            Assert.IsTrue(Here("named"), Notes);
        }

        // ------------------------------------------------------------------ #211: another name

        [UnityTest]
        public IEnumerator AFullShelfCanStillBeRenamed()
        {
            Build("hut");
            _world.Play.Set("score", 5.0);
            for (int i = 1; i <= Saves.MaxSaves; i++) Assert.IsTrue(_saves.Save("world " + i));
            Act("rename", "world 7", "Harbour");       // while they are still being written
            Assert.AreEqual(1, Said("\"world 7\" is now called \"Harbour\""), Notes);
            Assert.AreEqual(Saves.MaxSaves, _saves.Names().Count);
            Assert.AreEqual("world " + Saves.MaxSaves, _saves.Current, "they are somewhere else");
            Restart();
            Assert.AreEqual(Saves.MaxSaves, _saves.Names().Count);
            CollectionAssert.Contains(_saves.Names(), "Harbour");
            CollectionAssert.DoesNotContain(_saves.Names(), "world 7");
            yield return Load("harbour");
            Assert.IsTrue(Here("hut"));
            Assert.AreEqual(5.0, _world.Play.Number("score"));
            Assert.AreEqual(0, Said("damaged"), Notes);
        }

        [UnityTest]
        public IEnumerator ASaveIsRenamedWithoutWhatIsBeingPlayed()
        {
            TwoCastles();
            _world.ResetEverything(0.2f);
            Build("mill");
            Save("farm");
            Act("rename", "castle", "fort");
            Assert.AreEqual("farm", _saves.Current);
            Add("barn");
            Act("save");
            CollectionAssert.AreEquivalent(new[] { "farm", "fort" }, _saves.Names());
            yield return Load("fort");
            Assert.IsTrue(Here("well") && !Here("mill") && !Here("hut"));
            Garble(PathOf("w-castle"));
            Restart();
            CollectionAssert.AreEquivalent(new[] { "farm", "fort" }, _saves.Names(), "the copy before it has the name too");
            yield return Load("fort");
            Assert.IsTrue(Here("hut"), "and is still what it was");

            // the old name is free, and is another save
            Keep("castle", "new");
            CollectionAssert.AreEquivalent(new[] { "farm", "fort", "castle" }, _saves.Names());
            yield return Load("farm");
            Assert.IsTrue(Here("mill") && Here("barn"));
        }

        void TwoCastles()
        {
            Build("hut");
            Save("castle");
            Remove("hut");
            Add("well");
            Save("castle");
        }

        [UnityTest]
        public IEnumerator ThePlaceTheyAreInGoesOnBeingSavedUnderItsNewName()
        {
            TwoCastles();
            Act("rename", null, "fort");
            Assert.AreEqual("fort", _saves.Current);
            Add("mill");
            Act("save");
            CollectionAssert.AreEqual(new[] { "fort" }, _saves.Names());
            Act("rename", "fort", "Fort!");
            CollectionAssert.AreEqual(new[] { "Fort!" }, _saves.Names(), "the same name written differently is no other save");
            Restart();
            yield return Load("fort");
            Assert.IsTrue(Here("mill"));
        }

        [Test]
        public void ARenameThatCannotBeIsNoRename([Values("create", "write", "flush", "replace", null)] string bad)
        {
            TwoCastles();
            Keep("fort", "wall");
            var files = Files();
            if (bad != null) _saves.Step = (step, path) => { if (step == bad) throw new IOException("no room"); };
            Act("rename", "castle", bad == null ? "The Fort" : "keep");
            Assert.AreEqual(1, Said(bad == null ? "there is another save called \"fort\"" : "could not rename \"castle\""), Notes);
            CollectionAssert.AreEquivalent(files, Files());
            CollectionAssert.AreEquivalent(new[] { "castle", "fort" }, _saves.Names());
            Act("rename", "cast", "keep");
            Act("rename", "castle", "!");
            CollectionAssert.AreEquivalent(files, Files());
        }

        // ------------------------------------------------------------------ #212: deleted, and fetched back

        [UnityTest]
        public IEnumerator ADeletedWorldCanBeHadBackAfterARestart()
        {
            Keep("castle town", "town");
            _world.ResetEverything(0.2f);
            TwoCastles();
            _saves.TurnEnded();
            _saves.Flush();
            Act("delete", "castle");
            Assert.AreEqual(1, Said("deleted \"castle\". The last 10 deleted are kept"), Notes);
            CollectionAssert.AreEqual(new[] { "castle town" }, _saves.Names());
            Assert.IsNull(_saves.Current);
            StringAssert.Contains("deleted worlds that can be brought back: castle", _saves.Summary);
            Restart();
            CollectionAssert.AreEqual(new[] { "castle town" }, _saves.Names());
            Act("load", "castle keep");
            Assert.IsFalse(_saves.Loading);
            Act("deleted");
            Assert.AreEqual(1, Said("deleted (1): castle"), Notes);

            // the name is somebody else's by now
            Keep("castle", "new");
            string last = File.ReadAllText(PathOf("_last"));
            var files = Files();
            Act("undelete", "castle");
            Assert.AreEqual(1, Said("there is a save called \"castle\" now"), Notes);
            CollectionAssert.AreEquivalent(files, Files());
            Act("undelete", "castle", "old castle");
            Assert.AreEqual(1, Said("\"old castle\" is among your saved worlds again"), Notes);
            Assert.IsTrue(Here("new"), "nothing is loaded by it");
            Assert.AreEqual("castle", _saves.Current);
            Assert.AreEqual(last, File.ReadAllText(PathOf("_last")));
            CollectionAssert.AreEquivalent(new[] { "castle town", "castle", "old castle" }, _saves.Names());
            yield return Load("old castle");
            Assert.IsTrue(Here("well") && !Here("hut"));
            // with the copy before it
            Garble(Directory.GetFiles(_folder, "w-old-castle*.ndjson").Single());
            yield return Load("old castle");
            Assert.IsTrue(Here("hut"), Notes);
        }

        [Test]
        public void TheLastTenDeletedAreKeptAndTheUserIsToldWhichIsGone()
        {
            Build("hut");
            for (int i = 1; i <= Saves.MaxDeleted + 1; i++) Save("world " + i);
            for (int i = 1; i <= Saves.MaxDeleted; i++) Act("delete", "world " + i);
            Assert.AreEqual(0, Said("gone for good"), Notes);
            Act("delete", "world 11");
            Assert.AreEqual(1, Said("\"world 1\", deleted before them, is gone for good"), Notes);
            Restart();
            Act("deleted");
            Assert.AreEqual(1, Said("deleted (10): world 11, world 10, world 9"), Notes);
            Act("undelete");
            CollectionAssert.AreEqual(new[] { "world 11" }, _saves.Names(), "the last one deleted, when none is named");

            // nothing goes for good but by its whole name, and only from among the deleted
            Act("purge", "world");
            Act("purge", "world 11");
            Assert.AreEqual(1, Said("It is still saved: delete it first"), Notes);
            Act("purge");
            Act("deleted");
            Assert.AreEqual(1, Said("deleted (9)"), Notes);
            Act("purge", "world 5");
            Assert.AreEqual(1, Said("\"world 5\" is gone for good"), Notes);
            Act("undelete", "world 5");
            Assert.AreEqual(1, Said("no deleted world is called \"world 5\""), Notes);
            Act("purge", "all");
            Act("deleted");
            Assert.AreEqual(1, Said("nothing deleted is kept"), Notes);
            CollectionAssert.AreEqual(new[] { "world 11" }, _saves.Names());
        }

        [Test]
        public void AFullShelfTakesNothingBackAndKeepsIt()
        {
            Build("hut");
            Save("castle");
            Act("delete", "castle");
            for (int i = 1; i <= Saves.MaxSaves; i++) Assert.IsTrue(_saves.Save("world " + i));
            _saves.Flush();
            var files = Files();
            Act("undelete", "castle");
            Assert.AreEqual(1, Said("stays with the deleted ones"), Notes);
            CollectionAssert.AreEquivalent(files, Files());
            Assert.AreEqual(Saves.MaxSaves, _saves.Names().Count);
        }

        [Test]
        public void AMoveThatFailsIsNeitherADeletionNorAReturn([Values(".bak", ".ndjson")] string bad)
        {
            TwoCastles();
            var files = Files();
            void Fail(string step, string path) { if (step == "move" && path.EndsWith(bad)) throw new IOException("no"); }
            _saves.Step = Fail;
            Act("delete", "castle");
            Assert.AreEqual(1, Said("could not delete \"castle\": it is still there"), Notes);
            Assert.AreEqual(0, Said("deleted \""), Notes);
            CollectionAssert.AreEquivalent(files, Files());
            Assert.AreEqual("castle", _saves.Current);
            _saves.Step = null;
            Act("delete", "castle");
            files = Files();
            foreach (string to in new[] { null, "fort" })
            {
                _saves.Step = Fail;
                Act("undelete", "castle", to);
                Assert.AreEqual(1, Said("it is still with the deleted ones"), Notes);
                CollectionAssert.AreEquivalent(files, Files());
                CollectionAssert.IsEmpty(_saves.Names());
            }
            _saves.Step = null;
            Act("undelete", "castle");
            CollectionAssert.AreEqual(new[] { "castle" }, _saves.Names());
        }
    }
}
