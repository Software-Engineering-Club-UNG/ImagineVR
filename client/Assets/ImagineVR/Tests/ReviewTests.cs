using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Where two features meet: ground, joints and pictures.</summary>
    public class ReviewTests
    {
        const float Frame = 1f / 72f;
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

        // A post of scenery removed by a rule lets go of what was tied to it.
        [UnityTest]
        public IEnumerator ARopeLetsGoWhenARuleRemovesItsPost()
        {
            yield return GroundMade();
            Play("{\"op\":\"spawn\",\"id\":\"post\",\"asset\":\"cube\",\"at\":[0,0,6],\"scale\":[0.3,5,0.3]}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[1,3,6],\"scale\":0.4,\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":\"post\"}");
            yield return Seconds(0.5f);
            Assert.AreEqual(1, _world.Joints.Count, "precondition: hung");
            Play("{\"op\":\"when\",\"event\":\"start\",\"do\":[{\"act\":\"remove\",\"target\":\"post\"}]}");
            yield return Seconds(2f);
            Assert.IsNull(_world.Objects.Get("post"), "precondition: the post is gone");
            Assert.AreEqual(0, _world.Joints.Count, "the rope still hangs from nothing");
        }

        // A joint makes props of still scenery: a painting stays painted.
        [UnityTest]
        public IEnumerator APaintedWallKeepsItsPictureWhenJoined()
        {
            Assume.That(Pictures.Supported, "no graphics device");
            var server = Pictures.Server;
            Pictures.Server = null;
            yield return GroundMade();
            Play("{\"op\":\"spawn\",\"id\":\"art\",\"asset\":\"cube\",\"at\":[0,2,4],\"scale\":[1,1,0.1],\"image_url\":\"http://s/v1/gen/abc\"}");
            yield return Seconds(1f);
            Play("{\"op\":\"joint\",\"id\":\"w\",\"kind\":\"weld\",\"a\":\"art\"}");
            yield return Seconds(0.5f);
            int shown = 0;
            foreach (MeshRenderer r in _root.GetComponentsInChildren<MeshRenderer>())
                if (r.enabled && r.gameObject.name == "Picture") shown++;
            Pictures.Server = server;
            Assert.AreEqual(1, shown, "the painting is blank");
        }

        // Ground moved under the user carries them: no jerk of the view, and the whole height asked for.
        [UnityTest]
        public IEnumerator GroundRaisedOrDugUnderTheUserCarriesThemSmoothly()
        {
            yield return GroundMade();
            var rigObject = new GameObject("Rig");
            var rig = rigObject.AddComponent<Rig>();
            rig.Build();
            _world.Head = rig.Head;
            var vehicle = rigObject.AddComponent<Vehicle>();
            vehicle.Init(rig, _world, null);
            _world.Vehicle = vehicle;
            yield return Seconds(0.5f);
            foreach (var (mode, goal) in new[] { ("raise", 6f), ("dig", 0f) })
            {
                Play("{\"op\":\"sculpt\",\"mode\":\"" + mode + "\",\"at\":[0,0,0],\"radius\":6,\"depth\":6}");
                float last = rig.transform.position.y, most = 0f;
                for (int i = 0; i < 72 * 8; i++)
                {
                    yield return null;
                    most = Mathf.Max(most, Mathf.Abs(rig.transform.position.y - last));
                    last = rig.transform.position.y;
                }
                Assert.AreEqual(goal, _world.SurfaceHeight(0f, 0f), 0.2f, mode + ": the whole height");
                Assert.AreEqual(goal, last, 0.25f, mode + ": the user went with it");
                Assert.Less(most, 0.1f, mode + ": no jerk");
                Assert.Less(new Vector2(rig.Head.position.x, rig.Head.position.z).magnitude, 0.1f, mode + ": not pushed aside");
            }
            _world.Vehicle = null;
            _world.Head = _head.transform;
            Object.DestroyImmediate(rigObject);
        }
    }
}
