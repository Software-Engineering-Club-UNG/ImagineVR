using System.Collections;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Words in the world can be read: readings stay whole, clear of a ride, and sensibly sized.</summary>
    public class ReadingTests
    {
        World _world;
        Hud _hud;
        GameObject _root, _head, _hudObject, _frame;

        [SetUp]
        public void SetUp()
        {
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            TMP_FontAsset font = Resources.Load<TMP_FontAsset>("Fonts/ImagineMono");
            _world.Init(_head.transform, font);
            _hudObject = new GameObject("TestHud");
            _hud = _hudObject.AddComponent<Hud>();
            _hud.Build(_head.transform, font, _world.Play, _world);
            _world.Play.Hud = _hud;
        }

        [TearDown]
        public void TearDown()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(_hudObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            if (_frame != null) Object.DestroyImmediate(_frame);
            foreach (ParticleSystem particles in Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None)) Object.DestroyImmediate(particles.gameObject);
        }

        static IEnumerator Settle() { for (int i = 0; i < 12; i++) yield return null; }

        [UnityTest]
        public IEnumerator AReadingIsNeverParted()
        {
            _world.Play.Gauge = "120 km/h   alt 30 m   thr 50%";
            foreach (string name in new[] { "fares", "meter", "daylight" })
                Assert.IsTrue(Statement.TryParse("{\"op\":\"var\",\"name\":\"" + name + "\",\"value\":1234,\"label\":\"The " + name + " so far\"}", out Statement s) && Apply(s));
            yield return new WaitForSeconds(0.3f);
            TextMeshPro text = _hud.Strip.GetComponentInChildren<TextMeshPro>();
            text.ForceMeshUpdate();
            string seen = new string(text.textInfo.characterInfo.Take(text.textInfo.characterCount).Select(c => c.character).ToArray());
            foreach (string reading in new[] { "120 km/h", "alt 30 m", "thr 50%", "The fares so far 1234", "The meter so far 1234", "The daylight so far 1234" })
            {
                int at = seen.IndexOf(reading, System.StringComparison.Ordinal);
                Assert.GreaterOrEqual(at, 0, reading + " in " + seen);
                Assert.AreEqual(text.textInfo.characterInfo[at].lineNumber, text.textInfo.characterInfo[at + reading.Length - 1].lineNumber, reading);
            }
        }

        bool Apply(Statement s) { _world.Apply(s); return true; }

        GameObject Slab(Vector3 at, Vector3 size)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(cube.GetComponent<Collider>());
            cube.transform.SetParent(_frame.transform, false);
            cube.transform.localPosition = at;
            cube.transform.localScale = size;
            return cube;
        }

        [Test]
        public void ThePanelStandsClearOfTheRide()
        {
            _frame = new GameObject("Ride");
            var eye = new Vector3(-0.4f, 1.2f, 0f);
            Slab(new Vector3(0f, 0.6f, 0.95f), new Vector3(1.8f, 0.6f, 0.3f));      // a dashboard, its top 0.3 below the eyes
            Slab(new Vector3(-0.4f, 0.85f, 0.55f), new Vector3(0.4f, 0.4f, 0.05f)); // and a wheel nearer than words may come
            RideView view = RideView.Of(_frame.transform, eye);
            var size = new Vector2(0.8f, 0.25f);
            view.Find(size, 1.25f, out Quaternion facing, out float distance, out float shrink);
            Assert.GreaterOrEqual(distance, RideView.Nearest);
            Assert.GreaterOrEqual(view.Room(facing, size * shrink, 1.25f), distance - 0.001f, "nothing of the ride is between the eye and any of it");
            Vector3 topMiddle = facing * new Vector3(0f, size.y * 0.5f, 1.25f);
            Assert.Less(topMiddle.y, 0f, "it stays below the way ahead");
        }

        [Test]
        public void WordsAreSizedByHowFarOffTheyAre()
        {
            const float em = 0.16f;
            Assert.AreEqual(1f, ReadableLabel.Scale(em, 6f), 0.001f, "as made in between");
            foreach (float far in new[] { 0.8f, 1.2f, 3f, 6f, 15f, 30f })
            {
                float angle = em * ReadableLabel.Scale(em, far) / far;
                Assert.That(angle, Is.InRange(ReadableLabel.Smallest - 0.001f, ReadableLabel.Largest + 0.001f), "at " + far);
            }
        }

        [UnityTest]
        public IEnumerator ALabelShrinksCloseToAndFadesAgainstTheFace()
        {
            _world.Apply(Parse("{\"op\":\"spawn\",\"id\":\"basket\",\"asset\":\"crate\",\"at\":[0,0,4],\"label\":\"Shell basket\"}"));
            yield return Settle();
            ReadableLabel label = _root.GetComponentInChildren<ReadableLabel>();
            Assert.IsNotNull(label);
            TextMeshPro text = label.GetComponent<TextMeshPro>();
            label.Face(label.transform.position - Vector3.forward * 1.2f);
            Assert.LessOrEqual(text.fontSize * 0.1f * label.transform.lossyScale.y, ReadableLabel.Largest * 1.2f + 0.001f, "not enormous from close to");
            label.Face(label.transform.position - Vector3.forward * 0.3f);
            Assert.AreEqual(0f, text.alpha, 0.01f);
        }

        static Statement Parse(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            return s;
        }
    }
}
