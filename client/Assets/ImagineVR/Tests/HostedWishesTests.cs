using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    public sealed class HostedWishesTests
    {
        [Test]
        public void TheWearerFollowsTheSharedTurnExamples()
        {
            foreach (var example in Hosted.Shared("hosted-turns").Under("headset").Each("cases"))
            {
                string why = example.Text("why");
                var wishes = new HostedWishes();
                wishes.Seat("wearer", "host");
                wishes.Pass("first");
                wishes.Room(true);
                HostedWishes.Upload sent = null;
                double now = 0;
                foreach (var step in example.Each("steps"))
                {
                    if (step.Text("says") is string request) Assert.IsTrue(wishes.Add(request, new byte[] { 1 }, "application/json"), why);
                    if (step.Get("room") is bool active) wishes.Room(active);
                    if (step.Yes("second")) now++;
                    if (step.Yes("pass")) wishes.Pass("new-pass");
                    if (step.Yes("stranger")) wishes.Seat("stranger", "host");
                    if (step.ContainsKey("answer"))
                    {
                        Assert.IsNotNull(sent, why);
                        var answer = step.Under("answer");
                        var turn = answer.Under("turn");
                        wishes.Answer(sent, turn == null ? (int)(answer.Number("status") ?? 0) : 200, turn ?? answer);
                        sent = null;
                    }
                    if (step.Under("turn") is var progress && progress != null) wishes.Turn(progress.Text("request"), progress);
                    if (step.Under("told") is var told && told != null) wishes.Told(told.Text("request"), (long)told.Number("i").Value, told.Under("s"));

                    var actions = new List<(string Kind, string Request, double? Had)>();
                    while (wishes.Orders.Count > 0)
                    {
                        var order = wishes.Orders.Dequeue();
                        actions.Add((order.Text("k"), order.Text("request"), order.Get("had") is object had ? Convert.ToDouble(had) : (double?)null));
                    }
                    if (wishes.Next(now) is HostedWishes.Upload upload)
                    {
                        sent = upload;
                        actions.Add(("post", upload.Request, null));
                    }
                    if (step.ContainsKey("does"))
                    {
                        var expected = new List<(string Kind, string Request, double? Had)>();
                        foreach (var action in step.Each("does"))
                            expected.Add(action.Text("post") is string post ? ("post", post, null) : ("ask", action.Text("ask"), action.Number("had")));
                        CollectionAssert.AreEqual(expected, actions, why);
                    }

                    var shown = new List<(string Request, string Word)>();
                    while (wishes.Notices.Count > 0)
                    {
                        WishNotice notice = wishes.Notices.Dequeue();
                        string word = notice.Line?.Text("text") ?? (notice.State == "failed" && step.ContainsKey("answer") ? notice.Code : notice.State);
                        shown.Add((notice.Request, word));
                        if (step.ContainsKey("turn") && notice.MayHaveCost is bool may)
                            shown.Add((notice.Request, may ? "may have cost something" : "cost nothing"));
                    }
                    if (step.Get("shows") is List<object> examples)
                    {
                        var expected = new List<(string Request, string Word)>();
                        foreach (List<object> entry in examples) expected.Add(((string)entry[0], (string)entry[1]));
                        CollectionAssert.AreEqual(expected, shown, why);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ what was heard, before it is built (#185)

        static HostedWishes InAWorld()
        {
            var wishes = new HostedWishes();
            wishes.Seat("wearer", "host");
            wishes.Pass("first");
            wishes.World(3);
            wishes.Room(true);
            wishes.Look(100);
            return wishes;
        }

        /// <summary>That was said, and all that the Mac did was to make it out.</summary>
        static void Hears(HostedWishes wishes, string request, string words, string code = "check")
        {
            Assert.IsTrue(wishes.Add(request, new byte[] { 1 }, "audio/wav", "rosa", "calm", "always"));
            wishes.Answer(wishes.Next(1000 + request[0]), 200, Hosted.Said("state", "heard", "told", 0));
            wishes.Told(request, 1, Hosted.Said("op", "transcript", "text", words));
            wishes.Turn(request, Hosted.Said("request", request, "state", "stopped", "code", code, "told", 1, "asked", 0));
            wishes.Notices.Clear();
        }

        [Test]
        public void TheHeadsetAndTheContractSayTheSameOfWhatIsShownFirst()
        {
            Dictionary<string, object> said = Hosted.Shared("hosted-check");
            Assert.AreEqual((said.Number("keep_seconds"), said.Under("messages").Text("stale")), ((double?)HostedWishes.DraftKeeps, HostedWishes.Stale));
            CollectionAssert.AreEqual(new[] { "always", "unsure" }, (List<object>)said.Get("check"));
        }

        [TestCase("another world")]
        [TestCase("another line")]
        [TestCase("ten minutes")]
        [TestCase("another wearer")]
        public void WhatWaitsForAYesIsNotBuiltAfter(string what)
        {
            HostedWishes wishes = InAWorld();
            Hears(wishes, "a", "fifteen trees");
            Hears(wishes, "b", "and a red boat");
            wishes.World(3);
            wishes.Pass("first");
            wishes.Look(700);
            Assert.AreEqual("fifteen trees", wishes.Draft?.Text, "nothing has happened yet");
            Assert.IsEmpty(wishes.Notices);
            switch (what)
            {
                case "another world": wishes.World(4); break;
                case "another line": wishes.Pass("second"); break;
                case "ten minutes": wishes.Look(700.5); break;
                default: wishes.Seat("stranger", "host"); break;
            }
            Assert.IsNull(wishes.Draft);
            var said = wishes.Notices.Select(each => (each.State, each.Code, each.Message, each.MayHaveCost)).ToList();
            CollectionAssert.AreEqual(new[] { ("failed", "stale", HostedWishes.Stale, (bool?)false) }, said, "one sentence, of however many");
            wishes.Room(true);
            Assert.IsFalse(wishes.Build("a", "c") || wishes.Build("b", "d"));
            Assert.IsNull(wishes.Next(5000));
        }

        [Test]
        public void EachThatWasHeardWaitsForItsOwnYes()
        {
            HostedWishes wishes = InAWorld();
            Hears(wishes, "a", " fifteen trees ");
            Hears(wishes, "b", new string('b', HostedWishes.Letters + 50), "unsure");
            Hears(wishes, "c", "  ");
            Assert.AreEqual(("a", "fifteen trees", false), (wishes.Draft.Request, wishes.Draft.Text, wishes.Draft.Unsure));
            wishes.Room(false);
            Assert.IsFalse(wishes.Build("a", "d"), "not while the world stands still");
            Assert.AreEqual("a", wishes.Draft.Request, "and it waits still");
            wishes.Room(true);
            Assert.IsTrue(wishes.Build("a", "d"));
            Assert.IsFalse(wishes.Build("a", "e"), "once");
            Assert.AreEqual(("b", HostedWishes.Letters, true), (wishes.Draft.Request, wishes.Draft.Text.Length, wishes.Draft.Unsure), "what is shown is what counts");
            wishes.LetGo("b");
            Assert.IsNull(wishes.Draft, "nothing was heard of the third");
            HostedWishes.Upload upload = wishes.Next(5000);
            Assert.AreEqual(("d", "a", (string)null, "application/json"), (upload.Request, upload.Checked, upload.Check, upload.ContentType));
            Assert.AreEqual(("rosa", "calm"), (upload.To, upload.Preferences), "to whom it was said, and as they like it");
            Assert.IsEmpty(wishes.Orders, "the Mac needs no word of a no");
        }

        /// <summary>A line of the Mac's was lost, and the headset has asked after it, when the answer to its recording comes at last: that one has no lines with it.</summary>
        [Test]
        public void TheAnswerToARecordingIsNotTakenForAllThatWasMissing()
        {
            HostedWishes wishes = InAWorld();
            Assert.IsTrue(wishes.Add("a", new byte[] { 1 }, "audio/wav", check: "unsure"));
            HostedWishes.Upload upload = wishes.Next(1000);
            Dictionary<string, object> over = Hosted.Said("request", "a", "by", "wearer", "state", "stopped", "code", "unsure", "told", 1, "asked", 0);
            wishes.Turn("a", Hosted.Said("request", "a", "by", "wearer", "state", "transcribing", "told", 1));
            Assert.AreEqual(("ask", 1), (wishes.Orders.Dequeue().Text("k"), wishes.Orders.Count + 1));
            wishes.Answer(upload, 200, over);
            Assert.IsEmpty(wishes.Notices, "it is over, and nobody has seen the words");
            Assert.IsEmpty(wishes.Orders, "it has asked already");
            wishes.Told("a", 1, Hosted.Said("op", "transcript", "text", "fifteen trees"));
            wishes.Turn("a", over);
            Assert.AreEqual("fifteen trees", wishes.Draft?.Text);
            Assert.IsTrue(wishes.Draft.Unsure);
        }

        [Test]
        public void RestartOfTheSameHostEndsItsPreviousReceipts()
        {
            var wishes = new HostedWishes();
            wishes.Seat("wearer", "old-instance");
            wishes.Pass("first");
            wishes.Room(true);
            Assert.IsTrue(wishes.Add("a", new byte[] { 1 }, "application/json"));
            HostedWishes.Upload upload = wishes.Next(0);
            wishes.Seat("wearer", "new-instance");
            wishes.Pass("second");
            wishes.Room(true);

            wishes.Answer(upload, 200, Hosted.Said("state", "heard"));
            Assert.AreEqual("unknown", wishes.Notices.Dequeue().State);
            Assert.IsEmpty(wishes.Notices);
            Assert.IsNull(wishes.Next(100));
        }

        [Test]
        public void StoppingWhileWordsAreInFlightNamesTheRequestAndDropsWhatWasNeverSent()
        {
            var wishes = new HostedWishes();
            wishes.Seat("wearer", "host");
            wishes.Pass("first");
            wishes.Room(true);
            wishes.Add("first", new byte[] { 1 }, "application/json");
            wishes.Add("never-sent", new byte[] { 2 }, "application/json");
            HostedWishes.Upload upload = wishes.Next(0);
            wishes.Stop();
            Assert.AreEqual("first", wishes.Orders.Dequeue().Text("request"));
            Assert.AreEqual("stop", wishes.Orders.Dequeue().Text("k"));
            Assert.AreEqual("not_sent", wishes.Notices.Dequeue().State);
            wishes.Answer(upload, 0, null);
            Assert.IsNull(wishes.Next(100));
        }

        [Test]
        public void EvictedToldLinesStopAskingInsteadOfLoopingForever()
        {
            var wishes = new HostedWishes();
            wishes.Seat("wearer", "host");
            wishes.Pass("first");
            wishes.Room(true);
            wishes.Add("a", new byte[] { 1 }, "application/json");
            HostedWishes.Upload upload = wishes.Next(0);
            wishes.Answer(upload, 200, Hosted.Said("state", "heard", "told", 0));
            Assert.AreEqual("heard", wishes.Notices.Dequeue().State);

            // Server reports 3 told lines, client asks from 0, server sends none back (evicted).
            wishes.Turn("a", Hosted.Said("request", "a", "state", "done", "told", 3, "asked", 1));
            var ask = wishes.Orders.Dequeue();
            Assert.AreEqual("ask", ask.Text("k"));
            Assert.AreEqual(0, Convert.ToInt64(ask.Get("had")));
            wishes.Turn("a", Hosted.Said("request", "a", "state", "done", "told", 3, "asked", 1));
            Assert.IsEmpty(wishes.Orders);
            Assert.AreEqual("done", wishes.Notices.Dequeue().State);
        }
    }
}
