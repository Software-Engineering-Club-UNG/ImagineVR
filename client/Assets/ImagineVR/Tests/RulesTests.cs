using System.Collections;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>When a rule runs, in what order its actions do, and which thing an action is done to.</summary>
    public class RulesTests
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

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        double Number(string name) => _world.Play.Number(name);

        // ------------------------------------------------------------------ `start` (once, now), if it may

        // As the model writes a rule, and as the server repairs it.
        [TestCase("\"do\":[{\"act\":\"add\",\"var\":\"n\"}]")]
        [TestCase("\"target\":\"any\",\"do\":[{\"act\":\"add\",\"var\":\"n\",\"by\":1.0}]")]
        public void AStartRuleRunsOnceAndOnlyWhenItsConditionAndItsStageAllow(string rest)
        {
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"stage\",\"id\":\"one\",\"first\":true,\"next\":\"two\"}");
            Play("{\"op\":\"stage\",\"id\":\"two\"}");
            Play("{\"op\":\"when\",\"id\":\"never\",\"event\":\"start\",\"if\":\"1 == 0\"," + rest + "}");
            Assert.AreEqual(0.0, Number("n"), "its condition is false");
            Play("{\"op\":\"when\",\"id\":\"later\",\"event\":\"start\",\"stage\":\"two\"," + rest + "}");
            Assert.AreEqual(0.0, Number("n"), "it belongs to another stage");
            Play("{\"op\":\"when\",\"id\":\"now\",\"event\":\"start\",\"stage\":\"one\",\"if\":\"n == 0\"," + rest + "}");
            Assert.AreEqual(1.0, Number("n"));
            _world.Play.Set("n", 0.0);
            _world.Play.GoStage("two");
            _world.Rules.Fire("start", _world.Rules.OfPlayer());
            Assert.AreEqual(0.0, Number("n"), "`start` is when a rule arrives, and is not come back to");
            _world.Restoring = true;
            Play("{\"op\":\"when\",\"id\":\"saved\",\"event\":\"start\"," + rest + "}");
            _world.Restoring = false;
            Assert.AreEqual(0.0, Number("n"), "nor does it run for being put back");
        }
    }
}
