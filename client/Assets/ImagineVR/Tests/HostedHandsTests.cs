using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    public sealed class HostedHandsTests
    {
        OwnWorld _mac;
        Wearer _wearer;

        [SetUp]
        public void SetUp()
        {
            _mac = new OwnWorld { HasLease = true };
            _wearer = Hosted.Wearing();
        }

        [TearDown]
        public void TearDown() => _mac.Dispose();

        Dictionary<string, object> Act(long a, string what, Prop prop, Vector3? at = null)
        {
            Vector3 p = at ?? _wearer.Right.At + _wearer.Rig;
            return new Dictionary<string, object>
            {
                ["k"] = "act", ["g"] = 1.0, ["e"] = 1.0, ["n"] = (double)a, ["a"] = (double)a, ["do"] = what,
                ["hand"] = "r", ["i"] = (double)prop.Number, ["at"] = HostedState.Numbers(p.x, p.y, p.z, 0, 0, 0, 1),
                ["how"] = "touch", ["in"] = 0.0, ["jump"] = (double)_wearer.Jump
            };
        }

        [UnityTest]
        public IEnumerator ARepeatedGrabAndReleaseOnlyChangeTheWorldOnce()
        {
            _mac.Play("{'op':'give','asset':'ball','id':'ball'}");
            Prop ball = _mac.Only("ball");
            _wearer.Right.At = ball.transform.position;
            _mac.Authority.Posed(_wearer, 1000);

            Dictionary<string, object> grab = Act(1, "grab", ball);
            Dictionary<string, object> Acted(Dictionary<string, object> act) => _mac.Authority.Acted(act);
            Assert.AreEqual("not_now", Still(grab));
            string Still(Dictionary<string, object> act)
            {
                _mac.HasLease = false;
                string code = Acted(act).Text("code");
                _mac.HasLease = true;
                return code;
            }
            Assert.AreEqual("missing", Acted(Act(2, "release", ball)).Text("code"));
            Dictionary<string, object> outcome = Acted(grab);
            Assert.AreEqual("done", outcome.Text("code"));
            Assert.AreSame(_mac.Authority.Wearer.RightGrabber, ball.Holder);
            Assert.AreEqual("r", _mac.Changes("set").Last().Text("held"));
            CollectionAssert.AreEqual(new[] { 1.0 }, Wire.List(MiniJson.ParseObject(_mac.Commits.Last()), "acts"));
            long rev = _mac.Authority.Revision;
            grab["e"] = 2.0;
            grab["n"] = 15.0;
            grab["again"] = true;
            Dictionary<string, object> repeated = Acted(grab);
            Assert.IsTrue(repeated.Yes("again"));
            Assert.AreEqual(outcome["rev"], repeated["rev"]);
            Assert.AreEqual(rev, _mac.Authority.Revision);
            Assert.AreEqual("reused", Acted(Act(1, "release", ball)).Text("code"));

            var release = Act(2, "release", ball);
            release["thrown"] = true;
            release["v"] = HostedState.Numbers(0, 3, 5);
            release["spin"] = HostedState.Numbers(0, 1, 0);
            Assert.AreEqual("done", Acted(release).Text("code"));
            Assert.IsFalse(ball.Held);
            Assert.IsTrue(ball.Thrown);
            Vector3 speed = ball.Body.linearVelocity;
            Assert.Greater(speed.z, 5f);
            Assert.IsTrue(Acted(release).Yes("again"));
            Assert.AreEqual(speed, ball.Body.linearVelocity);
            Assert.AreEqual(rev + 1, _mac.Authority.Revision);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ReachAndTrackingGateAGrabAndTrackingLossPutsItDown()
        {
            _mac.Play("{'op':'give','asset':'ball','id':'ball'}");
            Prop ball = _mac.Only("ball");
            _wearer.Right.At = ball.transform.position;
            var grab = Act(1, "grab", ball);
            Assert.AreEqual("not_tracked", _mac.Authority.Acted(grab).Text("code"));
            _mac.Authority.Posed(_wearer, 1000);
            Assert.AreEqual("too_far", _mac.Authority.Acted(Act(2, "grab", ball, _wearer.Right.At + Vector3.forward * 3f)).Text("code"));
            var missed = Act(3, "grab", ball);
            missed["again"] = true;
            Assert.AreEqual("given_up", _mac.Authority.Acted(missed).Text("code"));
            Assert.IsFalse(ball.Held);
            Assert.AreEqual("done", _mac.Authority.Acted(Act(4, "grab", ball)).Text("code"));
            _wearer.Right.Tracked = false;
            _mac.Authority.Posed(_wearer, 1033);
            yield return null;
            yield return null;
            Assert.IsFalse(ball.Held);
            Assert.IsFalse(ball.Thrown);
            Assert.AreEqual("not_yours", _mac.Authority.Acted(Act(5, "release", ball)).Text("code"));
        }

        [UnityTest]
        public IEnumerator WhatTheHandPointsAtIsTakenFromTheGroundAndFromCloseByButNotThroughAWall()
        {
            _mac.Play("{'op':'give','asset':'ball','id':'ball'}");
            Prop ball = _mac.Only("ball");
            GameObject wall = null;
            long a = 0;
            string Points(Vector3 thing, Vector3 hand, float aside = 0f)
            {
                if (ball.Held) _mac.Authority.Wearer.RightGrabber.ForceRelease();
                ball.Body.isKinematic = true;
                ball.transform.position = ball.Body.position = thing;
                Physics.SyncTransforms();
                _wearer.Right.At = hand - _wearer.Rig;
                _wearer.Jump++;
                _mac.Authority.Posed(_wearer, 1000 + a * 33);
                Dictionary<string, object> act = Act(++a, "grab", ball, hand);
                Quaternion turn = Quaternion.LookRotation(thing - hand) * Quaternion.Euler(0f, aside, 0f);
                act["at"] = HostedState.Numbers(hand.x, hand.y, hand.z, turn.x, turn.y, turn.z, turn.w);
                act["how"] = "point";
                return _mac.Authority.Acted(act).Text("code");
            }
            try
            {
                Vector3 hand = _wearer.Rig + new Vector3(0.2f, 1.2f, 0.3f);
                float ground = _mac.World.Terrain.HeightAt(0f, 4f), radius = ball.Shape.bounds.extents.y;
                Assert.AreEqual("done", Points(new Vector3(0.2f, ground + radius, 4f), hand), "it lies on the ground, four metres off");
                Assert.AreEqual("done", Points(hand + new Vector3(0f, 0f, 0.3f + radius), hand), "it is a hand's breadth from the fingers");
                Assert.AreEqual("done", Points(new Vector3(0.2f, ground + radius, 7f), hand, 1f), "seven metres, and not quite at it");
                Assert.AreEqual("too_far", Points(new Vector3(0.2f, ground + radius, 4f), hand, 25f), "the hand points past it");
                Assert.AreEqual("too_far", Points(hand + new Vector3(0f, 0f, 12f), hand), "nobody reaches as far as that");
                wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.transform.position = new Vector3(0f, 1.5f, 2f);
                wall.transform.localScale = new Vector3(6f, 3f, 0.2f);
                Assert.AreEqual("too_far", Points(new Vector3(0.2f, ground + radius, 4f), hand), "there is a wall between");
            }
            finally { if (wall != null) Object.DestroyImmediate(wall); }
            yield return null;
        }

        [UnityTest]
        public IEnumerator ARepeatedUseDoesNotFireTheRuleAgain()
        {
            _mac.Play("{'op':'give','asset':'ball','id':'ball'}");
            _mac.Play("{'op':'var','name':'uses','value':0}");
            _mac.Play("{'op':'when','event':'use','target':'ball','do':[{'act':'add','var':'uses'}]}");
            Prop ball = _mac.Only("ball");
            _wearer.Right.At = ball.transform.position;
            _mac.Authority.Posed(_wearer, 1000);
            Assert.AreEqual("done", _mac.Authority.Acted(Act(1, "grab", ball)).Text("code"));

            string Use(long a, double t, bool on)
            {
                var act = Act(a, "use", ball);
                act["t"] = t;
                act["on"] = on;
                return _mac.Authority.Acted(act).Text("code");
            }
            Assert.AreEqual("done", Use(2, 1003, true));
            Assert.AreEqual("done", Use(3, 1005, false));
            Assert.AreEqual("done", Use(2, 1003, true), "the outcome is still available");
            Assert.AreEqual(1.0, _mac.World.Play.Number("uses"));
            Assert.AreEqual("done", Use(4, 1008, true), "a new pull");
            Assert.AreEqual(2.0, _mac.World.Play.Number("uses"));
            yield return null;
        }

        /// <summary>The picture is the headset's to take. The Mac has nobody's eyes, keeps nothing of a world, and where its files are is nobody's business.</summary>
        [UnityTest]
        public IEnumerator ACameraIsUsedOnceAndTheMacTakesNoPictureAndSaysNoPath()
        {
            string[] Files() => Directory.Exists(ImagineApp.Data) ? Directory.GetFiles(ImagineApp.Data, "ImagineVR-photo-*") : new string[0];
            foreach (string old in Files()) File.Delete(old);
            _mac.Play("{'op':'give','asset':'camera','id':'cam'}");
            Prop camera = _mac.Only("cam");
            _wearer.Right.At = camera.transform.position;
            _mac.Authority.Posed(_wearer, 1000);
            Assert.AreEqual("done", _mac.Authority.Acted(Act(1, "grab", camera)).Text("code"));
            int before = _mac.Commits.Count;
            string Use(long a, double t, bool on)
            {
                var act = Act(a, "use", camera);
                (act["t"], act["on"]) = (t, on);
                return _mac.Authority.Acted(act).Text("code");
            }
            Assert.AreEqual("done", Use(2, 1003, true));
            Assert.AreEqual("done", Use(2, 1003, true), "it comes twice");
            Assert.AreEqual("done", Use(3, 1005, false));
            for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { _mac.World.Shows(); yield return null; }
            List<string> said = _mac.Commits.Skip(before).ToList();
            foreach (string commit in said)
            {
                StringAssert.DoesNotContain("ImagineVR-photo", commit);
                StringAssert.DoesNotContain(MiniJson.Serialize(ImagineApp.Data).Trim('"'), commit);
            }
            Assert.AreEqual("r", _mac.Events("photo", before).Single().Text("hand"));
            Assert.IsEmpty(_mac.Events("note", before));
            Assert.IsEmpty(Files());
        }

        [UnityTest]
        public IEnumerator UndoRedoAndResetReplaceTheWorldWithoutTakingASimulationStep()
        {
            _mac.Play("{'op':'give','id':'ball','asset':'ball'}");
            _mac.Authority.Ends();
            _mac.Authority.Posed(_wearer, 1000);

            string History(long g, long action, string what) => _mac.Authority.Acted(new Dictionary<string, object>
            {
                ["g"] = (double)g, ["a"] = (double)action, ["do"] = what
            }).Text("code");

            Assert.AreEqual("done", History(1, 1, "undo"));
            long tick = _mac.Authority.Tick;
            yield return PlayedService.Until(() =>
            {
                if (_mac.NewGeneration >= 2) return true;
                Assert.AreEqual(tick, _mac.Authority.Tick, "the simulation advanced during undo");
                return false;
            }, "undo did not publish a world");
            Assert.AreEqual(0, _mac.World.Props.All.Count);
            Assert.AreEqual("old_world", History(1, 1, "undo"));

            _mac.Authority.Posed(_wearer, 1033);
            Assert.AreEqual("done", History(2, 2, "redo"));
            yield return PlayedService.Until(() => _mac.NewGeneration >= 3, "redo did not publish a world");
            Assert.IsNotNull(_mac.Only("ball"));

            _mac.Authority.Posed(_wearer, 1066);
            Assert.AreEqual("done", History(3, 3, "reset"));
            yield return PlayedService.Until(() => _mac.NewGeneration >= 4, "reset did not publish a world");
            Assert.AreEqual(0, _mac.World.Props.All.Count);
            _mac.Authority.Posed(_wearer, 1099);
            Assert.AreEqual("no_such", History(4, 4, "undo"));
        }

        [UnityTest]
        public IEnumerator ThePointedDoorTogglesOnceAndAReplayDoesNotToggleItBack()
        {
            _mac.Play(OwnWorld.Goal[2]);
            StructureDoor door = _mac.World.GetComponentsInChildren<StructureDoor>().Single(d => d.Id == "way");
            Vector3 from = door.Way(out Vector3 outside) + outside + Vector3.up;
            Quaternion aim = Quaternion.LookRotation(-outside);
            _wearer.Rig = new Vector3(from.x, 0, from.z);
            _wearer.Right.At = from - _wearer.Rig;
            _wearer.Right.Turn = _wearer.Right.Points = aim;
            _mac.Authority.Posed(_wearer, 1000);

            var action = new Dictionary<string, object>
            {
                ["k"] = "act", ["g"] = 1.0, ["a"] = 1.0, ["do"] = "door", ["id"] = "other", ["hand"] = "r", ["in"] = 0.0, ["jump"] = 0.0,
                ["at"] = HostedState.Numbers(from.x, from.y, from.z, aim.x, aim.y, aim.z, aim.w)
            };
            Assert.AreEqual("too_far", _mac.Authority.Acted(action).Text("code"));
            Assert.IsFalse(door.WantsOpen);

            action["id"] = door.Id;
            action["a"] = 2.0;
            Dictionary<string, object> outcome = _mac.Authority.Acted(action);
            Assert.AreEqual("done", outcome.Text("code"));
            Assert.IsTrue(door.WantsOpen);
            action["e"] = 2.0;
            action["n"] = 7.0;
            Assert.AreEqual(outcome["rev"], _mac.Authority.Acted(action)["rev"]);
            Assert.IsTrue(door.WantsOpen);
            yield return null;
        }

        /// <summary>One that is locked has been pressed all the same, so nothing was refused. It sounds dull and is felt, and doesn't click.</summary>
        [UnityTest]
        public IEnumerator ASwitchThatDoesNotWorkNowIsFeltAndDoesNotClick()
        {
            foreach (string line in new[] { "{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'coins','value':0}", "{'op':'var','name':'opened','value':0}", "{'op':'spawn','id':'gate','asset':'push_button','at':[0,0,4]}",
                "{'op':'when','id':'opens','event':'press','target':'gate','if':'coins >= 1','do':[{'act':'add','var':'opened'}]}" })
            {
                while (!_mac.Authority.Stands) yield return null;
                _mac.Play(line);
            }
            while (!_mac.Authority.Stands || _mac.World.Terrain.Settling) yield return null;
            Hittable gate = Hittable.All.Single(each => each.Group == "gate");
            Vector3 aim = gate.GetComponent<Collider>().bounds.center, from = aim + new Vector3(0f, 0.3f, -0.8f);
            Quaternion look = Quaternion.LookRotation(aim - from);
            _wearer.Right.At = from - _wearer.Rig;
            _mac.Authority.Posed(_wearer, 1000);
            string Pressed(long a) => _mac.Authority.Acted(new Dictionary<string, object>
            {
                ["k"] = "act", ["g"] = 1.0, ["e"] = 1.0, ["n"] = (double)a, ["a"] = (double)a, ["do"] = "press", ["hand"] = "r", ["i"] = (double)gate.Number,
                ["at"] = HostedState.Numbers(from.x, from.y, from.z, look.x, look.y, look.z, look.w), ["in"] = 0.0, ["jump"] = (double)_wearer.Jump
            }).Text("code");
            int before = _mac.Commits.Count;
            Assert.AreEqual("done", Pressed(1));
            Assert.AreEqual(0.0, _mac.World.Play.Number("opened"));
            CollectionAssert.AreEqual(new[] { "thud" }, _mac.Events("sound", before).Select(each => each.Text("name")));
            Assert.AreEqual("r", _mac.Events("haptic", before).Single().Text("hand"));

            _mac.World.Play.Set("coins", 1.0);
            before = _mac.Commits.Count;
            Assert.AreEqual("done", Pressed(2));
            Assert.AreEqual(1.0, _mac.World.Play.Number("opened"));
            CollectionAssert.AreEqual(new[] { "click" }, _mac.Events("sound", before).Select(each => each.Text("name")));
            Assert.IsEmpty(_mac.Events("haptic", before));
        }
    }
}
