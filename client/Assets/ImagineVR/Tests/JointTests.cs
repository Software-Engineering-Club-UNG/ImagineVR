using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>`joint`: what hangs, turns, slides and snaps, and what becomes of a joint when its ends go.</summary>
    public class JointTests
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

        Prop Only(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            Assert.Fail("no prop " + id);
            return null;
        }

        float FromPoint(string id, float x, float y, float z) =>
            Vector3.Distance(Only(id).transform.position, new Vector3(x, _world.SurfaceHeight(x, z) + y, z));

        void Ball(string joint)
        {
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[0,3,6],\"scale\":0.4,\"physics\":true}");
            Play(joint);
        }

        [UnityTest]
        public IEnumerator ARopeHoldsWhatHangsFromItAndIsDrawn()
        {
            Ball("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":[2,5,6],\"length\":2}");
            yield return Seconds(4f);
            Assert.AreEqual(1, _world.Joints.Holding("r"));
            Assert.Less(FromPoint("ball", 2, 5, 6), 2.5f);
            Assert.Greater(Only("ball").transform.position.y, 2f);
            Transform cords = _root.transform.Find("Cords");
            Assert.IsNotNull(cords);
            Assert.IsTrue(cords.GetComponent<MeshRenderer>().enabled);
        }

        [UnityTest]
        public IEnumerator SceneryThatIsJoinedIsMadeLooseAndAWeldHoldsIt()
        {
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"cube\",\"at\":[0,2,6],\"scale\":0.5}");
            Play("{\"op\":\"joint\",\"id\":\"w\",\"kind\":\"weld\",\"a\":\"box\"}");
            float y = Only("box").transform.position.y;
            yield return Seconds(1.5f);
            Assert.AreEqual(y, Only("box").transform.position.y, 0.05f);
            Assert.AreEqual(0, _world.Objects.Get("box").Items.Count);
        }

        [UnityTest]
        public IEnumerator AChainIsMadeOfSeveralPiecesAndAJointWaitsForItsThing()
        {
            Play("{\"op\":\"joint\",\"id\":\"c\",\"kind\":\"rope\",\"a\":\"link\",\"to\":[0,5,6]}");
            Assert.AreEqual(0, _world.Joints.Holding("c"));
            Play("{\"op\":\"spawn\",\"id\":\"link\",\"asset\":\"sphere\",\"at\":[0,4.5,6],\"scale\":0.2,\"physics\":true,\"repeat\":4,\"step\":[0,-0.5,0]}");
            yield return Seconds(2f);
            Assert.AreEqual(4, _world.Joints.Holding("c"));
            foreach (Prop p in _world.Props.All) Assert.Greater(p.transform.position.y, 2f);
        }

        [UnityTest]
        public IEnumerator AWeakJointSnapsAndARuleHearsIt()
        {
            Play("{\"op\":\"var\",\"name\":\"snaps\",\"value\":0}");
            Play("{\"op\":\"when\",\"event\":\"snap\",\"target\":\"r\",\"do\":[{\"act\":\"add\",\"var\":\"snaps\",\"by\":1}]}");
            Ball("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":[0,4,6],\"strength\":5}");
            Only("ball").Body.mass = 100f;
            yield return Seconds(2f);
            Assert.AreEqual(0, _world.Joints.Holding("r"));
            Assert.AreEqual(1.0, _world.Play.Number("snaps"), 0.01);
        }

        [UnityTest]
        public IEnumerator ResetMendsASnappedJointAndRemoveAndClearTakeItAway()
        {
            Ball("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":[0,4,6]}");
            yield return Seconds(0.5f);
            _world.Play.Reset("ball", 0f);
            yield return Seconds(0.5f);
            Assert.AreEqual(1, _world.Joints.Holding("r"), "made again with the thing");
            Assert.AreEqual(1, Only("ball").Joined);

            Play("{\"op\":\"remove\",\"id\":\"ball\"}");
            yield return Seconds(0.2f);
            Assert.AreEqual(0, _world.Joints.Count);

            Ball("{\"op\":\"joint\",\"id\":\"r\",\"a\":\"ball\"}");
            Play("{\"op\":\"clear\"}");
            yield return Seconds(0.2f);
            Assert.AreEqual(0, _world.Joints.Count);
        }

        [UnityTest]
        public IEnumerator ARuleCutsAJointByItsId()
        {
            Ball("{\"op\":\"joint\",\"id\":\"latch\",\"kind\":\"weld\",\"a\":\"ball\"}");
            Play("{\"op\":\"when\",\"event\":\"start\",\"do\":[{\"act\":\"remove\",\"target\":\"latch\",\"delay\":0.5}]}");
            yield return Seconds(1.5f);
            Assert.AreEqual(0, _world.Joints.Count);
            Assert.Less(Only("ball").transform.position.y, 2f, "it fell");
        }

        [UnityTest]
        public IEnumerator ASliderMotorGoesTheWayItsAxisPoints()
        {
            Play("{\"op\":\"spawn\",\"id\":\"lift\",\"asset\":\"cube\",\"at\":[0,1,6],\"scale\":0.5,\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"s\",\"kind\":\"slider\",\"a\":\"lift\",\"axis\":\"y\",\"limits\":[0,2],\"motor\":1}");
            float y = Only("lift").transform.position.y;
            yield return Seconds(1.2f);
            Assert.Greater(Only("lift").transform.position.y, y + 0.7f);
        }

        [UnityTest]
        public IEnumerator AHingeMotorTurnsAndStaysOnItsPivot()
        {
            Play("{\"op\":\"spawn\",\"id\":\"sail\",\"asset\":\"cube\",\"at\":[0,3,6],\"scale\":[2,0.2,0.2],\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"h\",\"kind\":\"hinge\",\"a\":\"sail\",\"axis\":\"z\",\"motor\":90}");
            Vector3 at = Only("sail").transform.position;
            yield return Seconds(1f);
            Assert.Greater(Quaternion.Angle(Quaternion.identity, Only("sail").transform.rotation), 45f);
            Assert.Less(Vector3.Distance(Only("sail").transform.position, at), 0.2f);
        }
    }
}
