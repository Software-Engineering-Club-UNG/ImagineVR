using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Sitting in a ride: the way ahead is clear and there is something round the rider. Rays are cast
    /// from the rider's eyes at the faces that would be drawn from there.
    /// </summary>
    public class CockpitTests
    {
        GameObject _head, _root, _rigObject;
        World _world;
        Rig _rig;
        Vehicle _vehicle;

        [SetUp]
        public void SetUp()
        {
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, _rig.Head);
            _vehicle.Init(_rig, _world, terminal);
            _world.Vehicle = _vehicle;
        }

        [TearDown]
        public void TearDown()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        /// <summary>How far to the first face drawn along the ray, or infinity.</summary>
        static float Seen(Mesh mesh, Vector3 from, Vector3 way)
        {
            Vector3[] v = mesh.vertices;
            int[] t = mesh.GetTriangles(0);
            float nearest = float.PositiveInfinity;
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], ab = v[t[i + 1]] - a, ac = v[t[i + 2]] - a, p = Vector3.Cross(way, ac), s = from - a;
                float det = Vector3.Dot(ab, p);
                if (Vector3.Dot(Vector3.Cross(ab, ac), way) >= 0f || Mathf.Abs(det) < 1e-9f) continue;
                float u = Vector3.Dot(s, p) / det;
                Vector3 q = Vector3.Cross(s, ab);
                float w = Vector3.Dot(way, q) / det, d = Vector3.Dot(ac, q) / det;
                if (u >= 0f && w >= 0f && u + w <= 1f && d > 0.001f) nearest = Mathf.Min(nearest, d);
            }
            return nearest;
        }

        static Vector3 Way(float down, float right) => Quaternion.Euler(down, right, 0f) * Vector3.forward;

        static string Ahead(AssetDef def, Vector3 eyes)
        {
            foreach (float yaw in new[] { -5f, 0f, 5f })
                foreach (float down in new[] { 0f, 3f })
                {
                    float d = Seen(def.Mesh, eyes, Way(down, yaw));
                    if (!float.IsInfinity(d)) return def.Id + " has its own body " + d.ToString("F2") + " m ahead (yaw " + yaw + ", down " + down + ")";
                }
            return null;
        }

        [Test]
        public void EveryLibraryVehicleLooksOutClearlyFromInsideSomething()
        {
            var wrong = new List<string>();
            int count = 0;
            foreach (AssetDef def in Library.AssetList)
            {
                if (def.Category != "vehicles" || def.Made) continue;
                count++;
                Assert.IsNotNull(def.Mesh);
                if (!def.HasSeat) { wrong.Add(def.Id + " has no seat"); continue; }
                string ahead = Ahead(def, def.Seat);
                if (ahead != null) wrong.Add(ahead);
                bool near = false;
                for (float down = 10f; down <= 70f && !near; down += 5f)
                    for (float yaw = -45f; yaw <= 45f && !near; yaw += 5f) near = Seen(def.Mesh, def.Seat, Way(down, yaw)) < 2.5f;
                if (!near) wrong.Add(def.Id + " shows nothing of itself close by");
            }
            Assert.Greater(count, 20);
            Assert.IsEmpty(wrong, string.Join("; ", wrong));
        }

        /// <summary>Gets on something invented and says where the eyes are, in its own space.</summary>
        Vector3 Board(string name, string kind, string parts, out AssetDef def)
        {
            Play("{\"op\":\"make\",\"name\":\"" + name + "\",\"kind\":\"" + kind + "\",\"parts\":[" + parts + "]}");
            Play("{\"op\":\"ride\",\"asset\":\"" + name + "\"}");
            def = Library.FindAsset(name);
            Transform visual = _rig.transform.Find("Vehicle_" + name);
            Assert.IsNotNull(visual, name);
            return visual.InverseTransformPoint(_rig.Head.position);
        }

        [Test]
        public void ASolidInventionIsNotSatInsideOf()
        {
            Vector3 eyes = Board("brick", "vehicle", "{\"shape\":\"cube\",\"position\":[0,1.1,0],\"scale\":[2,1.6,3],\"color\":\"#3080D0\"}", out AssetDef def);
            Assert.Greater(eyes.y, def.Bounds.max.y + 0.1f);
            Assert.IsNull(Ahead(def, eyes));
        }

        [Test]
        public void APanelInFrontIsSeenOverAndABarIsGivenToHold()
        {
            Vector3 eyes = Board("tub", "vehicle",
                "{\"shape\":\"cube\",\"position\":[0,0.45,0],\"scale\":[1.3,0.6,2.2],\"color\":\"#D0202A\"}," +
                "{\"shape\":\"cube\",\"position\":[0,0.85,0.95],\"scale\":[1.2,0.5,0.3],\"color\":\"#F2C020\"}," +
                "{\"shape\":\"cube\",\"position\":[0,0.6,-0.4],\"scale\":[1,0.3,0.6],\"color\":\"#202028\",\"role\":\"seat\"}", out AssetDef def);
            Assert.IsNull(Ahead(def, eyes));
            Assert.IsTrue(float.IsInfinity(Seen(def.Mesh, eyes, Way(14f, 0f))), "the yellow panel is below the view ahead");
            Assert.IsNotNull(_rig.transform.Find("Vehicle_tub/GrabBar"));
        }

        [Test]
        public void AGlassCabinIsSatInAsTheMakerMeant()
        {
            Vector3 eyes = Board("bubble", "vehicle",
                "{\"shape\":\"cube\",\"position\":[0,0.5,0],\"scale\":[1.6,0.5,3],\"color\":\"#C81E1E\"}," +
                "{\"shape\":\"cube\",\"position\":[0,1.1,0],\"scale\":[1.4,0.7,1.6],\"color\":\"#16242E\",\"finish\":\"glass\"}", out AssetDef def);
            Assert.Less(eyes.y, def.Bounds.max.y, "inside the glass, not on the roof");
        }
    }
}
