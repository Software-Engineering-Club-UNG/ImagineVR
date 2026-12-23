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
    /// <summary>What the headset is really sent for an example: the server's repaired lines, kept in AdventuresRepaired.txt (test_adventures.py holds them to it).</summary>
    static class Repaired
    {
        public static List<string> Lines(string example)
        {
            var lines = new List<string>();
            bool mine = false;
            foreach (string line in File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "AdventuresRepaired.txt")))
                if (line.StartsWith("#", StringComparison.Ordinal)) mine = line == "# " + example;
                else if (mine && line.Length > 0) lines.Add(line);
            Assert.IsNotEmpty(lines, example);
            return lines;
        }
    }

    /// <summary>The worked examples in shared/playbook with goals of their own: each can be played through to its win.</summary>
    public class ExamplesTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head, _rigObject, _pointer;
        World _world;
        Rig _rig;
        Vehicle _vehicle;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, _rig.Head);
            _vehicle.Init(_rig, _world, terminal);
            _world.Vehicle = _vehicle;
            _pointer = new GameObject("Pointer");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            Object.DestroyImmediate(_pointer);
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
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

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Build(string example, int seed = 0)
        {
            string path = Path.Combine(Application.dataPath, "..", "..", "shared", "playbook", example + ".ndjson");
            var lines = new List<string>(File.ReadAllLines(path));
            lines.RemoveAt(0);      // the header
            yield return Build(lines, seed);
        }

        IEnumerator Build(List<string> lines, int seed)
        {
            foreach (string line in lines)
            {
                if (line.Trim().Length == 0) continue;
                Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
                if (seed > 0 && s.Op == "terrain") s.Fields["seed"] = (double)seed;
                _world.Apply(s);
            }
            // The ground is made on another thread, in real time. By the tests' own clock that is seconds, and what is
            // loose (the quest's key) has fallen out of the world before there is ground to stand it back on.
            Time.captureDeltaTime = 0f;
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            Time.captureDeltaTime = Frame;
            yield return Seconds(3f);
        }

        IEnumerator Win(float within)
        {
            for (float t = 0f; t < within && _world.Play.Number("wins") < 1; t += Frame) yield return null;
            Assert.AreEqual(1.0, _world.Play.Number("wins"), 0.01, "the goal was not reached");
        }

        Prop Only(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            Assert.Fail("no prop " + id);
            return null;
        }

        int Living(string group)
        {
            int n = 0;
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == group && c.Up && !Health.IsDead(c.gameObject)) n++;
            return n;
        }

        int Count(string name) => (int)_world.Play.World("count", new System.Collections.Generic.List<string> { name });
        int Tipped(string name) => (int)_world.Play.World("tipped", new System.Collections.Generic.List<string> { name });

        /// <summary>An empty hand pointed from the user's side at a thing, and the trigger pulled.</summary>
        void Press(string id)
        {
            Vector3 at = _world.Rules.Nearest(id, out bool found).Position;
            Assert.IsTrue(found, id);
            Hittable hit = Array.Find(Hittable.All.ToArray(), h => h.Group == id);
            if (hit != null) at = hit.GetComponent<Collider>().bounds.center;
            _pointer.transform.position = at + new Vector3(0f, 0.6f, -1.2f);
            _pointer.transform.LookAt(at);
            Assert.IsTrue(_world.TryPress(_pointer.transform), "nothing answered at " + id);
        }

        [UnityTest]
        public IEnumerator ThePlaygroundsWreckingBallKnocksTheBlocksDownAndSetsUpAgain()
        {
            yield return Build("playground");
            Assert.AreEqual(0, Tipped("blocks"), "the latch holds the ball until it is let go");
            Assert.AreEqual(0.0, _world.Play.Number("wins"), 0.01);
            Assert.Greater(Only("seat").transform.position.y, 0.4f, "the swing hangs");
            Press("lever");
            yield return Win(8f);
            yield return Seconds(4f);
            Press("again");
            yield return Seconds(5f);
            Assert.AreEqual(0, Tipped("blocks"), "stood up again");
            Assert.AreEqual(1, _world.Joints.Holding("latch"), "the latch holds again");
            Assert.Less(Only("ball").transform.position.x, -3f, "and the ball waits in it");
            Press("lever");
            for (float s = 0f; s < 8f && Tipped("blocks") < 3; s += Frame) yield return null;
            Assert.GreaterOrEqual(Tipped("blocks"), 3, "a second go works as the first did");
        }

        [UnityTest]
        public IEnumerator TheSiegeIsWonByBreakingTheGateAndLettingTheKnightsIn()
        {
            yield return Build("siege");
            Assert.AreEqual(4, Living("foes"), "nobody fights through a shut gate");
            Assert.AreEqual("breach", _world.Play.Stage);
            AssetDef catapult = Library.FindAsset("war_catapult");
            var from = new Vector3(0f, 1.2f, 2f);
            float angle = 0.5f * Mathf.Asin(-Physics.gravity.y * 20f / (catapult.ShotSpeed * catapult.ShotSpeed));
            for (int shot = 0; shot < 8 && _world.Play.Stage == "breach"; shot++)
            {
                _world.Props.Fire(from, new Vector3(0f, Mathf.Sin(angle), Mathf.Cos(angle)), Color.white, catapult);
                yield return Seconds(2.5f);
            }
            Assert.AreEqual("charge", _world.Play.Stage, "the gate did not fall");
            yield return Win(40f);
        }

        [UnityTest]
        public IEnumerator TheTreasureIsDugUpOnlyOnTheSpot()
        {
            yield return Build("treasure");
            Prop shovel = null;
            foreach (Prop p in _world.Props.All) if (p != null && p.Def.Id == "shovel") shovel = p;
            Assert.IsNotNull(shovel);
            shovel.Drop();
            shovel.Body.isKinematic = true;
            IEnumerator Dig(float x, float z)
            {
                shovel.Body.position = shovel.transform.position = new Vector3(x, _world.SurfaceHeight(x, z) + 1f, z);
                _world.Rules.Fire("use", Rules.Of(shovel));
                yield return Seconds(1.2f);
            }
            yield return Dig(-5f, 8f);
            Assert.Less(_world.Terrain.HeightAt(-5f, 8f), -0.2f, "it digs wherever it is used");
            Assert.AreEqual(0.0, _world.Play.Number("found"), 0.01);
            for (int i = 0; i < 3; i++) yield return Dig(4f, 11f);
            Assert.AreEqual(3.0, _world.Play.Number("found"), 0.01);
            yield return Win(3f);
            Assert.Greater(Count("treasure_chest"), 0);
        }

        [UnityTest]
        public IEnumerator TheStormIsEscapedByClimbingTheLadderToTheRefuge()
        {
            yield return Build("storm");
            yield return Seconds(4f);
            Assert.Less(_world.Play.PlayerHealth, 100f, "out in the storm it wears them down");
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
            _vehicle.PlaceAt(new Vector3(0f, 0f, 6.1f), 0f);
            yield return Seconds(0.2f);
            Assert.IsTrue(_vehicle.Climber.TryTake(true), "the ladder is within reach");
            _vehicle.Autopilot = Vector2.up;
            for (int i = 0; i < 600 && _vehicle.Climber.Active; i++) yield return null;
            for (int i = 0; i < 300 && _world.Play.Number("wins") < 1; i++) yield return null;
            _vehicle.Autopilot = Vector2.zero;
            yield return Seconds(1f);
            Assert.AreEqual(4f, _rigObject.transform.position.y, 0.3f, "standing on the cliff");
            yield return Win(2f);
        }

        [UnityTest]
        public IEnumerator TheFarmIsWonByFeedingBeforeSunset()
        {
            yield return Build("farm");
            Assert.Greater(Creature.All.Count, 10, "the herds");
            var bales = new System.Collections.Generic.List<Prop>();
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == "hay") bales.Add(p);
            Assert.AreEqual(4, bales.Count);
            foreach (Prop bale in bales)
            {
                bale.Unpark();
                bale.Body.position = bale.transform.position = new Vector3(1.8f, 1.2f, 6f);
                bale.Body.linearVelocity = Vector3.zero;
                yield return Seconds(1f);
            }
            yield return Win(2f);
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
            if (repaired) yield return Build(Repaired.Lines("quest"), seed); else yield return Build("quest", seed);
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
            Assert.AreEqual(1.0, _world.Play.World("inside", new System.Collections.Generic.List<string> { "gateway" }), "precondition: at the gate, not " + stopped.ToString("F2"));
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
            _world.Play.Spoke += (id, text, voice) => { if (text.StartsWith("The gate")) _vehicle.StartCoroutine(Sent()); };
            IEnumerator Sent()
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
