using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.XR;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Nobody is not somebody at the middle of the place (#301): with no player, or one it is not known where, nothing is
    /// entered, left, come near, chased, shot at or earned; and one who is back has not arrived anew.
    /// </summary>
    public class PlayerHereTests
    {
        GameObject _root, _head, _camera, _rigObject;
        World _world;
        bool _tracked;
        readonly List<string> _events = new List<string>();     // what the rules did, in order

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(null, null);
            _tracked = true;
            _world.Player.Tracked = () => _tracked;
            _events.Clear();
            _world.Happened += _events.Add;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            foreach (GameObject each in new[] { _root, _head, _camera, _rigObject }) if (each != null) Object.DestroyImmediate(each);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += 1f / 72f) yield return null; }

        double Score => _world.Play.Number("score");
        string Events => string.Join(" ", _events);

        void Rule(string id, string about) =>
            Play("{\"op\":\"when\",\"id\":\"" + id + "\"," + about + ",\"do\":[{\"act\":\"add\",\"var\":\"score\"},{\"act\":\"banner\",\"text\":\"" + id + "\"}]}");

        /// <summary>At the middle of the place: a reward for being there, one for leaving, one for coming near a chest and two that ask where they are.</summary>
        void Rewards()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0}");
            Play("{\"op\":\"zone\",\"id\":\"goal\",\"at\":[0,1,0],\"radius\":2.5}");
            Play("{\"op\":\"spawn\",\"id\":\"chest\",\"asset\":\"chest\",\"at\":[0,0,1.2]}");
            Rule("enter", "\"event\":\"enter\",\"zone\":\"goal\",\"target\":\"player\"");
            Rule("exit", "\"event\":\"exit\",\"zone\":\"goal\",\"target\":\"player\"");
            Rule("near", "\"event\":\"near\",\"target\":\"chest\",\"radius\":2");
            Rule("by", "\"event\":\"becomes\",\"test\":\"dist(player, chest) < 2.5\"");
            Rule("in", "\"event\":\"becomes\",\"test\":\"inside(goal)\"");
        }

        /// <summary>Everyone and everything that minds the user, set about the middle of the place.</summary>
        void Dangers()
        {
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"spawn\",\"id\":\"brute\",\"asset\":\"zombie\",\"behavior\":\"attack\",\"speed\":3,\"damage\":10,\"at\":[0,0,6]}");
            Play("{\"op\":\"spawn\",\"id\":\"archer\",\"asset\":\"knight\",\"behavior\":\"shoot\",\"sight\":40,\"at\":[8,0,8]}");
            Play("{\"op\":\"spawn\",\"id\":\"tank\",\"asset\":\"tank\",\"path\":[[12,0,-10],[12,0,40]],\"speed\":0.2,\"behavior\":\"shoot\",\"sight\":100}");
        }

        void Arrive(Vector3 at)
        {
            _tracked = true;
            _head.transform.position = at;
            _world.Head = _head.transform;
        }

        Creature Living(string id) => Creature.All.Single(c => c != null && c.GroupId == id);
        static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        // ------------------------------------------------------------------ nobody

        [UnityTest]
        public IEnumerator NobodyAtTheMiddleOfThePlaceEarnsAndSuffersNothingAndSomebodyDoesOnce([Values("nobody", "a camera", "no tracking")] string who)
        {
            if (who == "a camera")
            {
                _camera = new GameObject("Watching") { tag = "MainCamera" };
                _camera.AddComponent<Camera>();
            }
            if (who == "no tracking") { _world.Head = _head.transform; _tracked = false; }
            Rewards();
            Dangers();
            while (_world.Terrain.Generating) yield return null;
            Vector3 brute = Living("brute").transform.position;
            yield return Seconds(6f);
            Assert.AreEqual("", Events);
            Assert.AreEqual(0.0, Score);
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
            Assert.AreEqual(0, _world.Props.All.Count(p => p != null && p.Hostile), "nobody is shot at");
            Assert.Less(Flat(Living("brute").transform.position - brute), 0.5f, "nor chased");
            Assert.AreEqual(9999.0, _world.Play.World("dist", new[] { "player", "chest" }));

            foreach (string id in new[] { "brute", "archer", "tank" }) Play("{\"op\":\"remove\",\"id\":\"" + id + "\"}");
            Arrive(Vector3.zero);
            yield return Seconds(2f);
            CollectionAssert.AreEquivalent(new[] { "enter", "near", "by", "in" }, _events, "somebody stands there, whatever the numbers are");
            Assert.AreEqual(4.0, Score);
        }

        [UnityTest]
        public IEnumerator SomebodyAtTheMiddleOfThePlaceIsChasedAndShotAt()
        {
            Arrive(new Vector3(0f, 1.6f, 0f));
            Play("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Dangers();
            while (_world.Terrain.Generating) yield return null;
            Vector3 brute = Living("brute").transform.position;
            bool shot = false;
            for (float t = 0f; t < 6f; t += 1f / 72f) { shot |= _world.Props.All.Any(p => p != null && p.Hostile); yield return null; }
            Assert.IsTrue(shot, "or the other test proves nothing");
            Assert.Greater(Flat(Living("brute").transform.position - brute), 1f);
            Assert.Less(_world.Play.PlayerHealth, 100f);
        }

        [UnityTest]
        public IEnumerator WhatIsDoneToThePlayerIsDoneToNobody()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Play("{\"op\":\"player\",\"health\":100}");
            Rule("hurt", "\"event\":\"hurt\",\"target\":\"player\"");
            Play("{\"op\":\"when\",\"id\":\"wave\",\"event\":\"start\",\"do\":[{\"act\":\"spawn\",\"id\":\"imp\",\"asset\":\"zombie\",\"near\":\"player\"},{\"act\":\"spawn\",\"id\":\"box\",\"asset\":\"crate\",\"at\":\"player\"}]}");
            _world.Play.HurtPlayer(30f, Vector3.forward);
            Health.Area(_world, Vector3.zero, 5f, 50f);
            yield return Seconds(0.5f);
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
            Assert.AreEqual("", Events);
            Assert.AreEqual(0, Creature.All.Count(c => c != null && c.transform.IsChildOf(_root.transform)), "nobody to come up round");
            Arrive(Vector3.zero);
            Health.Area(_world, Vector3.zero, 5f, 50f);
            Assert.AreEqual(50f, _world.Play.PlayerHealth, 0.01f);
        }

        // ------------------------------------------------------------------ gone, and back

        [UnityTest]
        public IEnumerator WhoeverIsBackWhereTheyWereEarnsNothingForIt([Values(false, true)] bool gone)
        {
            Arrive(new Vector3(0f, 1.6f, -9f));
            Rewards();
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(1f);
            Arrive(new Vector3(0f, 1.6f, 0f));
            yield return Seconds(1f);
            CollectionAssert.AreEquivalent(new[] { "enter", "near", "by", "in" }, _events, "precondition: they are in it");

            for (int i = 0; i < 3; i++)
            {
                // the head is somewhere it was never carried to, or there is none
                _tracked = false;
                _head.transform.position = new Vector3(40f, 0f, 40f);
                if (gone) _world.Head = null;
                yield return Seconds(1f);
                Assert.AreEqual(new Vector3(i == 0 ? 0f : 0.1f, 1.6f, 0f), _world.Player.Eyes, "where they were last");
                Assert.AreEqual(4, _events.Count, "gone: " + Events);
                Arrive(new Vector3(0.1f, 1.6f, 0f));
                yield return Seconds(1f);
                Assert.AreEqual(4, _events.Count, "and back: " + Events);
            }

            _head.transform.position = new Vector3(0f, 1.6f, -9f);
            yield return Seconds(1f);
            Assert.AreEqual("exit", Events.Split(' ').Last());
            Assert.AreEqual(5.0, Score, "they walked out, once");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            yield return Seconds(1f);
            Assert.AreEqual(9.0, Score, "and in again");
        }

        [UnityTest]
        public IEnumerator WhoeverIsBackSomewhereElseHasLeftOnce()
        {
            Arrive(new Vector3(0f, 1.6f, 0f));
            Rewards();
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(1f);
            _tracked = false;
            yield return Seconds(1f);
            _events.Clear();
            Arrive(new Vector3(0f, 1.6f, -9f));
            yield return Seconds(1f);
            CollectionAssert.AreEqual(new[] { "exit" }, _events);
        }

        /// <summary>A place put up while they were away, once or twice over, does not know that they had been in the zone.</summary>
        [UnityTest]
        public IEnumerator APlacePutUpAgainWhileTheyWereAwayRewardsNobodyForComingBackToIt([Values(1, 2)] int times)
        {
            for (int i = 0; i < times; i++)
            {
                _world.Restoring = true;
                Rewards();
                while (_world.Terrain.Generating) yield return null;
                yield return Seconds(0.5f);
                _world.Restoring = false;
                yield return Seconds(0.5f);
            }
            Arrive(new Vector3(0f, 1.6f, 0f));
            yield return Seconds(1f);
            Assert.AreEqual("", Events, "they are where they were left");
            Assert.AreEqual(1.0, _world.Play.World("inside", new[] { "goal" }));
            _head.transform.position = new Vector3(0f, 1.6f, -9f);
            yield return Seconds(1f);
            Assert.AreEqual("exit", Events);
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            yield return Seconds(1f);
            CollectionAssert.AreEquivalent(new[] { "exit", "enter", "near", "by", "in" }, _events);
        }

        [UnityTest]
        public IEnumerator WhatTheyCarryAZoneRoundWithThemIsNotLeftByWhatIsInIt()
        {
            Arrive(new Vector3(0f, 1.6f, 0f));
            Play("{\"op\":\"terrain\",\"type\":\"flat\"}");
            // A loose crate can fall out of the zone while the ground is still being made.
            while (_world.Terrain.Generating) yield return null;
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"crate\",\"at\":[1,0,1],\"physics\":true}");
            Play("{\"op\":\"zone\",\"id\":\"aura\",\"on\":\"player\",\"radius\":4}");
            Rule("in", "\"event\":\"enter\",\"zone\":\"aura\",\"target\":\"box\"");
            Rule("out", "\"event\":\"exit\",\"zone\":\"aura\",\"target\":\"box\"");
            yield return Seconds(1f);
            Assert.AreEqual("in", Events);
            _tracked = false;
            _head.transform.position = Vector3.one * 50f;
            yield return Seconds(1f);
            Arrive(new Vector3(0f, 1.6f, 0f));
            yield return Seconds(1f);
            Assert.AreEqual("in", Events);
        }

        [UnityTest]
        public IEnumerator NobodyDrivesALap()
        {
            _world.Roads = new RoadSystem(_world);
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"size\":\"wide\"}");
            while (_world.Terrain.Generating) yield return null;
            Play("{\"op\":\"road\",\"id\":\"ring\",\"kind\":\"track\",\"shape\":\"oval\",\"at\":[0,0,40],\"size\":[120,80],\"width\":14,\"checkpoints\":4}");
            _world.Head = _head.transform;
            _tracked = false;
            var ends = new List<Vector4>();
            _world.Roads.Near(0f, 0f, 5000f, ends, new List<float>());
            Assert.Greater(ends.Count, 10, "the line it runs along");
            IEnumerator Round()
            {
                foreach (Vector4 e in ends.Append(ends[0]))
                    for (var to = new Vector3(e.x, 1.6f, e.y); _head.transform.position != to;)
                    {
                        _head.transform.position = Vector3.MoveTowards(_head.transform.position, to, 3f);
                        yield return null;
                    }
            }
            yield return Round();
            yield return Round();
            Assert.AreEqual(0.0, _world.Play.Number("lap") + _world.Play.Number("lap_time"));
            _tracked = true;
            yield return Round();
            yield return Round();
            Assert.Greater(_world.Play.Number("lap"), 0.0, "or this proves nothing");
        }

        // ------------------------------------------------------------------ what the headset says

        /// <summary>In a headset it is what the headset says of itself that is believed, once it has said that it knows.</summary>
        [UnityTest]
        public IEnumerator AHeadsetThatNoLongerKnowsWhereItIsSaysSo()
        {
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            Assert.IsTrue(rig.Tracked, "a desktop always knows");
            typeof(Rig).GetField("<XrActive>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(rig, true);
            rig.enabled = false;
            XRHMD hmd = InputSystem.AddDevice<XRHMD>();
            try
            {
                yield return null;
                Assert.IsTrue(rig.Knows(), "one that never said so is somebody's all the same");
                foreach (int state in new[] { 3, 0, 2, 3 })
                {
                    using (StateEvent.From(hmd, out InputEventPtr change))
                    {
                        hmd.trackingState.WriteValueIntoEvent(state, change);
                        InputSystem.QueueEvent(change);
                    }
                    yield return null;
                    yield return null;
                    Assert.AreEqual(state == 3, rig.Knows(), "with " + state);
                }
            }
            finally { InputSystem.RemoveDevice(hmd); }
        }
    }

    public class PlayerInAppTests : InApp
    {
        [Test]
        public void TheAppAsksTheHeadset() => Assert.IsTrue(_app.World.Player.Tracked != null && _app.World.Player.Here && _app.World.Player.Eyes == _app.Rig.Head.position);
    }
}
