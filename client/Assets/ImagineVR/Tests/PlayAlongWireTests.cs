using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What goes between the Mac, the service and the headset when a friend sends something to be seen (#288): both ends held to shared/hosted-play-along.json, as the service is.</summary>
    public sealed class PlayAlongWireTests
    {
        static readonly Dictionary<string, object> Shared = Hosted.Shared("hosted-play-along");
        static IEnumerable<string> Cases => Shared.Each("cases").Select(each => each.Text("why"));
        static Dictionary<string, object> Case(string why) => Shared.Each("cases").Single(each => each.Text("why") == why);
        static string Long(string id) => string.Concat(Enumerable.Repeat(id, 16));

        World _world;
        PlayAlong _along;

        [SetUp]
        public void SetUp()
        {
            _world = new GameObject("World").AddComponent<World>();
            _world.Init(null, null);
            _world.Roads = new RoadSystem(_world);
            _along = new PlayAlong(_world);
        }

        [TearDown]
        public void TearDown()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(_world.gameObject);
        }

        static Dictionary<string, object> Copy(Dictionary<string, object> of) => MiniJson.ParseObject(MiniJson.Serialize(of));

        /// <summary>What a step asks for, as the tray would.</summary>
        static Effect Asked(Dictionary<string, object> step)
        {
            Dictionary<string, object> what = Copy(Shared.Under("asks").Under(step.Text("kind")));
            foreach (string each in new[] { "points", "i", "seed", "ms" }) if (step.ContainsKey(each)) what[each] = step[each];
            var effect = new Effect { Kind = step.Text("kind"), Seed = (uint)what.Number("seed"), Ms = (int)what.Number("ms"), I = (int)(what.Number("i") ?? 0) };
            if (what.Get("points") is List<object> points)
                foreach (object each in points) { var p = (List<object>)each; effect.Points.Add(new Vector3(HostedState.Number(p, 0), HostedState.Number(p, 1), HostedState.Number(p, 2))); }
            return effect;
        }

        static readonly string[] KnownBefore = { "not_playing", "watch_off", "help_off", "mischief_off", "cooldown", "too_many" };

        [Test]
        public void TheMacShowsWhatTheServiceSaysAndKnowsBeforehandWhatItWouldRefuse([ValueSource(nameof(Cases))] string why, [Values] bool roomFirst)
        {
            double now = 0.0;
            var said = new List<Dictionary<string, object>>();
            var offers = new Offers(() => now * 1000.0, each => { said.Add(Copy(each)); return true; });
            offers.Began += effect => _along.Show(effect);
            offers.Ended += (id, _) => _along.Over(id);
            var ids = new Dictionary<string, string>();
            var grant = new WatchGrant(true, true, true, 1, 1);
            WatchGrant before = default;
            void Allows(WatchGrant leave) { (before, grant) = (grant, leave); offers.Allowed(leave); }
            offers.Allowed(grant);
            offers.Plays(true);
            foreach (Dictionary<string, object> step in Case(why).Each("steps"))
            {
                double at = step.Number("at").Value;
                string where = why + ", at " + at;
                _along.Tick((float)(at - now));
                now = at;
                offers.Tick();
                string does = step.Text("do"), id = step.Text("id");
                List<Dictionary<string, object>> hears = step.Each("to_w").Select(Copy).ToList();
                string no = hears.FirstOrDefault(each => each.Text("k") == "effect_no" && each.Text("id") == id).Text("code");
                said.Clear();
                if (does == "ask" && !ids.ContainsKey(id))
                {
                    if (step.Text("v") == "old") offers.Allowed(before);
                    Effect effect = Asked(step);
                    string expected = KnownBefore.Contains(no) ? no : null;
                    Assert.AreEqual(expected, offers.No(effect.Kind), where + ": what is known of it before it is asked");
                    if (expected == "cooldown") Assert.AreEqual(hears[0].Number("wait_ms").Value, offers.Wait, 1.0, where);
                    Offers.Offer offer = offers.Ask(effect, 1);
                    Assert.AreEqual(expected == null, offer != null, where);
                    Assert.AreEqual(expected == null ? 1 : 0, said.Count, where + ": what is known to be refused is not even asked");
                    if (offer != null)
                    {
                        ids[id] = offer.Is.Id;
                        Assert.AreEqual(16, offer.Is.Id.Length);
                        Hosted.Has(said[0], "k", "effect", "id", offer.Is.Id, "g", 1.0, "v", (double)(step.Text("v") == "old" ? before : grant).Version, "kind", effect.Kind,
                            "seed", (double)effect.Seed, "ms", (double)effect.Ms);
                        if (effect.Kind == Effect.Hat) Assert.AreEqual((double)effect.I, said[0].Get("i"));
                        else Assert.AreEqual(effect.Points.Count, ((List<object>)said[0]["points"]).Count);
                    }
                    if (step.Text("v") == "old") offers.Allowed(grant);
                }
                if (does == "end")
                {
                    bool on = offers.Find(ids[id]).State == Offers.Stands.On;
                    offers.End(ids[id], step.Text("why_end"));
                    Assert.AreEqual(on ? 1 : 0, said.Count, where);
                    if (on) Hosted.Has(said[0], "k", "effect_end", "id", ids[id], "why", step.Text("why_end"));
                    Assert.IsNull(_along.Find(ids[id]), where + ": it is gone here at once");
                }
                void Room()
                {
                    if (does == "allow") Allows(new WatchGrant(step.Yes("watch"), step.Yes("help"), step.Yes("mischief"), grant.Version + 1, 1));
                    if (does is "off" or "leave" or "lost" or "world")
                    {
                        offers.Plays(false, does == "world" ? "new_world" : "not_playing");
                        Allows(new WatchGrant(false, false, false, grant.Version + 1, 1));
                    }
                    if (does == "back") offers.Plays(true);
                }
                if (roomFirst) Room();
                foreach (Dictionary<string, object> each in hears)
                {
                    each["id"] = ids.TryGetValue(each.Text("id"), out string real) ? real : Long(each.Text("id"));
                    if (each.Text("k") == "effect") each["start"] = now * 1000.0;
                    offers.Hears(each);
                }
                if (!roomFirst) Room();
                foreach (Dictionary<string, object> each in hears.Where(each => ids.ContainsValue(each.Text("id"))))
                {
                    Offers.Offer offer = offers.Find(each.Text("id"));
                    if (each.Text("k") == "effect_over") Assert.AreEqual((Offers.Stands.Over, each.Text("why")), (offer.State, offer.Why), where);
                    if (each.Text("code") is string code && code != "replayed") Assert.AreEqual((Offers.Stands.Refused, code), (offer.State, offer.Why), where);
                    StringAssert.IsMatch("^[A-Z].*\\.$", Offers.Told(offer), where);
                }
                string[] shows = ((List<object>)step["shows"]).Select(each => ids[(string)each]).ToArray();
                CollectionAssert.AreEquivalent(shows, Enumerable.Range(0, _along.Count).Select(i => _along.At(i).Id), where);
                CollectionAssert.AreEquivalent(shows, offers.OnShow.Select(each => each.Is.Id), where);
            }
        }

        [Test]
        public void TheHeadsetShowsWhatTheServiceSays([ValueSource(nameof(Cases))] string why)
        {
            PlainMac mac = PlainMac.Playing(1, 40);
            double began = mac.Now, now = 0.0;
            long version = 1;
            void Leave(bool watch, bool help, bool mischief) => mac.Says("k", "watch_state", "watch", watch, "help", help, "mischief", mischief, "version", version++, "g", 1);
            Leave(true, true, true);
            Shows();
            foreach (Dictionary<string, object> step in Case(why).Each("steps"))
            {
                double at = step.Number("at").Value;
                string does = step.Text("do"), where = why + ", at " + at;
                _along.Tick((float)(at - now));
                now = at;
                mac.Now = began + at;
                if (does == "dismiss")
                {
                    mac.Heard.Clear();
                    mac.Seat.Dismiss();
                    Shows();
                    Assert.AreEqual(0, _along.Count, where + ": they don't wait for the Mac to say so");
                    mac.Reads();
                    Assert.AreEqual(1, mac.Kinds.Count(kind => kind == "dismiss"), where);
                }
                if (does == "allow") Leave(step.Yes("watch"), step.Yes("help"), step.Yes("mischief"));
                foreach (Dictionary<string, object> each in step.Each("to_h").Select(Copy))
                {
                    each["id"] = Long(each.Text("id"));
                    if (each.Text("k") == "effect") each["start"] = mac.Now * 1000.0 + 5000.0;     // (that Mac's clock is so far ahead)
                    mac.Says(each);
                }
                if (does == "world") mac.Says("k", "world", "g", 2, "why", step.Text("why_world"));
                if (does == "lost") mac.Seat.Lost(null, mac.Now);
                if (does is "off" or "leave") mac.Begins("recovering", "not_ready");
                Shows();
                CollectionAssert.AreEquivalent(((List<object>)step["shows"]).Select(each => Long((string)each)), Enumerable.Range(0, _along.Count).Select(i => _along.At(i).Id), where);
                if (does == "lost") break;      // (whoever comes back begins anew, with nothing)
            }

            void Shows()
            {
                while (mac.Seat.Sent.Count > 0)
                {
                    (Effect effect, string over) = mac.Seat.Sent.Dequeue();
                    _along.Hears(effect, effect != null ? mac.Seat.Behind(effect, mac.Now) : 0f, over);
                }
            }
        }

        static object[] Ducks(PlainMac mac, double ago, long g = 1, string kind = "ducks") => new object[]
        {
            "k", "effect", "id", Long("a"), "g", g, "kind", kind, "seed", 7, "start", (mac.Now - ago) * 1000.0 + 5000.0, "ms", 15000,
            "points", new List<object> { new List<object> { -1.0, 0.0, 2.0 }, new List<object> { 1.0, 0.0, 2.0 } }
        };

        [Test]
        public void OneThatComesLateIsAsFarOnAsItIsOnTheMac()
        {
            PlainMac mac = PlainMac.Playing(1, 40);
            mac.Says("k", "watch_state", "watch", true, "help", true, "mischief", true, "version", 1, "g", 1);
            mac.Seat.Sent.Clear();
            mac.Says(Ducks(mac, 4.0));
            (Effect effect, _) = mac.Seat.Sent.Dequeue();
            float late = mac.Seat.Behind(effect, mac.Now);
            Assert.AreEqual(4f, late, 0.02f);
            _along.Show(effect, late);
            Assert.AreEqual(11f, _along.Left(effect.Id), 0.02f);
            _along.Tick(10.9f);
            Assert.AreEqual(1, _along.Count);
            _along.Tick(0.2f);
            Assert.AreEqual(0, _along.Count, "the wearer and the friend see the same of it");
            _along.Show(effect, 15.1f);
            Assert.AreEqual(0, _along.Count, "it is over already");
            Assert.AreEqual(0f, new Seat().Behind(effect, 100.0), "nothing is known of that clock");
        }

        [Test]
        public void TheHeadsetShowsNothingThatItsWearerHasNotAllowed()
        {
            PlainMac mac = PlainMac.Playing(1, 40);
            int Comes(long g, string kind) { mac.Seat.Sent.Clear(); mac.Says(Ducks(mac, 0.0, g, kind)); return mac.Seat.Sent.Count; }
            Assert.AreEqual((0, 0), (Comes(1, "ducks"), Comes(1, "fireflies")), "nobody has allowed anything");
            mac.Says("k", "watch_state", "watch", true, "help", true, "mischief", false, "version", 1, "g", 1);
            Assert.AreEqual((0, 1), (Comes(1, "ducks"), Comes(1, "fireflies")));
            mac.Says("k", "watch_state", "watch", true, "help", false, "mischief", true, "version", 2, "g", 1);
            Assert.AreEqual((1, 0), (Comes(1, "ducks"), Comes(1, "fireflies")));
            Assert.AreEqual(0, Comes(2, "ducks"), "it is meant for another world");
        }

        [Test]
        public void WhatCannotBeDrawnIsPassedOver()
        {
            Dictionary<string, object> Good(string kind) { Dictionary<string, object> said = Copy(Shared.Under("asks").Under(kind)); said["id"] = Long("a"); said["kind"] = kind; return said; }
            foreach (string kind in new[] { "fireflies", "ducks", "hat" })
            {
                Assert.IsNotNull(Effect.Read(Good(kind)), kind);
                foreach ((string field, object bad) in new (string, object)[] { ("id", null), ("seed", -1.0), ("seed", 4294967296.0), ("ms", 0.0), ("kind", "wasps"), (kind == "hat" ? "i" : "points", null) })
                {
                    Dictionary<string, object> said = Good(kind);
                    said[field] = bad;
                    Assert.IsNull(Effect.Read(said), kind + " with " + field + " " + bad);
                }
            }
            var point = new List<object> { 0.0, 0.0, 0.0 };
            Dictionary<string, object> With(string kind, params object[] points) { Dictionary<string, object> said = Good(kind); said["points"] = points.ToList(); return said; }
            Assert.IsNull(Effect.Read(With("ducks", point)));
            Assert.IsNull(Effect.Read(With("ducks", point, point, point)));
            Assert.IsNull(Effect.Read(With("fireflies")));
            Assert.IsNotNull(Effect.Read(With("fireflies", Enumerable.Repeat((object)point, 16).ToArray())));
            Assert.IsNull(Effect.Read(With("fireflies", Enumerable.Repeat((object)point, 17).ToArray())));
            Assert.IsNull(Effect.Read(With("fireflies", new List<object> { 0.0, 0.0 })));
            Assert.IsNull(Effect.Read(With("fireflies", new List<object> { 0.0, "up", 0.0 })));
            Dictionary<string, object> longer = Good("ducks");
            longer["ms"] = 60000.0;
            Assert.AreEqual(15000, Effect.Read(longer).Ms);
            foreach (string kind in new[] { "fireflies", "ducks", "hat" })
            {
                Effect effect = Effect.Read(Good(kind)), again = Effect.Read(Copy(effect.Said()));
                Assert.AreEqual(MiniJson.Serialize(effect.Said()), MiniJson.Serialize(again.Said()), "what is asked for is what is drawn");
            }
        }

        [Test]
        public void NobodyAnswersAndNothingIsSentLater()
        {
            double now = 0.0;
            var said = new List<Dictionary<string, object>>();
            var offers = new Offers(() => now, each => { said.Add(each); return true; });
            offers.Allowed(new WatchGrant(true, true, true, 1, 1));
            offers.Plays(true);
            Effect Hat() => new Effect { Kind = Effect.Hat, Seed = 9, Ms = 15000, I = 1007 };
            Offers.Offer one = offers.Ask(Hat(), 1);
            for (int i = 0; i < 20; i++) Assert.IsNull(offers.Ask(Hat(), 1), "whoever presses again and again asks once");
            Assert.AreEqual(1, said.Count);
            now = Offers.AnswerMs + 1;
            offers.Tick();
            Assert.AreEqual((Offers.Stands.Refused, "no_answer"), (one.State, one.Why));
            for (int i = 0; i < 100; i++) { now += 500; offers.Tick(); }
            Assert.AreEqual(1, said.Count, "a click that came to nothing is not kept");
            Assert.IsNotNull(offers.Ask(Hat(), 1));
            var nobody = new Offers(() => now, _ => false);
            nobody.Allowed(new WatchGrant(true, true, true, 1, 1));
            nobody.Plays(true);
            Assert.IsNull(nobody.Ask(Hat(), 1));
            Assert.IsNull(nobody.Last, "there was nobody to ask");
        }
    }
}
