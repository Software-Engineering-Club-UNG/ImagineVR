using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The toy car (#289), by whoever sits at the Mac: set down, driven and called back with the page's mouse and keys, in the Mac's own world.</summary>
    public sealed partial class TrayTests
    {
        int _roversAsked, _roversEnded;

        /// <summary>The service's part in it: it says yes, and tells both when it is over.</summary>
        void Rovers()
        {
            List<Dictionary<string, object>> asked = _service.Said("rover"), ended = _service.Said("rover_end");
            for (; _roversAsked < asked.Count; _roversAsked++)
            {
                Dictionary<string, object> it = asked[_roversAsked];
                _service.Says("k", "rover", "e", E, "id", it.Get("id"), "g", it.Get("g"), "at", it.Get("at"), "yaw", it.Get("yaw"), "seed", it.Get("seed"));
            }
            for (; _roversEnded < ended.Count; _roversEnded++) _service.Says("k", "rover_over", "e", E, "id", ended[_roversEnded].Get("id"), "why", ended[_roversEnded].Get("why"));
        }

        RoverCar Car => _world.Authority.Rover;
        static readonly Vector3 There = new Vector3(0.7f, 0f, 2.6f);

        [UnityTest, Timeout(240000)]
        public IEnumerator AToyCarIsSetDownDrivenAndCalledBack()
        {
            yield return Opens(Yard);
            Assert.AreEqual("Rover is off", Side(Rover.Kind));
            yield return Press(Key.Digit4);
            yield return Over(There);
            Assert.AreEqual(((string)null, false), (Tip, Previews), "nobody has allowed it");
            Allows(true, true, true, true);
            yield return Until_(() => _world.Rover.No == null, "they allow it");
            yield return Passes(0.1f);
            Assert.AreEqual("to drive", Side(Rover.Kind));

            // it is seen where it would stand; not at their feet
            _world.Spectator.SetMode(SpectatorCamera.ViewMode.Follow);
            yield return Passes(1.2f);
            yield return Click(Card(Rover.Kind));
            yield return Over(new Vector3(0.5f, 0f, 0.9f));
            Assert.IsFalse(Previews, "there they would step on it");
            yield return Over(There);
            Assert.AreEqual("Click to set it down.", Tip);
            Assert.IsTrue(Previews);
            Photo("rover-1-before");
            Assert.IsNull(Car);
            for (int i = 0; i < 3; i++) yield return Click(There);
            yield return Until_(() => Car != null, "it is there");
            yield return Passes(1.2f);
            Assert.AreEqual((1, SpectatorCamera.ViewMode.Rover), (_service.Said("rover").Count, _world.Spectator.Mode), "one click, one car, and they are behind it");
            Assert.Less(Vector3.Distance(There, Car.At), 0.12f);
            StringAssert.Contains("WASD or arrows drive it.", Regex.Replace(Read(), "\\s+", " "));
            Whole("behind the rover: ");
            Photo("rover-2-behind");

            // the arrows and the letters drive it, and move neither the focus nor the camera of another view
            Vector3 from = Car.At, ahead = Car.Turn * Vector3.forward;
            yield return Holds(1f, Key.UpArrow);
            Assert.Greater(Vector3.Dot(Car.At - from, ahead), 0.6f);
            yield return Holds(0.8f, Key.W, Key.D);
            Photo("rover-3-turns");
            Assert.Greater(Vector3.SignedAngle(ahead, Car.Turn * Vector3.forward, Vector3.up), 20f, "to the right");
            yield return Passes(0.8f);
            Assert.AreEqual(0f, Car.Speed, "nobody drives");
            yield return Click(Button("Free flight"));
            yield return Passes(1f);
            Vector3 eye = Eye.transform.position;
            from = Car.At;
            yield return Holds(0.6f, Key.S);
            Assert.Less(Vector3.Distance(eye, Eye.transform.position), 0.01f, "the keys are the car's");
            Assert.Greater(Vector3.Distance(from, Car.At), 0.15f);

            // F and H; and a click on the ground
            yield return Holds(0.4f, Key.F);
            Assert.IsTrue(Car.Does.Waves);
            foreach (int many in new[] { 1, 2, 2 })
            {
                yield return Press(Key.H);
                Assert.AreEqual(many, Car.Horns);
            }
            yield return Passes(0.1f);
            StringAssert.Contains("Twice is enough for now.", Read());
            _world.Spectator.SetMode(SpectatorCamera.ViewMode.Tabletop);
            yield return Passes(1.2f);
            Vector3 goal = new Vector3(-0.9f, 0f, 3.4f);
            yield return Click(goal);
            Assert.IsTrue(Car.Goal.HasValue);
            yield return Until_(() => !Car.Goal.HasValue, "it goes there", 15f);
            Assert.Less(Vector3.Distance(goal, Car.At), 0.2f);
            Assert.IsFalse(Car.Lost);

            // they pick it up: it is told, and it doesn't drive
            yield return Click(Button("Car"));
            yield return Grabs();
            yield return Holds(0.5f, Key.W);
            Assert.IsTrue(Car.Held);
            StringAssert.Contains("Being carried.", Read());
            Assert.AreEqual("being carried", Side(Rover.Kind));
            Photo("rover-4-carried");
            yield return LetsGo();
            yield return Until_(() => !Car.Flies, "it lands");

            // Esc is for the car first
            yield return Press(Key.Escape);
            yield return Until_(() => Car == null, "it is called back");
            yield return Passes(0.2f);
            Assert.AreEqual(HostPage.Watch, Screens.Page);
            Assert.AreNotEqual(SpectatorCamera.ViewMode.Rover, _world.Spectator.Mode);
            StringAssert.Contains("The rover is back in its box.", Read());
            Hosted.Has(_service.Said("rover_end").Single(), "why", "called_back");
            Whole("when it is gone: ");
            yield return Press(Key.Escape);
            yield return Passes(0.1f);
            Assert.AreNotEqual(HostPage.Watch, Screens.Page);
        }

        long _a;

        string Acts(string what, int i, Vector3 at, params object[] more)
        {
            Dictionary<string, object> act = Hosted.Said(new object[]
            {
                "k", "act", "g", _world.Authority.Generation, "a", ++_a, "do", what, "hand", "r", "in", 0, "jump", (int)_wearer.Jump, "i", i, "at", HostedState.Numbers(at.x, at.y, at.z, 0, 0, 0, 1)
            }.Concat(more).ToArray());
            return _world.Authority.Acted(act).Text("code");
        }

        /// <summary>They reach for it, and have it.</summary>
        IEnumerator Grabs()
        {
            _wearer.Right.At = Car.At + Vector3.up * 0.12f - _wearer.Rig;
            _wearer.Jump++;
            yield return Until_(() => _world.Authority.Wearer.Is.Jump == _wearer.Jump, "they reach for it");
            Assert.AreEqual("done", Acts("grab", Rover.Number, _wearer.Right.At + _wearer.Rig, "how", "touch"));
            Assert.IsTrue(Car.Held);
            _wearer.Right.At = new Vector3(0.2f, 1.25f, 0.4f);
            _wearer.Jump++;
            yield return Passes(0.5f);
        }

        IEnumerator LetsGo()
        {
            Assert.AreEqual("done", Acts("release", Rover.Number, _wearer.Right.At + _wearer.Rig, "thrown", false, "v", HostedState.Numbers(0, 0, 0), "spin", HostedState.Numbers(0, 0, 0)));
            yield return Passes(0.1f);
        }

        /// <summary>However it ends while they carry it: nothing of it is left, and that hand takes the next thing.</summary>
        [UnityTest, Timeout(300000)]
        public IEnumerator HoweverTheRoverEndsTheHandIsEmptyAndWorks()
        {
            yield return Opens(Yard);
            byte[] saved = _world.Authority.Snapshot();
            var ends = new (string Why, Action Does)[]
            {
                ("called_back", () => _world.Rover.End("called_back")),
                ("revoked", () => { _service.Says("k", "rover_over", "e", E, "id", _world.Rover.Is.Id, "why", "revoked"); Allows(true, true, true); }),
                ("not_playing", () => Room("recovering")),
                ("new_world", () => Assert.AreEqual("done", _world.Authority.Acted(Hosted.Said("k", "act", "g", _world.Authority.Generation, "a", ++_a, "do", "reset")).Text("code"))),
                ("new_world", () => Assert.IsTrue(_world.Authority.Load(saved, "aaaabbbbccccdddd", null))),
            };
            foreach ((string why, Action does) in ends)
            {
                Room("active");
                yield return Until_(() => _world.RoomState == "active" && _world.Authority.Wearer.Here && _world.Authority.Stands, "they play");
                Allows(true, true, true, true);
                yield return Until_(() => _world.Rover.No == null, "it is allowed: " + _world.Rover.No);
                yield return Until_(() => _world.Places != null && _world.Rover.Ask(There, 40f, 3, _world.Authority.Generation), "it is asked for");
                yield return Until_(() => Car != null, "it is there");
                yield return Passes(0.2f);
                yield return Grabs();
                long generation = _world.Authority.Generation;
                does();
                yield return Until_(() => Car == null && (why != "new_world" || _world.Authority.Generation > generation), "it is over: " + why);
                Assert.AreEqual((RoverAsks.Stands.None, why), (_world.Rover.State, _world.Rover.Why));
                yield return Passes(0.1f);
                CollectionAssert.IsEmpty(_world.World.GetComponentsInChildren<RoverLooks>(true), why + ": something of it is left");

                Room("active");
                yield return Until_(() => _world.RoomState == "active" && _world.Authority.Wearer.Here && _world.Authority.Stands && !_world.World.Terrain.Settling, "they play on");
                Assert.IsNull(_world.Authority.Rover);
                if (_world.World.Props.All.All(each => each.GroupId != "apple"))
                {
                    Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"id\":\"apple\",\"asset\":\"apple\",\"at\":[0.3,0,1.2],\"physics\":true}", out Statement s));
                    _world.Authority.Play(s, OwnWorld.Wish, 200);
                    yield return Passes(0.6f);
                }
                Prop apple = _world.World.Props.All.Single(each => each.GroupId == "apple");
                _wearer.Right.At = apple.transform.position - _wearer.Rig;
                _wearer.Jump++;
                yield return Until_(() => _world.Authority.Wearer.Is.Jump == _wearer.Jump, "they reach for the apple");
                Assert.AreEqual("done", Acts("grab", apple.Number, apple.transform.position, "how", "touch"), why);
                Assert.IsTrue(apple.Held, why);
                yield return Passes(0.1f);
                Assert.AreEqual("done", Acts("release", apple.Number, _wearer.Right.At + _wearer.Rig, "lost", true), why);
                Assert.IsFalse(apple.Held, why);
            }

            // and the world itself ends, and with it the page's: another begins with none
            Allows(true, true, true, true);
            yield return Until_(() => _world.Rover.Ask(There, 40f, 3, _world.Authority.Generation), "it is allowed");
            yield return Until_(() => Car != null, "it is there");
            yield return Grabs();
            _world.End();
            yield return null;
            yield return null;
            CollectionAssert.IsEmpty(Object.FindObjectsByType<RoverLooks>(FindObjectsInactive.Include, FindObjectsSortMode.None));
        }
    }
}
