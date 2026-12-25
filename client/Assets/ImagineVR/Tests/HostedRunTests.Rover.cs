using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The toy car (#289) with the real service between the Mac that drives it and the headset whose hand takes it.</summary>
    public sealed partial class HostedRunTests
    {
        IEnumerator Waits(double seconds)
        {
            double until = Time.realtimeSinceStartupAsDouble + seconds;
            yield return Until(() => Time.realtimeSinceStartupAsDouble > until, "", seconds + 5.0);
        }

        /// <summary>So that the hand, which is held out below the eyes, points there.</summary>
        void PointsAt(Vector3 at)
        {
            Quaternion turn = _rig.Head.rotation;
            for (int i = 0; i < 6; i++) turn = Quaternion.LookRotation(at - (_rig.Head.position + turn * new Vector3(0.22f, -0.28f, 0.45f)));
            _rig.DesktopLookAt(turn.eulerAngles.y - _rig.transform.eulerAngles.y, Mathf.DeltaAngle(0f, turn.eulerAngles.x));
        }

        /// <summary>What that hand would find, the nearest first: for whoever reads why it found nothing.</summary>
        static string Before(Transform hand) => "from " + hand.position + " to " + hand.forward + " there is " + string.Join(", ", Physics.SphereCastAll(hand.position, 0.14f, hand.forward, 9f).OrderBy(hit => hit.distance).Take(5)
            .Select(hit => hit.collider.name + " of " + hit.collider.transform.root.name + " after " + hit.distance.ToString("0.00")));

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator AToyCarIsDrivenFromTheMacAndPickedUpAndEachEndLeavesTheHandEmpty([Values(false, true)] bool spare)
        {
            yield return Meets(spare, new[] { "{'op':'sky','preset':'morning','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.1}", "{'op':'spawn','id':'man','asset':'snowman','at':[-2,0,5]}" });
            _link.Rover += _play.Drives;
            yield return Waits(1.0);
            var acts = new List<HostedAct>();
            long rev = _real.Authority.Revision;
            RoverCar Car() => _real.Authority.Rover;
            RoverSeen Toy() => _follower.Rover;
            var there = new Vector3(0.2f, 0f, 2.2f);
            Assert.AreEqual("watch_off", _real.Rover.No);
            _link.SetWatch(true, true, true);
            yield return Until(() => _real.Watch.Mischief, "the leave did not come");
            Assert.AreEqual("rover_off", _real.Rover.No, "it has a leave of its own");

            IEnumerator Comes()
            {
                yield return Until(LinkState.Playing);
                _link.SetWatch(true, false, false, true);
                yield return Until(() => _real.Rover.No == null && _real.Authority.Wearer.Here && _real.Authority.Stands && _follower.World != null, "it is not allowed: " + _real.Rover.No);
                Assert.IsTrue(_real.Rover.Ask(there, 0f, 4, _real.Authority.Generation));
                yield return Until(() => Car() != null && Toy() != null, "it is not in both: " + _real.Rover.Why);
            }

            IEnumerator Grips()
            {
                Vector3 stood = _rig.transform.position;
                PointsAt(Toy().Prop.transform.position + Vector3.up * 0.06f);
                yield return Waits(0.4);
                InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.E));
                yield return Waits(1.0);
                if (_rig.RightGrabber.Held != Toy().Prop || !Car().Held) Assert.Fail("it is not in the hand in both: " + Before(_rig.RightGrabber.transform) + ". The car is at " + Toy().Prop.transform.position + " and " + Car().At + ", acts: " + string.Join(", ", acts.Select(each => each.Do + " " + (each.Code ?? "no answer"))));
                _rig.DesktopLookAt(0f, 0f);
                yield return Waits(0.4);
                Assert.AreSame(Toy().Prop, _rig.RightGrabber.Held);
                Assert.Less(Vector3.Distance(stood, _rig.transform.position), 0.02f, "a car in the hand moves nobody");
                Assert.Less(Vector3.Distance(Toy().Prop.transform.position, Car().At), 0.03f, "it is in the same place in that hand");
            }

            _play.Acts = (what, fields) => { HostedAct act = _link.Act(what, fields); if (act != null) acts.Add(act); return act; };
            yield return Comes();
            Car().Gas = 1f;
            Car().Steer = 0.4f;
            Assert.IsTrue(Car().Honks());
            yield return Waits(1.2);
            Car().Gas = Car().Steer = 0f;
            yield return Waits(1.0);
            Assert.Greater(Vector3.Distance(there, Car().At), 0.6f);
            Assert.Less(Vector3.Distance(Car().At, Toy().Prop.transform.position), 0.01f);
            Assert.AreEqual((1, 0), (Toy().Looks.Honks, Toy().Looks.Puffed));

            // picked up, and put down again
            yield return Grips();
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            yield return Until(() => _rig.RightGrabber.Held == null && !Car().Held && !Car().Flies, "it is not put down");
            yield return Waits(0.8);
            Assert.Less(Vector3.Distance(Car().At, Toy().Prop.transform.position), 0.01f);

            foreach ((string why, Action does) in new (string, Action)[]
            {
                ("called_back", () => _real.Rover.End("called_back")),
                ("revoked", () => _link.SetWatch(true, false, false)),
                ("not_playing", () => _reach.Stop()),
                ("new_world", () => Assert.IsNotNull(_link.Act("reset", null))),
            })
            {
                if (Toy() == null) yield return Comes();
                yield return Grips();
                // (the sound of the headset's own hand is heard by the Mac's world here, where both are one program: that is all)
                var told = _commits.Where(each => each.G == 1 && each.Rev > rev && !(each.Changes.Count == 0 && each.Events.All(one => one is Dictionary<string, object> s && s.Text("act") == "sound" && s.Text("name") is "grab" or "release"))).ToList();
                Assert.IsEmpty(told, "none of it is anything that happened in the world, but there was " + string.Join("; ", told.Select(each => MiniJson.Serialize(each.Changes) + " " + MiniJson.Serialize(each.Events))));
                does();
                if (why == "revoked") yield return Until(() => _rig.RightGrabber.Held == null, "they wait for the Mac to say so", 0.1);
                yield return Until(() => Car() == null && Toy() == null && _rig.RightGrabber.Held == null, "it is not over in both: " + why);
                Assert.AreEqual(why, _real.Rover.Why);
                InputSystem.QueueStateEvent(_keys, new KeyboardState());
                yield return Waits(0.3);
                if (why == "revoked") yield return Same("after it");
            }
            yield return Until(() => _real.Authority.Generation == 2 && _link.State == LinkState.Playing, "no new world");
            yield return Comes();
            yield return Grips();
            Note("driven, picked up, and ended in four ways out of a hand that took it again, on " + _link.Carrier.By);
        }
    }
}
