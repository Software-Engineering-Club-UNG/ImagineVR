using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What the headset can draw and tick: the triangle budget, and no garbage from a herd.</summary>
    public class PerformanceTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            Random.InitState(7);
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _world.Roads = new RoadSystem(_world);
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"size\":\"wide\",\"t\":0.2}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        int Triangles()
        {
            _world.Objects.Census(out _, out _, out int triangles);
            return triangles;
        }

        /// <summary>Is there scenery combined for the thing standing here? Every vertex carries where its own thing stands.</summary>
        bool DrawnAt(Vector3 spot)
        {
            var pivots = new List<Vector4>();
            foreach (MeshFilter filter in _root.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.name != "Solid") continue;
                filter.sharedMesh.GetUVs(2, pivots);
                foreach (Vector4 p in pivots) if (Mathf.Abs(p.x - spot.x) < 0.05f && Mathf.Abs(p.z - spot.z) < 0.05f) return true;
            }
            return false;
        }

        [UnityTest]
        public IEnumerator ACityIsWellUnderItsLimit()
        {
            Play("{\"op\":\"road\",\"id\":\"grid\",\"kind\":\"street\",\"shape\":\"grid\",\"blocks\":[4,4],\"block\":[60,46],\"lamps\":true," +
                "\"buildings\":{\"assets\":[\"office_block\",\"glass_tower\",\"apartment_block\",\"shop\",\"brownstone\",\"art_deco_tower\"],\"density\":0.95}}");
            yield return Seconds(1f);
            _world.Objects.Census(out _, out int items, out int triangles);
            Assert.Greater(items, 150, "a whole city");
            Assert.Greater(triangles, 20000);
            Assert.Less(triangles, 150000);
        }

        [UnityTest]
        public IEnumerator HeavyScatterStaysUnderTheBudgetAndWholeNearTheUser()
        {
            Play("{\"op\":\"scatter\",\"id\":\"towers\",\"asset\":\"art_deco_tower\",\"count\":250,\"scale\":0.4,\"area\":\"around\",\"radius\":[8,180]}");
            yield return Seconds(1f);
            Group towers = _world.Objects.Get("towers");
            Assert.Greater(towers.Items.Count, 100, "nothing is refused");
            Assert.Greater(towers.Items.Count * (int)(towers.Items[0].Mesh.GetIndexCount(0) / 3), ObjectSystem.MaxTriangles, "heavy enough to matter");
            Assert.LessOrEqual(Triangles(), ObjectSystem.MaxTriangles);
            Vector3 user = _head.transform.position;
            Placement far = towers.Items[0];
            foreach (Placement p in towers.Items)
            {
                float d = new Vector2(p.Position.x - user.x, p.Position.z - user.z).magnitude;
                if (d < ObjectSystem.NearAlways) Assert.IsTrue(DrawnAt(p.Position), "a hole " + d + " m away");
                if (d > new Vector2(far.Position.x, far.Position.z).magnitude) far = p;
            }
            // and when they go out there, it is there
            _head.transform.position = new Vector3(far.Position.x, 1.6f, far.Position.z);
            yield return Seconds(1f);
            Assert.IsTrue(DrawnAt(far.Position), "what was left out comes back as it is neared");
            Assert.LessOrEqual(Triangles(), ObjectSystem.MaxTriangles);
        }

        [UnityTest]
        public IEnumerator FortyHerdAnimalsTickWithoutGarbage()
        {
            for (int i = 0; i < 40; i++)
                Play("{\"op\":\"spawn\",\"id\":\"s" + i + "\",\"asset\":\"sheep\",\"behavior\":\"wander\",\"at\":[" + (i % 8 - 4) * 3 + ",0," + (10 + i / 8 * 3) + "]}");
            yield return Seconds(2f);
            Assert.AreEqual(Creature.MaxLive, Creature.All.Count, "all that may be alive at once");
            var ticks = new List<System.Action>();
            foreach (Creature c in Creature.All)
            {
                c.enabled = false;      // ticked here instead, where it can be measured
                ticks.Add((System.Action)System.Delegate.CreateDelegate(typeof(System.Action), c, "Update"));
            }
            Recorder garbage = Recorder.Get("GC.Alloc");
            garbage.FilterToCurrentThread();
            int Count(System.Action work)
            {
                garbage.enabled = false;
                garbage.enabled = true;
                work();
                garbage.enabled = false;
                return garbage.sampleBlockCount;
            }
            System.Action herd = () => { for (int i = 0; i < ticks.Count; i++) ticks[i](); };
            System.Action waste = () => System.GC.KeepAlive(new byte[64]);
            yield return null;
            Count(waste);
            yield return null;
            Assert.Greater(Count(waste), 0, "the measure sees an allocation");
            for (int f = 0; f < 72; f++) { Count(herd); yield return null; }      // first-time caches
            int allocations = 0;
            for (int f = 0; f < 144; f++)
            {
                allocations += Count(herd);
                yield return null;
            }
            Assert.AreEqual(0, allocations);
        }
    }
}
