using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>The headset's side of a room, second by second, with a Mac that has no network: docs/hosted-play.md, "Messages", "Commits" and "Actions" (#274, #278).</summary>
    public sealed class HostedSeatTests
    {
        static readonly Dictionary<string, object> Rooms = Hosted.Shared("hosted-room");

        [TestCase(72)]
        [TestCase(120)]
        public void PoseTrafficStaysNearThirtySamplesPerSecond(int framesPerSecond)
        {
            var mac = PlainMac.Playing();
            double start = mac.Now;
            int poses = 0, bytes = 0;
            mac.Posed = frame => { poses++; bytes += frame.Length; };
            for (int frame = 0; frame < 2 * framesPerSecond; frame++)
            {
                mac.Now = start + (double)frame / framesPerSecond;
                mac.Seat.Is(mac.Wearer, mac.Now);
                mac.Reads();
            }
            Assert.That(poses, Is.InRange(58, 61));
            Assert.AreEqual(poses * 128, bytes);
            TestContext.WriteLine($"{framesPerSecond} frames/s: {poses / 2.0} poses/s, {bytes / 2.0} payload bytes/s");
        }

        [Test]
        public void ABeatGoesOutEachSecondAndAtOnceWhenTheHeadsetIsTakenOff()
        {
            var mac = new PlainMac();
            mac.LetsIn();
            mac.Goes(10.0);
            Assert.AreEqual(11, mac.Beats, 1);
            Assert.IsTrue((bool)mac.Beat.Get("ready"));
            Assert.That(mac.Poses, Is.InRange(90, 110), "a pose with each tenth of a second, as that is how often this looks");
            int before = mac.Beats;
            mac.Wearer.Ready = false;
            mac.Goes(0.0);
            Assert.AreEqual(before + 1, mac.Beats);
            Assert.IsFalse((bool)mac.Beat.Get("ready"));
            mac.Wearer.Ready = true;
            mac.Goes(1.0);
            Assert.IsTrue((bool)mac.Beat.Get("ready"));
            // a picture that stands still is nobody who is ready, whatever the last one said
            mac.Goes(4.5, frames: false);
            Assert.IsTrue((bool)mac.Beat.Get("ready"));
            int poses = mac.Poses;
            mac.Goes(1.5, frames: false);
            Assert.IsFalse((bool)mac.Beat.Get("ready"));
            Assert.AreEqual(poses, mac.Poses, "an old pose was said again");
        }

        [Test]
        public void NoMoreThanThirtyPosesASecondAndOnlyTheNewest()
        {
            var seat = new Seat();
            seat.Admitted(Hosted.Said("k", "admitted", "e", 1, "instance", "i", "participant", "p", "trace", "t", "pass", "x", "state", "connected"), 0.0);
            int poses = 0;
            for (int ms = 0; ms < 10000; ms += 5)
            {
                Wearer wearer = Hosted.Wearing();
                wearer.Head.y = ms;
                seat.Is(wearer, ms / 1000.0);
                while (seat.Next(ms / 1000.0) is object said)
                    if (said is byte[] pose)
                    {
                        poses++;
                        Assert.AreEqual((float)ms, System.BitConverter.ToSingle(pose, 48));
                    }
            }
            Assert.That(poses, Is.InRange(290, 301));
        }

        [Test]
        public void NobodyGoesInBeforeTheHeadsetIsWornAndKnowsWhereItIs()
        {
            var mac = new PlainMac { Wearer = Hosted.Wearing(ready: false, tracked: false) };
            mac.LetsIn();
            mac.Goes(1.0);
            Assert.AreEqual(0, mac.Heard.Count, "it went in by itself");
            Assert.IsNull(mac.Seat.No);
            mac.Seat.Enter();
            mac.Goes(1.0);
            Assert.AreEqual("not_ready", mac.Seat.No);
            mac.Wearer = Hosted.Wearing(ready: true, tracked: false);
            mac.Goes(1.0);
            Assert.AreEqual("not_tracked", mac.Seat.No);
            Assert.IsTrue(mac.Seat.Entering);
            Assert.AreEqual(0, mac.Heard.Count);
            mac.Wearer = Hosted.Wearing();
            mac.Wearer.Right.Holds = 1007;
            mac.Goes(0.3);
            Assert.AreEqual(new[] { "enter" }, mac.Kinds);
            Hosted.Has(mac.Heard[0], "g", 0, "rev", 0);
            Hosted.Has(mac.Heard[0].Under("holding"), "r", 1007);
            Assert.IsNull(mac.Heard[0].Under("holding").Get("l"));
            Assert.IsNull(mac.Seat.No);
            Assert.AreEqual(1.0, mac.Heard[0].Number("n"));
        }

        [Test]
        public void WhenTheMacSaysNoTheFirstTimeItIsTheWearersToTryAgain()
        {
            var mac = new PlainMac();
            mac.LetsIn();
            mac.Seat.Enter();
            mac.Goes(0.3);
            mac.Says("k", "no", "of", 1, "code", "too_slow", "message", "x");
            Assert.AreEqual("too_slow", mac.Seat.No);
            Assert.IsFalse(mac.Seat.Entering);
            mac.Goes(5.0);
            Assert.AreEqual(1, mac.Heard.Count);
            mac.Seat.Enter();
            mac.Goes(0.3);
            Assert.AreEqual(new[] { "enter", "enter" }, mac.Kinds);
            // but what only takes a moment goes on by itself
            mac.Says("k", "no", "of", 2, "code", "not_tracked", "message", "x");
            mac.Goes(1.5);
            Assert.AreEqual(3, mac.Heard.Count);
        }

        [Test]
        public void AWorldIsBelievedWhenItIsWhole()
        {
            var mac = new PlainMac();
            mac.LetsIn();
            mac.Seat.Enter();
            mac.Goes(0.3);
            mac.Announces(3, 43);
            mac.Fetches(null);
            Assert.AreEqual(0, mac.Shows().Count);
            byte[] changed = PlainMac.World.ToArray();
            changed[5]++;
            mac.Fetches(changed);
            Assert.AreEqual(0, mac.Shows().Count, "something else was shown than what was announced");
            mac.Fetches(PlainMac.World);
            var whole = (HostedSnapshot)mac.Shows().Single();
            Assert.AreEqual((3L, 43L, 5L), (whole.G, whole.Rev, whole.Tick));
            mac.Goes(0.0);
            Hosted.Has(mac.Last("applied"), "g", 3, "rev", 43);
            Assert.AreEqual((3L, 43L), mac.Seat.Has);
        }

        [Test]
        public void AfterThreeTimesTheWearerIsTold()
        {
            var mac = new PlainMac();
            mac.LetsIn();
            mac.Seat.Enter();
            mac.Goes(0.3);
            mac.Announces(3, 43);
            for (int i = 0; i < 3; i++) mac.Fetches(new byte[3]);
            Assert.IsNull(mac.Seat.ToFetch);
            Assert.AreEqual("world_broken", mac.Seat.No);
            mac.Goes(5.0);
            Assert.AreEqual(new[] { "enter" }, mac.Kinds);
            Assert.AreEqual("not_understood", Hosted.Code(() => mac.Says("k", "snapshot", "id", "../../host.pem", "g", 3, "rev", 43, "tick", 5, "bytes", 5, "sha256", new string('0', 64))));
        }

        [Test]
        public void WhoWasInTheWorldComesBackWithWhatTheyHave()
        {
            PlainMac mac = PlainMac.Playing(3, 40);
            mac.Says("k", "commit", "g", 3, "prev", 40, "rev", 41, "tick", 6, "changes", new List<object>(), "events", new List<object>());
            mac.Shows();
            mac.Seat.Lost(null, mac.Now);
            Assert.IsFalse(mac.Seat.Goes);
            Assert.AreEqual(60.0, (mac.Seat.Until.Value - mac.Now), 1.1, "it counts from the last beat that was answered");
            mac.Now += 20.0;
            mac.E = 8;
            mac.LetsIn("recovering");
            Assert.AreEqual(40.0, (mac.Seat.Until.Value - mac.Now), 1.1);
            mac.Goes(0.3);
            Hosted.Has(mac.Last("enter"), "g", 3, "rev", 41);
            Assert.AreEqual(1, mac.Kinds.Count(each => each == "enter"));
            mac.Says("k", "commit", "g", 3, "prev", 41, "rev", 42, "tick", 7, "changes", new List<object>(), "events", new List<object>());
            mac.Says("k", "ready", "g", 3, "rev", 42, "tick", 7);
            mac.Goes(0.2);
            Assert.IsNull(mac.Last("applied"), "it said that it has what is not shown yet");
            mac.Shows();
            mac.Goes(0.1);
            Assert.AreEqual(42.0, mac.Last("applied").Number("rev"));
            mac.Says("k", "room", "state", "active", "why", null, "left_ms", null, "g", 3, "rev", 42, "tick", 7);
            Assert.IsTrue(mac.Seat.Goes);
            Assert.IsNull(mac.Seat.Until);
        }

        [Test]
        public void AHeadsetThatIsPutOnAgainGetsANewEpochOnItsConnection()
        {
            PlainMac mac = PlainMac.Playing();
            mac.Wearer.Ready = false;
            mac.Goes(0.2);
            mac.Says("k", "room", "state", "suspended", "why", "not_ready", "left_ms", 60000, "g", 3, "rev", 40, "tick", 5);
            mac.Goes(3.0);
            Assert.AreEqual(0, mac.Heard.Count);
            Assert.AreEqual(57.0, (mac.Seat.Until.Value - mac.Now), 0.2);
            mac.Wearer.Ready = true;
            mac.Goes(0.3);
            Assert.AreEqual(new[] { "enter" }, mac.Kinds);
            double beat = mac.Beat.Number("n").Value;
            mac.Begins("recovering");
            Assert.AreEqual("pass 8", mac.Seat.Pass);
            mac.Goes(2.0);
            Assert.AreEqual(1, mac.Heard.Count, "it asked twice for the same");
            // the Mac looks for a greater number than that of the last beat, whatever the epoch
            Assert.Greater(mac.Beat.Number("n").Value, beat);
            mac.Says("k", "ready", "g", 3, "rev", 40, "tick", 5);
            mac.Goes(0.1);
            Hosted.Has(mac.Last("applied"), "n", 1, "rev", 40);           // numbers begin anew with an epoch
        }

        [Test]
        public void ANewWorldIsEnteredByItself()
        {
            PlainMac mac = PlainMac.Playing();
            mac.Says("k", "world", "g", 4, "why", "load");
            mac.Says("k", "room", "state", "recovering", "why", "new_world", "left_ms", 60000, "g", 4, "rev", 0, "tick", 0);
            mac.Goes(1.0);
            Assert.AreEqual(new[] { "enter" }, mac.Kinds);
            mac.Announces(4, 2);
            mac.Fetches(PlainMac.World);
            mac.Shows();
            Assert.AreEqual((4L, 2L), mac.Seat.Has);
        }

        [Test]
        public void WhatIsBuiltIsNotAskedForAgainWhileItIsBuilt()
        {
            var mac = new PlainMac();
            mac.LetsIn("recovering");
            mac.Goes(0.3);
            mac.Announces(3, 43);
            mac.Fetches(PlainMac.World);
            var whole = (HostedSnapshot)mac.Seat.Told.Dequeue();
            mac.Goes(20.0);
            Assert.AreEqual(1, mac.Kinds.Count(each => each == "enter"));
            mac.Seat.Stands(whole, true, mac.Now);
            mac.Goes(0.1);
            Assert.AreEqual("applied", mac.Kinds.Last());
        }

        [Test]
        public void AWorldThatStandsWhenItsRoomIsOverCountsForNothing()
        {
            var mac = new PlainMac();
            mac.LetsIn("recovering");
            mac.Goes(0.3);
            mac.Announces(3, 43);
            mac.Fetches(PlainMac.World);
            var whole = (HostedSnapshot)mac.Seat.Told.Dequeue();
            mac.E = 9;
            mac.LetsIn("connected", participant: "bbbb");
            Assert.AreSame(Seat.Gone, mac.Seat.Told.Dequeue());
            mac.Seat.Stands(whole, true, mac.Now);
            Assert.AreEqual((0L, 0L), mac.Seat.Has);
            Assert.IsFalse(mac.Seat.Entered);
        }

        [Test]
        public void FiveSecondsWithoutAnAnswerAreAnEnd()
        {
            PlainMac mac = PlainMac.Playing();
            mac.Goes(1.0);
            mac.Answers = false;
            mac.Goes(2.0);
            Assert.IsTrue(mac.Seat.Goes);
            mac.Goes(1.2);
            Assert.IsFalse(mac.Seat.Goes, "the Mac's world stands by now");
            Assert.IsFalse(mac.Seat.Silent);
            mac.Goes(2.2);
            Assert.IsTrue(mac.Seat.Silent);
        }

        [Test]
        public void WhoeverWasLateHimselfReadsFirst()
        {
            PlainMac mac = PlainMac.Playing();
            mac.Now += 7.0;             // nobody looked: the app stood still, and what the Mac said lies there
            mac.Seat.Look(mac.Now);
            Assert.IsFalse(mac.Seat.Silent);
            mac.Now += 0.1;
            mac.Goes(0.0);              // and here it is answered
            mac.Goes(3.0);
            Assert.IsFalse(mac.Seat.Silent);
            mac.Answers = false;
            mac.Now += 7.0;
            mac.Seat.Look(mac.Now);
            mac.Goes(0.6);
            Assert.IsTrue(mac.Seat.Silent);
        }

        [Test]
        public void AnActionIsAskedAfterWhenItsOutcomeWasLost()
        {
            PlainMac mac = PlainMac.Playing();
            HostedAct grab = mac.Seat.Act("grab", Hosted.Said("hand", "r", "i", 1007), mac.Now), let = mac.Seat.Act("release", Hosted.Said("hand", "r", "i", 1007), mac.Now);
            mac.Goes(0.0);
            Assert.AreEqual(new[] { 1.0, 2.0 }, mac.Heard.Select(each => each.Number("a").Value).ToArray());
            string first = MiniJson.Serialize(mac.Heard[0]);
            mac.Says("k", "outcome", "g", 3, "a", 2, "code", "not_yours", "rev", null);
            Assert.AreEqual("not_yours", let.Code);
            mac.Seat.Lost(null, mac.Now);
            mac.Heard.Clear();
            mac.E = 8;
            mac.LetsIn("recovering");
            mac.Goes(0.3);
            Assert.IsNull(mac.Seat.Act("use", null, mac.Now), "the world stands");
            mac.Says("k", "ready", "g", 3, "rev", 40, "tick", 5);
            mac.Goes(0.1);
            Assert.AreEqual(new[] { "enter", "applied" }, mac.Kinds, "it was asked after before the world went on");
            mac.Says("k", "room", "state", "active", "why", null, "left_ms", null, "g", 3, "rev", 40, "tick", 5);
            mac.Goes(0.0);
            Dictionary<string, object> again = mac.Last("act");
            Assert.AreEqual(true, again.Get("again"));
            foreach (string gone in new[] { "again", "e", "n" }) again.Remove(gone);
            Dictionary<string, object> before = MiniJson.ParseObject(first);
            foreach (string gone in new[] { "e", "n" }) before.Remove(gone);
            Assert.AreEqual(MiniJson.Serialize(before), MiniJson.Serialize(again), "it has to be the same, or the Mac takes it for another one");
            mac.Says("k", "outcome", "g", 3, "a", 1, "code", "done", "rev", 41, "again", true);
            Assert.AreEqual(("done", 41L), (grab.Code, grab.Rev.Value));
            Assert.AreEqual(0, mac.Seat.Unanswered);
            Assert.AreEqual(3L, mac.Seat.Act("use", null, mac.Now).Number);
        }

        [Test]
        public void ANumberThatWasNotUsedIsUsedNext()
        {
            PlainMac mac = PlainMac.Playing();
            HostedAct one = mac.Seat.Act("press", null, mac.Now), two = mac.Seat.Act("press", null, mac.Now);
            mac.Says("k", "outcome", "g", 3, "a", 1, "code", "not_now", "rev", null);
            Assert.AreEqual("not_now", one.Code);
            Assert.IsNull(mac.Seat.Act("press", null, mac.Now), "which number the next has hangs on what becomes of the second");
            mac.Says("k", "outcome", "g", 3, "a", 2, "code", "missing", "rev", null, "from", 1);
            Assert.AreEqual("missing", two.Code);
            Assert.AreEqual(1L, mac.Seat.Act("press", null, mac.Now).Number);
        }

        [Test]
        public void AnAppThatWasStartedAgainAsksWhichNumberComesNext()
        {
            var mac = new PlainMac();
            mac.LetsIn("recovering");
            mac.Goes(0.3);
            mac.Announces(3, 43);
            mac.Fetches(PlainMac.World);
            mac.Shows();
            mac.Says("k", "room", "state", "active", "why", null, "left_ms", null, "g", 3, "rev", 43, "tick", 5);
            HostedAct act = mac.Seat.Act("grab", Hosted.Said("i", 1007), mac.Now);
            Assert.IsNull(mac.Seat.Act("grab", null, mac.Now));
            mac.Goes(0.0);
            double asked = mac.Last("act").Number("a").Value;
            Assert.Greater(asked, 1e9);
            mac.Says("k", "outcome", "g", 3, "a", asked, "code", "missing", "rev", null, "from", 18);
            Assert.IsNull(act.Code, "it has not been done yet, and will be");
            mac.Goes(0.0);
            Assert.AreEqual(18.0, mac.Last("act").Number("a"));
            Assert.AreEqual(1007.0, mac.Last("act").Number("i"));
            Assert.AreEqual(19L, mac.Seat.Act("release", null, mac.Now).Number);
        }

        [Test]
        public void WithACommitMissingOnlyLettingGoIsDone()
        {
            PlainMac mac = PlainMac.Playing(3, 40);
            mac.Says("k", "commit", "g", 3, "prev", 41, "rev", 42, "tick", 6, "changes", new List<object>(), "events", new List<object>());
            Assert.IsNull(mac.Seat.Act("grab", null, mac.Now));
            Assert.IsNotNull(mac.Seat.Act("release", null, mac.Now));
        }

        [Test]
        public void NoMoreThanTheMacBears()
        {
            PlainMac mac = PlainMac.Playing();
            int acts = 0;
            while (mac.Seat.Act("use", null, mac.Now) != null) acts++;
            Assert.AreEqual(32, acts);
            // 100 ordered messages a second are the end of the connection
            for (int i = 0; i < 300; i++) mac.Says("k", "commit", "g", 3, "prev", 41 + 2 * i, "rev", 42 + 2 * i, "tick", 6, "changes", new List<object>(), "events", new List<object>());
            for (int round = 0; round < 20; round++)
            {
                int before = mac.Ordered;
                for (int i = 0; i < 10; i++) { mac.Says("k", "outcome", "g", 3, "a", 1 + round * 10 + i, "code", "done", "rev", null); mac.Seat.Act("release", null, mac.Now); }
                mac.Goes(0.1);
                Assert.LessOrEqual(mac.Ordered - before, 50);
            }
            Assert.LessOrEqual(mac.Ordered, 50 * 3 + 32);
        }

        [Test]
        public void WhatIsWishedForIsSaidAgainOnTheNextConnection()
        {
            var mac = new PlainMac();
            mac.LetsIn();
            mac.Seat.Remember();
            mac.Goes(0.0);
            Assert.AreEqual(new[] { "remember" }, mac.Kinds);
            Assert.IsNull(mac.Seat.Remembered);
            mac.Seat.Lost(null, mac.Now);
            mac.E = 8;
            mac.LetsIn();
            mac.Goes(0.0);
            Assert.AreEqual(new[] { "remember", "remember" }, mac.Kinds);
            mac.Says("k", "remembered");
            Assert.AreEqual(true, mac.Seat.Remembered);
            mac.Seat.Lost(null, mac.Now);
            mac.E = 9;
            mac.LetsIn();
            mac.Goes(0.0);
            Assert.AreEqual(2, mac.Kinds.Count);
        }

        [Test]
        public void WhatOfAnotherEpochComesIsNotRead()
        {
            PlainMac mac = PlainMac.Playing();
            string old = "{\"k\":\"room\",\"e\":6,\"n\":9,\"state\":\"suspended\"}";
            mac.Seat.Hears(Wire.Read(old), old.Length, mac.Now);
            Assert.AreEqual("active", mac.Seat.State);
            byte[] moves = Hosted.Hex(((Dictionary<string, object>)((List<object>)Hosted.Shared("hosted-wire").Get("motion"))[0]).Text("hex"));      // epoch 7 and generation 3
            mac.Seat.Hears(moves, moves.Length, mac.Now);
            var motion = new HostedMotion();
            Assert.IsTrue(mac.Seat.Moves(ref motion));
            Assert.AreEqual(1007, motion.Things[0].I);
            mac.Seat.Hears(moves, moves.Length, mac.Now);
            Assert.IsFalse(mac.Seat.Moves(ref motion), "it is not newer than the last");
            moves[4] = 6;
            moves[12]++;
            mac.Seat.Hears(moves, moves.Length, mac.Now);
            Assert.IsFalse(mac.Seat.Moves(ref motion));

            moves[4] = 7;
            mac.Seat.Hears(moves, moves.Length, mac.Now);
            mac.Begins("recovering");
            Assert.IsFalse(mac.Seat.Moves(ref motion), "queued motion from before the room changed");
        }

        /// <summary>
        /// Each example of the room from the headset's side: it is told what the service's own room says there, and has to be where that is, and to do what the
        /// example has the headset do.
        /// </summary>
        [Test]
        public void ItFollowsEveryExampleOfTheRoom()
        {
            int heard = 0;
            foreach (Dictionary<string, object> each in Rooms.Each("cases"))
            {
                string why = each.Text("why");
                bool began = each.Text("after") == "active";
                PlainMac mac = began ? PlainMac.Playing(1, 40) : new PlainMac();
                if (!began) mac.LetsIn();
                foreach (Dictionary<string, object> step in each.Each("steps"))
                {
                    // where the example does not write what was said, the room said at least where it is
                    string now = step.Under("want").Text("state");
                    if (step.Under("want").Get("to_h") == null && now != mac.Seat.State && (now == "suspended" || now == "recovering" || now == "active")) mac.Says("k", "room", "state", now, "why", "slept");
                    foreach (Dictionary<string, object> said in step.Under("want").Each("to_h"))
                    {
                        heard++;
                        var whole = new Dictionary<string, object>(said);
                        string kind = said.Text("k"), state = said.Text("state");
                        if (said.Text("pass") != null) { mac.Begins(state); whole = null; }
                        else if (kind == "room" && !said.ContainsKey("why") && state == "recovering") whole["why"] = "new_world";
                        if (whole != null) mac.Says(whole);
                        if (kind == "bye")
                        {
                            Assert.AreEqual(said.Text("code"), mac.Seat.Bye.Text("code"), why);
                            break;
                        }
                        if (state != null) Assert.AreEqual(state, mac.Seat.State, why);
                        if (kind == "no") Assert.AreEqual(said.Text("code"), mac.Seat.No, why);
                        // whatever it was, a headset that is worn wants back in, and asks once
                        if (state == "recovering" || kind == "resync" || state == "suspended")
                        {
                            mac.Heard.Clear();
                            mac.Goes(0.5);
                            Assert.AreEqual(said.Text("pass") != null ? 0 : 1, mac.Kinds.Count(one => one == "enter"), why);
                        }
                    }
                }
            }
            Assert.Greater(heard, 25);
        }

        [Test]
        public void TheMacsClockIsKnownWithinWhatTheBeatsAllow()
        {
            var clocks = new ClockBounds();
            // the Mac's clock is 5000 ahead. 20 ms there and 60 back, then the other way round
            (double Low, double High)? told = clocks.Beat(1000, 6020, 1080, 1.0);
            Assert.AreEqual((4939.0, 5021.0), told.Value);
            told = clocks.Beat(2000, 7060, 2080, 2.0);
            Assert.AreEqual((4979.0, 5021.1), told.Value, "each is a bound, and the narrower counts, a little wider for its age");
            Assert.IsNull(clocks.Beat(3000, 8040, 3080, 3.0), "that is no news");
            for (int t = 4; t < 12; t++) told = clocks.Beat(1000 * t, 1000 * t + 5040, 1000 * t + 80, t);
            Assert.IsNull(told);
            Assert.IsNotNull(clocks.Beat(12000, 17040, 12080, 12.0), "ten seconds are over");
            told = clocks.Beat(90000, 95040, 90080, 90.0);
            Assert.AreEqual((4959.0, 5041.0), told.Value, "what is older than a minute says nothing any more");
        }
    }
}
