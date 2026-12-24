using System;
using System.Collections.Generic;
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
