using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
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
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Build(string example)
        {
            string path = Path.Combine(Application.dataPath, "..", "..", "shared", "playbook", example + ".ndjson");
            string[] lines = File.ReadAllLines(path);
            for (int i = 1; i < lines.Length; i++)      // the first is the header
            {
                if (lines[i].Trim().Length == 0) continue;
                Assert.IsTrue(Statement.TryParse(lines[i], out Statement s), lines[i]);
                _world.Apply(s);
            }
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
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
    }
}
