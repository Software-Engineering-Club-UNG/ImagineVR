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
    /// <summary>What who plays alone has to make things easy, and who plays in the Mac's world has as well.</summary>
    public sealed partial class HostedPlayTests
    {
        /// <summary>A rig that writes down what is felt in its hands.</summary>
        public sealed class FeltRig : Rig
        {
            public readonly List<(bool Right, float Strength)> Felt = new List<(bool, float)>();
            public override void Haptic(bool right, float amplitude, float seconds) { Felt.Add((right, amplitude)); }
        }

        FeltRig Feels()
        {
            Object.DestroyImmediate(_play.gameObject);
            Object.DestroyImmediate(_rig.gameObject);
            var rig = new GameObject("Rig").AddComponent<FeltRig>();
            rig.Build();
            _rig = rig;
            _play = HostedPlay.Of(null, _rig);
            return rig;
        }

        static bool Plays(string name) => Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None).Any(each => each.isPlaying && each.clip == Sfx.Get(name));
        static bool Says(string what) => Object.FindObjectsByType<Callout>(FindObjectsSortMode.None).Any(each => Plain(each.Said).Contains(what));

        void Arrives(object[] change, object[] once = null) => _play.Follower.Commit(new HostedCommit
        {
            G = _g, Rev = ++_rev, Tick = 10 * _rev, Acts = new List<object>(),
            Events = once != null ? new List<object> { Hosted.Said(once) } : new List<object>(),
            Changes = change != null ? new List<object> { Hosted.Said(change) } : new List<object>()
        });

        object[] Puts(string request, params object[] statement) => new object[] { "c", "put", "s", Hosted.Said(statement), "by", new List<object> { request, 1 } };

        IEnumerator Until(System.Func<bool> done, string why) => PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return done(); }, why);

        [UnityTest]
        public IEnumerator WhatIsBuiltForThemIsHeardFeltAndCountedAndTheTerminalGetsOutOfTheWay()
        {
            FeltRig rig = Feels();
            foreach (AudioSource left in Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None)) left.Stop();      // (of the test before)
            _place = new[] { "{'op':'sky','preset':'day','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'post','asset':'street_lamp','at':[3,0,6]}" };
            yield return EntersNothing(new[] { "{'op':'spawn','id':'tree','asset':'oak_tree','at':[0,0,6]}", "{'op':'remove','id':'post'}" });
            _play.Types = (_, _) => First;
            yield return Frames(3);
            Assert.IsEmpty(rig.Felt, "a world that is put up whole is put up in silence");
            Assert.IsFalse(Plays("blip"));
            StringAssert.StartsWith("try \"", _play.Voice.HintText(), "there is an idea of what to ask for");

            _play.Type("an oak where the lamp is");
            Comes();
            yield return Until(() => _play.Follower.World.Objects.Get("tree") != null, "it was not built");
            Assert.IsTrue(Plays("blip"));
            CollectionAssert.Contains(rig.Felt, (true, 0.15f));
            _play.Hears(Is(First, "done"));
            Assert.IsTrue(Plays("done"));
            yield return Until(() => _play.Terminal.Collapsed, "the terminal stayed open");

            _play.Terminal.SetCollapsed(false);
            yield return Press(Key.I);
            yield return Reads("the last build:");
            yield return Reads("built oak tree");
            yield return Reads("removed street lamp");

            for (int i = 0; i < 60; i++) _play.Terminal.Note("line " + i);
            yield return Press(Key.PageUp);
            Assert.IsTrue(_play.Terminal.Reading, "they read back");
            _play.Terminal.Latest();

            rig.Felt.Clear();
            Arrives(null, new object[] { "act", "note", "text", "no room for the tree" });
            yield return Reads("no room for the tree");
            Assert.IsEmpty(rig.Felt);
            Arrives(null, new object[] { "act", "note", "text", "3 down", "news", true });
            yield return Reads("3 down");
            CollectionAssert.AreEquivalent(new[] { (true, 0.7f), (false, 0.7f) }, rig.Felt);

            // what is wrong stays before them
            _play.Terminal.SetCollapsed(false);
            _play.Type("a whale");
            _play.Hears(Is(First, "failed", "broke"));
            for (float until = Time.time + 5f; Time.time < until;) yield return Frames(1);
            Assert.IsFalse(_play.Terminal.Collapsed);
        }

        [UnityTest]
        public IEnumerator TheHandsAreToldWhatToDoAndWhatTheyHoldDoes()
        {
            yield return Enters("{'op':'sky','preset':'day','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'post','asset':'street_lamp','at':[3,0,6]}");
            ImagineApp.Quiet = false;
            _play.Wearing(true, true, true, true, true);
            yield return Until(() => Says("say what you imagine") || Says("and speak"), "not told how to talk");

            Arrives(Puts(First, "op", "give", "id", "gun", "asset", "blaster"));
            yield return Until(() => Says("to take it"), "not told how to take it");
            Prop gun = _play.Follower.World.Props.All.Single(p => p.GroupId == "gun");
            Vector3 at = _rig.RightHand.position + Vector3.forward * 0.08f;
            Commit("c", "set", "i", (double)gun.Number, "at", HostedState.Numbers(at.x, at.y, at.z));
            yield return Frames(15);
            Physics.SyncTransforms();
            _play.Acts = (_, _) => new HostedAct { Do = "grab", G = 1, Number = 1 };
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.E));
            yield return Frames(3);
            Assert.AreSame(gun, _rig.RightGrabber.Held);
            Assert.IsTrue(Says("release to drop or throw"), "not told what to do with it");
            HeldHelp help = _play.GetComponent<HeldHelp>();
            Assert.IsNull(help.Shown(true));
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.E, Key.H));
            yield return Frames(3);
            Assert.IsNotNull(help.Shown(true));
            yield return Frames(3, false);
            Assert.IsNull(help.Shown(true), "nothing of it in the menu");
        }

        [UnityTest]
        public IEnumerator ARideSaysHowToDriveItAndShowsItsDashboard()
        {
            ImagineApp.Quiet = false;
            yield return Enters("{'op':'sky','preset':'day','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'post','asset':'street_lamp','at':[9,0,9]}",
                "{'op':'ride','asset':'sports_car'}");
            yield return Until(() => Says("to get off"), "not told how to drive");
            Assert.IsTrue(Says("to go"), "it is a car");
            int number = _play.Follower.Riding.Value.I;
            Commit("c", "ride", "i", (double)number, "seat", HostedState.Numbers(0, 0, 0), "drive", "car", "gauge", "12 km/h   1");
            yield return Until(() => _play.Follower.World.Play.Gauge == "12 km/h   1", "no dashboard");
            Commit("c", "ride", "i", null, "seat", null);
            yield return Until(() => _play.Follower.World.Play.Gauge == "", "the dashboard stayed");
        }
    }
}
