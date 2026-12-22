using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>`sculpt`: the drawn ground, the solid ground and the heights asked of it change together, and stay changed.</summary>
    public class SculptTests
    {
        const float Frame = 1f / 72f;
        const string Hole = "{\"op\":\"sculpt\",\"mode\":\"dig\",\"at\":[0,0,7.5],\"radius\":5,\"depth\":2}";
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _world.Roads = new RoadSystem(_world);
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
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

        IEnumerator GroundMade()
        {
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            yield return Seconds(0.5f);
        }

        /// <summary>Where a ray from above meets the solid ground, or NaN where there is none.</summary>
        static float Solid(float x, float z)
        {
            foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(x, 40f, z), Vector3.down, 80f))
                if (hit.collider.name == "TerrainCollider") return hit.point.y;
            return float.NaN;
        }

        /// <summary>The collider is made on a worker: waits until it agrees with the heights here.</summary>
        IEnumerator SolidAgrees(float x, float z)
        {
            for (int i = 0; i < 900; i++)
            {
                if (Mathf.Abs(Solid(x, z) - _world.Terrain.SolidHeightAt(x, z)) < 0.05f) yield break;
                yield return null;
            }
            Assert.Fail("solid ground at " + x + "," + z + " is " + Solid(x, z) + ", asked " + _world.Terrain.SolidHeightAt(x, z));
        }

        [UnityTest]
        public IEnumerator AHoleIsStillThereAndSolidWhenTheUserComesBack()
        {
            yield return GroundMade();
            Play(Hole);
            yield return Seconds(0.2f);
            Assert.Less(_world.Terrain.HeightAt(0f, 7.5f), -1.5f);
            Assert.AreEqual(0f, _world.Terrain.HeightAt(30f, 30f), 0.01f, "only what was touched moved");
            yield return SolidAgrees(0f, 7.5f);
            Assert.Less(Solid(0f, 7.5f), -1.5f);

            _head.transform.position = new Vector3(0f, 1.6f, 100f);
            yield return SolidAgrees(0f, 100f);
            yield return Seconds(0.5f);
            Assert.IsFalse(float.IsNaN(Solid(0f, 100f)), "ground under the user far away");

            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            yield return SolidAgrees(0f, 7.5f);
            yield return Seconds(0.5f);
            Assert.Less(Solid(0f, 7.5f), -1.5f);

            // a second change to ground whose collider has already been made and swapped more than once
            Play(Hole);
            yield return Seconds(0.2f);
            yield return SolidAgrees(0f, 7.5f);
            Assert.Less(Solid(0f, 7.5f), -3f);
        }

        [UnityTest]
        public IEnumerator TheDrawnMeshFollowsAndClearPutsItBack()
        {
            yield return GroundMade();
            Play(Hole);
            yield return Seconds(0.2f);
            Assert.Less(Deepest(), -1.5f);
            Play("{\"op\":\"clear\",\"keep\":[\"terrain\",\"sky\"]}");
            yield return Seconds(0.2f);
            Assert.AreEqual(0f, Deepest(), 0.01f);
            Assert.AreEqual(0f, _world.Terrain.HeightAt(0f, 7.5f), 0.01f);
            yield return SolidAgrees(0f, 7.5f);
        }

        float Deepest()
        {
            float low = 0f;
            foreach (MeshFilter filter in _root.GetComponentsInChildren<MeshFilter>())
                if (filter.name == "Terrain")
                    foreach (Vector3 v in filter.sharedMesh.vertices) low = Mathf.Min(low, v.y);
            return low;
        }

        [UnityTest]
        public IEnumerator GroundRaisedUnderAPropCarriesItUp()
        {
            yield return GroundMade();
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"cube\",\"at\":[0,0.2,7.5],\"physics\":true}");
            yield return Seconds(2f);
            Play("{\"op\":\"sculpt\",\"mode\":\"raise\",\"at\":[0,0,7.5],\"radius\":6,\"depth\":1.5}");
            yield return Seconds(2f);
            Prop box = null;
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == "box") box = p;
            Assert.IsNotNull(box);
            Vector3 at = box.transform.position;
            Assert.Greater(box.Shape.bounds.min.y, _world.Terrain.SolidHeightAt(at.x, at.z) - 0.15f);
        }

        [UnityTest]
        public IEnumerator ARoadIsNotUndermined()
        {
            yield return GroundMade();
            Play("{\"op\":\"road\",\"id\":\"high_street\",\"points\":[[-20,0,12],[20,0,12]]}");
            Play("{\"op\":\"sculpt\",\"mode\":\"dig\",\"at\":[0,0,12],\"radius\":6,\"depth\":3}");
            yield return Seconds(0.2f);
            Assert.AreEqual(0f, _world.Terrain.HeightAt(0f, 12f), 0.05f);
        }

        [UnityTest]
        public IEnumerator AnExplosionLeavesAHollowThatDoesNotDeepenForEver()
        {
            yield return GroundMade();
            for (int i = 0; i < 20; i++)
            {
                _world.Terrain.Crater(new Vector3(0f, 0f, 7.5f), 5f);
                yield return null;
            }
            yield return Seconds(0.2f);
            float h = _world.Terrain.HeightAt(0f, 7.5f);
            Assert.Less(h, -0.2f);
            Assert.Greater(h, -TerrainData.CraterDeepest - 0.01f);
        }
    }
}
