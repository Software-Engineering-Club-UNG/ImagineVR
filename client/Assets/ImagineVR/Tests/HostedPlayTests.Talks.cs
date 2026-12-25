using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The characters of the Mac's world and whoever wears the headset: who hears them, by the rule of who plays alone (AddressedTests).</summary>
    public sealed partial class HostedPlayTests
    {
        const string Ann = "{'op':'spawn','id':'ann','asset':'knight','name':'Ann','behavior':'still','at':[0,0,4.6]}";

        [UnityTest]
        public IEnumerator WhoIsBeforeThemHearsThemAndNobodyBehindThemOrAClosedDoor()
        {
            var sent = new List<string>();
            _play.Types = (text, to) => { sent.Add("types to " + (to ?? "the builder")); return First; };
            _play.Speaks = (wav, to) => { sent.Add("says to " + (to ?? "the builder")); return Second; };
            HostedState.Thing ann = default;
            yield return EntersAs(mac =>
            {
                var all = new List<HostedState.Thing>();
                HostedState.Things(mac.World, all);
                ann = all.Single(each => each.Of == "ann");
            }, Place, AddressedTests.Rooms, Ann);
            yield return Frames(3);
            string Goes(bool typed = false)
            {
                if (typed) _play.Type("hello"); else _play.Say(new byte[44]);
                return sent.Last();
            }
            void Looks(float yaw) => _rig.DesktopLookAt(yaw, 0f);

            Looks(0f);
            Assert.AreEqual("says to the builder", Goes(), "through a closed door");
            Commit("c", "door", "id", "way", "open", true);
            yield return Waits(1f);
            yield return Printing();
            StringAssert.DoesNotContain("to ann", Printed());
            Assert.AreEqual("says to ann", Goes());
            yield return Reads("to ann");
            Assert.AreEqual("types to ann", Goes(true), "what they type goes the same way");
            Looks(-14f);
            Assert.AreEqual("says to ann", Goes(), "not only straight ahead");
            Looks(180f);
            Assert.AreEqual("says to the builder", Goes(), "behind them");
            Assert.AreEqual("types to the builder", Goes(true));
            Looks(0f);

            // someone of another world, as there is while the next one is being built
            var other = new GameObject("Another world").AddComponent<World>();
            try
            {
                other.Init(null, null);
                Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"id\":\"bob\",\"asset\":\"knight\",\"name\":\"Bob\",\"behavior\":\"still\",\"at\":[0,0,1.5]}", out Statement bob));
                other.Apply(bob);
                Assert.IsTrue(Creature.All.Any(c => c != null && c.GroupId == "bob" && c.Talks), "precondition");
                Assert.AreEqual("says to ann", Goes());
            }
            finally { Object.DestroyImmediate(other.gameObject); }
            _play.Follower.World.Shows();

            // one for which the headset has to make somebody without a line that says so
            Commit("c", "gone", "list", new List<object> { (double)ann.I });
            yield return Frames(3);
            Assert.AreEqual("says to the builder", Goes(), "nobody is there");
            Commit("c", "made", "list", new List<object> { ann.Row() });
            yield return Frames(3);
            Assert.AreEqual("says to ann", Goes(), "she has a name still");
        }

        /// <summary>Nobody asked for it, so nobody is told to say it again, and what they have folded away stays so.</summary>
        [UnityTest]
        public IEnumerator TheStoryGoesOnByItselfAndMakesLittleOfItWhenItDoesNot()
        {
            int stopped = 0;
            _play.Stops = () => stopped++;
            yield return Enters(Place, Guide);
            yield return Frames(3);
            _play.Terminal.SetCollapsed(true);
            _play.Hears(new WishNotice { Request = First, State = "asking", World = true });
            yield return Frames(2);
            StringAssert.Contains("The story goes on", Status());
            yield return Press(Key.Escape);
            Assert.AreEqual(1, stopped);
            _play.Hears(new WishNotice { Request = First, State = "failed", Code = "broke_off", Message = "It broke off. Say it again.", MayHaveCost = true, World = true });
            Assert.IsTrue(_play.Terminal.Collapsed);
            Assert.AreEqual(TerminalState.Ready, _play.Terminal.State);
            _play.Terminal.SetCollapsed(false);
            yield return Reads("The story pauses here.");
            StringAssert.DoesNotContain("again", Printed());
            StringAssert.DoesNotContain("cost", Printed());
        }

        [UnityTest]
        public IEnumerator WhatWasHeardForACharacterIsToldToThemAndNotBuilt()
        {
            yield return Enters(Place, Ground, Ann);
            Wears();
            Heard("have you seen my dog");
            _draft.To = "ann";
            yield return Waits(0.6f);
            Assert.AreEqual("Tell ann", OnCard("Name"));
            Photo("5-for-ann", "heard");
            Points("Never mind");
            yield return Frames(2);
            yield return Pull();
            yield return Reads("Not said.");

            Heard("have you seen my dog");
            _draft.To = "the_old_shopkeeper_by_the_harbour";
            yield return Frames(2);
            Assert.AreEqual("Tell them", OnCard("Name"), "a name that has no room there");
            _draft = null;
            yield return Frames(2);
            Heard("a dog");
            yield return Frames(2);
            Assert.AreEqual("Build it", OnCard("Name"));
        }
    }
}
