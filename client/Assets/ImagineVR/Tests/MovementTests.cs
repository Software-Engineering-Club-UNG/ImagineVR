using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Zones that change how things move, and climbing: what they do, that they stop, and that nobody ends up inside anything.</summary>
    public class MovementTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head, _rigObject;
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
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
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
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        IEnumerator Seconds(float seconds)
        {
            // the ground is made on another thread in real time, and these seconds go by as fast as the frames can: on a busy
            // machine a thing would have fallen out of the world before there was anything under it
            float asked = Time.realtimeSinceStartup;
            while ((_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)) && Time.realtimeSinceStartup - asked < 20f) yield return null;
            for (float t = 0f; t < seconds; t += Frame) yield return null;
        }

        Vector3 Feet => _rigObject.transform.position;

        Prop Only(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            Assert.Fail("no prop " + id);
            return null;
        }

        /// <summary>Puts the rig in a headset's hands: nothing reads the keyboard or tracking, and the test moves the hands.</summary>
        void Headset()
        {
            _rig.enabled = false;
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;     // no grip is really squeezed: they would let go at once
            Application.onBeforeRender -= (UnityAction)Delegate.CreateDelegate(typeof(UnityAction), _rig, "UpdateHandPoses");
            // nothing puts the hands back each frame here, so their bodies must not move them
            foreach (Rigidbody body in _rigObject.GetComponentsInChildren<Rigidbody>()) body.interpolation = RigidbodyInterpolation.None;
            typeof(Rig).GetField("<XrActive>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_rig, true);
        }

        // ------------------------------------------------------------------ zones

        [Test]
        public void WhereZonesOverlapTheResultIsSettled()
        {
            Play("{\"op\":\"zone\",\"id\":\"mud\",\"at\":[0,0,5],\"size\":[4,4,4],\"effect\":{\"slow\":0.5}}");
            Play("{\"op\":\"zone\",\"id\":\"tar\",\"at\":[0,0,5],\"size\":[4,4,4],\"effect\":{\"slow\":0.25}}");
            Play("{\"op\":\"zone\",\"id\":\"pad\",\"at\":[0,0,5],\"size\":[4,4,4],\"effect\":{\"boost\":2}}");
            Play("{\"op\":\"zone\",\"id\":\"small\",\"at\":[0,0,5],\"size\":[2,2,2],\"effect\":{\"gravity\":0}}");
            Play("{\"op\":\"zone\",\"id\":\"large\",\"at\":[0,0,5],\"size\":[9,9,9],\"effect\":{\"gravity\":2,\"water\":true}}");
            var p = new Vector3(0f, 0.5f, 5f);
            Field f = _world.Play.Zones.At(p, p);
            Assert.AreEqual(0.5f, f.Pace, 1e-4f, "the strongest slow, times the strongest boost");
            Assert.AreEqual(0f, f.Gravity, "the smallest zone decides the gravity");
            Assert.IsTrue(f.Water);
            Assert.AreEqual(4.5f, f.Surface, 0.05f);
            Play("{\"op\":\"remove\",\"id\":\"small\"}");
            Assert.AreEqual(2f, _world.Play.Zones.At(p, p).Gravity);
            Play("{\"op\":\"clear\"}");
            f = _world.Play.Zones.At(p, p);
            Assert.AreEqual(1f, f.Pace);
            Assert.IsFalse(f.HasGravity || f.Water);
        }

        [UnityTest]
        public IEnumerator SlowGroundSlowsWalkingAndLetsGoAtItsEdge()
        {
            yield return Seconds(0.5f);
            Play("{\"op\":\"zone\",\"id\":\"mud\",\"at\":[0,0,0],\"size\":[40,0.5,40],\"effect\":{\"slow\":0.3}}");
            _vehicle.Autopilot = Vector2.up;
            yield return Seconds(1f);
            Assert.AreEqual(0.9f, _vehicle.Speed, 0.1f, "a zone no deeper than the ankles still counts");
            Play("{\"op\":\"remove\",\"id\":\"mud\"}");
            yield return Seconds(0.5f);
            Assert.AreEqual(3f, _vehicle.Speed, 0.1f);
        }

        [UnityTest]
        public IEnumerator LooseThingsFloatInNoGravityAndFallWhenTheZoneGoes()
        {
            yield return Seconds(0.5f);
            Play("{\"op\":\"zone\",\"id\":\"still\",\"at\":[0,2,4],\"size\":[4,6,4],\"effect\":{\"gravity\":0}}");
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"cube\",\"at\":[0,2,4],\"scale\":0.3,\"physics\":true}");
            float from = Only("box").transform.position.y;
            yield return Seconds(1f);
            Assert.AreEqual(from, Only("box").transform.position.y, 0.05f);
            Play("{\"op\":\"remove\",\"id\":\"still\"}");
            yield return Seconds(1.2f);
            Assert.Less(Only("box").transform.position.y, 0.4f);
        }

        [UnityTest]
        public IEnumerator LightThingsFloatHeavyThingsSinkAndTheUserSwims()
        {
            yield return Seconds(0.5f);
            Play("{\"op\":\"zone\",\"id\":\"pool\",\"at\":[0,2,0],\"size\":[20,4,20],\"effect\":{\"water\":true}}");
            Play("{\"op\":\"spawn\",\"id\":\"cork\",\"asset\":\"cube\",\"at\":[2,1,3],\"scale\":0.4,\"physics\":true,\"mass\":8}");
            Play("{\"op\":\"spawn\",\"id\":\"iron\",\"asset\":\"cube\",\"at\":[-2,3,3],\"scale\":0.4,\"physics\":true,\"mass\":200}");
            yield return Seconds(6f);
            Assert.AreEqual(4f, Only("cork").transform.position.y, 0.5f);
            Assert.Less(Only("iron").transform.position.y, 0.4f);
            Assert.Greater(_rig.Head.position.y, 3.9f, "borne up until their eyes are clear of it");
            Assert.Less(_rig.Head.position.y, 4.9f);
            Play("{\"op\":\"remove\",\"id\":\"pool\"}");
            yield return Seconds(1.5f);
            Assert.AreEqual(0f, Feet.y, 0.1f);
        }

        [UnityTest]
        public IEnumerator ALiftCarriesARideUpAndSetsItDown()
        {
            yield return Seconds(0.5f);
            Play("{\"op\":\"ride\",\"asset\":\"car\"}");
            yield return Seconds(1f);
            float seat = Feet.y;
            Play("{\"op\":\"zone\",\"id\":\"lift\",\"at\":[0,5,0],\"size\":[10,10,10],\"effect\":{\"gravity\":-0.5}}");
            yield return Seconds(1.5f);
            Assert.Greater(Feet.y, seat + 2f);
            Play("{\"op\":\"remove\",\"id\":\"lift\"}");
            yield return Seconds(3f);
            Assert.AreEqual(seat, Feet.y, 0.1f);
        }

        // ------------------------------------------------------------------ climbing

        [UnityTest]
        public IEnumerator ALadderIsClimbableAndAPlainThingIsNot()
        {
            yield return Seconds(0.3f);
            Play("{\"op\":\"spawn\",\"id\":\"up\",\"asset\":\"ladder\",\"at\":[0,0,1]}");
            Play("{\"op\":\"spawn\",\"id\":\"crate\",\"asset\":\"crate\",\"at\":[3,0,1],\"solid\":true}");
            Assert.AreEqual(1, Climbable.All.Count);
            Play("{\"op\":\"modify\",\"id\":\"crate\",\"climb\":true}");
            Assert.AreEqual(2, Climbable.All.Count);
            Play("{\"op\":\"modify\",\"id\":\"up\",\"climb\":false}");
            yield return null;
            Assert.AreEqual(1, Climbable.All.Count);
        }

        [Test]
        public void OnlyTheFlaggedPartsOfAMadeThingAreHeld()
        {
            Play("{\"op\":\"make\",\"name\":\"fort\",\"parts\":[{\"shape\":\"cube\",\"position\":[0,2,0],\"scale\":[4,4,4]},{\"shape\":\"cube\",\"position\":[1,2,2.05],\"rotation\":[0,0,30],\"scale\":[0.6,3,0.1],\"climb\":true}]}");
            Play("{\"op\":\"spawn\",\"id\":\"fort\",\"asset\":\"fort\",\"at\":[0,0,8],\"rot_y\":0}");
            Assert.AreEqual(1, Library.Asset("fort").Holds.Count);
            Assert.AreEqual(1, Climbable.All.Count);
            Transform t = Climbable.All[0].transform;
            Assert.Less(Climbable.All[0].Distance(t.TransformPoint(new Vector3(1f, 2f, 2.1f))), 0.01f);
            Assert.Greater(Climbable.All[0].Distance(t.TransformPoint(new Vector3(-1.5f, 2f, 2.1f))), 0.5f);
        }

        [UnityTest]
        public IEnumerator HandOverHandGoesUpAndLettingGoComesDown()
        {
            Play("{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[0,0,1],\"scale\":[3,8,0.4],\"solid\":true,\"climb\":true}");
            yield return Seconds(0.5f);
            Headset();
            float x = 0.2f;
            for (int pull = 0; pull < 4; pull++)
            {
                bool right = pull % 2 == 0;
                Transform hand = right ? _rig.RightHand : _rig.LeftHand;
                hand.localPosition = new Vector3(right ? x : -x, 1.9f, 0.75f);
                Assert.IsTrue(_vehicle.Climber.TryTake(right), "pull " + pull);
                _vehicle.Climber.LetGo(!right);
                for (int i = 0; i < 40; i++) { hand.localPosition += Vector3.down * 0.02f; yield return null; }
            }
            Assert.Greater(Feet.y, 2.8f);
            Assert.Less(Feet.y, 3.4f);
            for (int i = 0; i < 20; i++) yield return null;      // hanging still
            float hung = Feet.y;
            _vehicle.Climber.LetGo(true);
            _vehicle.Climber.LetGo(false);
            yield return Seconds(0.2f);
            Assert.Less(Feet.y, hung);
            yield return Seconds(1.5f);
            Assert.AreEqual(0f, Feet.y, 0.1f);
        }

        [UnityTest]
        public IEnumerator ALetGoOverTheTopStandsOnTheTop()
        {
            Play("{\"op\":\"spawn\",\"id\":\"block\",\"asset\":\"cube\",\"at\":[0,0,1.6],\"scale\":[3,2,2],\"solid\":true,\"climb\":true}");
            yield return Seconds(0.5f);
            Headset();
            Transform hand = _rig.RightHand;
            hand.localPosition = new Vector3(0.2f, 1.9f, 0.7f);
            Assert.IsTrue(_vehicle.Climber.TryTake(true));
            for (int i = 0; i < 60; i++) { hand.localPosition += Vector3.down * 0.02f; yield return null; }
            _vehicle.Climber.LetGo(true);
            yield return Seconds(1.5f);
            Assert.AreEqual(2f, Feet.y, 0.15f);
            Assert.Greater(_rig.Head.position.z, 0.5f);
        }

        [UnityTest]
        public IEnumerator TheKeyboardClimbsALadderToTheTop()
        {
            Play("{\"op\":\"spawn\",\"id\":\"up\",\"asset\":\"ladder\",\"at\":[0,0,0.7]}");
            yield return Seconds(0.5f);
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
            Assert.IsTrue(_vehicle.Climber.TryTake(true));
            _vehicle.Autopilot = Vector2.up;
            for (int i = 0; i < 400 && _vehicle.Climber.Active; i++) yield return null;
            _vehicle.Autopilot = Vector2.zero;
            yield return Seconds(1f);
            Assert.IsFalse(_vehicle.Climber.Active);
            Assert.AreEqual(4f, Feet.y, 0.2f);
        }

        [UnityTest]
        public IEnumerator PullingDownNeverPutsTheUserUnderTheGround()
        {
            Play("{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[0,0,1],\"scale\":[3,8,0.4],\"solid\":true,\"climb\":true}");
            yield return Seconds(0.5f);
            Headset();
            _rig.LeftHand.localPosition = new Vector3(-0.2f, 1f, 0.75f);
            Assert.IsTrue(_vehicle.Climber.TryTake(false));
            for (int i = 0; i < 60; i++) { _rig.LeftHand.localPosition += Vector3.up * 0.02f; yield return null; Assert.Greater(Feet.y, -0.01f); }
            Assert.IsFalse(_vehicle.Climber.Active, "further than an arm: the hand slipped");
        }

        [UnityTest]
        public IEnumerator ClearingThePlaceLetsGo()
        {
            Play("{\"op\":\"spawn\",\"id\":\"up\",\"asset\":\"ladder\",\"at\":[0,0,0.7]}");
            yield return Seconds(0.5f);
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
            Assert.IsTrue(_vehicle.Climber.TryTake(true));
            Play("{\"op\":\"clear\"}");
            Assert.IsFalse(_vehicle.Climber.Active);
            yield return Seconds(1.5f);
            Assert.AreEqual(0, Climbable.All.Count);
            Assert.AreEqual(0f, Feet.y, 0.1f);
        }
    }
}
