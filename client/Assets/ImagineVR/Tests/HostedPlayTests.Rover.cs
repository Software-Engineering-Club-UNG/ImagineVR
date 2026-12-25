using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The toy car that a friend at the Mac drives (#289), before the eyes and in the hand of whoever wears the headset.</summary>
    public sealed partial class HostedPlayTests
    {
        long _roverTick;
        int _roverActs;
        readonly List<HostedAct> _roverSent = new List<HostedAct>();

        static readonly string[] Garden =
        {
            "{'op':'sky','preset':'clear_noon','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.1}", "{'op':'spawn','id':'man','asset':'snowman','at':[-2.2,0,5]}",
            "{'op':'spawn','id':'table','asset':'table','at':[2.2,0,4]}", "{'op':'give','id':'apple','asset':'apple'}"
        };

        RoverSeen Toy => _play.Follower.Rover;

        void SetsDown(Vector3 at, float yaw, uint seed)
        {
            (_roverTick, _roverActs) = (1, 0);
            _play.Drives(new Rover.Call { Id = "aaaaaaaaaaaaaaaa", G = _g, At = at, Yaw = yaw, Seed = seed });
        }

        /// <summary>As the Mac tells of it, thirty times a second of its own.</summary>
        void Tells(Vector3 at, Quaternion turn, Vector3 speed, Rover.Doing does)
        {
            does.Acts = _roverActs;
            var moves = new HostedMotion { G = _g, Rev = _rev, Tick = _roverTick += 3, Rate = 1f, Count = 1 };
            moves.Things[0] = new HostedMotion.Thing { I = Rover.Number, At = at, Turn = turn, Speed = speed, Does = does.Bits };
            _play.Follower.Moves(moves);
        }

        /// <summary>It drives a bend for so long, and stands.</summary>
        IEnumerator DrivesABend(Vector3 at, float yaw, float seconds, float turns, Rover.Doing does = default, float speed = 1.1f)
        {
            float t = 0f, told = 0f;
            while (t < seconds)
            {
                for (; told <= t; told += 1f / 30f)
                {
                    Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
                    Tells(at, turn, turn * Vector3.forward * speed, does);
                    yaw += turns / 30f;
                    at += Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * (speed / 30f);
                }
                yield return Frames(1);
                t += Time.deltaTime;
            }
        }

        /// <summary>To be looked at: what the car is like, from as near as anybody comes.</summary>
        [UnityTest]
        public IEnumerator ThePicturesOfTheRover()
        {
            yield return Enters(Garden);
            yield return Press(Key.C);
            for (uint seed = 0, done = 0; done < 3 && seed < 60; seed++)
            {
                if ((int)(Sight.Chance(seed, 1) * 3) % 3 != done) continue;
                done++;
                SetsDown(new Vector3(0.1f, 0f, 1.7f), 150f, seed);
                yield return Rests(0.8f, new Vector3(0.1f, 0f, 1.7f), Quaternion.Euler(0f, 150f, 0f));
                RoverLooks looks = Toy.Looks;
                Near("rover-near-" + done, looks.transform, new Vector3(0.24f, 0.2f, 0.34f));
                if (done == 1)
                {
                    Near("rover-near-side", looks.transform, new Vector3(0.42f, 0.13f, 0f));
                    Near("rover-near-back", looks.transform, new Vector3(-0.22f, 0.26f, -0.36f));
                    Near("rover-near-top", looks.transform, new Vector3(0.05f, 0.45f, 0.1f));
                }
            }
            _rig.DesktopLookAt(0f, 42f);
            yield return Frames(3);
            Photo("rover-ground", "rover");
            yield return DrivesABend(new Vector3(-0.9f, 0f, 1.5f), 70f, 0.9f, 60f, new Rover.Doing { Waves = true });
            Near("rover-near-bend", Toy.Looks.transform, new Vector3(0.2f, 0.17f, 0.42f));
            Photo("rover-drives", "rover");
        }

        IEnumerator Rests(float seconds, Vector3 at, Quaternion turn, Rover.Doing does = default)
        {
            for (float t = 0f, told = 0f; t < seconds; t += Time.deltaTime)
            {
                for (; told <= t; told += 1f / 15f) { Tells(at, turn, Vector3.zero, does); _roverTick += 3; }
                yield return Frames(1);
            }
        }

        /// <summary>By another camera, which stands there by the car's own measure.</summary>
        void Near(string name, Transform car, Vector3 from)
        {
            Camera cam = _rig.Cam;
            Vector3 was = cam.transform.position;
            (Quaternion turn, float near) = (cam.transform.rotation, cam.nearClipPlane);
            Vector3 at = car.TransformPoint(from);
            cam.transform.SetPositionAndRotation(at, Quaternion.LookRotation(car.TransformPoint(new Vector3(0f, 0.1f, 0f)) - at));
            cam.nearClipPlane = 0.02f;
            Photo(name, "rover");
            cam.transform.SetPositionAndRotation(was, turn);
            cam.nearClipPlane = near;
        }

        /// <summary>A rule darkens their view, and so does being hurt, for a moment. One that had begun when they went to another world is over there.</summary>
        [UnityTest]
        public IEnumerator AViewThatWasDarkIsClearInTheNextWorld()
        {
            Comfort[] Before() => _rig.Head.GetComponentsInChildren<Comfort>(true);
            yield return Enters(Garden);
            int many = Before().Length;
            _play.Hud.Fade(1.5f, Color.black);
            for (float until = Time.time + 0.6f; Time.time < until;) yield return Frames(1);
            float Dark() => Before().Where(each => each.GetComponent<MeshRenderer>().enabled).Select(each => each.GetComponent<MeshRenderer>().sharedMaterial.GetFloat("_Fade")).DefaultIfEmpty(0f).Max();
            Assert.Greater(Dark(), 0.8f, "it is dark");
            for (float until = Time.time + 1.4f; Time.time < until;) yield return Frames(1);
            Assert.AreEqual(0f, Dark(), 0.01f, "and light again by itself");
            _play.Hud.Hurt(Vector3.zero);
            for (float until = Time.time + 0.1f; Time.time < until;) yield return Frames(1);
            { float shade = Dark(); Assert.IsTrue(shade > 0.1f && shade < 0.4f, "hurt: a shade, and no more, not " + shade); }
            _play.Hud.Fade(1.5f, Color.black);
            for (float until = Time.time + 0.6f; Time.time < until;) yield return Frames(1);
            Assert.Greater(Dark(), 0.8f, "dark once more");
            for (int i = 0; i < 3; i++) yield return Enters(Garden);
            for (float until = Time.time + 0.8f; Time.time < until;) yield return Frames(1);
            Assert.AreEqual(many, Before().Length, "none of the worlds before is before their eyes");
            Assert.IsFalse(Before().Any(each => each.GetComponent<MeshRenderer>().enabled), "it is dark still");
        }

        IEnumerator GripsIt(bool on)
        {
            InputSystem.QueueStateEvent(_keys, on ? new KeyboardState(Key.E) : new KeyboardState());
            yield return Frames(3);
        }

        void Answered(string code)
        {
            HostedAct act = _roverSent.Last();
            act.Code = code;
            if (code == "done") _roverActs++;
            _play.Follower.Came(act);
        }

        string Sign() => _rig.Head.GetComponentsInChildren<TextMeshPro>().SingleOrDefault(each => each.name == "Watch indicator")?.text ?? "";

        /// <summary>
        /// They see it drive, take it, carry it and put it down as any other thing. And however it ends while they have it, that hand is empty at once and takes the next thing.
        /// </summary>
        [UnityTest]
        public IEnumerator TheRoverIsTakenLikeAnythingElseAndNoEndOfItLeavesAHandFull()
        {
            yield return Enters(Garden);
            _play.WatchLabel = "MAC WATCH + ROVER";
            _play.Acts = (what, fields) =>
            {
                _roverSent.Add(new HostedAct { Do = what, G = _g, Number = _roverSent.Count + 1 });
                _roverSentOf = (int)fields.Number("i");
                return _roverSent.Last();
            };
            _play.Wearing(true, true, true, true, true);
            SetsDown(new Vector3(-0.9f, 0f, 1.6f), 90f, 4);
            yield return DrivesABend(new Vector3(-0.9f, 0f, 1.6f), 90f, 1f, 0f);
            Assert.Greater(Toy.Looks.Speed, 0.9f, "it drives by so much");
            Assert.Greater(Toy.Prop.transform.position.x, -0.2f);
            StringAssert.StartsWith("A toy car from the Mac", Sign());
            Assert.AreEqual(1, _play.Follower.World.Props.All.Count(each => each != null), "the apple, and no car: it is no thing of this world either");
            // it honks and waves, and is put back with a puff; each once
            Vector3 stands = new Vector3(0.4f, 0f, 1.5f);
            yield return Rests(0.4f, stands, Quaternion.identity);
            yield return Rests(0.3f, stands, Quaternion.identity, new Rover.Doing { Horns = 1, Waves = true });
            Assert.AreEqual((1, 0), (Toy.Looks.Honks, Toy.Looks.Puffed));
            yield return Rests(0.4f, stands + Vector3.right, Quaternion.identity, new Rover.Doing { Horns = 1, Puffs = 1 });
            Assert.AreEqual((1, 1), (Toy.Looks.Honks, Toy.Looks.Puffed));
            Assert.Less(Vector3.Distance(stands + Vector3.right, Toy.Prop.transform.position), 0.02f);

            Prop apple = _play.Follower.World.Props.All.Single(each => each != null);
            var nothing = new Rover.Doing { Horns = 1, Puffs = 1 };
            var ends = new (string Name, Func<IEnumerator> Does)[]
            {
                ("let go", null),
                ("over", () => Over(() => _play.Drives(null))),
                ("refused", () => Over(() => Answered("held"))),
                ("another is set down", () => Over(() => SetsDown(new Vector3(1f, 0f, 2f), 0f, 5))),
                ("no world", () => Over(() => { _play.Drives(null); _play.Follower.Gone(); })),
                ("a new world", () => Enters(Garden)),
            };
            foreach ((string name, Func<IEnumerator> does) in ends)
            {
                if (_play.Follower.World == null) { _rev = 0; yield return Enters(Garden); }
                apple = _play.Follower.World.Props.All.Single(each => each != null);
                _play.Wearing(true, true, true, true, true);
                Vector3 hand = _rig.RightHand.position + _rig.RightHand.forward * 0.05f - Vector3.up * 0.1f;
                SetsDown(hand, 20f, 4);
                yield return Rests(0.4f, hand, Quaternion.Euler(0f, 20f, 0f), nothing);
                Physics.SyncTransforms();
                yield return GripsIt(true);
                Assert.AreSame(Toy.Prop, _rig.RightGrabber.Held, name + ": it is in the hand before the Mac has said so");
                Assert.AreEqual(("grab", Rover.Number), (_roverSent.Last().Do, _roverSentOf));
                if (name != "refused")
                {
                    Answered("done");
                    // what was on its way says still that it stands there
                    _roverActs--;
                    yield return Rests(0.1f, hand, Quaternion.identity, nothing);
                    _roverActs++;
                    yield return Rests(0.2f, hand, Quaternion.identity, new Rover.Doing { Horns = 1, Puffs = 1, Hand = 2, Revs = true });
                    Assert.AreSame(Toy.Prop, _rig.RightGrabber.Held, name);
                    Assert.IsFalse(Sign().StartsWith("A toy car"), "they know by now");
                }
                if (does == null)
                {
                    _rig.DesktopLookAt(12f, 16f);
                    yield return Rests(0.7f, hand, Quaternion.identity, new Rover.Doing { Horns = 1, Puffs = 1, Hand = 2, Revs = true });
                    Photo("rover-in-hand", "rover");
                    _rig.DesktopLookAt(0f, 0f);
                    yield return Frames(2);
                    yield return GripsIt(false);
                    Assert.AreEqual("release", _roverSent.Last().Do);
                    Answered("done");
                    yield return Rests(0.7f, stands, Quaternion.identity, nothing);
                    Assert.Less(Vector3.Distance(stands, Toy.Prop.transform.position), 0.02f, "it is where the Mac has it");
                    _play.Drives(null);
                }
                else
                {
                    yield return does();
                    Assert.IsNull(_rig.RightGrabber.Held, name + ": it is still in the hand");
                    if (name == "refused") _play.Drives(null);
                    if (_play.Follower.World == null) { _rev = 0; yield return Enters(Garden); }
                    yield return GripsIt(false);
                    if (name == "another is set down") { Assert.IsNotNull(Toy); _play.Drives(null); }
                }
                Assert.IsNull(Toy, name);
                yield return Frames(3);
                CollectionAssert.IsEmpty(_play.Follower.World.GetComponentsInChildren<RoverLooks>(true), name);

                // and the hand takes the next thing
                apple = _play.Follower.World.Props.All.Single(each => each != null);
                _play.Wearing(true, true, true, true, true);
                Vector3 at = _rig.RightHand.position + Vector3.forward * 0.06f;
                Commit("c", "set", "i", (double)apple.Number, "at", HostedState.Numbers(at.x, at.y, at.z));
                yield return Frames(15);
                Physics.SyncTransforms();
                yield return GripsIt(true);
                Assert.AreSame(apple, _rig.RightGrabber.Held, name + ": that hand takes nothing any more");
                Assert.AreEqual(apple.Number, _roverSentOf);
                Commit("c", "set", "i", (double)apple.Number, "held", "r");
                (_roverSent.Last().Code, _roverSent.Last().Rev) = ("done", _rev);
                _play.Follower.Came(_roverSent.Last());
                yield return Frames(2);
                yield return GripsIt(false);
                Assert.IsNull(_rig.RightGrabber.Held, name);
                Commit("c", "set", "i", (double)apple.Number, "held", null, "at", HostedState.Numbers(3, 0.1f, 6));
                (_roverSent.Last().Code, _roverSent.Last().Rev) = ("done", _rev);
                _play.Follower.Came(_roverSent.Last());
                yield return Frames(10);
            }
        }

        int _roverSentOf;

        IEnumerator Over(Action does)
        {
            does();
            yield return Frames(1);
        }
    }
}
