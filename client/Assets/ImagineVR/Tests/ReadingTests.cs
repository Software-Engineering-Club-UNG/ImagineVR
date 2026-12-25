using System.Collections;
using System.Collections.Generic;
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

        // ------------------------------------------------------------------ clocks

        static readonly System.Text.RegularExpressions.Regex Bold = new System.Text.RegularExpressions.Regex("<b>([^<#]*)</b>");

        void Line(string line) => Apply(Parse(line));

        /// <summary>One clock, on the strip and on a board, with nothing else going on that would have either drawn again.</summary>
        void Clock(double value, double rate)
        {
            Line("{\"op\":\"var\",\"name\":\"clock\",\"value\":" + value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"rate\":" + rate.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"min\":0,\"as\":\"time\",\"label\":\"Time\"}");
            Line("{\"op\":\"hud\",\"board\":{\"id\":\"wall\",\"show\":[\"clock\"]}}");
        }

        static string Reads(TextMeshPro text) => Bold.Match(text.text ?? "").Groups[1].Value;
        TextMeshPro Board => _root.transform.Find("Board_wall").GetComponentInChildren<TextMeshPro>();

        /// <summary>A board is read from where the user stood when they asked for it, whichever way they looked: its writing is towards them, the right way round, and before its panel.</summary>
        [UnityTest]
        public IEnumerator ABoardIsReadFromWhereTheUserStood([Values(0f, 90f, 200f)] float yaw)
        {
            Line("{\"op\":\"var\",\"name\":\"score_frame\",\"value\":1,\"label\":\"Frame\"}");
            Line("{\"op\":\"var\",\"name\":\"pins_left\",\"value\":10}");
            Line("{\"op\":\"hud\",\"frame\":[2,3," + yaw + "],\"board\":{\"id\":\"wall\",\"at\":[0,2,10],\"title\":\"LANE 7\",\"show\":[\"score_frame\",\"pins_left\"]}}");
            for (float until = Time.realtimeSinceStartup + 3f; string.IsNullOrEmpty(Board.text) && Time.realtimeSinceStartup < until;) yield return null;
            Vector3 eye = new Vector3(2f, 1.7f, 3f), way = Board.transform.position - eye;
            Assert.AreEqual(10f, new Vector2(way.x, way.z).magnitude, 0.1f, "ten metres in front of them");
            Assert.Greater(Vector3.Dot(way.normalized, Board.transform.forward), 0.95f, "they see its back");
            Transform panel = Board.transform.parent.GetComponentInChildren<MeshFilter>().transform == Board.transform ? Board.transform.parent.Find("Quad") : Board.transform.parent.GetComponentInChildren<MeshFilter>().transform;
            Assert.Less(Vector3.Dot(Board.transform.position - panel.position, way.normalized), 0f, "the panel is before the writing");
            StringAssert.Contains("LANE 7", Board.text);
            Board.ForceMeshUpdate();
            Assert.Greater(Board.textInfo.lineInfo[0].lineHeight, 0.2f, "from ten metres off it can't be read");
            Assert.IsFalse(Board.isTextOverflowing, "it does not fit on its panel");
            Assert.AreEqual(3, Board.textInfo.lineCount);
            StringAssert.Contains("FRAME  <b>1</b>", Board.text);
            StringAssert.DoesNotContain("SCORE", Board.text, "its own name, and not the one that the rules have for it");
            StringAssert.Contains("PINS LEFT  <b>10</b>", Board.text);
        }

        /// <summary>Each thing the strip and the board have said in turn, over so much time gone by in steps of these sizes.</summary>
        IEnumerator Watch(List<string> strip, List<string> board, float seconds, params float[] steps)
        {
            float from = Time.time;
            for (int i = 0; Time.time - from < seconds; i++)
            {
                Time.captureDeltaTime = steps[i % steps.Length];
                yield return null;
                if (_hud.Strip.gameObject.activeSelf) Note(strip, Reads(_hud.Strip.GetComponentInChildren<TextMeshPro>()));
                Note(board, Reads(Board));
            }
            Time.captureDeltaTime = 0f;

            static void Note(List<string> said, string now) { if (now.Length > 0 && (said.Count == 0 || said[said.Count - 1] != now)) said.Add(now); }
        }

        [UnityTest]
        public IEnumerator ACountdownShowsItsLastSecondAndStopsAtNothing([Values(false, true)] bool uneven)
        {
            // (what the rule does draws nothing again, so that the clock alone is what has it drawn)
            int fired = 0;
            _world.Play.Spoke += (id, text, voice) => fired++;
            Clock(2, -1);
            Line("{\"op\":\"when\",\"id\":\"out\",\"event\":\"becomes\",\"test\":\"clock <= 0\",\"do\":[{\"act\":\"narrate\",\"text\":\"Out of time\"}]}");
            var strip = new List<string>();
            var board = new List<string>();
            yield return Watch(strip, board, 4f, uneven ? new[] { 0.013f, 0.27f, 0.04f, 0.19f } : new[] { 0.2f });
            CollectionAssert.AreEqual(new[] { "0:02", "0:01", "0:00" }, strip, "on the strip");
            CollectionAssert.AreEqual(new[] { "0:02", "0:01", "0:00" }, board, "on the board");
            Assert.AreEqual(1, fired, "it ran out once");
        }

        [UnityTest]
        public IEnumerator ACountUpStartsAtNothingAndShowsASecondOnceOneHasGone()
        {
            Clock(0, 1);
            var strip = new List<string>();
            var board = new List<string>();
            yield return Watch(strip, board, 0.7f, 0.1f);
            CollectionAssert.AreEqual(new[] { "0:00" }, strip);
            CollectionAssert.AreEqual(new[] { "0:00" }, board);
            yield return Watch(strip, board, 0.8f, 0.1f);
            CollectionAssert.AreEqual(new[] { "0:00", "0:01" }, strip);
            CollectionAssert.AreEqual(new[] { "0:00", "0:01" }, board);
        }

        [UnityTest]
        public IEnumerator MinutesAndHoursAreCountedAfterTheSecondIsRounded()
        {
            foreach ((double value, double rate, string[] said) in new[]
            {
                (3600.0, 0.0, new[] { "1:00:00" }),
                (86400.0, 0.0, new[] { "24:00:00" }),
                (3599.5, -1.0, new[] { "1:00:00", "59:59" }),
                (3599.5, 1.0, new[] { "59:59", "1:00:00" }),
                (60.5, -1.0, new[] { "1:01", "1:00" }),
                (59.5, 1.0, new[] { "0:59", "1:00" }),
            })
            {
                Clock(value, rate);
                var strip = new List<string>();
                var board = new List<string>();
                Time.captureDeltaTime = 0.11f;
                yield return null;
                yield return null;
                yield return Watch(strip, board, 0.8f, 0.11f);
                // (the first of them may have been said while it settled)
                CollectionAssert.AreEqual(said, strip, value + " at " + rate + ", on the strip");
                CollectionAssert.AreEqual(said, board, value + " at " + rate + ", on the board");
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
