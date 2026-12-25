using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What a save was before it was written over, and getting that back as a copy (#138).</summary>
    public class SavesOlderTests : SavesOnDisk
    {
        [TearDown]
        public void RoomAgain() => Saves.OlderRoom = Saves.MaxOlderBytes;

        void Keep(string name, string only)
        {
            _world.ResetEverything(0.2f);
            Build(only);
            Save(name);
        }

        string FileOf(string name) => new HostedSaveDisk(_folder).ListNamed().Single(save => save.Name == name).Path;
        List<Saves.Older> Versions(string name) => Saves.OlderOf(FileOf(name));
        /// <summary>Which of the builds each version is of, the latest first.</summary>
        string[] Of(string name) => Versions(name).Select(version => Mark(version.Path)).ToArray();
        static string Mark(string file)
        {
            Assert.IsTrue(Saves.TryReadSave(file, out List<Statement> read, out _, out _, out _), file);
            return read.Last(s => s.Op == "spawn").Str("id");
        }
        Dictionary<string, string> Files() => Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).ToDictionary(f => f.Substring(_folder.Length), File.ReadAllText);

        [UnityTest]
        public IEnumerator WhatIsWrittenOverIsKeptAFewOfEachAndTheOldestGoFirst()
        {
            for (int i = 1; i <= Saves.MaxOlder + 3; i++) Keep("Castle", "build" + i);
            CollectionAssert.AreEqual(new[] { "build7", "build6", "build5", "build4", "build3" }, Of("Castle"));
            Assert.IsTrue(Versions("Castle").All(version => version.Saved.HasValue), "when each was");
            Save("Castle");
            Save("Castle");
            Assert.AreEqual("build7", Of("Castle")[0], "saved again unchanged, which pushes nothing out");
            CollectionAssert.AreEqual(new[] { "Castle" }, _saves.Names(), "a version is no save of its own");
            yield return null;
        }

        [UnityTest]
        public IEnumerator AllOfThemTogetherHaveSoMuchRoomAndTheOldestOfAnyWorldGoesFirst()
        {
            Keep("Old", "old1");
            Keep("Old", "old2");
            Keep("New", "new1");
            Keep("New", "new2");
            Saves.OlderRoom = new FileInfo(Versions("New")[0].Path).Length * 5 / 2;      // two and a half of them
            Keep("New", "new3");
            Assert.IsEmpty(Of("Old"));
            CollectionAssert.AreEqual(new[] { "new2", "new1" }, Of("New"));
            yield return null;
        }

        [UnityTest]
        public IEnumerator AFullDiskOrAWriteCutOffLeavesTheNewestAndTheOlderOnesAsTheyWere()
        {
            for (int i = 1; i <= Saves.MaxOlder + 1; i++) Keep("Castle", "build" + i);
            string newest = FileOf("Castle");
            var files = Files();
            _world.ResetEverything(0.2f);
            Build("lost");
            foreach (bool version in new[] { true, false })
                foreach (string boundary in new[] { "create", "write", "flush", "replace" })
                {
                    _saves.Step = (step, path) => { if (step == boundary && (version ? path.Contains("~") : path == newest)) throw new IOException("No space left on device", 28); };
                    Save("Castle");
                    CollectionAssert.AreEquivalent(files, Files(), (version ? "the version, at " : "the save, at ") + boundary);
                }
            _saves.Step = null;
            Save("Castle");
            Assert.AreEqual("build6", Of("Castle")[0]);
            yield return null;
        }

        [UnityTest]
        public IEnumerator TheCopiesTheHeadsetMakesByItselfAreNoVersions()
        {
            Keep("Castle", "first");
            Keep("Castle", "second");
            for (int i = 0; i < Saves.MaxOlder * 2; i++)
            {
                Add("more" + i);
                _saves.TurnEnded();
                _saves.Flush();
            }
            CollectionAssert.AreEqual(new[] { "first" }, Of("Castle"));
            Assert.AreEqual(1, Directory.GetFiles(Path.Combine(_folder, "older")).Length, "nor are there versions of them");
            yield return null;
        }

        [UnityTest]
        public IEnumerator VersionsGoAlongUnderAnotherNameAndGoWithADeletedWorld()
        {
            Keep("Castle", "first");
            Keep("Castle", "second");
            Assert.IsTrue(_saves.Rename("Castle", "Fort"));
            CollectionAssert.AreEqual(new[] { "first" }, Of("Fort"));
            Assert.AreEqual(FileOf("Fort"), new HostedSaveDisk(_folder).PathOf("fort"), "and with a Mac it is the same one");
            Keep("Castle", "other");
            Assert.IsEmpty(Of("Castle"));
            Assert.IsTrue(_saves.Delete("Fort"));
            Assert.IsEmpty(Directory.GetFiles(Path.Combine(_folder, "older")));
            yield return null;
        }

        [UnityTest]
        public IEnumerator AVersionIsOpenedAsACopyAndTheNewestStaysAsItIs()
        {
            Keep("Castle", "first");
            Keep("Castle", "second");
            string newest = File.ReadAllText(FileOf("Castle"));
            Assert.AreEqual("Castle copy", Saves.CopyOlder(Versions("Castle")[0].Path, "Castle", out string why), why);
            Assert.AreEqual("Castle copy 2", Saves.CopyOlder(Versions("Castle")[0].Path, "Castle", out why), why);
            _world.ResetEverything(0.2f);
            Assert.IsTrue(_saves.Load("Castle copy"));
            for (int i = 0; i < 3000 && _saves.Loading; i++) yield return null;
            Assert.IsTrue(Here("first") && !Here("second"), Notes);
            Add("since");
            Save("");
            Assert.AreEqual("since", Mark(FileOf("Castle copy")), "\"save it\" goes to the copy");
            Assert.AreEqual(newest, File.ReadAllText(FileOf("Castle")));
        }
    }
}
