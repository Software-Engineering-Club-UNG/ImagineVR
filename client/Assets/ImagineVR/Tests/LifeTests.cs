using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Living things keeping company, taking fright and noticing the user, and leaving those with orders alone.</summary>
    public class LifeTests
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
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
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

        static float Apart(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

        void Spawn(string id, string asset, float x, float z, string behavior) =>
            Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"" + asset + "\",\"behavior\":\"" + behavior + "\",\"at\":[" + x + ",0," + z + "]}");

        static Creature Of(string id) => Creature.All.Single(c => c.GroupId == id);

        [Test]
        public void FellowsGiveWayWhenCloseAndCloseUpWhenFar()
        {
            var rules = new Flocking { Range = 20f, Spacing = 2f, Comfort = 3f, Separate = 1f, Align = 0.5f, Cohere = 0.5f };
            var mates = new Flocking.Mate[Flocking.Most];
            int n = Flocking.Keep(mates, 0, new Vector3(0.5f, 0f, 0f), Vector3.zero);
            Assert.Less(rules.Pull(Vector3.zero, mates, n).x, 0f, "too close");
            n = Flocking.Keep(mates, 0, new Vector3(9f, 0f, 0f), new Vector3(0f, 0f, 2f));
            Vector3 pull = rules.Pull(Vector3.zero, mates, n);
            Assert.Greater(pull.x, 0f, "left behind");
            Assert.Greater(pull.z, 0f, "falls in with the way the other goes");
            n = 0;
            for (int i = 20; i > 0; i--) n = Flocking.Keep(mates, n, new Vector3(i, 0f, 0f), Vector3.zero);
            Assert.AreEqual(Flocking.Most, n);
            Assert.LessOrEqual(mates.Max(m => m.Offset.x), Flocking.Most, "only the nearest are minded");
        }

        [UnityTest]
        public IEnumerator SheepKeepTogetherAndApart()
        {
            for (int i = 0; i < 5; i++) Spawn("s" + i, "sheep", (i - 2) * 3.5f, 20f, "wander");
            yield return Seconds(12f);
            var at = Creature.All.Select(c => c.transform.position).ToList();
            Vector3 middle = at.Aggregate(Vector3.zero, (a, b) => a + b) / at.Count;
            Assert.Less(at.Max(p => Apart(p, middle)), 12f, "a herd stays a herd");
            for (int i = 0; i < at.Count; i++)
                for (int j = i + 1; j < at.Count; j++) Assert.Greater(Apart(at[i], at[j]), 0.3f, "nobody stands inside another");
        }

        [UnityTest]
        public IEnumerator ABangScattersSheepButNotAGuard()
        {
            Spawn("sheep", "sheep", 3f, 15f, "wander");
            Spawn("guard", "knight", -3f, 15f, "guard");
            yield return Seconds(1.5f);
            Creature sheep = Of("sheep"), guard = Of("guard");
            var bang = new Vector3(0f, 0f, 15f);
            float before = Apart(sheep.transform.position, bang);
            Vector3 post = guard.transform.position;
            Sfx.Play("boom", bang);
            yield return Seconds(2.6f);
            Assert.Greater(Apart(sheep.transform.position, bang), before + 1.2f, "it ran");
            Assert.Less(Apart(guard.transform.position, post), 0.3f, "a guard holds its ground");
        }

        [UnityTest]
        public IEnumerator SomeoneStandingByLooksAtTheUser()
        {
            // "still" at a spawn is scenery; `modify` is how a living one is told to hold still
            Spawn("p", "person", 0f, 3.5f, "wander");
            Play("{\"op\":\"modify\",\"id\":\"p\",\"behavior\":\"still\"}");
            Creature someone = Creature.All[0];
            yield return Seconds(2.5f);
            Vector3 to = _head.transform.position - someone.transform.position;
            to.y = 0f;
            Assert.Less(Vector3.Angle(someone.transform.forward, to), 30f);
        }

        [UnityTest]
        public IEnumerator BirdsStayInTheAirAndNearHome()
        {
            for (int i = 0; i < 6; i++) Play("{\"op\":\"spawn\",\"id\":\"b" + i + "\",\"asset\":\"bird\",\"behavior\":\"wander\",\"at\":[" + (i - 3) + ",4,25]}");
            yield return Seconds(10f);
            foreach (Creature c in Creature.All)
            {
                Assert.Greater(c.transform.position.y, 1f);
                Assert.Less(Apart(c.transform.position, new Vector3(0f, 0f, 25f)), 30f);
            }
        }
    }
}
