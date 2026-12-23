using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Debug = UnityEngine.Debug;
using Is = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace ImagineVR.Tests
{
    /// <summary>What is worked out many times a second is worked out cheaply, and comes to what it always did.</summary>
    public class RuntimeCostTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            Random.InitState(11);
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        IEnumerator Ground(string more)
        {
            Play("{\"op\":\"terrain\"," + more + ",\"t\":0.2}");
            for (int i = 0; i < 900 && _world.Terrain.Generating; i++) yield return null;
            yield return null;
        }

        /// <summary>How long so many goes take, in microseconds each, and what they leave for the collector, in bytes each. The first few are not counted.</summary>
        internal static string Cost(Action what, int times)
        {
            for (int i = 0; i < 20; i++) what();
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < times; i++) what();
            double us = watch.Elapsed.TotalMilliseconds * 1000.0 / times;
            long most = 0;
            for (int k = 0; k < 4; k++)     // the collector may come round in the middle of one
            {
                GC.Collect();
                long before = GC.GetTotalMemory(true);
                for (int i = 0; i < times; i++) what();
                most = Math.Max(most, GC.GetTotalMemory(false) - before);
            }
            return us.ToString("0.000") + " us, " + most / times + " bytes each";
        }

        // ------------------------------------------------------------------ the nearest of a name (#243)

        void Same(string target, string when)
        {
            foreach (bool any in new[] { false, true })
            {
                Rules.Subject was = RuntimeAsItWas.NearestThing(_world, target, out bool there, any), now = _world.Rules.NearestThing(target, out bool found, any);
                string what = when + ": " + target + (any ? ", any" : "");
                Assert.AreEqual(there, found, what);
                Assert.AreEqual(was.Group, now.Group, what);
                Assert.AreEqual(was.Asset, now.Asset, what);
                Assert.AreEqual(was.Position, now.Position, what);
                Assert.AreEqual(was.Item, now.Item, what);
                Assert.AreSame(was.Object, now.Object, what);
            }
        }

        int Asks(string target)
        {
            int before = TerrainSystem.Asked;
            _world.Rules.NearestThing(target, out _);
            return TerrainSystem.Asked - before;
        }

        [UnityTest]
        public IEnumerator TheNearestOfANameIsFoundWithoutAskingHowHighEverythingStands()
        {
            yield return Ground("\"type\":\"hills\",\"seed\":5");
            Play("{\"op\":\"scatter\",\"id\":\"wood\",\"asset\":\"pine\",\"count\":150,\"radius\":[6,60],\"seed\":2}");
            Play("{\"op\":\"scatter\",\"id\":\"stones\",\"asset\":\"rock\",\"count\":60,\"radius\":[6,60],\"seed\":3}");
            Play("{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[-20,0,30],\"repeat\":40,\"step\":[1,0,0]}");
            // two as near as each other, a name that begins another, and things of one kind that are loose, alive and still
            Play("{\"op\":\"spawn\",\"id\":\"gate\",\"asset\":\"barrel\",\"at\":[25,0,40]}");
            Play("{\"op\":\"spawn\",\"id\":\"gate_1\",\"asset\":\"chair\",\"at\":[8,0,6]}");
            Play("{\"op\":\"spawn\",\"id\":\"gate_2\",\"asset\":\"chair\",\"at\":[-8,0,6]}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"ball\",\"at\":[3,2,9],\"physics\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"rock_star\",\"asset\":\"person\",\"at\":[5,0,12],\"behavior\":\"wander\"}");
            for (int i = 0; i < 30; i++) yield return null;
            int placed = _world.Objects.Groups.Sum(g => g.Items.Count);
            Assert.Greater(placed, 240, "precondition");

            var names = new[] { "gate", "gate_1", "wood", "pine", "tree", "stones", "rock", "boulders", "wall", "cube", "ball", "rock_star", "person", "chair", "nothing_here", "player", "any", "" };
            for (int i = 0; i < 25; i++)
            {
                _head.transform.position = i == 0 ? new Vector3(0f, 1.6f, 0f) : new Vector3(Random.Range(-50f, 50f), 1.6f, Random.Range(-50f, 50f));
                foreach (string name in names) Same(name, "from " + _head.transform.position);
                yield return null;      // (the one that wanders goes on)
            }
            Assert.AreEqual(0, Asks("nothing_here"));
            Assert.AreEqual(0, Asks("rock_star"), "alive, not scenery");
            foreach (string name in new[] { "gate", "wood", "cube", "chair" }) Assert.AreEqual(1, Asks(name), name);

            foreach (string name in new[] { "gate", "nothing_here" })
                Debug.Log("Runtime: nearest \"" + name + "\" among " + placed + " placements: was " + Cost(() => RuntimeAsItWas.NearestThing(_world, name, out _), 1000) +
                    "; is " + Cost(() => _world.Rules.NearestThing(name, out _), 1000) + "; heights asked for: was " + placed + ", is " + Asks(name));

            Play("{\"op\":\"remove\",\"id\":\"gate\"}");
            Same("gate", "with that one gone");
            Assert.AreEqual("gate_1", _world.Rules.NearestThing("gate", out _).Group.Replace("gate_2", "gate_1"));
            Play("{\"op\":\"remove\",\"id\":\"wood\"}");
            Same("pine", "with the wood gone");
            Assert.AreEqual(0, Asks("pine"));
        }

        // ------------------------------------------------------------------ the shape of a zone (#245)

        [Test]
        public void AZoneHoldsWhatItAlwaysDid()
        {
            int inside = 0, through = 0, all = 0;
            for (int i = 0; i < 400; i++)
            {
                bool sphere = i % 3 == 0;
                float radius = Random.Range(0.2f, 9f), yaw = i % 5 == 0 ? 90f * (i % 4) : Random.Range(-720f, 720f);
                var size = new Vector3(Random.Range(0.2f, 12f), Random.Range(0.2f, 6f), Random.Range(0.2f, 12f));
                var centre = new Vector3(Random.Range(-60f, 60f), Random.Range(-3f, 9f), Random.Range(-60f, 60f));
                var form = new ZoneForm(sphere, radius, size, yaw);
                Quaternion turned = Quaternion.Euler(0f, yaw, 0f);
                for (int k = 0; k < 250; k++)
                {
                    // half of them right on its faces, edges and corners, or a hair to either side
                    var of = new Vector3(Random.Range(-1f, 1f), Random.Range(-1f, 1f), Random.Range(-1f, 1f));
                    if (k % 2 == 0) for (int axis = 0; axis < 3; axis++) if ((k >> (axis + 1) & 1) != 0) of[axis] = Mathf.Sign(of[axis]) * (1f + (k % 3 - 1) * 1e-3f);
                    Vector3 p = centre + (sphere ? of.normalized * radius * (k % 2 == 0 ? 1f + (k % 3 - 1) * 1e-3f : of.magnitude) : turned * Vector3.Scale(of * (k % 2 == 0 ? 1f : 1.3f), size * 0.5f));
                    // its very edge is a matter of rounding: a point on it to seven figures may fall either way
                    Vector3 off = Quaternion.Inverse(turned) * (p - centre);
                    if (sphere ? Mathf.Abs(off.magnitude - radius) < 3e-5f : Enumerable.Range(0, 3).Any(axis => Mathf.Abs(Mathf.Abs(off[axis]) - size[axis] * 0.5f) < 3e-5f)) continue;
                    bool was = RuntimeAsItWas.Contains(sphere, radius, size, yaw, centre, p);
                    Assert.AreEqual(was, form.Contains(centre, p), (sphere ? "ball " + radius : "box " + size + " turned " + yaw) + " at " + centre + ", " + p);
                    Vector3 way = Random.onUnitSphere * Random.Range(0.02f, 14f);
                    if (k % 7 == 0) way = turned * Vector3.right * 5f;
                    bool crossed = RuntimeAsItWas.Crossed(sphere, radius, size, yaw, centre, p, way);
                    if (!sphere || Mathf.Abs(Vector3.Cross(way.normalized, p - centre).magnitude - radius) > 1e-3f)
                        Assert.AreEqual(crossed, form.Crossed(centre, p, way), (sphere ? "ball " + radius : "box " + size + " turned " + yaw) + " at " + centre + ", from " + p + " by " + way);
                    all++;
                    if (was) inside++;
                    if (crossed && !was) through++;
                }
            }
            Assert.That(inside, NUnit.Framework.Is.InRange(all / 8, all * 7 / 8), "a test of both");
            Assert.Greater(through, all / 20);
            Assert.IsTrue(new ZoneForm(true, 2f, Vector3.one, 0f).Contains(Vector3.one, new Vector3(3f, 1f, 1f)), "its edge is in it");
            Assert.IsTrue(new ZoneForm(false, 0f, new Vector3(4f, 2f, 2f), 0f).Contains(Vector3.one, new Vector3(3f, 2f, 0f)), "and so is a corner");
            Assert.IsFalse(new ZoneForm(true, -1f, Vector3.one, 0f).Contains(Vector3.zero, Vector3.zero), "one of less than no size holds nothing");

            var box = new ZoneForm(false, 0f, new Vector3(4f, 3f, 6f), 33f);
            var points = new Vector3[960];
            for (int i = 0; i < points.Length; i++) points[i] = Random.insideUnitSphere * 5f;
            int n = 0;
            Debug.Log("Runtime: 960 points against a turned box: was " + Cost(() => { foreach (Vector3 p in points) if (RuntimeAsItWas.Contains(false, 0f, new Vector3(4f, 3f, 6f), 33f, Vector3.zero, p)) n++; }, 500) +
                "; is " + Cost(() => { foreach (Vector3 p in points) if (box.Contains(Vector3.zero, p)) n++; }, 500));
            Assert.That(() => { box.Contains(Vector3.zero, points[0]); box.Crossed(Vector3.zero, points[0], points[1]); }, Is.Not.AllocatingGCMemory());
        }

        [UnityTest]
        public IEnumerator AZoneWrittenAgainOrFixedToSomethingIsWhereAndHowItNowIs()
        {
            yield return Ground("\"type\":\"flat\"");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"ball\",\"at\":[3,0.5,9],\"physics\":true}");
            Play("{\"op\":\"zone\",\"id\":\"box\",\"shape\":\"box\",\"at\":[0,1,9],\"size\":[8,4,1]}");
            for (int i = 0; i < 40; i++) yield return null;
            double In(string zone) => _world.Play.World("inside", new[] { zone, "ball" });
            Assert.AreEqual(1, In("box"));
            Play("{\"op\":\"zone\",\"id\":\"box\",\"shape\":\"box\",\"at\":[0,1,9],\"size\":[8,4,1],\"rot_y\":90}");
            Assert.AreEqual(0, In("box"), "turned across, at once");
            Play("{\"op\":\"zone\",\"id\":\"box\",\"shape\":\"box\",\"at\":[0,1,9],\"size\":[8,4,8],\"rot_y\":90}");
            Assert.AreEqual(1, In("box"));
            Play("{\"op\":\"spawn\",\"id\":\"cart\",\"asset\":\"barrel\",\"at\":[-20,0,20]}");
            Play("{\"op\":\"spawn\",\"id\":\"crate\",\"asset\":\"cube\",\"at\":[-10,0.5,9],\"physics\":true}");
            Play("{\"op\":\"zone\",\"id\":\"round\",\"on\":\"crate\",\"shape\":\"box\",\"size\":[3,4,3]}");
            for (int i = 0; i < 40; i++) yield return null;
            Assert.AreEqual(0, In("round"));
            Prop crate = _world.Props.All.First(p => p.GroupId == "crate"), ball = _world.Props.All.First(p => p.GroupId == "ball");
            crate.transform.position = ball.transform.position + Vector3.right;
            Assert.AreEqual(1, In("round"), "it went with the crate");
        }

        sealed class Course
        {
            public string Id;
            public bool Sphere, Water;
            public float Radius, Yaw, Slow = 1f, Boost = 1f, Gravity = float.NaN;
            public Vector3 Size, Push;
            public readonly HashSet<Prop> Inside = new HashSet<Prop>();
            public bool Holds(Vector3 centre, Vector3 p) => RuntimeAsItWas.Contains(Sphere, Radius, Size, Yaw, centre, p);
            public float Volume => Sphere ? 4.19f * Radius * Radius * Radius : Size.x * Size.y * Size.z;
        }

        /// <summary>
        /// Twenty-four zones and forty loose things for six hundred frames. Beside it goes the reckoning as it was, on the
        /// same things in the same places: everything that comes and goes does so in both, and in the same order.
        /// </summary>
        [UnityTest]
        public IEnumerator AHazardCourseRunsAsItDid()
        {
            yield return Ground("\"type\":\"flat\"");
            var zones = new List<Course>();
            for (int i = 0; i < 24; i++)
            {
                var z = new Course { Id = "z" + i, Sphere = i % 2 == 0, Radius = 2 + i % 3, Yaw = i % 2 == 0 ? 0f : i * 17, Size = i % 2 == 0 ? Vector3.one : new Vector3(3 + i % 4, 2 + i % 3, 5f) };
                string effect;
                switch (i % 6)
                {
                    case 0: z.Slow = 0.4f; effect = "\"slow\":0.4"; break;
                    case 1: z.Gravity = 0.2f; effect = "\"gravity\":0.2"; break;
                    case 2: z.Water = true; effect = "\"water\":true"; break;
                    case 3: z.Push = new Vector3(3f, 0f, 1f); effect = "\"push\":[3,0,1]"; break;
                    case 4: z.Boost = 2f; effect = "\"boost\":2"; break;
                    default: z.Gravity = -0.3f; effect = "\"gravity\":-0.3"; break;
                }
                string form = z.Sphere ? "\"shape\":\"sphere\",\"radius\":" + z.Radius : "\"shape\":\"box\",\"size\":[" + z.Size.x + "," + z.Size.y + "," + z.Size.z + "],\"rot_y\":" + z.Yaw;
                Play("{\"op\":\"zone\",\"id\":\"" + z.Id + "\"," + form + ",\"at\":[" + ((i % 6 - 2.5f) * 4f) + ",1," + (10f + i / 6 * 5f) + "],\"effect\":{" + effect + "}}");
                foreach (string ev in new[] { "enter", "exit" })
                    Play("{\"op\":\"when\",\"id\":\"" + ev + i + "\",\"event\":\"" + ev + "\",\"zone\":\"" + z.Id + "\",\"target\":\"ball\",\"do\":[{\"act\":\"say\",\"text\":\"" + ev + " " + z.Id + "\"}]}");
                zones.Add(z);
            }
            var came = new List<string>();
            _world.Happened += came.Add;
            for (int i = 0; i < 40; i++)
                Play("{\"op\":\"spawn\",\"id\":\"ball_" + i + "\",\"asset\":\"ball\",\"physics\":true,\"at\":[" + (i % 8 - 3.5f) * 3.5f + "," + (3 + i % 5) + "," + (9 + i / 8 * 5) + "]}");
            List<Prop> balls = _world.Props.All.Where(p => p.GroupId.StartsWith("ball")).ToList();
            Assert.AreEqual(40, balls.Count);

            var looked = new Dictionary<Prop, (Vector3 at, float speed, float time)>();
            int events = 0, through = 0, wet = 0, pulled = 0;
            for (int f = 0; f < 600; f++)
            {
                // each is hit towards one zone after another, now gently and now hard; what has strayed is put back first
                if (f % 40 == 0)
                    for (int i = 0; i < balls.Count; i++)
                    {
                        Rigidbody body = balls[i].Body;
                        if ((body.position - new Vector3(0f, 1f, 17f)).magnitude > 18f) balls[i].transform.position = body.position = new Vector3((i % 8 - 3.5f) * 3.5f, 2f + i % 3, 9f + i / 8 * 5f);
                        _world.Play.Zones.Centre(zones[(i * 5 + f / 40) % zones.Count].Id, out Vector3 to);
                        body.linearVelocity = (to - body.position).normalized * (f % 80 == 0 ? 7f : 40f) + Vector3.up * 1.5f;
                    }
                came.Clear();
                yield return null;
                balls.RemoveAll(p => p == null);        // what one of them has drawn up out of the world is gone, and has not left it
                foreach (Course z in zones) z.Inside.RemoveWhere(p => p == null);
                if (balls[0].LookedTime != Time.time) { Assert.IsEmpty(came, "they look every third frame"); continue; }
                var expected = new List<string>();
                foreach (Course z in zones)
                {
                    Assert.IsTrue(_world.Play.Zones.Centre(z.Id, out Vector3 centre));
                    foreach (Prop p in balls)
                    {
                        Vector3 at = p.LookedAt;
                        bool was = z.Inside.Contains(p), now = z.Holds(centre, at);
                        if (!now && !was && looked.TryGetValue(p, out var before) && !p.Body.isKinematic)
                        {
                            float since = Time.time - before.time, gone = (at - before.at).magnitude;
                            now = since > 0f && since <= 0.2f && gone >= 0.02f && gone <= Mathf.Max(before.speed, p.LookedSpeed) * since * 1.5f + 0.1f &&
                                RuntimeAsItWas.Crossed(z.Sphere, z.Radius, z.Size, z.Yaw, centre, before.at, at - before.at);
                            if (now) through++;
                        }
                        if (now == was) continue;
                        expected.Add((now ? "enter " : "exit ") + z.Id);
                        if (now) z.Inside.Add(p); else z.Inside.Remove(p);
                    }
                }
                CollectionAssert.AreEqual(expected, came, "frame " + f);
                events += came.Count;
                foreach (Prop p in balls) looked[p] = (p.LookedAt, p.LookedSpeed, p.LookedTime);

                foreach (Prop p in balls)
                {
                    Vector3 low = p.transform.position, high = low + Vector3.up * 0.4f, middle = (low + high) * 0.5f;
                    Field here = _world.Play.Zones.At(low, high), then = Field.None;
                    float smallest = float.MaxValue;
                    foreach (Course z in zones)
                    {
                        _world.Play.Zones.Centre(z.Id, out Vector3 centre);
                        if (!z.Holds(centre, low) && !z.Holds(centre, middle) && !z.Holds(centre, high)) continue;
                        then.Slow = Mathf.Min(then.Slow, z.Slow);
                        then.Boost = Mathf.Max(then.Boost, z.Boost);
                        then.Push += z.Push;
                        if (!float.IsNaN(z.Gravity) && z.Volume <= smallest) { smallest = z.Volume; then.HasGravity = true; then.Gravity = z.Gravity; }
                        if (!z.Water) continue;
                        var flat = new Vector2(middle.x - centre.x, middle.z - centre.z);
                        float top = centre.y + (z.Sphere ? Mathf.Sqrt(Mathf.Max(0f, z.Radius * z.Radius - flat.sqrMagnitude)) : z.Size.y * 0.5f);
                        then.Surface = then.Water ? Mathf.Max(then.Surface, top) : top;
                        then.Water = true;
                    }
                    string where = "frame " + f + ", " + p.GroupId + " at " + low.ToString("F4");
                    Assert.AreEqual(then.Pace, here.Pace, 1e-5f, where);
                    Assert.AreEqual(then.HasGravity ? then.Gravity : 1f, here.HasGravity ? here.Gravity : 1f, 1e-5f, where);
                    Assert.AreEqual(then.Water, here.Water, where);
                    Assert.AreEqual(then.Surface, here.Surface, 1e-4f, where);
                    Assert.Less((then.Push - here.Push).magnitude, 1e-4f, where);
                    if (here.Water) wet++;
                    if (here.HasGravity) pulled++;
                }
            }
            Debug.Log("Runtime: a hazard course: " + events + " came and went, " + through + " of them right through between two looks");
            Assert.Greater(balls.Count, 20, "and most are still there at the end");
            Assert.Greater(events, 100, "a course that something happens on");
            Assert.Greater(through, 0);
            Assert.Greater(wet, 50);
            Assert.Greater(pulled, 50);
        }

        /// <summary>One that is put on the far side of a zone did not go through it, and one that is hit through it did.</summary>
        [UnityTest]
        public IEnumerator WhatIsPutBeyondAZoneDidNotCrossIt()
        {
            yield return Ground("\"type\":\"flat\"");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"ball\",\"physics\":true,\"at\":[0,1,12]}");
            Play("{\"op\":\"zone\",\"id\":\"line\",\"shape\":\"box\",\"at\":[30,3,-30],\"size\":[1,6,30]}");
            Play("{\"op\":\"var\",\"name\":\"crossed\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"over\",\"event\":\"enter\",\"zone\":\"line\",\"target\":\"ball\",\"do\":[{\"act\":\"add\",\"var\":\"crossed\"}]}");
            Prop ball = _world.Props.All.Single();
            void Put(Vector3 at, Vector3 going) { ball.transform.position = ball.Body.position = at; ball.Body.linearVelocity = going; }
            Put(new Vector3(26f, 3f, -30f), Vector3.zero);
            for (int i = 0; i < 6; i++) yield return null;
            Put(new Vector3(34f, 3f, -30f), Vector3.zero);
            for (int i = 0; i < 6; i++) yield return null;
            Assert.AreEqual(0.0, _world.Play.Number("crossed"));
            Put(new Vector3(36f, 3f, -30f), new Vector3(-90f, 1f, 0f));
            for (int i = 0; i < 12; i++) yield return null;
            Assert.AreEqual(1.0, _world.Play.Number("crossed"));
        }

        // ------------------------------------------------------------------ what a rule asks (#244)

        sealed class Host : IExprHost
        {
            public readonly Dictionary<string, object> Vars = new Dictionary<string, object>();
            public readonly List<IReadOnlyList<string>> Asked = new List<IReadOnlyList<string>>();
            public Func<string, IReadOnlyList<string>, double> Answer = (f, args) => 1.0;
            public object Var(string name) => Vars.TryGetValue(name, out object v) ? v : null;
            double IExprHost.World(string function, IReadOnlyList<string> args) { Asked.Add(args); return Answer(function, args); }
        }

        const string Sum = "min(max(score, 3), clamp(lap * 2, 1, 9)) + max(1, min(score, lap), 2) > 4 and not (score == 7 or lap / 0 > 1)";

        [Test]
        public void AskingAboutNumbersLeavesNothingBehind()
        {
            var host = new Host { Vars = { ["score"] = 5.0, ["lap"] = 4.0 } };
            Expr sum = Expr.Of(Sum);
            Assert.IsTrue(sum.Valid);
            Assert.IsTrue(sum.Truth(host));
            Debug.Log("Runtime: a sum of nested min, max and clamp: " + Cost(() => sum.Truth(host), 10000));
            Assert.That(() => { sum.Truth(host); }, Is.Not.AllocatingGCMemory());
            host.Vars["score"] = 7.0;
            Assert.IsFalse(sum.Truth(host));
        }

        [Test]
        public void NamesAreTheSameEachTimeAndWorkedOutOnesAreNot()
        {
            Host one = new Host(), two = new Host();
            Expr pins = Expr.Of("standing(pins) + dist(ball, 'the hole') + count(3)");
            for (int i = 0; i < 3; i++) Assert.AreEqual(3.0, pins.Number(one));
            Assert.AreEqual(9, one.Asked.Count);
            Expr standing = Expr.Of("standing(pins)");
            Debug.Log("Runtime: standing(pins): " + Cost(() => { two.Asked.Clear(); standing.Number(two); }, 10000));
            for (int i = 0; i < 9; i++) Assert.AreSame(one.Asked[i % 3], one.Asked[i]);
            CollectionAssert.AreEqual(new[] { "ball", "the hole" }, one.Asked[1]);
            CollectionAssert.AreEqual(new[] { "3" }, one.Asked[2]);
            Assert.Throws<NotSupportedException>(() => ((IList<string>)one.Asked[0])[0] = "skittles", "nobody can change them for the next");
            two.Answer = (f, args) => f == "standing" ? 10.0 : 0.0;
            Assert.AreEqual(10.0, pins.Number(two), "another world has its own answers");
            Assert.AreEqual(3.0, pins.Number(one), "and leaves this one's as they were");
            one.Asked.Clear();

            // one that is worked out, asked for inside itself: each has its own
            Expr row = Expr.Of("count(count(lap + 1) + lap)");
            one.Asked.Clear();
            one.Vars["lap"] = 1.0;
            one.Answer = (f, args) => args[0] == "2" && one.Asked.Count < 3 ? row.Number(one) : 5.0;
            row.Number(one);
            CollectionAssert.AreEqual(new[] { "2", "2", "2", "6", "6" }, one.Asked.Take(5).Select(a => a[0]));
        }

        [Test]
        public void WhatIsNotAskedIsNotRolled()
        {
            var host = new Host { Vars = { ["score"] = 1.0, ["word"] = "blue", ["empty"] = "" } };
            Random.InitState(3);
            float next = Random.value;
            Random.InitState(3);
            Assert.IsFalse(Expr.Of("score > 2 and rand() < 2").Truth(host));
            Assert.IsTrue(Expr.Of("score == 1 or rand() < 2").Truth(host));
            Assert.AreEqual(0.0, Expr.Of("8 / 0").Number(host));
            Assert.AreEqual(1.0, Expr.Of("word == 'blue'").Number(host));
            Assert.AreEqual(0.0, Expr.Of("word + 1 > 1").Number(host), "text is nothing in a sum");
            Assert.AreEqual(1.0, Expr.Of("not empty").Number(host));
            Assert.AreEqual(1.0, Expr.Of("score == '1'").Number(host));
            Assert.AreEqual(next * 4f, Expr.Of("rand(4)").Number(host), 1e-6, "this is the first that rolled");
        }
    }
}
