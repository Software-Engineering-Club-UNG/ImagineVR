using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// An asset is made twice: roughly at once, and in detail a little later. The lines are what the
    /// server sends (tests/test_refine.py writes the file and fails when it is out of date), a rough
    /// one and then its detailed one. The second must look different and do the same.
    /// </summary>
    public sealed class RefineTests
    {
        GameObject _root, _head;
        World _world;
        string[] _lines;

        [SetUp]
        public void SetUp()
        {
            _lines = File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR/Tests/Refined.txt"));
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        AssetDef Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
            return Library.FindAsset(s.Str("name", s.Str("asset", "")));
        }

        static string Does(AssetDef d) => string.Join(" ", d.Category, d.Drive, d.HasSeat, d.Seat, d.Health, d.Climb, d.StrikePower, d.StrikeLoft, d.Holdable, d.Tool, d.Behavior,
            d.HasMuzzle, d.ShotSound, d.FireEvery, d.Automatic, d.ShotSpeed, d.Damage, d.Magazine, d.Blast, d.Hitscan, d.Recoil);

        [Test]
        public void TheDetailedOneDoesWhatTheRoughOneDid()
        {
            Assert.AreEqual(8, _lines.Length);
            for (int i = 0; i < _lines.Length; i += 2)
            {
                AssetDef rough = Play(_lines[i]);
                string did = Does(rough);
                int vertices = rough.Mesh.vertexCount;
                AssetDef fine = Play(_lines[i + 1]);
                Assert.AreEqual(rough.Id, fine.Id);
                Assert.AreNotEqual(vertices, fine.Mesh.vertexCount, fine.Id + " is drawn in detail");
                Assert.AreEqual(did, Does(fine), fine.Id);
            }
        }

        [UnityTest]
        public IEnumerator ItsShotsHurtAsMuch()
        {
            foreach (string line in _lines) Play(line);
            Play("{\"op\":\"spawn\",\"id\":\"pole\",\"asset\":\"beanpole\",\"health\":12,\"at\":[0,0,9]}");
            yield return null;
            yield return new WaitForFixedUpdate();
            Health pole = null;
            foreach (Health h in Object.FindObjectsByType<Health>(FindObjectsSortMode.None)) if (h.Max == 12f) pole = h;
            Assert.IsNotNull(pole);
            _world.Props.Fire(new Vector3(0f, 0.6f, 0f), Vector3.forward, Color.red, Library.FindAsset("zapper"));
            Assert.AreEqual(9f, pole.Hp, "a shot takes three, at once, as the rough one's did");
        }
    }
}
