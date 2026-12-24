using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Whether what a picture is of can be seen in it (Visibility.cs, #270).</summary>
    public sealed class VisibilityTests
    {
        GameObject _head, _root;
        World _world;
        Camera _camera;

        [SetUp]
        public void SetUp()
        {
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _camera = _head.AddComponent<Camera>();
            _camera.fieldOfView = 70f;
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
        }

        [TearDown]
        public void TearDown()
        {
            _world.ResetEverything(0.2f);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        /// <summary>Until the ground is there and everything has grown to its size.</summary>
        IEnumerator Settled()
        {
            float end = Time.realtimeSinceStartup + 20f;
            yield return null;
            while (_world.Terrain.Busy || _world.Objects.Groups.Exists(g => g.Dirty || Mathf.Abs(g.Appear - g.AppearTarget) > 0.001f))
            {
                Assert.Less(Time.realtimeSinceStartup, end, "it never settled");
                yield return null;
            }
            yield return null;
        }

        /// <summary>How many of the combined meshes of scenery are drawn, with no stand-in left behind.</summary>
        static int Drawn()
        {
            Assert.IsNull(GameObject.Find("Seen_lighthouse"), "a stand-in was left");
            int n = 0;
            foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
                if (r.enabled && (r.name == "Solid" || r.name == "Glow")) n++;
            return n;
        }

        Visibility.Result Look(string id, int instance = -1, float yaw = 0f, float minCoverage = Visibility.MinCoverage)
        {
            _head.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            return Visibility.Measure(_world, _camera, id, instance, 640, 360, minCoverage);
        }

        const string Lighthouse = "{\"op\":\"spawn\",\"id\":\"lighthouse\",\"asset\":\"lighthouse\",\"at\":[0,0,40]}";
        const string Wall = "{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[0,0,10],\"scale\":[30,30,0.5]}";

        [UnityTest]
        public IEnumerator ALandmarkIsSeenAndTheSameOneBehindAWallIsNot()
        {
            Play(Lighthouse);
            yield return Settled();
            Visibility.Result open = Look("lighthouse");
            Assert.AreEqual(Visibility.Verdict.Seen, open.Verdict, open.Coverage + " of " + open.InFrame);
            Assert.Greater(open.Coverage, 0.9f);
            int drawn = Drawn();
            Play(Wall);
            yield return Settled();
            Visibility.Result hidden = Look("lighthouse");
            Assert.AreEqual(Visibility.Verdict.Occluded, hidden.Verdict, hidden.Coverage + " of " + hidden.InFrame);
            Assert.AreEqual(0, hidden.Visible);
            Assert.Greater(hidden.InFrame, 100);
            Assert.AreEqual(Visibility.Verdict.Seen, Look("wall").Verdict);
            Assert.AreEqual(drawn + 1, Drawn(), "everything is drawn as it was, afterwards, and the wall with it");
        }

        [UnityTest]
        public IEnumerator OffCameraAndAbsentAreNotTheSameAsHidden()
        {
            Play(Lighthouse);
            yield return Settled();
            Assert.AreEqual(Visibility.Verdict.OffCamera, Look("lighthouse", yaw: 180f).Verdict);
            Assert.AreEqual(Visibility.Verdict.Seen, Look("lighthouse", yaw: 20f).Verdict, "the camera turned, and it still in the picture");
            Assert.AreEqual(Visibility.Verdict.Absent, Look("castle").Verdict);
            Assert.AreEqual(Visibility.Verdict.Absent, Look("lighthouse", instance: 1).Verdict);
        }

        [UnityTest]
        public IEnumerator OneOfTwoOfTheSameInOneCombinedMeshIsToldFromTheOther()
        {
            // two crates of one statement, drawn as one mesh: one in the open and one behind a wall
            Play("{\"op\":\"spawn\",\"id\":\"pair\",\"asset\":\"crate\",\"at\":[-3,0,8],\"scale\":1.5,\"repeat\":2,\"step\":[6,0,0]}");
            Play("{\"op\":\"spawn\",\"id\":\"screen\",\"asset\":\"cube\",\"at\":[2,0,5],\"scale\":[4,4,0.3]}");
            yield return Settled();
            Assert.AreEqual(2, _world.Objects.Get("pair").Items.Count);
            Assert.AreEqual(Visibility.Verdict.Seen, Look("pair", instance: 0).Verdict);
            Assert.AreEqual(Visibility.Verdict.Occluded, Look("pair", instance: 1).Verdict);
            Visibility.Result both = Look("pair");
            Assert.Greater(both.Coverage, 0.25f);
            Assert.Less(both.Coverage, 0.75f, "half of the two of them");
            Assert.AreEqual(Visibility.Verdict.Occluded, Look("pair", instance: 1, minCoverage: 0.01f).Verdict, "none of it, whatever the threshold");
        }

        [UnityTest]
        public IEnumerator AThresholdOfNothingAllowsWhatIsSmall()
        {
            Play("{\"op\":\"spawn\",\"id\":\"speck\",\"asset\":\"cube\",\"at\":[0,1,60],\"scale\":0.3}");
            yield return Settled();
            Assert.AreEqual(Visibility.Verdict.Occluded, Look("speck").Verdict, "too small a part of the picture to count");
            Assert.AreEqual(Visibility.Verdict.Seen, Visibility.Measure(_world, _camera, "speck", -1, 640, 360, 0f, 0f).Verdict);
        }
    }
}
