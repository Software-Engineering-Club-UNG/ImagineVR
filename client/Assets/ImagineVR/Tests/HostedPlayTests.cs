using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What whoever wears the headset has before them in the Mac's world, with nothing at the other end but the test (#280).</summary>
    public sealed class HostedPlayTests
    {
        Rig _rig;
        HostedPlay _play;
        Keyboard _keys;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;
        long _rev;

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);      // kept outside what is destroyed after each test
            ImagineApp.Quiet = true;
            ImagineApp.Typing = false;
            _focus = InputSystem.settings.editorInputBehaviorInPlayMode;
            _behind = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            _keys = InputSystem.AddDevice<Keyboard>();
            _rig = new GameObject("Rig").AddComponent<Rig>();
            _rig.Build();
            _play = HostedPlay.Of(null, _rig);
        }

        [TearDown]
        public void TearDown()
        {
            InputSystem.RemoveDevice(_keys);
            InputSystem.settings.editorInputBehaviorInPlayMode = _focus;
            InputSystem.settings.backgroundBehavior = _behind;
            if (_play != null) Object.DestroyImmediate(_play.gameObject);
            Object.DestroyImmediate(_rig.gameObject);
            Library.ForgetMade();
            ImagineApp.Quiet = false;
        }

        IEnumerator Frames(int n, bool plays = true) { for (int i = 0; i < n; i++) { yield return null; _play.Tick(Time.deltaTime, plays); } }

        /// <summary>They are in a world of these lines.</summary>
        IEnumerator Enters(params string[] lines) => EntersAs(_ => { }, lines);

        IEnumerator EntersAs(Action<OwnWorld> does, params string[] lines)
        {
            HostedSnapshot all;
            using (var mac = new OwnWorld())
            {
                foreach (string line in lines)
                {
                    yield return PlayedService.Until(() => { mac.World.Shows(); return mac.Authority.Stands && !mac.World.Terrain.Settling; }, "the ground is there");
                    mac.Play(line);
                }
                yield return PlayedService.Until(() => mac.Authority.Stands && !mac.World.Terrain.Settling, "all of it is there");
                does(mac);
                all = new HostedSnapshot { Id = "0", G = 1, Rev = _rev = mac.Authority.Revision, Tick = mac.Authority.Tick, Lines = mac.Authority.Snapshot() };
            }
            bool? stands = null;
            _play.Follower.Whole(all, good => stands = good);
            for (int i = 0; stands == null && i < 2000; i++) yield return Frames(1, false);
            Assert.AreEqual(true, stands);
        }

        void Commit(params object[] change) => _play.Follower.Commit(new HostedCommit
        {
            G = 1, Rev = ++_rev, Tick = 10 * _rev, Acts = new List<object>(), Events = new List<object>(), Changes = new List<object> { Hosted.Said(change) }
        });

        static string Plain(string rich) => Regex.Replace(rich, "<[^>]*>", "");
        string Printed() => Regex.Replace(string.Join(" ", _play.Terminal.GetComponentsInChildren<TextMeshPro>(true).Where(row => row.name.StartsWith("Row")).Reverse().Select(row => Plain(row.text))), "\\s+", " ");
        string Status() => Plain(_play.Terminal.GetComponentsInChildren<TextMeshPro>(true).Single(row => row.name == "Status").text);

        IEnumerator Reads(string what) => PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return Printed().Contains(what); }, "never read: " + what);

        IEnumerator Press(Key key)
        {
            InputSystem.QueueStateEvent(_keys, new KeyboardState(key));
            yield return Frames(2);
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            yield return Frames(2);
        }

        const string First = "1111222233334444", Second = "5555666677778888";

        static WishNotice Is(string request, string state, string code = null, bool? cost = null) => new WishNotice { Request = request, State = state, Code = code, MayHaveCost = cost };
        static WishNotice Tells(string request, string op, string text) => new WishNotice { Request = request, Line = Hosted.Said("op", op, "text", text) };

        [UnityTest]
        public IEnumerator WhatTheySayGoesToTheMacAndWhatBecomesOfItIsReadAndTheMenuButtonStopsIt()
        {
            var typed = new List<string>();
            int said = 0, stopped = 0;
            _play.Types = text => { typed.Add(text); return typed.Count == 1 ? First : null; };
            _play.Speaks = wav => { said++; return Second; };
            _play.Stops = () => stopped++;
            yield return Enters("{'op':'sky','preset':'day','t':0.1}", "{'op':'spawn','id':'lamp','asset':'street_lamp','at':[0,0,4]}");
            Assert.IsFalse(_play.Terminal.gameObject.activeSelf || _play.Voice.enabled, "nothing is asked for before they are in it");
            yield return Frames(2);
            Assert.IsTrue(_play.Terminal.gameObject.activeSelf && _play.Voice.enabled);
            Assert.IsNotNull(_play.Follower.World.Objects.Get("lamp"));

            _play.Type("a lighthouse");
            CollectionAssert.AreEqual(new[] { "a lighthouse" }, typed);
            Assert.AreEqual(TerminalState.Thinking, _play.Terminal.State);
            yield return Reads("> a lighthouse");
            _play.Hears(Is(First, "heard"));
            yield return Frames(2);
            StringAssert.Contains("Waiting for its turn", Status());
            _play.Hears(Is(First, "building"));
            yield return Frames(2);
            Assert.AreEqual(TerminalState.Building, _play.Terminal.State);

            // another is said meanwhile, and what was heard of it takes the place of the dots
            _play.Say(new byte[44]);
            _play.Hears(Is(Second, "transcribing"));
            yield return Frames(2);
            Assert.AreEqual(1, said);
            StringAssert.Contains("Transcribing on the Mac", Status());
            _play.Hears(Tells(Second, "transcript", "and a red boat"));
            yield return Reads("> and a red boat");
            _play.Hears(Tells(First, "say", "There's your lighthouse."));
            yield return Reads("There's your lighthouse.");
            _play.Hears(Is(First, "done"));
            Assert.AreEqual(TerminalState.Thinking, _play.Terminal.State, "the other is not done");

            yield return Press(Key.Escape);
            Assert.AreEqual(1, stopped);
            _play.Hears(Is(Second, "stopped", cost: true));
            Assert.AreEqual(TerminalState.Ready, _play.Terminal.State);
            yield return Reads("Stopped. What is built stays.");
            yield return Reads("This may have cost something.");

            // one that doesn't get away
            _play.Type("a whale");
            yield return Reads("That could not be sent just now.");
            Assert.AreEqual(TerminalState.Problem, _play.Terminal.State);

            // with something else before them their buttons are for that
            yield return Frames(2, false);
            Assert.IsFalse(_play.Terminal.gameObject.activeSelf || _play.Voice.enabled);
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.Escape));
            yield return Frames(2, false);
            Assert.AreEqual(1, stopped);
        }

        [UnityTest]
        public IEnumerator ARefusedGripReturnsThePropWithoutMovingTheWearer()
        {
            yield return Enters("{'op':'give','id':'ball','asset':'ball'}");
            Prop ball = _play.Follower.World.Props.All.Single(p => p.GroupId == "ball");
            Vector3 at = ball.transform.position;
            _rig.transform.position += new Vector3(at.x - _rig.RightHand.position.x, 0f, at.z - _rig.RightHand.position.z);
            _play.Wearing(true, true, true, true, true);
            yield return Frames(3);
            // Put the ball at the hand using a commit, so the test can distinguish the original from the grip pose.
            at = _rig.RightHand.position + Vector3.forward * 0.08f;
            Commit("c", "set", "i", (double)ball.Number, "at", HostedState.Numbers(at.x, at.y, at.z));
            yield return Frames(15);
            Physics.SyncTransforms();

            var sent = new HostedAct { Do = "grab", G = 1, Number = 1 };
            int sentFrame = -1;
            _play.Acts = (what, fields) =>
            {
                Assert.AreEqual("grab", what);
                Assert.AreEqual((double)ball.Number, fields["i"]);
                sentFrame = Time.frameCount;
                return sent;
            };
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.E));
            yield return Frames(2);
            Assert.AreSame(ball, _rig.RightGrabber.Held, "an outcome has not come yet");
            Assert.That(Time.frameCount - sentFrame, NUnit.Framework.Is.InRange(0, 1), "local grip feedback is visible by the next test frame");
            Vector3 head = _rig.Head.position, hand = _rig.RightHand.position;
            sent.Code = "too_far";
            _play.Follower.Came(sent);
            Assert.IsNull(_rig.RightGrabber.Held);
            Assert.Less(Vector3.Distance(at, ball.transform.position), 0.01f);
            Assert.AreEqual(head, _rig.Head.position);
            Assert.AreEqual(hand, _rig.RightHand.position);
            yield return Reads("That is out of reach.");
        }

        [UnityTest]
        public IEnumerator WhatIsLetGoAndTakenAgainAtOnceStaysInTheHand()
        {
            yield return Enters("{'op':'give','id':'ball','asset':'ball'}");
            Prop ball = _play.Follower.World.Props.All.Single(p => p.GroupId == "ball");
            Vector3 at = ball.transform.position;
            _rig.transform.position += new Vector3(at.x - _rig.RightHand.position.x, 0f, at.z - _rig.RightHand.position.z);
            _play.Wearing(true, true, true, true, true);
            yield return Frames(3);
            at = _rig.RightHand.position + Vector3.forward * 0.08f;
            Commit("c", "set", "i", (double)ball.Number, "at", HostedState.Numbers(at.x, at.y, at.z));
            yield return Frames(15);
            Physics.SyncTransforms();

            var acts = new List<HostedAct>();
            _play.Acts = (what, fields) =>
            {
                acts.Add(new HostedAct { Do = what, G = 1, Number = acts.Count + 1 });
                return acts.Last();
            };
            IEnumerator Grips(bool on)
            {
                InputSystem.QueueStateEvent(_keys, on ? new KeyboardState(Key.E) : new KeyboardState());
                yield return Frames(2);
            }
            void Answered(int act, string held)
            {
                Commit("c", "set", "i", (double)ball.Number, "held", held);
                acts[act].Rev = _rev;
                acts[act].Code = "done";
                _play.Follower.Came(acts[act]);
            }
            yield return Grips(true);
            Answered(0, "r");
            yield return Frames(2);
            Assert.AreSame(ball, _rig.RightGrabber.Held);

            // the finger slips, and grips again before the Mac has answered either
            yield return Grips(false);
            Assert.IsNull(_rig.RightGrabber.Held);
            yield return Grips(true);
            CollectionAssert.AreEqual(new[] { "grab", "release", "grab" }, acts.Select(each => each.Do));
            Answered(1, null);
            yield return Frames(2);
            Answered(2, "r");
            yield return Frames(3);
            Assert.AreSame(ball, _rig.RightGrabber.Held, "the Mac has it in the hand, and the headset shows an empty one that can never let go");
            yield return Grips(false);
            Assert.AreEqual("release", acts.Last().Do);
            Assert.AreEqual(4, acts.Count);
        }

        static string Stands(Rig rig) => new Vector3(rig.Head.position.x, rig.transform.position.y, rig.Head.position.z).ToString("F1") + " " + rig.transform.eulerAngles.y.ToString("F0");

        [UnityTest]
        public IEnumerator WhoComesBackWithAnAppThatWasClosedStandsWhereTheyStood()
        {
            void At(OwnWorld mac, float x, float z, float yaw)
            {
                Wearer wearer = Hosted.Wearing();
                (wearer.Rig, wearer.Yaw) = (new Vector3(x, 0f, z), yaw);
                mac.Authority.Posed(wearer, 1000);
            }
            const string ground = "{'op':'terrain','type':'flat','t':0.1}";
            yield return EntersAs(mac => At(mac, 5f, -8f, 90f), ground);
            Assert.AreEqual("(5.0, 0.0, -8.0) 90", Stands(_rig));

            // one who was there all the time stands where they do by now, whatever the last pose to arrive said
            _rig.transform.position = new Vector3(6f, 0f, -8f);
            yield return EntersAs(mac => At(mac, 5f, -8f, 90f), ground);
            Assert.AreEqual("(6.0, 0.0, -8.0) 90", Stands(_rig));

            // unless the Mac has put them elsewhere since
            Wearer before = _play.Wearing(true, true, true, true, true), after = default;
            yield return EntersAs(mac => { At(mac, 6f, -8f, 90f); mac.World.Play.MovePlayer(new Vector3(0f, 0f, 3f), 0f); }, ground);
            Assert.AreEqual("(0.0, 0.0, 3.0) 0", Stands(_rig));
            after = _play.Wearing(true, true, true, true, true);
            Assert.AreNotEqual(before.Jump, after.Jump, "and the poses say so");

            // another room is another matter
            _play.Follower.Gone();
            _play.Forget();
            yield return EntersAs(mac => At(mac, -4f, 1f, 180f), ground);
            Assert.AreEqual("(-4.0, 0.0, 1.0) 180", Stands(_rig));
        }

        [UnityTest]
        public IEnumerator TheHeadsetFollowsTheDrawnSeatWithItsOwnTrackingFrame()
        {
            yield return Enters("{'op':'terrain','type':'flat','t':0.1}", "{'op':'ride','asset':'golf_cart'}");
            yield return Frames(2);
            Assert.IsTrue(_play.Follower.Riding.HasValue);
            var ride = _play.Follower.Riding.Value;
            Vector3 before = _rig.transform.position;
            Assert.Less(Vector3.Distance(ride.Frame.TransformPoint(ride.Seat), before), 0.001f);
            Wearer sampled = _play.Wearing(true, true, true, true, true);
            Assert.AreEqual(ride.I, sampled.In);
            Assert.Less(Vector3.Distance(ride.Seat, sampled.Rig), 0.001f);

            Vector3 next = ride.Frame.position + Vector3.forward * 3f;
            Commit("c", "set", "i", (double)ride.I, "at", HostedState.Numbers(next.x, next.y, next.z));
            yield return PlayedService.Until(() =>
            {
                _play.Tick(Time.deltaTime, true);
                return Vector3.Distance(before, _rig.transform.position) > 2.9f;
            }, "the drawn seat did not move the rig");
            Wearer moved = _play.Wearing(true, true, true, true, true);
            Assert.AreEqual(sampled.Jump, moved.Jump);
            Assert.Less(Vector3.Distance(sampled.Head, moved.Head), 0.001f);
            Assert.Less(Vector3.Distance(sampled.Right.At, moved.Right.At), 0.001f);
        }

        [UnityTest]
        public IEnumerator WalkingMovesTheTrackedRigAndTheNextPoseUsesThatFrame()
        {
            yield return Enters("{'op':'sky','preset':'day','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}");
            yield return Frames(3);
            Wearer before = _play.Wearing(true, true, true, true, true);
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.W));
            yield return PlayedService.Until(() =>
            {
                _play.Tick(Time.deltaTime, true);
                return _rig.transform.position.z > before.Rig.z + 0.25f;
            }, "the local rig did not walk");
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            Wearer after = _play.Wearing(true, true, true, true, true);
            Assert.AreEqual(before.Jump, after.Jump);
            Assert.AreEqual(_rig.transform.position, after.Rig);
            Assert.AreEqual(_rig.Head.position, after.Rig + Quaternion.Euler(0f, after.Yaw, 0f) * after.Head);
        }

        [UnityTest]
        public IEnumerator TheyStandOnTheGroundOfTheMacsWorldAndWhereItPutsThem([Values(GroundEdit.Raise, GroundEdit.Dig)] GroundEdit edit)
        {
            yield return Enters("{'op':'terrain','type':'flat','t':0.1}");
            yield return Frames(3);
            World world = _play.Follower.World;
            Commit("c", "player", "at", new List<object> { 12.0, (double)world.SurfaceHeight(12f, -7f), -7.0 }, "yaw", 90.0);
            Vector3 head = _rig.Head.position;
            Assert.AreEqual(12f, head.x, 0.01f);
            Assert.AreEqual(-7f, head.z, 0.01f);
            Assert.AreEqual(90f, _rig.transform.eulerAngles.y, 0.1f);
            Assert.AreEqual(world.SurfaceHeight(12f, -7f), _rig.transform.position.y, 0.01f);

            yield return Frames(3);
            // Reach the edited surface using the local character controller on dry, level ground.
            float was = _rig.transform.position.y;
            Commit("c", "ground", "edits", new List<object> { new List<object> { (double)edit, 12.0, -7.0, 6.0, 2.0 } });
            yield return PlayedService.Until(() =>
            {
                _play.Tick(Time.deltaTime, true);
                Vector3 feet = _rig.transform.position, eye = _rig.Head.position;
                // The character controller stands on the coarser collision triangles in a cut.
                float ground = Mathf.Max(world.SurfaceHeight(eye.x, eye.z), world.Terrain.SolidHeightAt(eye.x, eye.z));
                return !world.Terrain.Settling && Mathf.Abs(feet.y - was) > 0.5f && Mathf.Abs(ground - feet.y) < 0.1f;
            }, "the wearer did not settle on the edited ground");

            _play.Follower.Gone();
            yield return Frames(2, false);
            Assert.IsTrue(world == null, "nothing of it is left");
            Assert.IsNull(_play.Follower.World);
            Assert.IsNull(_play.Hud);
        }
    }
}
