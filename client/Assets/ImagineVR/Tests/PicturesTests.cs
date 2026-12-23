using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Generated pictures without a network: with no server set nothing is fetched, and the test
    /// hands the texture over itself.
    /// </summary>
    public class PicturesTests
    {
        const string Wall = "{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[0,0,4],\"scale\":[4,3,0.2],\"image_url\":\"http://elsewhere.example/v1/gen/abc123\"}";
        GameObject _root, _head;
        World _world;
        ImagineSettings _server;

        [SetUp]
        public void SetUp()
        {
            Assume.That(Pictures.Supported, "no graphics device to run the shaders on");
            _server = Pictures.Server;
            Pictures.Server = null;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            if (_root == null) return;
            Pictures.Server = _server;
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        [Test]
        public void OnlyTheKeyOfAPictureAddressIsUsed()
        {
            Assert.AreEqual("abc123", Pictures.KeyOf("http://elsewhere.example/v1/gen/abc123"));
            foreach (string bad in new[] { null, "", "http://x/v1/audio/abc", "http://x/v1/gen/", "http://x/v1/gen/a/b", "http://x/v1/gen/a?u=//y", "http://x/v1/gen/..", "http://x/v1/gen/" + new string('a', 41) })
                Assert.IsNull(Pictures.KeyOf(bad), bad);
        }

        [Test]
        public void TheLargestFaceTakesThePicture()
        {
            var b = new Bounds(new Vector3(0f, 0.5f, 0f), Vector3.one);
            Pictures.Face(b, new Vector3(4f, 3f, 0.2f), new Vector3(0f, 0f, -20f), out Vector3 point, out _, out Vector2 size, out _, out _);
            Assert.Less(point.z, -0.5f);
            Assert.LessOrEqual(size.x, 4f);
            Assert.LessOrEqual(size.y, 3f);
            Pictures.Face(b, new Vector3(4f, 0.1f, 3f), Vector3.zero, out point, out _, out _, out _, out _);
            Assert.Greater(point.y, 1f, "a floor is painted on top");
        }

        [UnityTest]
        public IEnumerator AWallShowsItsPictureAndLetsItGoWhenItGoes()
        {
            Play(Wall);
            yield return Frames(2);
            Assert.AreEqual(1, _world.Pictures.OnShapes.Count);
            Pictures.Entry entry = _world.Pictures.OnShapes[0];
            var texture = new Texture2D(4, 3);
            _world.Pictures.Arrive(entry, texture);
            Assert.AreSame(texture, entry.Material.GetTexture("_MainTex"));

            Play("{\"op\":\"clear\"}");
            yield return Frames(3);
            Assert.AreEqual(0, _world.Pictures.OnShapes.Count);
            Assert.IsTrue(texture == null, "the texture was destroyed");
            Assert.IsTrue(entry.Dead);
        }

        /// <summary>The server pays for a picture only where this says one will be shown (gen.takes_a_picture).</summary>
        [UnityTest]
        public IEnumerator OnlyAPlainShapeOrTheCubeStoodInForAStrangerTakesAPicture()
        {
            const string Picture = ",\"at\":[0,0,6],\"image_url\":\"http://s/v1/gen/k1\"}";
            Play("{\"op\":\"spawn\",\"id\":\"tree\",\"asset\":\"pine_tree\"" + Picture);
            Play("{\"op\":\"make\",\"name\":\"tin_robot\",\"parts\":[{\"shape\":\"cube\",\"scale\":[1,1,1]}]}");
            Play("{\"op\":\"spawn\",\"id\":\"robot\",\"asset\":\"tin_robot\"" + Picture);
            yield return Frames(2);
            Assert.AreEqual(0, _world.Pictures.OnShapes.Count);
            Play("{\"op\":\"spawn\",\"id\":\"odd\",\"asset\":\"zzqx\"" + Picture);
            yield return Frames(2);
            Assert.AreEqual(1, _world.Pictures.OnShapes.Count);
            Library.ForgetMade();
        }

        [UnityTest]
        public IEnumerator OnlySoManyAreKept()
        {
            for (int i = 0; i < Pictures.MaxPictures + 3; i++)
                Play("{\"op\":\"spawn\",\"id\":\"p" + i + "\",\"asset\":\"cube\",\"at\":[" + i + ",0,6],\"image_url\":\"http://s/v1/gen/k" + i + "\"}");
            yield return Frames(3);
            Assert.AreEqual(Pictures.MaxPictures, _world.Pictures.OnShapes.Count);
            Assert.AreEqual("k3", _world.Pictures.OnShapes[0].Key);
        }

        [UnityTest]
        public IEnumerator ThePanoramaReplacesTheSkyUntilAnotherSkyDoes()
        {
            Play("{\"op\":\"sky\",\"preset\":\"dusk\",\"image_url\":\"http://s/v1/gen/sky1\"}");
            Material sky = _world.Sky.Material;
            Assert.AreEqual("ImagineVR/Sky", sky.shader.name, "procedural until it arrives");
            var texture = new Texture2D(8, 4);
            _world.Pictures.Arrive(_world.Pictures.Sky, texture);
            Assert.AreEqual("ImagineVR/SkyPano", sky.shader.name);
            Play("{\"op\":\"sky\",\"fog\":0.2}");
            Assert.AreEqual("ImagineVR/SkyPano", sky.shader.name);
            Play("{\"op\":\"sky\",\"preset\":\"morning\"}");
            yield return Frames(2);
            Assert.AreEqual("ImagineVR/Sky", sky.shader.name);
            Assert.IsTrue(texture == null);
        }
    }
}
