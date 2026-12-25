using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The toy car in the Mac's world (#289), and what goes between that and the headset: both ends held to shared/hosted-rover.json, as the service is.</summary>
    public sealed class RoverTests
    {
        static readonly Dictionary<string, object> Shared = Hosted.Shared("hosted-rover");
        static IEnumerable<string> Cases => Shared.Each("cases").Select(each => each.Text("why"));
        static Dictionary<string, object> Case(string why) => Shared.Each("cases").Single(each => each.Text("why") == why);
        static string Long(string id) => string.Concat(Enumerable.Repeat(id, 16));
        static Dictionary<string, object> Copy(Dictionary<string, object> of) => MiniJson.ParseObject(MiniJson.Serialize(of));

        static Vector3 V(object of) { var p = (List<object>)of; return new Vector3(HostedState.Number(p, 0), HostedState.Number(p, 1), HostedState.Number(p, 2)); }

        [Test]
        public void TheMacDoesWhatTheServiceSays([ValueSource(nameof(Cases))] string why, [Values] bool roomFirst)
        {
            double now = 0.0;
            var said = new List<Dictionary<string, object>>();
            var asks = new RoverAsks(() => now * 1000.0, each => { said.Add(Copy(each)); return true; });
            string stands = null;
            asks.Began += call => stands = call.Id;
            asks.Ended += _ => stands = null;
            var ids = new Dictionary<string, string>();
            WatchGrant grant = new WatchGrant(true, true, true, 1, 1, true), before = default;
            void Allows(WatchGrant leave) { (before, grant) = (grant, leave); asks.Allowed(leave); }
            asks.Allowed(grant);
            asks.Plays(true);
            foreach (Dictionary<string, object> step in Case(why).Each("steps"))
            {
                now = step.Number("at").Value;
                string where = why + ", at " + now, does = step.Text("do"), id = step.Text("id");
                asks.Tick();
                List<Dictionary<string, object>> hears = step.Each("to_w").Select(Copy).ToList();
                string no = hears.FirstOrDefault(each => each.Text("k") == "rover_no")?.Text("code");
                said.Clear();
                if (does == "ask" && !ids.ContainsKey(id) && !step.ContainsKey("place"))
                {
                    if (step.Text("v") == "old") asks.Allowed(before);
                    string known = no is "not_playing" or "watch_off" or "rover_off" or "too_many" ? no : null;
                    Assert.AreEqual(known, asks.No, where + ": what is known of it before it is asked");
                    Dictionary<string, object> what = Shared.Under("asks");
                    Assert.AreEqual(known == null, asks.Ask(V(what["at"]), (float)what.Number("yaw"), (uint)what.Number("seed"), 1), where);
                    Assert.AreEqual(known == null ? 1 : 0, said.Count, where + ": what is known to be refused is not even asked");
                    if (known == null)
                    {
                        ids[id] = asks.Is.Id;
                        Hosted.Has(said[0], "k", "rover", "g", 1.0, "v", (double)(step.Text("v") == "old" ? before : grant).Version, "yaw", what.Get("yaw"), "seed", what.Get("seed"));
                        CollectionAssert.AreEqual((List<object>)what["at"], (List<object>)said[0]["at"]);
                    }
                    if (step.Text("v") == "old") asks.Allowed(grant);
                }
                if (does == "end")
                {
                    asks.End(step.Text("why_end"));
                    Hosted.Has(said.Single(), "k", "rover_end", "id", ids[id], "why", step.Text("why_end"));
                    Assert.IsNull(stands, where + ": it is gone here at once");
                }
                void Room()
                {
                    if (does == "allow") Allows(new WatchGrant(step.Yes("watch"), step.Yes("help"), step.Yes("mischief"), grant.Version + 1, 1, step.Yes("rover")));
                    if (does is "off" or "leave" or "lost" or "world")
                    {
                        asks.Plays(false, does == "world" ? "new_world" : "not_playing");
                        Allows(new WatchGrant(false, false, false, grant.Version + 1, 1));
                    }
                    if (does == "back") asks.Plays(true);
                }
                if (roomFirst) Room();
                foreach (Dictionary<string, object> each in hears)
                {
                    each["id"] = ids.TryGetValue(each.Text("id"), out string real) ? real : Long(each.Text("id"));
                    asks.Hears(each);
                }
                if (!roomFirst) Room();
                Assert.AreEqual(step.Text("out") is string out_ ? ids[out_] : null, stands, where);
                Assert.AreEqual(stands != null, asks.State == RoverAsks.Stands.Out, where);
                if (stands == null && asks.Told != null) StringAssert.IsMatch("^[A-Z].*\\.$", asks.Told, where);
            }
        }

        [Test]
        public void TheHeadsetHasTheOneThatTheServiceNamesAndNoOther([ValueSource(nameof(Cases))] string why)
        {
            PlainMac mac = PlainMac.Playing(1, 40);
            double began = mac.Now;
            long version = 1;
            string stands = null;
            void Leave(bool watch, bool help, bool mischief, bool rover) => mac.Says("k", "watch_state", "watch", watch, "help", help, "mischief", mischief, "rover", rover, "version", version++, "g", 1);
            void Shows() { while (mac.Seat.Rovers.Count > 0) stands = mac.Seat.Rovers.Dequeue()?.Id; }
            mac.Says("k", "rover", "id", Long("f"), "g", 1, "at", new List<object> { 1.0, 0.0, 2.0 }, "yaw", 0, "seed", 1);
            Shows();
            Assert.IsNull(stands, "nobody has allowed any");
            Leave(true, true, true, true);
            Shows();
            foreach (Dictionary<string, object> step in Case(why).Each("steps"))
            {
                string does = step.Text("do"), where = why + ", at " + step.Number("at");
                mac.Now = began + step.Number("at").Value;
                if (does == "allow")
                {
                    // whoever wears it has the hand empty before the service has heard of it
                    mac.Seat.SetWatch(step.Yes("watch"), step.Yes("help"), step.Yes("mischief"), step.Yes("rover"));
                    Shows();
                    Assert.AreEqual(step.Text("out") is string kept ? Long(kept) : null, stands, where + ": they don't wait for the Mac");
                    Leave(step.Yes("watch"), step.Yes("help"), step.Yes("mischief"), step.Yes("rover"));
                }
                if (does == "dismiss") mac.Seat.Dismiss();
                foreach (Dictionary<string, object> each in step.Each("to_h").Select(Copy))
                {
                    each["id"] = Long(each.Text("id"));
                    mac.Says(each);
                }
                if (does == "world") mac.Says("k", "world", "g", 2, "why", step.Text("why_world"));
                if (does == "lost") mac.Seat.Lost(null, mac.Now);
                if (does is "off" or "leave") mac.Begins("recovering", "not_ready");
                Shows();
                Assert.AreEqual(step.Text("out") is string out_ ? Long(out_) : null, stands, where);
            }
        }

        // ------------------------------------------------------------------ in the Mac's world

        OwnWorld _mac;
        Wearer _wearer;
        Followed _both;

        [TearDown]
        public void TearDown()
        {
            _both?.Dispose();
            if (_both == null) _mac?.Dispose();
            (_mac, _both) = (null, null);
            Time.timeScale = 1f;
        }

        IEnumerator Opens(params string[] lines)
        {
            _mac = new OwnWorld();
            _mac.World.Shows();
            foreach (string line in lines.Prepend("{'op':'terrain','type':'flat','material':'grass','t':0.1}"))
            {
                yield return PlayedService.Until(() => _mac.Authority.Stands && !_mac.World.Terrain.Settling, "the ground is there");
                _mac.Play(line);
            }
            yield return PlayedService.Until(() => _mac.Authority.Stands && !_mac.World.Terrain.Settling, "all of it is there");
            _wearer = Hosted.Wearing();
            _mac.Authority.Posed(_wearer, 1000);
            // (what is loose comes to rest)
            _mac.HasLease = true;
            for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;) yield return null;
            _mac.Authority.Posed(_wearer, 3000);
            yield return null;
        }

        RoverCar SetsDown(float x, float z, float yaw, float y = 0f) => _mac.Authority.SetsDown(new Rover.Call { Id = "aaaaaaaaaaaaaaaa", G = 1, At = new Vector3(x, y, z), Yaw = yaw, Seed = 3 });

        /// <summary>So many seconds of the car alone: the world around it stands still meanwhile.</summary>
        static void Goes(RoverCar car, float seconds, Action each = null)
        {
            Physics.SyncTransforms();
            for (int i = Mathf.RoundToInt(seconds * 90f); i > 0; i--) { car.Step(1f / 90f); each?.Invoke(); }
        }

        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        [UnityTest]
        public IEnumerator ItGoesWhereItIsDrivenRoundWhatIsThereAndOverNobodysFeet()
        {
            yield return Opens("{'op':'spawn','id':'barrel','asset':'barrel','at':[2,0,4],'physics':true}", "{'op':'spawn','id':'rock','asset':'boulder','at':[-4,0,4]}");
            _mac.HasLease = false;
            Prop barrel = _mac.Only("barrel");
            RoverCar car = SetsDown(0f, 2f, 90f);
            car.Gas = 1f;
            Goes(car, 1.5f);
            Assert.That(car.At.x, Is.InRange(1.3f, 1.8f));
            Assert.AreEqual(RoverCar.Fast, car.Speed, 0.01f);
            Assert.AreEqual(2f, car.At.z, 0.01f, "straight on");
            car.Steer = -1f;
            Vector3 before = car.At;
            float widest = 0f;
            Goes(car, 4f, () => widest = Mathf.Max(widest, Flat(before, car.At)));
            Assert.Less(widest, 1.2f, "it goes round in a small ring");
            (car.Gas, car.Steer) = (0f, 0f);
            Goes(car, 1f);
            Assert.AreEqual(0f, car.Speed);

            // at their feet it stops, and gets away again
            car = SetsDown(0f, 1.6f, 180f);
            car.Gas = 1f;
            Goes(car, 3f);
            Assert.That(Flat(car.At, _mac.Authority.Wearer.Feet), Is.InRange(0.2f, 0.45f));
            Assert.IsTrue(car.Stopped);
            car.Gas = -1f;
            Goes(car, 1f);
            Assert.Greater(Flat(car.At, _mac.Authority.Wearer.Feet), 0.7f);
            car.Gas = 0f;

            // by itself: round the barrel to what is behind it, and to no place that is in a rock
            Vector3 stood = barrel.transform.position;
            car = SetsDown(2f, 2.2f, 0f);
            car.Gas = 1f;
            Goes(car, 2f);
            Assert.IsTrue(car.Stopped);
            Assert.Less(car.At.z, 3.9f);
            car.Gas = 0f;
            Vector3 goal = new Vector3(2f, 0f, 5.6f);
            car.Drives(goal);
            for (int i = 0; i < 20 && car.Goal.HasValue; i++) Goes(car, 1f);
            Assert.IsFalse(car.Lost, "it is " + car.At);
            Assert.Less(Flat(goal, car.At), 0.15f);
            car.Drives(new Vector3(-4f, 0f, 4f));
            for (int i = 0; i < 30 && car.Goal.HasValue; i++) Goes(car, 1f);
            Assert.IsTrue(car.Lost, "nobody drives into a rock");
            Assert.AreEqual(stood, barrel.transform.position, "the barrel was not touched");
            CollectionAssert.AreEqual(new[] { true, true, false }, new[] { car.Honks(), car.Honks(), car.Honks() });
        }

        Dictionary<string, object> Act(int a, string what, int i, Vector3 at, params object[] more) => _mac.Authority.Acted(Hosted.Said(new object[]
        {
            "k", "act", "g", _mac.Authority.Generation, "e", 1, "n", a, "a", a, "do", what, "hand", "r", "in", 0, "jump", (int)_wearer.Jump, "i", i, "at", HostedState.Numbers(at.x, at.y, at.z, 0, 0, 0, 1)
        }.Concat(more).ToArray()));

        void Reaches(Vector3 at)
        {
            _wearer.Right.At = at - _wearer.Rig;
            _wearer.Jump++;
            Poses();
        }

        double _now = 4000;
        void Poses() => _mac.Authority.Posed(_wearer, (long)(_now += 33));

        /// <summary>On a table and on the roof of a house it drives as far as the edge. Thrown, it is always on its wheels again.</summary>
        [UnityTest]
        public IEnumerator PutOnARoofItStaysUpThereAndThrownItComesDownOnItsWheels()
        {
            yield return Opens("{'op':'spawn','id':'table','asset':'table','at':[0,0,2.5]}", "{'op':'spawn','id':'home','asset':'house','at':[0,0,12]}");
            RoverCar car = SetsDown(1.6f, 1f, 0f);
            Reaches(car.At + Vector3.up * 0.1f);
            Assert.AreEqual("done", Act(1, "grab", Rover.Number, car.At + Vector3.up * 0.1f, "how", "touch").Text("code"));
            Assert.AreEqual("held", Act(2, "grab", Rover.Number, car.At + Vector3.up * 0.1f, "how", "touch").Text("code"));
            Assert.AreEqual((2, 1), (car.Does.Hand, car.Does.Acts));
            car.Gas = 1f;
            Assert.IsTrue(car.Does.Revs, "whoever is at the wheel gives it the gun, and it goes nowhere");
            Vector3 over = new Vector3(0f, 1.2f, 2.5f);
            Reaches(over);
            yield return new WaitForFixedUpdate();      // (it is moved by the steps of the world, and many a frame has none)
            yield return new WaitForFixedUpdate();
            Assert.Less(Vector3.Distance(over, car.At), 0.35f, "it is in the hand");
            Assert.AreEqual("done", Act(3, "release", Rover.Number, over, "thrown", false, "v", HostedState.Numbers(0, 0, 0), "spin", HostedState.Numbers(0, 0, 0)).Text("code"));
            car.Gas = 0f;
            _mac.HasLease = false;
            yield return null;
            Goes(car, 1.5f);
            Assert.AreEqual(0.75f, car.At.y, 0.03f, "it stands on the table");
            Assert.IsFalse(car.Flies);
            car.Gas = 1f;
            Goes(car, 2f);
            Assert.AreEqual(0.75f, car.At.y, 0.03f, "it stops at the edge: somebody has to come and take it down");
            Assert.That(car.At.z, Is.InRange(2.7f, 2.95f));
            Assert.IsTrue(car.Stopped);
            car.Gas = 0f;

            // on a pitched roof it stands as steep as that is, and drives down as far as the eaves; nobody has asked for a house that is solid
            RoverCar high = SetsDown(1f, 10f, 180f, 7f);
            Goes(high, 1.5f);
            Assert.AreEqual((false, 0), (high.Flies, high.Puffs), "it lies on the roof at " + high.At);
            Assert.That(high.At.y, Is.InRange(3.8f, 6.6f));
            Assert.That(Vector3.Angle(high.Turn * Vector3.up, Vector3.up), Is.InRange(25f, 36f));
            high.Gas = 1f;
            Goes(high, 4f);
            Assert.AreEqual((true, false, 0), (high.Stopped, high.Flies, high.Puffs));
            Assert.That(high.At.y, Is.InRange(3.8f, 4.4f));
            Assert.Less(high.At.z, 9f);

            car = SetsDown(1.6f, 1f, 0f);
            foreach ((Vector3 speed, bool back) in new[] { (new Vector3(1f, 3f, 5f), false), (new Vector3(0f, 16f, 3f), true) })
            {
                Goes(car, 1f);
                _mac.HasLease = true;
                (int puffs, Vector3 stood) = (car.Puffs, car.At);
                Reaches(car.At + Vector3.up * 0.1f);
                int a = back ? 6 : 4;
                Assert.AreEqual("done", Act(a, "grab", Rover.Number, car.At + Vector3.up * 0.1f, "how", "touch").Text("code"));
                Assert.AreEqual("done", Act(a + 1, "release", Rover.Number, car.At + Vector3.up * 0.1f, "thrown", true, "v", HostedState.Numbers(speed.x, speed.y, speed.z), "spin", HostedState.Numbers(9, 2, 5)).Text("code"));
                Assert.IsTrue(car.Flies);
                _mac.HasLease = false;
                yield return null;
                Goes(car, 6f);
                Assert.IsFalse(car.Flies);
                Assert.Greater((car.Turn * Vector3.up).y, 0.99f, "on its wheels");
                Assert.AreEqual(back ? puffs + 1 : puffs, car.Puffs, "from too high it comes back with a puff");
                if (back) Assert.Less(Vector3.Distance(stood, car.At), 0.6f); else Assert.Greater(Vector3.Distance(stood, car.At), 2f);
            }
        }

        // ------------------------------------------------------------------ and it is nothing of that world

        /// <summary>All that anybody else is told of the world: what is saved and sent, what the builder reads, what can be undone.</summary>
        string Known()
        {
            var all = new StringBuilder();
            Poses();
            // (the first line counts the steps, and with those come no changes)
            foreach (string line in Encoding.UTF8.GetString(_mac.Authority.Snapshot()).Split('\n').Skip(1)) all.AppendLine(line);
            _mac.Authority.Context(_mac.Authority.Position()).Write((name, value) => all.AppendLine(name + ": " + value), null, 1, "s");
            all.AppendLine(string.Join("\n", _mac.Ledger.Lines()));
            all.AppendLine("props " + _mac.World.Props.All.Count(each => each != null) + ", creatures " + Creature.All.Count(each => HostedState.Of(_mac.World, each)) + ", rev " + _mac.Authority.Revision);
            var things = new List<HostedState.Thing>();
            HostedState.Things(_mac.World, things);
            all.AppendLine("things " + string.Join(" ", things.Select(each => each.I + "@" + each.At.ToString("F3"))));
            return all.ToString();
        }

        [UnityTest]
        public IEnumerator ItIsInNoSaveNoUndoNoRuleNoZoneNoCountAndNothingThatTheBuilderIsTold()
        {
            yield return Opens("{'op':'var','name':'score','value':0,'label':'Goals'}", "{'op':'zone','id':'goal','at':[0,0,3],'size':[3,2,1.5]}",
                "{'op':'when','id':'any','event':'enter','zone':'goal','do':[{'act':'add','var':'score'}]}",
                "{'op':'spawn','id':'ball','asset':'ball','at':[0.9,0,3.4],'physics':true}", "{'op':'spawn','id':'table','asset':'table','at':[-2.5,0,4]}");
            yield return new WaitForSecondsRealtime(2f);
            string before = Known();
            StringAssert.Contains("ball", before);
            int commits = _mac.Commits.Count, motions = _mac.Motions.Count;

            // through the zone, against the ball, honking; into a hand, thrown over the goal, and once more
            RoverCar car = SetsDown(0f, 1.7f, 0f);
            Assert.AreEqual(before, Known(), "it has only been set down");
            car.Gas = 1f;
            car.Honks();
            car.Waves();
            yield return new WaitForSecondsRealtime(1.6f);
            Assert.Greater(car.At.z, 2.6f, "it is in the goal");
            car.Drives(new Vector3(1.6f, 0f, 3.4f));
            car.Gas = 0f;
            yield return new WaitForSecondsRealtime(2f);
            Assert.Greater(_mac.Motions.Count, motions + 20, "the headset hears of it");
            Assert.AreEqual(before, Known(), "it has driven through all of it");

            Vector3 rests = _wearer.Right.At;
            Reaches(car.At + Vector3.up * 0.1f);
            yield return null;
            Assert.AreEqual("done", Act(1, "grab", Rover.Number, car.At + Vector3.up * 0.1f, "how", "touch").Text("code"));
            Assert.IsNull(_mac.Authority.Wearer.RightGrabber.Held, "for the world that hand is empty");
            Reaches(rests);
            yield return null;
            yield return null;
            Assert.IsTrue(car.Held);
            Assert.AreEqual(before, Known(), "it is in a hand");
            Assert.AreEqual("done", Act(2, "release", Rover.Number, rests, "thrown", true, "v", HostedState.Numbers(0, 2, 3), "spin", HostedState.Numbers(3, 0, 0)).Text("code"));
            yield return new WaitForSecondsRealtime(1.5f);
            Assert.AreEqual(before, Known(), "it has been thrown");
            _mac.Authority.TakesAway();
            yield return null;
            Assert.AreEqual(before, Known(), "it is gone");
            Assert.AreEqual(commits, _mac.Commits.Count, "nothing has happened in the world");
        }

        /// <summary>What the headset shows is what the Mac had a moment before, on a good line and on a bad one.</summary>
        [UnityTest, Timeout(120000)]
        public IEnumerator TheHeadsetShowsItWhereItWasAMomentBefore([Values(0, 5)] int loses)
        {
            _both = new Followed(loses);
            _mac = _both.Mac;
            IEnumerator Until(Func<bool> so, string what, float seconds = 15f)
            {
                for (float until = Time.realtimeSinceStartup + seconds; !so();)
                {
                    Assert.Less(Time.realtimeSinceStartup, until, what);
                    yield return null;
                    _both.Frame(Time.unscaledDeltaTime);
                }
            }
            _mac.Play("{'op':'terrain','type':'flat','material':'grass','t':0.1}");
            _wearer = Hosted.Wearing();
            _mac.Authority.Posed(_wearer, 1000);
            _both.Enters();
            yield return Until(() => _both.InStep, "they are in it");
            _wearer = Hosted.Wearing();
            _mac.Authority.Posed(_wearer, 2000);
            var call = new Rover.Call { Id = "aaaaaaaaaaaaaaaa", G = 1, At = new Vector3(0f, 0f, 2f), Yaw = 60f, Seed = 3 };
            RoverCar car = _mac.Authority.SetsDown(call);
            _both.Headset.Drives(call);
            RoverSeen seen = _both.Headset.Rover;
            Assert.IsNotNull(seen);
            var trail = new Queue<(float T, Vector3 At)>();
            float worst = 0f, jumps = 0f, longest = 0f;
            // (to the way between two frames, and not to where it was in one: a slow frame is no fault of the car's)
            float Off(Vector3 at)
            {
                float least = float.MaxValue;
                Vector3? before = null;
                foreach (var (_, next) in trail)
                {
                    Vector3 from = before ?? next, way = next - from;
                    least = Mathf.Min(least, Vector3.Distance(at, from + way * (way.sqrMagnitude > 0f ? Mathf.Clamp01(Vector3.Dot(at - from, way) / way.sqrMagnitude) : 0f)));
                    before = next;
                }
                return least;
            }
            Vector3 was = seen.Prop.transform.position;
            float began = Time.realtimeSinceStartup;
            car.Gas = 1f;
            yield return Until(() =>
            {
                float t = Time.realtimeSinceStartup - began;
                car.Steer = Mathf.Sin(t * 1.7f);
                if (t > 1f && car.Horns == 0) car.Honks();
                trail.Enqueue((t, car.At));
                while (trail.Peek().T < t - 0.8f) trail.Dequeue();
                Vector3 now = seen.Prop.transform.position;
                if (t > 1f) worst = Mathf.Max(worst, Off(now));
                longest = Mathf.Max(longest, Time.unscaledDeltaTime);
                jumps = Mathf.Max(jumps, Vector3.Distance(was, now) / Mathf.Max(Time.unscaledDeltaTime, 0.011f));
                was = now;
                return t > 6f;
            }, "it drives", 10f);
            Assert.Less(worst, 0.05f, "off the way that it went; the longest frame took " + longest);
            Assert.Less(jumps, loses == 0 ? 3f : 6f, "metres a second: it leaps");
            Assert.AreEqual((1, 0), (seen.Looks.Honks, seen.Looks.Puffed));
            (car.Gas, car.Steer) = (0f, 0f);
            yield return Until(() => car.Speed == 0f, "it stands");
            began = Time.realtimeSinceStartup;
            yield return Until(() => Time.realtimeSinceStartup - began > 1f, "a second");
            Assert.Less(Vector3.Distance(car.At, seen.Prop.transform.position), 0.01f);
            Assert.Less(Quaternion.Angle(car.Turn, seen.Prop.transform.rotation), 2f);
        }
    }
}
