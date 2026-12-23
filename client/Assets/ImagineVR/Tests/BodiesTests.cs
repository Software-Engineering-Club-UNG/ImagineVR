using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The bodies in the sky: each is itself, a tint is honoured, and a `planet` that says which one it is, is that one.</summary>
    public sealed class BodiesTests
    {
        static readonly string[] Bodies = { "planet", "ringed_planet", "rocky_planet", "cloudy_planet", "earth", "red_planet", "gas_giant", "ice_planet", "moon", "sun" };

        static AssetDef Dressed(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            return Library.Heavenly(Library.FindAsset(s.Str("asset")), s);
        }

        static bool Grey(Mesh mesh) => mesh.colors.All(c => Mathf.Abs(c.r - c.g) < 0.01f && Mathf.Abs(c.g - c.b) < 0.01f);

        [Test]
        public void EachIsSmallAndPaintedAndGreyWhenTinted()
        {
            foreach (string id in Bodies)
            {
                AssetDef plain = Library.Asset(id);
                Assert.IsNotNull(plain, id);
                Assert.Less(plain.Mesh.triangles.Length / 3, 900, id);
                Assert.IsFalse(Grey(plain.Mesh) && id != "moon", id + " has colours of its own");
                AssetDef tinted = Dressed("{\"op\":\"spawn\",\"asset\":\"" + id + "\",\"tint\":\"#C05030\"}");
                Assert.AreEqual(id, tinted.Id);
                Assert.IsTrue(Grey(tinted.Mesh), id + " tinted");
                Assert.AreSame(tinted, Dressed("{\"op\":\"spawn\",\"asset\":\"" + id + "\",\"tint\":\"#3070D0\"}"), "built once");
            }
        }

        [TestCase("planet", "Mars", "p1", "red_planet")]
        [TestCase("planet", "The Sun", "p1", "sun")]
        [TestCase("planet", "", "jupiter", "gas_giant")]
        [TestCase("planet", "Earth's Moon", "p1", "moon")]
        [TestCase("planet", "", "planet_venus", "cloudy_planet")]
        [TestCase("planet", "Home", "p1", "planet")]
        [TestCase("mars", "", "p1", "red_planet")]
        [TestCase("jupiter", "", "p1", "gas_giant")]
        [TestCase("gas_giant", "", "p1", "gas_giant")]
        [TestCase("saturn", "", "p1", "ringed_planet")]
        [TestCase("red_planet", "Jupiter", "p1", "red_planet")]
        public void TheNameSaysWhichOne(string asset, string label, string id, string wanted)
        {
            Assert.AreEqual(wanted, Dressed("{\"op\":\"spawn\",\"asset\":\"" + asset + "\",\"label\":\"" + label + "\",\"id\":\"" + id + "\"}").Id);
        }

        /// <summary>A planet in a museum is pointed at and pressed, again and again. It floats, but nobody is to find themselves astride it.</summary>
        [Test]
        public void AWorldIsNotSomethingToGetOn()
        {
            foreach (string id in new[] { "earth", "gas_giant", "ringed_planet", "moon", "sun", "planet" })
                Assert.IsFalse(ObjectSystem.Rideable(Library.Asset(id)), id);
            foreach (string id in new[] { "horse", "taxi", "hot_air_balloon", "dragon" })
                Assert.IsTrue(ObjectSystem.Rideable(Library.Asset(id)), id);
        }

        [UnityTest]
        public IEnumerator AnOldScriptsPlanetStandsAsTheOneItNames()
        {
            var head = new GameObject("TestHead");
            var root = new GameObject("TestWorld");
            var world = root.AddComponent<World>();
            world.Init(head.transform, null);
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"id\":\"mars\",\"asset\":\"planet\",\"at\":[0,2,6],\"tint\":\"#C05030\",\"label\":\"Mars\"}", out Statement s));
            world.Apply(s);
            for (int i = 0; i < 12; i++) yield return null;
            Assert.AreEqual("red_planet", world.Objects.Get("mars").Asset);
            Object.DestroyImmediate(root);
            Object.DestroyImmediate(head);
        }
    }
}
