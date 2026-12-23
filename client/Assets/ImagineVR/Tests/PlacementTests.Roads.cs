using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What is strewn over the country keeps off the roads (#259).</summary>
    public partial class PlacementTests
    {
        const string Cross = "{'op':'road','id':'cross','kind':'street','points':[[-20,0,-50],[4,0,-10],[-6,0,44],[10,0,100]]}";
        const string Ring = "{'op':'road','id':'ring','kind':'path','shape':'ring','at':[50,0,-40],'size':[50,50],'width':4}";
        // a bridge with 8 m of room beneath it (see RoadTests.Bridge)
        static readonly string[] High =
        {
            "{'op':'terrain','type':'flat','regions':[{'at':[0,0,45],'size':[90,26],'height':-5,'level':true}]}",
            "{'op':'road','id':'span','kind':'bridge','width':8,'points':[[0,0,8],[0,3,26],[0,3,64],[0,0,82]]}",
        };

        /// <summary>Every point of what a road is laid along, from the drawing of the road and not from its measure of itself.</summary>
        static IEnumerable<Vector3> Surface(string road)
        {
            Mesh mesh = GameObject.Find("Road_" + road).GetComponent<MeshFilter>().sharedMesh;
            Vector3[] v = mesh.vertices;
            int[] t = mesh.triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                if (Vector3.Cross(b - a, c - a).normalized.y < 0.3f) continue;
                int n = Mathf.CeilToInt(Mathf.Max((b - a).magnitude, (c - a).magnitude, (c - b).magnitude) / 0.4f);
                for (int j = 0; j <= n; j++) for (int k = 0; k <= n - j; k++) yield return a + (b - a) * j / n + (c - a) * k / n;
            }
        }

        bool OnARoad(in Placement p, AssetDef def)
        {
            // points all over its foot, half a metre apart at most
            Vector3 size = Vector3.Scale(def.Bounds.size, p.Scale);
            int across = Mathf.CeilToInt(size.x / 0.5f), along = Mathf.CeilToInt(size.z / 0.5f);
            for (int i = 0; i <= across; i++)
                for (int k = 0; k <= along; k++)
                {
                    var on = new Vector3(Mathf.Lerp(def.Bounds.min.x, def.Bounds.max.x, i / (float)Mathf.Max(across, 1)) * p.Scale.x, 0f, Mathf.Lerp(def.Bounds.min.z, def.Bounds.max.z, k / (float)Mathf.Max(along, 1)) * p.Scale.z);
                    if (_world.Roads.OnAnyRoad(p.Position + p.Rotation * on, 0.1f)) return true;
                }
            return false;
        }

        /// <summary>Everything of that scatter, none of it on a road.</summary>
        List<Placement> Beside(string id, int least)
        {
            List<Placement> items = Items(id);
            Assert.GreaterOrEqual(items.Count, least, id);
            AssetDef def = Library.Asset(_world.Objects.Get(id).Asset);
            foreach (Placement p in items) Assert.IsFalse(OnARoad(p, def), id + " in the road at " + p.Position);
            return items;
        }

        [UnityTest]
        public IEnumerator WhatIsStrewnBesideARoadLeavesItsWholeWidthClear()
        {
            yield return Play(Flat, Bend, Cross, Ring);
            Do("{'op':'scatter','id':'wood','asset':'pine_tree','count':260,'radius':[4,105],'solid':true,'seed':3}");
            Do("{'op':'scatter','id':'shrubs','asset':'bush','count':200,'radius':[4,100],'solid':true,'seed':4}");
            Do("{'op':'scatter','id':'groves','asset':'oak_tree','count':60,'clusters':6,'radius':[30,80],'solid':true,'seed':5}");
            Do("{'op':'scatter','id':'orchard','asset':'cherry_tree','count':80,'arrange':'rows','radius':[10,100],'solid':true}");
            Do("{'op':'scatter','id':'pebbles','asset':'rock','count':120,'scale':[0.2,0.3],'radius':[4,100],'solid':true,'seed':6}");
            List<Placement> wood = Beside("wood", 200);
            Beside("shrubs", 180);
            Beside("groves", 25);
            Beside("orchard", 30);
            Beside("pebbles", 120);
            // there is scenery to see on either side, all the way along
            for (int x = -80; x < 80; x += 40)
                foreach (float side in new[] { -1f, 1f })
                    Assert.IsTrue(wood.Any(p => p.Position.x >= x && p.Position.x < x + 40f && Mathf.Sign(p.Position.z - Along(p.Position.x)) == side && Mathf.Abs(p.Position.z - Along(p.Position.x)) < 25f), "nothing on side " + side + " from " + x);
            // and a lorry as wide as the road drives down it, over the crossing and back round the ring
            _rigObject.transform.position = new Vector3(0f, 50f, 0f);      // (not the user, who was standing on it)
            Physics.SyncTransforms();
            int met = 0;
            foreach (string road in new[] { "bend", "cross", "ring" })
                foreach (Vector3 at in Surface(road).Where((_, i) => i % 7 == 0))
                {
                    if (!_world.Roads.OnAnyRoad(at, -0.3f)) continue;       // (its pavement and its posts)
                    met++;
                    Assert.IsFalse(Physics.CheckBox(at + Vector3.up * 1.7f, new Vector3(0.1f, 1.4f, 0.1f), Quaternion.identity, ~0, QueryTriggerInteraction.Ignore), "in the way on " + road + " at " + at);
                }
            Assert.Greater(met, 2000, "precondition");
        }

        /// <summary>Where the winding street is at this x.</summary>
        static float Along(float x)
        {
            float[] xs = { -90f, -40f, 0f, 45f, 90f }, zs = { 40f, 60f, 42f, 64f, 45f };
            int i = Mathf.Clamp(Array.FindLastIndex(xs, each => each <= x), 0, 3);
            return Mathf.Lerp(zs[i], zs[i + 1], (x - xs[i]) / (xs[i + 1] - xs[i]));
        }

        [UnityTest]
        public IEnumerator WhatIsPutOnARoadStaysOnIt()
        {
            yield return Play(Flat, Bend);
            Do("{'op':'spawn','id':'cone','asset':'road_cone','at':[0,0,42]}");
            Do("{'op':'spawn','id':'block','asset':'crate','at':[-20,0,52],'solid':true}");
            Do("{'op':'scatter','id':'slalom','asset':'road_cone','count':8,'along':[[-40,0,60],[0,0,42],[45,0,64]]}");
            Do("{'op':'scatter','id':'leaves','asset':'cube','count':60,'scale':0.05,'radius':[30,60],'seed':3}");       // what lies flat is in nobody's way
            Do("{'op':'scatter','id':'balloons','asset':'balloon','count':60,'height':[6,9],'radius':[30,60],'seed':3}");
            Do("{'op':'scatter','id':'walkers','asset':'person','count':8,'behavior':'wander','radius':[30,60],'seed':3}");
            Do("{'op':'scatter','id':'wood','asset':'pine_tree','count':150,'radius':[30,60],'solid':true,'seed':3}");
            Assert.AreEqual(new Vector3(0f, 0f, 42f), Flattened(Items("cone").Single()));
            Assert.AreEqual(new Vector3(-20f, 0f, 52f), Flattened(Items("block").Single()));
            Assert.AreEqual(8, Items("slalom").Count);
            Assert.GreaterOrEqual(Items("slalom").Count(p => _world.Roads.OnAnyRoad(p.Position, 0f)), 6);
            Assert.AreEqual(60, Items("leaves").Count);
            Assert.IsTrue(Items("leaves").Any(p => _world.Roads.OnAnyRoad(p.Position, 0f)));
            Assert.IsTrue(Items("balloons").Any(p => _world.Roads.OnAnyRoad(p.Position, 0f)));
            Beside("wood", 50);
            // something of a size is met by what drives there: it has not been moved, nor taken away by the trees that came after it
            Physics.SyncTransforms();
            Assert.IsTrue(Physics.CheckBox(new Vector3(-20f, 0.5f, 52f), Vector3.one * 0.4f));
        }

        static Vector3 Flattened(Placement p) => new Vector3(Mathf.Round(p.Position.x * 100f) / 100f, 0f, Mathf.Round(p.Position.z * 100f) / 100f);

        [UnityTest]
        public IEnumerator WhatIsLowEnoughMayStandUnderAHighBridge()
        {
            yield return Play(High);
            Assert.AreEqual(-5f, _world.Terrain.HeightAt(0f, 45f), 0.1f, "precondition");
            // the first are lower than the 7.6 m beneath the deck, the second are not
            Do("{'op':'scatter','id':'low','asset':'bush','count':120,'frame':[0,45,0],'radius':[2,12],'seed':3}");
            Do("{'op':'scatter','id':'high','asset':'pine_tree','count':60,'scale':[2,2.4],'frame':[0,45,0],'radius':[2,30],'seed':3}");
            Do("{'op':'scatter','id':'ramp','asset':'bush','count':60,'frame':[0,14,0],'radius':[2,8],'seed':3}");
            AssetDef bush = Library.Asset("bush"), pine = Library.Asset("pine_tree");
            Assert.Greater(pine.Bounds.max.y * 2f, 8f, "precondition");
            Assert.Greater(Items("low").Count(p => OnARoad(p, bush)), 10);
            Assert.Greater(Items("high").Count, 10);
            Assert.AreEqual(0, Items("high").Count(p => OnARoad(p, pine)));
            // where it comes down to the ground there is no room under it
            Assert.Greater(Items("ramp").Count, 5);
            foreach (Placement p in Items("ramp").Concat(Items("low")).Where(p => _world.Roads.OnAnyRoad(p.Position, 0f)))
                Assert.Greater(_world.Roads.Headroom(p.Position), bush.Bounds.max.y * p.Scale.y, "at " + p.Position);
            Assert.IsFalse(Items("ramp").Any(p => p.Position.z < 12f && OnARoad(p, bush)));
        }

        [UnityTest]
        public IEnumerator WhatGaveWayComesBackWhereItWentThen()
        {
            Keep();
            yield return Play(Flat, Bend, "{'op':'scatter','id':'wood','asset':'pine_tree','count':120,'radius':[10,80],'solid':true,'seed':3}",
                "{'op':'scatter','id':'shrubs','asset':'bush','count':80,'clusters':5,'radius':[20,70],'seed':4}", "{'op':'scatter','id':'orchard','asset':'cherry_tree','count':50,'arrange':'rows','radius':[10,90]}",
                // a road that comes later: what stands there by then stays, now and after a load
                Cross, "{'op':'scatter','id':'far','asset':'pine_tree','count':12,'area':'behind','radius':[70,100],'seed':9}");
            string[] ids = { "wood", "shrubs", "orchard", "far" };
            Dictionary<string, string> was = ids.ToDictionary(id => id, Stood);
            yield return Again("wood", new Vector3(30f, 0f, 30f));
            foreach (string id in ids) Assert.IsNull(Differs(was[id], Stood(id)), id + ": " + Differs(was[id], Stood(id)));
            // more of them, and once more
            Do("{'op':'modify','id':'wood','count':150}");
            Do("{'op':'modify','id':'orchard','count':30}");
            was = ids.ToDictionary(id => id, Stood);
            Beside("wood", 125);
            yield return Again("wood", new Vector3(-30f, 0f, -30f));
            foreach (string id in ids) Assert.IsNull(Differs(was[id], Stood(id)), id + ", changed: " + Differs(was[id], Stood(id)));
            // the server is told nothing of it
            StringAssert.DoesNotContain("_took", _saves.ForServer());
        }

        /// <summary>A place kept before anything gave way comes back as it was left, trees in the road and all.</summary>
        [UnityTest]
        public IEnumerator AnOlderSaveIsNotRearranged()
        {
            const string trees = "{'op':'scatter','id':'wood','asset':'pine_tree','count':120,'radius':[10,80],'seed':3}";
            yield return Play(Flat, trees);
            string was = Stood("wood");
            Sweep();
            yield return null;
            Begin();
            Keep();
            yield return Play(Flat, Bend, trees);
            Assert.IsNotNull(Differs(was, Stood("wood")), "precondition");
            Assert.IsTrue(_saves.Save("old"));
            _saves.Flush();
            string path = Path.Combine(_folder, "w-old.ndjson"), text = File.ReadAllText(path), older = System.Text.RegularExpressions.Regex.Replace(text, ",\"_took\":\"[^\"]*\"", "");
            Assert.AreNotEqual(text, older);
            File.WriteAllText(path, older);
            yield return Load("old", Vector3.zero);
            Assert.IsNull(Differs(was, Stood("wood")));
        }

        [UnityTest]
        public IEnumerator ALargeScatterCostsLittleMoreAmongManyRoads()
        {
            string Cost(string line)
            {
                Statement.TryParse(line.Replace('\'', '"'), out Statement s);
                return RuntimeCostTests.Cost(() => _world.Objects.Scatter(s), 5);
            }
            const string trees = "{'op':'scatter','id':'a','asset':'pine_tree','count':300,'radius':[8,105],'seed':3}", grass = "{'op':'scatter','id':'a','asset':'flower_patch','count':600,'radius':[8,105],'seed':3}";
            yield return Play(Flat);
            Debug.Log("Placement: no road: 300 trees " + Cost(trees) + "; 600 flowers " + Cost(grass));
            yield return Play(Bend);
            Debug.Log("Placement: one road: 300 trees " + Cost(trees) + "; 600 flowers " + Cost(grass));
            yield return Play("{'op':'road','id':'grid','kind':'street','shape':'grid','blocks':[4,4],'block':[60,46]}");
            Debug.Log("Placement: a town: 300 trees " + Cost(trees) + "; 600 flowers " + Cost(grass));
        }
    }
}
