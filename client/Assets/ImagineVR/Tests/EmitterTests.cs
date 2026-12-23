using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Smoke, fire and the like: each goes when it is over, or with the world it is in, whichever is sooner.</summary>
    public sealed class EmitterTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            Begin();
        }

        void Begin()
        {
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            if (_root != null) Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            foreach (Emitter e in All()) Object.DestroyImmediate(e.gameObject);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        static Emitter[] All() => Object.FindObjectsByType<Emitter>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        static string[] Kinds() => All().Select(e => e.Kind).OrderBy(k => k).ToArray();

        /// <summary>A rule that sets something going for so long, and what makes it do so.</summary>
        void Burn(string kind, float seconds)
        {
            Play("{\"op\":\"when\",\"id\":\"burn\",\"event\":\"signal\",\"name\":\"now\",\"do\":[{\"act\":\"fx\",\"kind\":\"" + kind + "\",\"at\":[0,0,5],\"seconds\":" + seconds + "}]}");
            int before = All().Length;
            _world.Rules.Fire("signal", new Rules.Subject { Group = "now" });
            if (All().Length == before) Emitters.Timed(_world, kind, new Vector3(0f, 0f, 5f), seconds, 1f, null);
            Assert.AreEqual(before + 1, All().Length, "precondition");
        }

        [UnityTest]
        public IEnumerator OneThatBurnsForTwoMinutesGoesWithTheWorldItIsIn()
        {
            foreach (string way in new[] { "clear", "keep", "everything", "dark", "destroyed" })
            {
                for (int round = 0; round < 20; round++)
                {
                    Burn("fire", 120f);
                    Play("{\"op\":\"fx\",\"id\":\"chimney\",\"kind\":\"smoke\",\"at\":[2,0,5]}");
                    if (round % 2 == 0) yield return null;
                    switch (way)
                    {
                        case "clear": Play("{\"op\":\"clear\"}"); break;
                        case "keep": Play("{\"op\":\"clear\",\"keep\":[\"terrain\",\"sky\",\"weather\",\"ambience\"]}"); break;
                        case "everything": Play("{\"op\":\"clear\",\"everything\":true}"); break;
                        case "dark": _world.ResetToDark(1f); break;
                        default: Object.Destroy(_root); Begin(); break;
                    }
                    if (way != "destroyed") Assert.AreEqual(0, Emitters.Count, way);     // (that one goes at the end of the frame)
                    // begun in the very same frame, one of them by the same name: theirs is the new place
                    Emitters.Timed(_world, "sparks", Vector3.zero, 120f, 1f, null);
                    Play("{\"op\":\"fx\",\"id\":\"chimney\",\"kind\":\"fountain\",\"at\":[2,0,5]}");
                    yield return null;
                    CollectionAssert.AreEqual(new[] { "fountain", "sparks" }, Kinds(), way + ", round " + round);
                    Assert.AreEqual(2, Emitters.Count, way);
                    foreach (Emitter e in All()) Assert.AreEqual(_world.transform, e.transform.parent, "none lies about outside a world");
                    Emitters.Clear(_world);
                    yield return null;
                    Assert.IsEmpty(All(), way);
                }
            }
        }

        [UnityTest]
        public IEnumerator OneThatIsLeftAloneLastsItsTime()
        {
            Emitters.Timed(_world, "smoke", new Vector3(1f, 2f, 3f), 1f, 2f, Color.red);
            Emitter e = All().Single();
            Assert.Less((e.transform.position - new Vector3(1f, 2f, 3f)).magnitude, 1e-4f);
            float t = 0f;
            for (; t < 3f && e != null; t += Frame) yield return null;
            Assert.AreEqual(1f, t, 0.05f);
            Assert.AreEqual(0, Emitters.Count);
        }

        [UnityTest]
        public IEnumerator OneWithANameIsReplacedAndRemovedByIt()
        {
            Play("{\"op\":\"fx\",\"id\":\"chimney\",\"kind\":\"smoke\",\"at\":[2,0,5]}");
            yield return null;
            Play("{\"op\":\"fx\",\"id\":\"chimney\",\"kind\":\"fire\",\"at\":[2,0,5]}");
            yield return null;      // the first goes now, and leaves the name to the second
            CollectionAssert.AreEqual(new[] { "fire" }, Kinds());
            Assert.AreEqual(1, Emitters.Count);
            Emitters.Timed(_world, "sparks", Vector3.zero, 120f, 1f, null);
            Play("{\"op\":\"remove\",\"id\":\"chimney\"}");
            yield return null;
            CollectionAssert.AreEqual(new[] { "sparks" }, Kinds(), "that one has no name to be removed by");
        }

        [UnityTest]
        public IEnumerator AnotherWorldsAreItsOwn()
        {
            Emitters.Timed(_world, "smoke", Vector3.zero, 120f, 1f, null);
            var head = new GameObject("OtherHead");
            var root = new GameObject("OtherWorld");
            World other = root.AddComponent<World>();
            other.Init(head.transform, null);
            Emitters.Timed(other, "fire", Vector3.zero, 120f, 1f, null);
            Emitters.Clear(_world);
            yield return null;
            CollectionAssert.AreEqual(new[] { "fire" }, Kinds());
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(head);
            Assert.IsEmpty(All());
            Assert.AreEqual(0, Emitters.Count);
        }
    }
}
