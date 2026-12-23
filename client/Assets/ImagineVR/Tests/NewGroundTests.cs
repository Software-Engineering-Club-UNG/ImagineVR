using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The ground is replaced under what stands on it (not dug: that is SculptTests): the body, the label, the light and what is pressed go with what is seen.</summary>
    public sealed class NewGroundTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, -20f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, TMP_Settings.defaultFontAsset);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        /// <summary>Flat ground, all of it but where the things stand, which is this high.</summary>
        IEnumerator Ground(float high, string more = "")
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.3,\"regions\":[{\"material\":\"concrete\",\"at\":[0,0,8],\"size\":[24,12],\"height\":" +
                high.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"blend\":1}]" + more + "}");
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(0.6f);
        }

        /// <summary>How low and how high what is drawn of a group reaches, over the vertices near one place.</summary>
        Vector2 Drawn(string id, float x, float z)
        {
            float low = float.MaxValue, high = float.MinValue;
            foreach (MeshFilter f in _world.transform.Find("Scenery/Group_" + id).GetComponentsInChildren<MeshFilter>())
            {
                if (f.name != "Solid") continue;
                foreach (Vector3 v in f.sharedMesh.vertices)
                    if (Mathf.Abs(v.x - x) < 1f && Mathf.Abs(v.z - z) < 1f) { low = Mathf.Min(low, v.y); high = Mathf.Max(high, v.y); }
            }
            return new Vector2(low, high);
        }

        List<GameObject> Extras(string id, string name) => _world.Objects.Get(id).Extras.Where(e => e != null && e.name.StartsWith(name)).ToList();

        [UnityTest]
        public IEnumerator WhatStandsOnReplacedGroundIsSolidWhereItIsSeen()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            yield return Ground(0f);
            // one on the ground, one held up in the air, and a stack of three
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"cube\",\"at\":[-6,0,8],\"solid\":true,\"label\":\"Box\",\"light\":\"#FFCC88\"}");
            Play("{\"op\":\"spawn\",\"id\":\"shelf\",\"asset\":\"cube\",\"at\":[0,3,8],\"solid\":true,\"label\":\"Shelf\",\"light\":\"#FFCC88\"}");
            Play("{\"op\":\"spawn\",\"id\":\"pile\",\"asset\":\"cube\",\"at\":[6,0,8],\"solid\":true,\"label\":\"Pile\",\"light\":\"#FFCC88\",\"repeat\":3,\"step\":[0,1,0]}");
            Play("{\"op\":\"when\",\"id\":\"pressed\",\"event\":\"press\",\"target\":\"box\",\"do\":[{\"act\":\"add\",\"var\":\"pressed\"}]}");
            Play("{\"op\":\"var\",\"name\":\"pressed\",\"value\":0}");
            yield return Seconds(1f);
            var places = new[] { ("box", -6f, 0f, 1), ("shelf", 0f, 3f, 1), ("pile", 6f, 0f, 3) };
            var were = new Dictionary<string, List<GameObject>>();
            foreach (var (id, _, _, _) in places) were[id] = Extras(id, "");
            var hand = new GameObject("Hand");
            hand.transform.SetParent(_root.transform, false);

            foreach (float high in new[] { 0f, 4f, 0f, 6f, -2f, 4f, 0f })
            {
                yield return Ground(high);
                float ground = _world.SurfaceHeight(-6f, 8f);
                Assert.AreEqual(high, ground, 0.15f, "precondition: the ground is there");
                foreach (var (id, x, above, copies) in places)
                {
                    string what = id + " with the ground at " + high;
                    Vector2 seen = Drawn(id, x, 8f);
                    Assert.AreEqual(ground + above, seen.x, 0.02f, what + ": drawn on it");
                    CollectionAssert.AreEquivalent(were[id], Extras(id, ""), what + ": the same holders, no more and no fewer");
                    List<GameObject> solid = Extras(id, "Solid"), look = Extras(id, "Look_");
                    Assert.AreEqual(copies, solid.Count, what);
                    Assert.AreEqual(copies, look.Count, what);
                    Physics.SyncTransforms();
                    Assert.AreEqual(seen.x, solid.Min(s => s.GetComponentInChildren<Collider>().bounds.min.y), 0.02f, what + ": the bottom of its body");
                    Assert.AreEqual(seen.y, solid.Max(s => s.GetComponentInChildren<Collider>().bounds.max.y), 0.02f, what + ": the top of its body");
                    // each of a stack keeps its own height
                    List<float> bodies = solid.Select(s => s.transform.position.y - ground).OrderBy(y => y).ToList();
                    List<float> holders = look.Select(s => s.transform.position.y - ground).OrderBy(y => y).ToList();
                    for (int i = 0; i < copies; i++)
                    {
                        Assert.AreEqual(above + i, bodies[i], 0.02f, what + ": body " + i);
                        Assert.AreEqual(above + i, holders[i], 0.02f, what + ": label and light " + i);
                    }
                    Assert.AreEqual(copies, look.Sum(l => l.GetComponentsInChildren<TextMeshPro>().Length), what + ": one label each");
                    Assert.AreEqual(copies, look.Sum(l => l.GetComponents<LightSource>().Length), what + ": one light each");
                    // solid where it is seen, and nowhere else
                    Vector3 middle = new Vector3(x, (seen.x + seen.y) * 0.5f, 8f);
                    Assert.IsTrue(Physics.Raycast(new Vector3(x, seen.y + 1f, 8f), Vector3.down, out RaycastHit hit, 2f, ~0, QueryTriggerInteraction.Ignore), what);
                    Assert.AreEqual(seen.y, hit.point.y, 0.02f, what + ": its top stops a thing");
                    for (float y = -8f; y < 16f; y += 0.5f)
                        if (y > seen.y + 0.3f || y < seen.x - 0.3f)
                            Assert.IsFalse(Physics.OverlapSphere(new Vector3(x, y, 8f), 0.2f, ~0, QueryTriggerInteraction.Ignore).Any(c => c.GetComponentInParent<Hittable>() != null), what + ": something solid left at " + y);
                }
                double before = _world.Play.Number("pressed");
                hand.transform.position = new Vector3(-6f, ground + 0.5f, 6f);
                hand.transform.rotation = Quaternion.identity;
                Assert.IsTrue(_world.TryPress(hand.transform), "pressed with the ground at " + high);
                yield return null;
                Assert.AreEqual(before + 1, _world.Play.Number("pressed"));
            }
        }

        [UnityTest]
        public IEnumerator WhatLayAsleepOnItIsNotLeftInTheAir()
        {
            yield return Ground(4f);
            Play("{\"op\":\"spawn\",\"id\":\"table\",\"asset\":\"cube\",\"at\":[0,0,8],\"scale\":[2,1,2],\"solid\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"cup\",\"asset\":\"cube\",\"at\":[0,1.1,8],\"scale\":0.3,\"physics\":true}");
            Prop cup = _world.Props.All.Single(p => p.GroupId == "cup");
            for (int i = 0; i < 1500 && !cup.Body.IsSleeping(); i++) yield return null;
            Assert.IsTrue(cup.Body.IsSleeping(), "precondition: at rest");
            Assert.AreEqual(5.15f, cup.transform.position.y, 0.2f, "precondition: on the table");
            yield return Ground(0f);
            yield return Seconds(2f);
            Assert.Less(cup.Shape.bounds.min.y, 1.1f, "it came down with the table, or off it");
        }

        [UnityTest]
        public IEnumerator WhatFloatsIsSolidOnTheWaterAndAStandInsLabelStaysOverIt()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            yield return Ground(0f);
            Play("{\"op\":\"spawn\",\"id\":\"boat\",\"asset\":\"boat\",\"at\":[-6,0,8],\"solid\":true,\"label\":\"Boat\"}");
            Play("{\"op\":\"spawn\",\"id\":\"gizmo\",\"asset\":\"zorblax_qq\",\"at\":[6,0,8]}");
            Play("{\"op\":\"make\",\"name\":\"fan\",\"parts\":[{\"shape\":\"cube\",\"size\":[0.4,2,0.4],\"position\":[0,1,0]},{\"shape\":\"cube\",\"size\":[2,0.2,0.1],\"position\":[0,2,0.3],\"anim\":{\"spin\":[0,0,90]}}]}");
            Play("{\"op\":\"spawn\",\"id\":\"mill\",\"asset\":\"fan\",\"at\":[0,0,8]}");
            yield return Seconds(1f);
            Assert.AreEqual(1, Extras("gizmo", "Label").Count, "precondition: an unknown thing is a labelled block");
            Assert.AreEqual(1, Extras("mill", "Turning_").Count, "precondition: its sails are drawn apart");
            float over = Extras("gizmo", "Label")[0].transform.position.y - _world.SurfaceHeight(6f, 8f);
            foreach (string type in new[] { "ocean", "flat", "ocean" })
            {
                Play("{\"op\":\"terrain\",\"type\":\"" + type + "\",\"seed\":4,\"t\":0.3}");
                while (_world.Terrain.Generating) yield return null;
                yield return Seconds(0.6f);
                foreach (Group g in _world.Objects.Groups) if (!g.Id.StartsWith(World.Cover)) g.Dirty = true;      // drawn again, for whatever reason
                yield return null;
                yield return null;
                Assert.AreEqual(over, Extras("gizmo", "Label")[0].transform.position.y - _world.SurfaceHeight(6f, 8f), 0.02f, type);
                Assert.AreEqual(_world.SurfaceHeight(0f, 8f), Extras("mill", "Turning_")[0].transform.position.y, 0.02f, type);
                if (type == "ocean") Assert.Greater(_world.Terrain.WaterY, _world.SurfaceHeight(-6f, 8f) + 0.2f, "precondition: it is afloat");
                Placement p = _world.Objects.Get("boat").Items[0];
                float drawn = Drawn("boat", -6f, 8f).x - p.Mesh.bounds.min.y;
                Assert.AreEqual(drawn, Extras("boat", "Solid")[0].transform.position.y, 0.05f, type + ": the boat's body");
                Assert.AreEqual(drawn, Extras("boat", "Look_")[0].transform.position.y, 0.05f, type + ": the boat's label");
                Play("{\"op\":\"modify\",\"id\":\"boat\",\"label\":\"Still a boat\"}");
                Assert.AreEqual(1, Extras("boat", "Look_").Count, type + ": told again, it is the same label");
            }
        }
    }
}
