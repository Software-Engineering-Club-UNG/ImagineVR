using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Wind that pushes, lightning that is heard about and never strobes, and a day that runs.</summary>
    public class WeatherTests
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
            Wind.Reset();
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

        [UnityTest]
        public IEnumerator WindPushesALightBallTheWayItBlows()
        {
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"beach_ball\",\"at\":[0,0.5,5],\"physics\":true}");
            yield return Seconds(1.5f);
            float before = Only("ball").transform.position.x;
            Play("{\"op\":\"weather\",\"wind\":1,\"wind_dir\":90}");
            yield return Seconds(4f);
            Assert.Greater(Only("ball").transform.position.x - before, 1f);
            Assert.IsFalse(_world.Weather.IsActive, "wind alone starts nothing falling");
            Play("{\"op\":\"clear\"}");
            yield return Seconds(3f);
            Assert.AreEqual(Vector3.zero, Wind.Velocity);
        }

        [UnityTest]
        public IEnumerator LightningStrikesTheNamedThingAndNeverTwiceInAHurry()
        {
            Play("{\"op\":\"spawn\",\"id\":\"tall\",\"asset\":\"pine_tree\",\"at\":[0,0,30]}");
            Play("{\"op\":\"when\",\"id\":\"zap\",\"event\":\"lightning\",\"target\":\"tall\",\"do\":[{\"act\":\"add\",\"var\":\"n\",\"by\":1}]}");
            yield return Seconds(0.5f);
            Play("{\"op\":\"weather\",\"strike\":\"tall\"}");
            Play("{\"op\":\"weather\",\"strike\":\"tall\"}");
            Assert.AreEqual(1.0, _world.Play.Number("n"), "the second waits its turn");
            float peak = 0f, last = 0f, step = 0f;
            for (float t = 0f; t < 2f; t += Frame)
            {
                yield return null;
                float flash = _world.Weather.Storm.Flash;
                peak = Mathf.Max(peak, flash);
                step = Mathf.Max(step, flash - last);
                last = flash;
            }
            Assert.That(peak, Is.InRange(0.1f, 0.6f));
            Assert.Less(step, 0.15f, "it swells, it does not snap on");
            yield return Seconds(Storm.MinGap);
            Assert.AreEqual(2.0, _world.Play.Number("n"));
        }

        [UnityTest]
        public IEnumerator TimeRunsAndDuskIsHeardOf()
        {
            Play("{\"op\":\"when\",\"id\":\"d\",\"event\":\"dusk\",\"do\":[{\"act\":\"add\",\"var\":\"n\",\"by\":1}]}");
            Play("{\"op\":\"sky\",\"cycle\":30,\"hour\":18.5,\"t\":0.2}");
            yield return Seconds(1f);
            Assert.AreEqual(1.0, _world.Play.Number("n"));
            yield return Seconds(4f);
            Assert.Greater(_world.Sky.Current.Night, 0.7f);
            Play("{\"op\":\"sky\",\"cycle\":0}");
            float hour = _world.Sky.Hour;
            yield return Seconds(1f);
            Assert.AreEqual(hour, _world.Sky.Hour, 1e-4f);
        }

        [UnityTest]
        public IEnumerator RainWetsTheGroundAndClearingDriesIt()
        {
            Play("{\"op\":\"weather\",\"type\":\"rain\"}");
            yield return Seconds(2f);
            Assert.Greater(_world.Weather.Wet, 0.03f);
            Play("{\"op\":\"clear\"}");
            Assert.AreEqual(0f, _world.Weather.Wet);
        }
    }
}
