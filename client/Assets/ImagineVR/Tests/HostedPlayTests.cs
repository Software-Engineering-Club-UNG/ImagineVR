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
        IEnumerator Enters(params string[] lines)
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

        IEnumerator Reads(string what)
        {
            for (int i = 0; i < 600 && !Printed().Contains(what); i++) yield return Frames(1);
            StringAssert.Contains(what, Printed());
        }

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
            Assert.IsFalse(_rig.RightGrabber.enabled, "their hands take nothing of the Mac's");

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
        public IEnumerator TheyStandOnTheGroundOfTheMacsWorldAndWhereItPutsThem()
        {
            yield return Enters("{'op':'terrain','type':'hills','height':1,'t':0.1,'seed':3}");
            yield return Frames(3);
            World world = _play.Follower.World;
            Commit("c", "player", "at", new List<object> { 12.0, (double)world.SurfaceHeight(12f, -7f), -7.0 }, "yaw", 90.0);
            yield return Frames(3);
            Vector3 head = _rig.Head.position;
            Assert.AreEqual(12f, head.x, 0.01f);
            Assert.AreEqual(-7f, head.z, 0.01f);
            Assert.AreEqual(90f, _rig.transform.eulerAngles.y, 0.1f);
            Assert.AreEqual(world.SurfaceHeight(12f, -7f), _rig.transform.position.y, 0.01f);

            // the ground under them is raised
            float was = _rig.transform.position.y;
            Commit("c", "ground", "edits", new List<object> { new List<object> { 0.0, 12.0, -7.0, 6.0, 2.0 } });
            for (int i = 0; i < 300 && Mathf.Abs(_rig.transform.position.y - was) < 0.5f; i++) yield return Frames(1);
            Assert.Greater(Mathf.Abs(_rig.transform.position.y - was), 0.5f, "precondition: it is not where it was");
            Assert.AreEqual(world.SurfaceHeight(12f, -7f), _rig.transform.position.y, 0.05f);

            _play.Follower.Gone();
            yield return Frames(2, false);
            Assert.IsTrue(world == null, "nothing of it is left");
            Assert.IsNull(_play.Follower.World);
            Assert.IsNull(_play.Hud);
        }
    }
}
