using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What is done in a place is kept without another word being said, and nothing is written when nothing is done.</summary>
    public class SavesProgressTests : SavesOnDisk
    {
        const string House = "{\"op\":\"structure\",\"id\":\"house\",\"entry\":\"entry\",\"zones\":[{\"id\":\"entry\",\"x\":0,\"z\":0,\"width\":6,\"depth\":6," +
            "\"openings\":[{\"side\":\"north\",\"door\":\"way\"}]}],\"doors\":[{\"id\":\"way\"}]}";
        readonly List<string> _written = new List<string>();
        GameObject _rigObject;

        [TearDown]
        public void AndTheRig() { if (_rigObject != null) Object.DestroyImmediate(_rigObject); }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += 1f / 72f) yield return null; }

        void Count() { _written.Clear(); _saves.Written += write => _written.Add(write.Name); }

        Prop Ball => _world.Props.All.Single(p => p != null && p.GroupId == "ball");
        double Score => _world.Play.Number("score");
        StructureDoor Door => _world.Structures.Doors.First();

        /// <summary>A house with a door, a ball and a score, in a stage whose clock runs; the turn that built it is over.</summary>
        IEnumerator Game(float every)
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            while (_world.Terrain.Generating) yield return null;
            Play(House);
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"ball\",\"at\":[2,0,10],\"physics\":true}");
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0}");
            Play("{\"op\":\"stage\",\"id\":\"one\"}");
            yield return Seconds(2f);
            Assert.AreEqual(1, _world.Structures.DoorCount);
            _saves.KeepEvery = every;
            _saves.TurnEnded();
            _saves.Flush();
        }

        void Progress()
        {
            _world.Play.Set("score", 7.0);
            Door.Set("open");
            Prop ball = Ball;
            ball.Body.position = ball.transform.position = new Vector3(5f, ball.transform.position.y, 12f);
        }

        void AsItWasLeft()
        {
            Assert.AreEqual(7.0, Score);
            Assert.IsTrue(Door.Open, "the door");
            Assert.Less(Vector3.Distance(new Vector3(5f, Ball.transform.position.y, 12f), Ball.transform.position), 0.5f, "the ball");
        }

        [UnityTest]
        public IEnumerator WhatIsDoneAfterABuildIsKeptWithinAMinute()
        {
            Assert.LessOrEqual(_saves.KeepEvery, 45f);
            yield return Game(_saves.KeepEvery);
            Progress();
            yield return Seconds(60f);
            _saves.Flush();
            // as if the headset had died: nobody is told that the app is being left
            Restart();
            yield return Load("last");
            AsItWasLeft();
        }

        [UnityTest]
        public IEnumerator WhatWasDoneLastIsKeptWhenTheAppIsLeft([Values(false, true)] bool paused)
        {
            yield return Game(1000f);
            Progress();
            yield return Seconds(1f);
            if (paused) _saves.SendMessage("OnApplicationPause", true); else _saves.SendMessage("OnApplicationQuit");
            Restart();
            yield return Load("last");
            AsItWasLeft();
        }

        [UnityTest]
        public IEnumerator NothingIsWrittenWhileNothingIsDone()
        {
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            rig.enabled = false;        // the head is where it is put
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, rig.Head);
            _world.Head = rig.Head;
            _world.Vehicle = _rigObject.AddComponent<Vehicle>();
            _world.Vehicle.Init(rig, _world, terminal);
            rig.Head.localPosition = new Vector3(0.2f, 1.6f, 0.2f);
            yield return Game(1f);
            yield return Seconds(2.5f);
            Count();
            double before = _world.Play.Number("time");
            for (int i = 0; i < 40; i++)
            {
                // nobody stands quite still, and the clock of the stage goes on
                rig.Head.localPosition = new Vector3(0.2f + 0.06f * (i % 3), 1.6f, 0.2f - 0.05f * (i % 2));
                yield return Seconds(0.25f);
            }
            _saves.Flush();
            Assert.Greater(_world.Play.Number("time"), before + 5.0, "precondition: something does go on by itself");
            CollectionAssert.IsEmpty(_written);

            _world.Play.Set("score", 1.0);
            yield return Seconds(3.5f);
            _saves.Flush();
            Assert.AreEqual(1, _written.Count, "one point is one copy, and not one every time it is looked");
            rig.Head.localPosition = new Vector3(9f, 1.6f, 0.2f);
            yield return Seconds(2.5f);
            _saves.Flush();
            Assert.AreEqual(2, _written.Count, "they have gone somewhere else");
        }

        [UnityTest]
        public IEnumerator OneCopyAtMostWaitsForASlowDisk()
        {
            yield return Game(0.2f);
            yield return Seconds(1f);
            Count();
            int begun = 0;
            using (var gate = new ManualResetEventSlim())
            {
                _saves.Step = (step, path) => { if (step == "create") Interlocked.Increment(ref begun); if (step == "replace") gate.Wait(20000); };
                for (int i = 1; i <= 50; i++) { _world.Play.Set("score", (double)i); yield return Seconds(0.2f); }
                Assert.AreEqual(1, begun);
                CollectionAssert.IsEmpty(_written);
                gate.Set();
                for (int i = 0; i < 2000 && _written.Count < 2; i++) yield return null;
            }
            yield return Seconds(2f);
            _saves.Flush();
            Assert.AreEqual(2, _written.Count, "the one that waited, and how it is now");
            Restart();
            yield return Load("last");
            Assert.AreEqual(50.0, Score);
        }

        [UnityTest]
        public IEnumerator ACopyThatCannotBeWrittenCostsNeitherTheLastOneNorANamedSave()
        {
            yield return Game(0.5f);
            Save("castle");
            yield return Seconds(1.2f);
            string named = File.ReadAllText(PathOf("w-castle")), last = File.ReadAllText(PathOf("_auto"));
            _saves.Step = (step, path) => { if (step == "replace") throw new IOException("no room"); };
            _notes.Clear();
            Progress();
            yield return Seconds(4f);
            _saves.Flush();
            Assert.AreEqual(last, File.ReadAllText(PathOf("_auto")));
            Assert.AreEqual(1, Said("could not keep this place"), "told once: " + Notes);

            // and what was done is not forgotten when there is room again, though nothing more is done
            _saves.Step = null;
            yield return Seconds(2f);
            _saves.Flush();
            StringAssert.Contains("\"score\":7", File.ReadAllText(PathOf("_auto")));
            Assert.AreEqual(named, File.ReadAllText(PathOf("w-castle")), "a named save is the user's to change");
            Assert.AreEqual("castle", _saves.Current);
        }

        [UnityTest]
        public IEnumerator APlaceThatIsBeingPutUpOrBuiltIsNotKeptUntilItIsThere()
        {
            yield return Game(0.05f);
            Save("castle");
            yield return Seconds(1f);

            // while a turn builds something else in its place
            string castle = File.ReadAllText(PathOf("_auto"));
            Count();
            _saves.BeginTurn("a hut");
            _saves.Mark();
            Play("{\"op\":\"clear\"}");
            Build("hut");
            yield return Seconds(1f);
            _saves.Flush();
            CollectionAssert.IsEmpty(_written);
            Assert.AreEqual(castle, File.ReadAllText(PathOf("_auto")));
            _saves.TurnEnded();
            _saves.Flush();
            StringAssert.Contains("hut", File.ReadAllText(PathOf("_auto")));

            // while a save is put up, in a turn that is stopped and never says that it ended
            _saves.BeginTurn("bring back my castle");
            Assert.IsTrue(_saves.Load("castle"));
            string hut = File.ReadAllText(PathOf("_auto"));
            while (_saves.Loading)
            {
                Assert.AreEqual(hut, File.ReadAllText(PathOf("_auto")));
                yield return null;
            }
            _world.Play.Set("score", 3.0);
            yield return Seconds(1f);
            _saves.Flush();
            StringAssert.Contains("\"score\":3", File.ReadAllText(PathOf("_auto")));

            // started over: nothing is there to keep, and what was there is kept
            string kept = File.ReadAllText(PathOf("_auto"));
            _world.ResetEverything(0.2f);
            yield return Seconds(1f);
            _saves.Flush();
            Assert.AreEqual(kept, File.ReadAllText(PathOf("_auto")));
        }
    }
}
