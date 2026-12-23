using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>More of some of the worked examples than their one way through, which is in PlaybookTests: a second go, a way to lose, a gate on any hills.</summary>
    public class ExamplesTests : PlayedWorld
    {
        [SetUp]
        public void SetUp() => Bare();

        [TearDown]
        public void TearDown()
        {
            Sweep();
            if (_app != null) { typeof(ImagineApp).GetProperty("Instance").SetValue(null, null); Object.DestroyImmediate(_app); }
        }

        GameObject _app;

        /// <summary>What is in the hands is asked of the app (`holding`): one that is there but never starts.</summary>
        void HandsAreTheRigs()
        {
            _app = new GameObject("TestApp");
            _app.SetActive(false);
            ImagineApp app = _app.AddComponent<ImagineApp>();
            typeof(ImagineApp).GetProperty("Rig").SetValue(app, _rig);
            typeof(ImagineApp).GetProperty("Instance").SetValue(null, app);
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
        }

        IEnumerator Build(string example, int seed = 0)
        {
            string path = Path.Combine(Application.dataPath, "..", "..", "shared", "playbook", example + ".ndjson");
            var lines = new List<string>(File.ReadAllLines(path));
            lines.RemoveAt(0);      // the header
            yield return Build(lines, seed);
        }

        [UnityTest]
        public IEnumerator ThePlaygroundsWreckingBallKnocksTheBlocksDownAndSetsUpAgain()
        {
            yield return Build("playground");
            Assert.AreEqual(0, Tipped("blocks"), "the latch holds the ball until it is let go");
            Assert.AreEqual(0, Number("wins"));
            Assert.Greater(Only("seat").transform.position.y, 0.4f, "the swing hangs");
            Press("lever");
            yield return Until(() => Number("wins") > 0, 8f);
            Assert.AreEqual(1, Number("wins"), "the goal was not reached");
            yield return Seconds(4f);
            Press("again");
            yield return Seconds(5f);
            Assert.AreEqual(0, Tipped("blocks"), "stood up again");
            Assert.AreEqual(1, _world.Joints.Holding("latch"), "the latch holds again");
            Assert.Less(Only("ball").transform.position.x, -3f, "and the ball waits in it");
            Press("lever");
            for (float s = 0f; s < 8f && Tipped("blocks") < 3; s += Frame) yield return null;
            Assert.GreaterOrEqual(Tipped("blocks"), 3, "a second go works as the first did");
            yield return Seconds(3f);
            Assert.AreEqual(2, Number("wins"), "won once each time");
        }

        /// <summary>Whoever is killed at the wheel wakes on foot, and so without what the game is played in, unless the example gives it back.</summary>
        [UnityTest]
        public IEnumerator KnockedOutTheyAreSoonBackInWhatTheyFightIn([Values("dogfight", "tanks")] string example)
        {
            yield return Build(Sent.Lines(example));
            string asset = _vehicle.Asset;
            Assert.IsNotNull(asset, "precondition");
            bool flying = _vehicle.Model.Altitude > 50f;
            _world.Play.HurtPlayer(10000f, Vector3.zero);
            yield return Seconds(7f);
            Assert.AreEqual(1, Number("losses"), "they are told so");
            Assert.AreEqual(asset, _vehicle.Asset);
            Assert.AreEqual(_world.Play.PlayerMax, _world.Play.PlayerHealth, 7f);
            Assert.AreEqual(flying, _vehicle.Model.Altitude > 50f, "up where the others are");
        }

        /// <summary>The jet flies at up to 120 metres a second, and what its guns throw at 80: left at that, it overtakes its own shots.</summary>
        [UnityTest]
        public IEnumerator AJetDoesNotOvertakeItsOwnShots()
        {
            yield return Build(Sent.Lines("dogfight"));
            Controllers();
            Assert.Greater(_vehicle.Model.Speed, 80f, "precondition");
            Pull(1f);
            yield return Until(() => _world.Props.All.Exists(p => p != null && p.GroupId == "shot" && !p.Hostile), 1f);
            Pull(0f);
            Prop shot = _world.Props.All.Find(p => p != null && p.GroupId == "shot" && !p.Hostile);
            Assert.IsNotNull(shot, "precondition: it fires");
            yield return Seconds(1f);
            Assert.Greater(Vector3.Dot(shot.transform.position - _rigObject.transform.position, _rigObject.transform.forward), 60f, "well ahead of the jet a second later");
        }

        [UnityTest]
        public IEnumerator TheFarmIsLostWhenTheSunGoesDownFirst()
        {
            yield return Build("farm");
            Assert.IsTrue(Statement.TryParse("{\"op\":\"sky\",\"cycle\":60,\"hour\":18.3}", out Statement late));
            _world.Apply(late);
            yield return Seconds(4f);
            Assert.AreEqual(1.0, _world.Play.Number("losses"), 0.01);
        }

        // The gate is what goes, not the key held nearer; the wall stands clear of it; and they walk through on their own feet.
        [UnityTest]
        public IEnumerator TheQuestsGateOpensToItsKeyAndCanBeWalkedThrough([Values(false, true)] bool repaired, [Values(2, 4)] int seed)
        {
            HandsAreTheRigs();
            int opened = 0;
            _world.Play.Spoke += (id, text, voice) => { if (text.StartsWith("The gate")) opened++; };
            // the hills are different every time: here the gate stands in a dip, or 4 m up
            if (repaired) yield return Build(Sent.Lines("quest"), seed); else yield return Build("quest", seed);
            Prop key = Only("gate_key");

            IEnumerator Walk(float from, float seconds)
            {
                _vehicle.PlaceAt(new Vector3(4f, _world.SurfaceHeight(4f, from), from), 0f);
                for (int i = 0; i < 900 && !_world.Terrain.Covers(4f, from); i++) yield return null;
                yield return Seconds(0.5f);
                _vehicle.Autopilot = Vector2.up;
                Vector3 last = _rigObject.transform.position;
                for (float t = 0f; t < seconds; t += Frame)
                {
                    if (key != null && key.Held) key.transform.position = _rig.RightHand.position;
                    yield return null;
                    Vector3 step = _rigObject.transform.position - last;
                    Assert.Less(new Vector2(step.x, step.z).magnitude, 0.1f, "walked, and never put anywhere or shoved: at " + last.ToString("F2"));
                    last = _rigObject.transform.position;
                }
                _vehicle.Autopilot = Vector2.zero;
            }

            yield return Walk(22f, 5f);
            Vector3 stopped = _rigObject.transform.position;
            Assert.Less(stopped.z, 29f, "locked");
            Assert.AreEqual(1.0, _world.Play.World("inside", new List<string> { "gateway" }), "precondition: at the gate, not " + stopped.ToString("F2"));
            Assert.AreEqual("find_key", _world.Play.Stage);

            void Take() => typeof(Grabber).GetMethod("Grab", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_rig.RightGrabber, new object[] { key, "test" });
            Take();
            Assert.AreEqual("open_gate", _world.Play.Stage);
            _rig.RightGrabber.ForceRelease();
            yield return Walk(22f, 5f);
            Assert.Less(_rigObject.transform.position.z, 29f, "still locked: the key was left behind");
            Assert.AreEqual("open_gate", _world.Play.Stage);
            Take();
            _vehicle.PlaceAt(new Vector3(4f, 0f, 15f), 0f);
            yield return Seconds(0.2f);
            Assert.AreEqual(0, opened);
            // the dragon is met beyond the gate: here it is only seen to come, once, and well clear of who opened it
            int dragons = 0;
            float off = 0f;
            _world.Play.Spoke += (id, text, voice) => { if (text.StartsWith("The gate")) _vehicle.StartCoroutine(Came()); };
            IEnumerator Came()
            {
                yield return null;
                foreach (Creature c in Creature.All.ToArray()) if (c != null && c.GroupId == "vharn") { dragons++; off = Vector3.Distance(c.transform.position, _rig.Head.position); Object.Destroy(c.gameObject); }
            }
            yield return Walk(22f, 5f);
            Assert.AreEqual("dragon", _world.Play.Stage);
            Assert.AreEqual(1, opened, "once");
            Assert.AreEqual(1, dragons);
            Assert.Greater(off, 15f);
            Assert.IsTrue(key == null, "the key is used up");
            Assert.IsNull(_rig.RightGrabber.Held);
            Assert.AreEqual(0, Count("gate"), "nothing of the gate is left, nor of its key");
            Assert.AreEqual(2, _world.Objects.Get("wall").Items.Count, "the wall still stands");
            Assert.Greater(_rigObject.transform.position.z, 34f, "through the opening");
            Assert.AreEqual(4f, _rigObject.transform.position.x, 0.5f, "straight, and not round the end of the wall");
        }
    }
}
