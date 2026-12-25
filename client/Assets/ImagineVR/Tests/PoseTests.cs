using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Where the wearer of the headset is, as the headset says it and as the Mac's world has it: docs/hosted-play.md, "The one frame" (#281).</summary>
    public sealed class PoseTests
    {
        const float Frame = 1f / 72f;
        OwnWorld _mac;
        Wearer _wearer;
        long _t;

        Proxy Wearer => _mac.Authority.Wearer;
        World World => _mac.World;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _mac = new OwnWorld { HasLease = true };
            _wearer = Hosted.Wearing();
            _wearer.Left = _wearer.Right;
            _wearer.Left.At.x = -0.25f;
            _t = 1000;
        }

        [TearDown]
        public void TearDown()
        {
            _mac.Dispose();
            Time.captureDeltaTime = 0f;
            Time.timeScale = 1f;
        }

        void Says(int ms = 33) { _t += ms; _mac.Authority.Posed(_wearer, _t); }

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        IEnumerator Lines(params string[] lines)
        {
            foreach (string line in lines)
            {
                yield return PlayedService.Until(() => _mac.Authority.Stands && !World.Terrain.Settling, "the ground is there");
                _mac.Play(line);
            }
            yield return PlayedService.Until(() => _mac.Authority.Stands && !World.Terrain.Settling, "all of it is there");
        }

        [UnityTest]
        public IEnumerator AHandGoesFromOnePoseToTheNextAndLeapsWhereTheyDoNotGoOn()
        {
            Says();
            Assert.AreEqual(new Vector3(0.25f, 1.1f, 0.3f), Wearer.RightHand.position);
            // two metres a second, said 30 times in it: in each frame it has moved, and never as far as from one pose to the next
            Vector3 was = Wearer.RightHand.position;
            float most = 0f, least = 9f;
            int frames = 0;
            for (int pose = 0; pose < 20; pose++)
            {
                _wearer.Right.At += Vector3.forward * (2f * 0.036f);
                Says(36);
                for (int i = 0; i < (pose % 5 < 3 ? 3 : 2); i++, frames++)
                {
                    yield return null;
                    float step = (Wearer.RightHand.position - was).magnitude;
                    was = Wearer.RightHand.position;
                    if (pose == 0) continue;
                    (most, least) = (Mathf.Max(most, step), Mathf.Min(least, step));
                }
            }
            Assert.Less(most, 2f * Frame * 1.8f);
            Assert.Greater(least, 0f);
            Assert.AreEqual(20 * 0.072f, was.z - 0.3f, 0.05f);

            // a turn on the spot is no way that the hand went
            _wearer.Yaw = 45f;
            _wearer.Jump++;
            Says();
            Vector3 there = Quaternion.Euler(0f, 45f, 0f) * _wearer.Right.At;
            Assert.Less((Wearer.RightHand.position - there).magnitude, 0.001f, "at once");
            yield return null;
            Assert.Less((Wearer.RightHand.position - there).magnitude, 0.001f);
            yield return null;
            Assert.AreEqual(Vector3.zero, Wearer.RightGrabber.Velocity);
            Assert.AreEqual(Vector3.zero, Wearer.RightGrabber.Swing);
        }

        [UnityTest]
        public IEnumerator SomebodyIsHereOnlyWhileTheirHeadsetKnowsWhereTheirHeadIs()
        {
            yield return Lines("{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'come','value':0}", "{'op':'zone','id':'middle','at':[0,0,0],'size':[2,4,2]}",
                "{'op':'when','id':'comes','event':'enter','target':'player','zone':'middle','do':[{'act':'add','var':'come'}]}");
            yield return Frames(20);
            Assert.IsFalse(World.Player.Here, "nobody has come");
            Assert.AreEqual(0.0, World.Play.Number("come"), "and nobody is not somebody in the middle");

            _wearer.Rig = new Vector3(0f, 0f, -5f);
            Says();
            yield return Frames(5);
            Assert.IsTrue(World.Player.Here);
            // the head is lost: they are nowhere, and not in the middle either
            _wearer.Tracked = false;
            (_wearer.Rig, _wearer.Head) = (Vector3.zero, Vector3.zero);
            for (int i = 0; i < 10; i++) { Says(); yield return Frames(2); }
            Assert.IsFalse(World.Player.Here);
            Assert.AreEqual(0.0, World.Play.Number("come"));
            // and one who is tracked there is there
            (_wearer.Tracked, _wearer.Head) = (true, new Vector3(0f, 1.6f, 0f));
            _wearer.Jump++;
            for (int i = 0; i < 10; i++) { Says(); yield return Frames(2); }
            Assert.IsTrue(World.Player.Here);
            Assert.AreEqual(1.0, World.Play.Number("come"));
            // nothing is heard of them for a second
            // Two frames already passed since the last sample. Leave room on each side of the cutoff.
            yield return Frames(67);
            Assert.IsTrue(World.Player.Here);
            yield return Frames(10);
            Assert.IsFalse(World.Player.Here);
            Says();
            yield return Frames(8);
            Assert.IsTrue(World.Player.Here);
            Assert.AreEqual(1.0, World.Play.Number("come"), "coming back is no arrival");
        }

        [UnityTest]
        public IEnumerator WhereTheWorldHasPutThemNoOlderPoseTakesThemBack()
        {
            yield return Lines("{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'gone','value':0}", "{'op':'zone','id':'gate','at':[0,0,0],'size':[2,4,2]}",
                "{'op':'when','id':'through','event':'enter','target':'player','zone':'gate','do':[{'act':'add','var':'gone'},{'act':'teleport','to':[0,0,20],'face':90}]}");
            _wearer.Rig = new Vector3(0f, 0f, -3f);
            _wearer.Jump++;
            Says();
            yield return Frames(5);
            _wearer.Rig = Vector3.zero;
            _wearer.Jump++;
            int puts = _mac.Changes("player").Count;
            for (int i = 0; i < 12 && _mac.Changes("player").Count == puts; i++) { Says(); yield return Frames(2); }
            Dictionary<string, object> put = _mac.Changes("player").Last();
            Assert.AreEqual(20.0, Statement.Wrap(put).Vec("at", Vector3.zero).z, 0.001);
            Assert.Less((Wearer.Feet - new Vector3(0f, 0f, 20f)).magnitude, 0.01f, "at once");
            // what was on its way still says the gate, and so does a turn on the spot that they made there meanwhile
            for (int i = 0; i < 6; i++) { if (i == 3) _wearer.Jump++; Says(); yield return Frames(2); }
            Assert.Less((Wearer.Feet - new Vector3(0f, 0f, 20f)).magnitude, 0.01f);
            Assert.IsTrue(World.Player.Here);
            Assert.AreEqual(1.0, World.Play.Number("gone"), "they went through it once");
            // the headset has heard of it
            (_wearer.Rig, _wearer.Yaw) = (new Vector3(0.3f, 0f, 20f), 90f);
            _wearer.Jump++;
            Says();
            Assert.Less((Wearer.Feet - new Vector3(0.3f, 0f, 20f)).magnitude, 0.01f);
            Assert.IsFalse(Wearer.Put);
            _wearer.Rig.x = 0.5f;
            Says();
            yield return Frames(6);
            Assert.Less((Wearer.Feet - new Vector3(0.5f, 0f, 20f)).magnitude, 0.01f, "and they walk on from there");
        }

        [UnityTest]
        public IEnumerator WhatIsGivenIsBeforeThemWhereverAnybodyElseLooks()
        {
            // somebody at this Mac flies about with the mouse and the keys, and has a camera of their own
            var focus = InputSystem.settings.editorInputBehaviorInPlayMode;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            var background = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            Keyboard keys = InputSystem.AddDevice<Keyboard>();
            Mouse mouse = InputSystem.AddDevice<Mouse>();
            var looks = new GameObject("Somebody else's camera") { tag = "MainCamera" };
            looks.AddComponent<Camera>();
            looks.transform.position = new Vector3(-40f, 12f, -40f);
            try
            {
                yield return Lines("{'op':'sky','preset':'day','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}");
                (_wearer.Rig, _wearer.Yaw) = (new Vector3(10f, 0f, 5f), 90f);
                _wearer.Jump++;
                Says();
                yield return Frames(3);
                InputSystem.QueueStateEvent(keys, new KeyboardState(Key.E, Key.Q, Key.W, Key.F, Key.Space, Key.U, Key.R));
                InputSystem.QueueStateEvent(mouse, new MouseState { delta = new Vector2(200f, 40f) }.WithButton(MouseButton.Left).WithButton(MouseButton.Right));
                yield return null;
                Assert.IsTrue(keys.wKey.isPressed && mouse.leftButton.isPressed, "the desktop input was delivered");
                Vector3 hand = Wearer.RightHand.position;
                for (int i = 0; i < 15; i++) { Says(); yield return Frames(2); }
                Assert.Less((Wearer.RightHand.position - hand).magnitude, 0.001f);
                Assert.Less((Wearer.Feet - new Vector3(10f, 0f, 5f)).magnitude, 0.001f);
                Assert.AreEqual(0f, Wearer.Grip(true) + Wearer.Grip(false) + Wearer.Trigger(true) + Wearer.MoveStick.magnitude);
                _mac.Play("{'op':'give','asset':'ball'}");
                yield return null;
                Prop ball = World.Props.All.Single(p => p.Given);
                Vector3 to = ball.transform.position - new Vector3(10f, 1.6f, 5f);
                Assert.Less(to.magnitude, 1.2f, "it is with them");
                Assert.Greater(Vector3.Dot(new Vector3(to.x, 0f, to.z).normalized, Vector3.right), 0.7f, "and before them");
            }
            finally
            {
                InputSystem.RemoveDevice(keys);
                InputSystem.RemoveDevice(mouse);
                InputSystem.settings.editorInputBehaviorInPlayMode = focus;
                InputSystem.settings.backgroundBehavior = background;
                Object.DestroyImmediate(looks);
            }
        }

        // ------------------------------------------------------------------ on the headset

        [Test]
        public void TheHeadsetCountsAJumpWhereverAPoseDoesNotGoOnFromTheOneBefore()
        {
            var rig = new GameObject("Rig").AddComponent<Rig>();
            try
            {
                rig.Build();
                var worn = new Worn();
                Wearer Now(bool head = true, float dt = Frame) => worn.Of(rig, true, true, head, true, true, dt);
                bool Jumps(Action does, float dt = Frame) { ushort was = Now().Jump; does(); ushort now = Now(true, dt).Jump; Assert.LessOrEqual((ushort)(now - was), 1); return now != was; }
                Transform t = rig.transform;
                Now();
                Assert.IsFalse(Jumps(() => { }));
                Assert.IsFalse(Jumps(() => t.position += Vector3.forward * 0.1f), "a step");
                Assert.IsFalse(Jumps(() => t.position += Vector3.forward * 1.5f, 0.3f), "as far as they walk in a frame that took long");
                Assert.IsTrue(Jumps(() => t.RotateAround(rig.Head.position, Vector3.up, 45f)), "a snap turn");
                Assert.IsTrue(Jumps(() => t.position += Vector3.right * 5f), "put elsewhere");
                Assert.IsTrue(Jumps(() => rig.Head.localPosition += Vector3.right * 0.8f), "recentred");
                Assert.IsTrue(Jumps(() => rig.Head.localRotation = Quaternion.Euler(0f, 90f, 0f)), "and that way");
                Assert.IsFalse(Jumps(() => rig.Head.localRotation *= Quaternion.Euler(0f, 9f, 0f)), "they turn their head fast");
                ushort before = Now().Jump;
                Now(false);
                Assert.AreNotEqual(before, Now().Jump, "it was lost, and is found again");
                Assert.IsTrue(Jumps(worn.Leaps), "a short way, but not their own");
                // where they are is measured in the rig, wherever that is and whichever way it is turned
                t.SetPositionAndRotation(new Vector3(3f, 0.5f, -2f), Quaternion.Euler(0f, 30f, 0f));
                Wearer is_ = Now();
                Assert.Less((is_.Rig + Quaternion.Euler(0f, is_.Yaw, 0f) * is_.Head - rig.Head.position).magnitude, 0.001f);
                Assert.Less((is_.Rig + Quaternion.Euler(0f, is_.Yaw, 0f) * is_.Right.At - rig.RightHand.position).magnitude, 0.001f);
                Assert.Less(Quaternion.Angle(Quaternion.Euler(0f, is_.Yaw, 0f) * is_.Right.Turn, rig.RightHand.rotation), 0.1f);
            }
            finally { Object.DestroyImmediate(rig.gameObject); }
        }
    }
}
