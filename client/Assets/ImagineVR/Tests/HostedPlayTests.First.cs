using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The first build in the Mac's world (#165): each step goes on when it has really happened.</summary>
    public sealed partial class HostedPlayTests
    {
        static string FirstNote => Path.Combine(ImagineApp.Data, "first-build.json");
        List<Queue<HostedCommit>> _wishes;
        int _asked;
        string[] _place = new string[0];        // what stands there before the first wish

        [SetUp]
        public void KnowsNothing() { File.Delete(FirstNote); _place = new string[0]; }

        [TearDown]
        public void KnowsNothingAgain() { File.Delete(FirstNote); }

        /// <summary>A place with nothing in it but `_place`, and what the Mac will tell of each of these wishes when its time comes.</summary>
        IEnumerator EntersNothing(params string[][] wishes)
        {
            HostedSnapshot all;
            _wishes = new List<Queue<HostedCommit>>();
            using (var mac = new OwnWorld())
            {
                foreach (string line in _place)
                {
                    mac.Play(line);
                    yield return PlayedService.Until(() => { mac.World.Shows(); return mac.Authority.Stands && !mac.World.Terrain.Settling; }, "all of the place is there");
                }
                all = new HostedSnapshot { Id = "0", G = 1, Rev = _rev = mac.Authority.Revision, Tick = mac.Authority.Tick, Lines = mac.Authority.Snapshot() };
                foreach (string[] wish in wishes)
                {
                    int since = mac.Commits.Count;
                    foreach (string line in wish)
                    {
                        mac.Play(line);
                        yield return PlayedService.Until(() => { mac.World.Shows(); return mac.Authority.Stands && !mac.World.Terrain.Settling; }, "all of it is there");
                    }
                    _wishes.Add(new Queue<HostedCommit>(mac.Commits.Skip(since).Select(MiniJson.ParseObject).Select(said => new HostedCommit
                    {
                        G = 1, Rev = (long)said.Number("rev"), Tick = (long)said.Number("tick"),
                        Acts = new List<object>(), Events = new List<object>(), Changes = (List<object>)said.Get("changes")
                    })));
                }
            }
            bool? stands = null;
            _play.Follower.Whole(all, good => stands = good);
            for (int i = 0; stands == null && i < 2000; i++) yield return Frames(1, false);
            Assert.AreEqual(true, stands);
            _asked = 0;
            _play.Types = (text, to) => "a" + ++_asked;
        }

        /// <summary>They ask for something, and that comes of it. Null: nothing but its end.</summary>
        IEnumerator Asks(string state = "done", string code = null)
        {
            _play.Type("something");
            string request = "a" + _asked;
            yield return Frames(2);
            if (state == "done" && _wishes.Count > 0)
            {
                Comes();
            }
            _play.Hears(Is(request, state, code, false));
            yield return Frames(3);
        }

        /// <summary>All that the Mac tells of the next wish.</summary>
        void Comes()
        {
            foreach (HostedCommit each in _wishes[0]) { _rev = Math.Max(_rev, each.Rev); _play.Follower.Commit(each); }
            _wishes.RemoveAt(0);
        }

        IEnumerator Shows(FirstBuild.Step step, string what)
        {
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return _play.First.Now == step; }, "it is not at " + step + " but at " + _play.First.Now);
            yield return Reads(what);
        }

        List<Callout> Labels => Object.FindObjectsByType<Callout>(FindObjectsSortMode.None).ToList();

        IEnumerator InHand(Prop thing, float seconds)
        {
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.E));
            yield return Frames(3);
            Commit("c", "set", "i", (double)thing.Number, "held", "r");
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return _rig.RightGrabber.Held == thing; }, "it is in the hand");
            yield return Waits(seconds);
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            yield return Frames(3);
            Commit("c", "set", "i", (double)thing.Number, "held", null);
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return _rig.RightGrabber.Held == null; }, "it is out of the hand");
        }

        const string Ball = "{'op':'spawn','id':'red_ball','asset':'ball','at':[0.3,0,1.2],'physics':true}";

        [UnityTest]
        public IEnumerator ANewcomerIsLedThroughAFirstBuildAsItReallyHappens()
        {
            yield return EntersNothing(
                new[] { "{'op':'sky','preset':'clear_noon','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.1}" },
                new[] { Ball },
                new[] { "{'op':'spawn','id':'tree','asset':'pine_tree','at':[-2,0,5]}" },
                new[] { "{'op':'modify','id':'red_ball','tint':'#2050FF'}" });
            Wears();
            _play.Types = (text, to) => "a" + ++_asked;
            Assert.IsFalse(FirstBuild.Known);
            yield return Frames(5);
            Assert.IsFalse(_play.First.On, "they have only just come");
            yield return Shows(FirstBuild.Step.Say, "1 of 3 Say something small Hold A, say \"a red ball\", and let go. This goes to the AI set up on your Mac, which may cost something. B skips this.");
            Assert.AreEqual("try \"a red ball\"", _play.Voice.HintText());
            Assert.AreEqual("hold <b>A</b> and say <b>a red ball</b>", Labels.Single().Said);
            yield return Waits(0.5f);
            Photo("1-say", "first");

            // it goes wrong, and they are where they were
            yield return Asks("failed", "not_heard");
            yield return Shows(FirstBuild.Step.Say, "Whether it hears you: X, Help & voice, Try the microphone.");
            yield return Asks("failed", "no_key");
            yield return Shows(FirstBuild.Step.Say, "the local workshop is there, and free: X, Start over, Try local workshop.");
            yield return Asks("failed", "broke_off");
            yield return Shows(FirstBuild.Step.Say, "Nothing is lost. Hold A, say \"a red ball\", and let go.");

            // what they ask for can't be picked up
            yield return Asks();
            yield return Shows(FirstBuild.Step.Say, "There is nothing in that to pick up. Ask for something small as well: \"a red ball\".");
            yield return Asks();
            yield return Shows(FirstBuild.Step.Take, "2 of 3 Pick it up Reach for it, or point at it, and hold the grip. Touching is not enough. It drops when you let go. What can be used, the trigger uses. B skips this.");
            Prop ball = _play.Follower.World.Props.All.Single(p => p.GroupId == "red_ball");
            yield return Waits(0.5f);
            Assert.AreEqual("hold the <b>grip</b> to take it", Labels.Single().Said);
            Assert.Less(Vector3.Distance(Labels.Single().transform.position, ball.transform.position), 0.6f);
            Photo("2-take", "first");

            // a hand that lets go too soon
            yield return InHand(ball, 0.1f);
            yield return Shows(FirstBuild.Step.Take, "Keep holding: it drops when you let go.");
            yield return InHand(ball, 1f);
            yield return Shows(FirstBuild.Step.Change, "3 of 3 Change it Hold A, say \"make it blue\", and let go. B skips this.");
            Assert.AreEqual("try \"make it blue\"", _play.Voice.HintText());
            yield return Waits(0.5f);
            Assert.AreEqual("hold <b>A</b> and say <b>make it blue</b>", Labels.Single().Said);
            Photo("3-change", "first");

            // another thing is no change of one
            yield return Asks();
            yield return Shows(FirstBuild.Step.Change, "Nothing was changed by that. Name the thing and say what should be different:");
            (int before, int did) = (_asked, _acts.Count);
            yield return Asks();
            yield return Shows(FirstBuild.Step.Off, "That is how everything here is made: say it, take it, change it.");
            yield return Reads("To see it again: X, then Help & voice.");
            yield return Waits(0.6f);
            Photo("4-done", "first");
            Assert.IsEmpty(Labels, "and nothing of it is left");
            Assert.AreEqual((before + 1, did), (_asked, _acts.Count), "it asks for nothing by itself");
            StringAssert.DoesNotContain("make it blue", _play.Voice.HintText());
            Assert.IsTrue(FirstBuild.Known);
        }

        [UnityTest]
        public IEnumerator TheFirstBuildCanBeLeftAndSeenAgainAndIsInNobodysWay()
        {
            yield return EntersNothing(new[] { "{'op':'sky','preset':'clear_noon','t':0.1}", Ball }, new[] { "{'op':'modify','id':'red_ball','tint':'#2050FF'}" });
            Wears();
            _play.Types = (text, to) => "a" + ++_asked;
            yield return Shows(FirstBuild.Step.Say, "1 of 3");

            // B is for what else it is for first
            Heard("a red ball");
            yield return Waits(0.6f);
            yield return Press(Key.B);
            Assert.AreEqual((1, true), (_did.Count, _play.First.On));
            yield return Press(Key.B);
            Assert.IsFalse(_play.First.On);
            yield return Reads("Skipped. To see it again: X, then Help & voice.");
            yield return Waits(0.5f);
            Assert.IsEmpty(Labels);
            Assert.IsTrue(FirstBuild.Known);
            long rev = _play.Follower.World.Objects.Count;

            // again, and what is there already is not what they make now
            yield return Asks();
            Assert.IsFalse(_play.First.On);
            _play.ShowFirstRequestGuide();
            yield return Shows(FirstBuild.Step.Say, "1 of 3");
            yield return Waits(2.5f);
            Assert.AreEqual(FirstBuild.Step.Say, _play.First.Now);
            _play.Forget();
            Assert.IsFalse(_play.First.On, "they are somewhere else");

            // who knows it is not told again by itself
            yield return Waits(2f);
            Assert.IsFalse(_play.First.On);
            Assert.AreEqual(0, _acts.Count);
        }

        [UnityTest]
        public IEnumerator WhatIsDoneInAnotherOrderIsDoneAllTheSame([Values(false, true)] bool gone)
        {
            yield return EntersNothing(new[] { "{'op':'sky','preset':'clear_noon','t':0.1}", Ball }, gone ? new[] { "{'op':'remove','id':'red_ball'}" } : new[] { "{'op':'modify','id':'red_ball','tint':'#2050FF'}" });
            Wears();
            _play.Types = (text, to) => "a" + ++_asked;
            yield return Shows(FirstBuild.Step.Say, "1 of 3");
            yield return Asks();
            yield return Shows(FirstBuild.Step.Take, "2 of 3");
            yield return Asks();
            if (gone)
            {
                yield return Shows(FirstBuild.Step.Say, "1 of 3");
                yield break;
            }
            Assert.AreEqual(FirstBuild.Step.Take, _play.First.Now);
            yield return InHand(_play.Follower.World.Props.All.Single(p => p.GroupId == "red_ball"), 1f);
            yield return Shows(FirstBuild.Step.Off, "That is how everything here is made");
        }

        [UnityTest]
        public IEnumerator WhoPractisesOrComesToAPlaceOfTheirsIsNotLed()
        {
            yield return EntersNothing();
            Wears();
            yield return Frames(3);
            _play.Workshop = true;
            yield return Waits(2f);
            Assert.IsFalse(_play.First.On, "the workshop has its own signs");
            _play.Workshop = false;
            _play.ShowFirstRequestGuide();
            Assert.IsTrue(_play.First.On);
            _play.Workshop = true;
            yield return Frames(2);
            Assert.IsFalse(_play.First.On);
            Assert.IsFalse(FirstBuild.Known, "they have neither done it nor said no");

            _play.Workshop = false;
            _play.Forget();
            yield return Enters(Place, Ground, Ball);
            yield return Waits(2f);
            Assert.IsFalse(_play.First.On, "it is theirs already");
        }
    }
}
