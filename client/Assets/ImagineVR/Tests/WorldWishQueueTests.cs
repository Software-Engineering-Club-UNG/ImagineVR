using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    public sealed class WorldWishQueueTests
    {
        [Test]
        public void TheAuthorityFollowsTheSharedTurnExamples()
        {
            foreach (var example in Hosted.Shared("hosted-turns").Under("world").Each("cases"))
            {
                string why = example.Text("why");
                var actions = new List<Dictionary<string, object>>();
                var made = new HashSet<string>();
                List<object> needs = null;
                long rev = 0;
                double now = 0;
                WorldWishQueue.Wish requested = null, restoring = null;

                var queue = new WorldWishQueue(
                    wish => { requested = wish; actions.Add(Hosted.Said("ask", wish.Request, "attempt", wish.Attempt)); },
                    _ => { },
                    wish => { restoring = wish; actions.Add(Hosted.Said("restore", wish.Request)); },
                    fields => { fields["played"] = fields["request"]; actions.Add(fields); },
                    line =>
                    {
                        if (line.Op == "ready") needs = line.Fields["needs"] as List<object>;
                        bool landed = line.Op is "spawn" or "sky" or "ground";
                        if (landed) rev++;
                        if (line.Str("id") is string id) made.Add(id);
                        return new WorldWishQueue.Applied(landed, needs != null && needs.OfType<string>().All(made.Contains), 1, rev);
                    });

                foreach (var step in example.Each("steps"))
                {
                    actions.Clear();
                    var wish = step.Under("wish");
                    if (wish != null) queue.Arrives(wish.Text("request"), wish.Text("to"));
                    if (step.Text("event") is string story) queue.Happens(story, "the bell rang");
                    if (step.Get("lease") is bool lease) queue.Lease(lease);
                    if (step.Number("answer") is double answer) queue.Answer(requested, (int)answer, step.Text("code"));
                    if (step.Under("line") is var line && line != null)
                    {
                        Assert.IsTrue(Statement.TryParse(MiniJson.Serialize(line), out Statement statement), why);
                        queue.Line(requested, statement);
                    }
                    if (step.Yes("end")) queue.End(requested);
                    if (step.Yes("play")) queue.Play();
                    if (step.Under("stop") is var stop && stop != null) queue.Stop(stop.Text("request"));
                    if (step.Yes("told")) queue.Restored(restoring, true);
                    if (step.Yes("again")) queue.Again();
                    if (step.Yes("gone")) queue.Gone();
                    if (step.Number("seconds") is double seconds) queue.Time(now += seconds);
                    if (!step.ContainsKey("does")) continue;

                    var expected = step.Each("does").ToArray();
                    Assert.AreEqual(expected.Length, actions.Count, why);
                    for (int i = 0; i < expected.Length; i++)
                    {
                        foreach (var each in expected[i])
                        {
                            object actual = actions[i].Get(each.Key);
                            if (each.Value is double number) Assert.AreEqual(number, Convert.ToDouble(actual), why + " · " + each.Key);
                            else Assert.AreEqual(each.Value, actual, why + " · " + each.Key);
                        }
                    }
                }
            }
        }

        [Test]
        public void StoppingBeforeTheFirstLineRestoresWithoutDispatchingTheSameWishAgain()
        {
            var sent = new List<string>();
            WorldWishQueue.Wish restoring = null;
            var queue = new WorldWishQueue(wish => sent.Add(wish.Request), _ => { }, wish => restoring = wish,
                _ => { }, _ => throw new InvalidOperationException("nothing should be applied"));

            queue.Lease(true);
            queue.Arrives("a", null);
            queue.Arrives("b", null);
            queue.Answer(queue.Current, 200);
            queue.Stop("a");
            queue.Stop("a");
            Assert.AreEqual("a", restoring.Request);
            queue.Restored(restoring, true);
            CollectionAssert.AreEqual(new[] { "a", "b" }, sent);
        }

        [Test]
        public void AFilteredAnswerRestoresBeforeTheNextWishIsSent()
        {
            var sent = new List<string>();
            WorldWishQueue.Wish restored = null;
            var queue = new WorldWishQueue(wish => sent.Add(wish.Request), _ => { }, wish => restored = wish,
                _ => { }, line => new WorldWishQueue.Applied(false, false, 1, 0, restore: line.Op == "clear"));
            queue.Lease(true);
            queue.Arrives("a", null);
            queue.Arrives("b", null);
            WorldWishQueue.Wish first = queue.Current;
            queue.Answer(first, 200);
            Assert.IsTrue(queue.Line(first, Statement.Make("clear")));
            Assert.IsTrue(queue.Line(first, Statement.Make("done")));
            queue.Play();
            Assert.IsNull(restored, "the current stream is still finishing");
            queue.Play();
            Assert.AreSame(first, restored);
            CollectionAssert.AreEqual(new[] { "a" }, sent);
            queue.Restored(restored, true);
            CollectionAssert.AreEqual(new[] { "a", "b" }, sent);
        }

        [Test]
        public void WhatWasSaidToSomeoneWhoHasGoneIsNotToldToAnybodyElse()
        {
            var told = new List<Dictionary<string, object>>();
            var sent = new List<string>();
            var there = new HashSet<string> { "ann", "bob" };
            var queue = new WorldWishQueue(wish => sent.Add(wish.Request), _ => { }, _ => { }, told.Add, _ => new WorldWishQueue.Applied(false, false, 1, 0), there.Contains);
            queue.Arrives("a", null);
            queue.Arrives("b", "ann");
            queue.Arrives("c", "bob");
            queue.Lease(true);
            there.Remove("ann");        // while the first of them was in hand
            queue.Stop("a");
            CollectionAssert.AreEqual(new[] { "a", "c" }, sent);
            Assert.AreEqual(("b", "failed", "nobody_there"), (told[1].Text("request"), told[1].Text("over"), told[1].Text("code")));
            Assert.AreEqual("c", queue.Current.Request);
            Assert.AreEqual(2, told.Count);
        }

        [Test]
        public void StoppingAllOrStoppingWhileAskingReportsStoppedWithoutHanging()
        {
            var told = new List<Dictionary<string, object>>();
            var cut = new List<string>();
            var sent = new List<string>();
            var queue = new WorldWishQueue(wish => sent.Add(wish.Request), wish => cut.Add(wish.Request),
                _ => throw new InvalidOperationException("no restore while still asking"),
                told.Add, _ => throw new InvalidOperationException("nothing should be applied"));

            queue.Lease(true);
            queue.Arrives("a", null);
            queue.Arrives("b", null);
            queue.Stop(null);
            CollectionAssert.AreEqual(new[] { "a" }, sent);
            CollectionAssert.AreEqual(new[] { "a" }, cut);
            Assert.AreEqual(1, told.Count);
            Assert.AreEqual("a", told[0].Text("request"));
            Assert.AreEqual("stopped", told[0].Text("over"));
            Assert.IsNull(queue.Current);
        }
    }
}
