using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace ImagineVR.Tests
{
    /// <summary>Finding where something is along its route: the same place as ever, without going over the whole of a long one.</summary>
    public sealed class RouteTests
    {
        static List<Vector3> Points(int count, int seed, bool repeats)
        {
            var random = new System.Random(seed);
            var points = new List<Vector3>();
            Vector3 p = Vector3.zero;
            while (points.Count < count)
            {
                points.Add(p);
                if (repeats && random.Next(5) == 0) continue;       // the same point again
                p += new Vector3((float)random.NextDouble() * 12f - 4f, (float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 12f - 4f);
            }
            return points;
        }

        /// <summary>How far along each point is, as a route has it.</summary>
        static List<float> Marks(List<Vector3> points, bool loop)
        {
            var all = new List<Vector3>(points);
            if (loop && all.Count > 2) all.Add(all[0]);
            var marks = new List<float>();
            float d = 0f;
            for (int i = 0; i < all.Count; i++)
            {
                if (i > 0) d += Vector3.Distance(new Vector3(all[i - 1].x, 0f, all[i - 1].z), new Vector3(all[i].x, 0f, all[i].z)) + 0.001f;
                marks.Add(d);
            }
            return marks;
        }

        [Test]
        public void EverythingIsWhereItWasAlongAnyRoute()
        {
            foreach (int count in new[] { 2, 3, 6, 7, 8, 9, 32, 256 })
                foreach (bool loop in new[] { false, true })
                    foreach (bool repeats in new[] { false, true })
                    {
                        List<Vector3> points = Points(count, count * 7 + (repeats ? 1 : 0), repeats);
                        var now = new Route(points, loop);
                        var was = new RuntimeAsItWas.Route(points, loop);
                        string which = count + " points" + (loop ? ", a loop" : "") + (repeats ? ", some twice" : "");
                        var random = new System.Random(5);
                        var distances = new List<float> { 0f, -0f, now.Length, -now.Length, now.Length * 2f, now.Length * 1000f, -1f, -1e6f, float.Epsilon };
                        foreach (float mark in Marks(points, loop))
                            foreach (float around in new[] { mark, mark - 1e-4f, mark + 1e-4f, mark + now.Length, mark - now.Length }) distances.Add(around);
                        while (distances.Count < 10000) distances.Add(((float)random.NextDouble() * 4f - 1.5f) * now.Length);
                        foreach (float d in distances)
                        {
                            Vector3 there = now.At(d, out Vector3 heading), before = was.At(d, out Vector3 headed);
                            if (!there.Equals(before) || !heading.Equals(headed)) Assert.Fail(which + ", at " + d.ToString("R") + ": was " + before.ToString("F5") + " towards " + headed.ToString("F5") + ", is " + there.ToString("F5") + " towards " + heading.ToString("F5"));
                        }
                    }
        }

        [Test]
        public void ALongRouteIsNotGoneOverFromItsStart()
        {
            foreach (int count in new[] { 2, 4, 6, 8, 12, 32, 256, 4096 })
            {
                List<Vector3> points = Points(count, 3, false);
                var now = new Route(points, false);
                var was = new RuntimeAsItWas.Route(points, false);
                int most = 0, all = 0;
                Route.Looks = 0;
                for (int i = 0; i <= 1000; i++)
                {
                    int before = Route.Looks;
                    now.At(now.Length * i / 1000f, out _);
                    was.At(now.Length * i / 1000f, out _);
                    most = Mathf.Max(most, Route.Looks - before);
                    all += Route.Looks - before;
                }
                Assert.LessOrEqual(most, Mathf.CeilToInt(Mathf.Log(count, 2f)), count + " points");
                float looked = was.Looks / 1001f, d = 0f;
                string cost = RuntimeCostTests.Cost(() => { d += now.Length * 0.137f; if (d > now.Length) d -= now.Length; now.At(d, out _); }, 20000);
                string old = RuntimeCostTests.Cost(() => { d += now.Length * 0.137f; if (d > now.Length) d -= now.Length; was.At(d, out _); }, 20000);
                Debug.Log("Runtime: a route of " + count + " points: was " + old + ", " + looked.ToString("0.0") + " looks; is " + cost + ", " + (all / 1001f).ToString("0.0") + " looks, at most " + most);
                Assert.That(() => { now.At(d, out _); }, Is.Not.AllocatingGCMemory());
            }
        }

        [Test]
        public void ADeckThatRisesCarriesWhatIsOnItWithoutANewRoute()
        {
            var line = new List<Vector3>();
            var along = new List<float>();
            for (int i = 0; i < 40; i++) { line.Add(new Vector3(0f, 4f, i * 5f)); along.Add(i); }
            var deck = new Ribbon(line, false, null, 4f, 5f, 0f, 0f, 4f, true);
            var route = new Route(line, false, deck, along);
            Assert.IsTrue(route.Laid);
            for (int i = 0; i < 40; i++) deck.Mid[i].y = 4f + i * 0.1f;
            for (int i = 0; i <= 200; i++)
            {
                Vector3 p = route.At(route.Length * i / 200f, out Vector3 heading);
                Assert.AreEqual(4f + p.z / 5f * 0.1f, p.y, 1e-2f, "at " + p);
                Assert.AreEqual(0.1f, heading.y, 1e-3f);
            }
        }
    }
}
