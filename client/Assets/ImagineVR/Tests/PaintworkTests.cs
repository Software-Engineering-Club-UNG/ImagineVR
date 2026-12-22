using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>A strong tint replaces an asset's paint and leaves its trim; white, none and pale tints are as they were.</summary>
    public sealed class PaintworkTests
    {
        static Color Lin(string hex)
        {
            Color c = Pal.Hex(hex);
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? c.linear : c;
        }

        static List<Color> Shown(string asset, Color tint) => Library.Asset(asset).Mesh.colors.Select(c => Paintwork.Tinted(c, tint)).ToList();

        static float Share(IEnumerable<Color> colors, System.Func<Color, bool> test) => colors.Count(test) / (float)colors.Count();

        static bool Bluish(Color c) => c.b > c.r * 1.5f && c.b > c.g * 1.2f;

        [TestCase("sports_car")]
        [TestCase("oak_tree")]
        [TestCase("house")]
        [TestCase("dragon")]
        [TestCase("person")]
        [TestCase("boat")]
        [TestCase("dog")]
        [TestCase("chair")]
        [TestCase("sword")]
        [TestCase("castle_tower")]
        public void PaintedBlueItIsBlueAndNotAllOfIt(string asset)
        {
            List<Color> shown = Shown(asset, Lin("#2060E0"));
            Assert.Greater(Share(shown, Bluish), 0.08f, "some of it is plainly blue");
            Assert.Less(Share(shown, Bluish), 0.995f, "and the trim is left");
        }

        [TestCase("sports_car")]
        [TestCase("house")]
        [TestCase("cube")]
        public void WhiteAndPaleTintsOnlyMultiply(string asset)
        {
            foreach (Color tint in new[] { Color.white, Lin("#E0F0D8") })
                foreach (Color c in Library.Asset(asset).Mesh.colors)
                {
                    Color shown = Paintwork.Tinted(c, tint);
                    Assert.AreEqual(c.r * tint.r, shown.r, 1e-4f);
                    Assert.AreEqual(c.g * tint.g, shown.g, 1e-4f);
                    Assert.AreEqual(c.b * tint.b, shown.b, 1e-4f);
                }
        }

        [Test]
        public void ARedCarAskedToBeBlueIsNotBlack()
        {
            Assert.Greater(Shown("sports_car", Lin("#2060E0")).Where(Bluish).Max(c => c.b), 0.4f);
        }

        [Test]
        public void ARuleAboutPlanetsFindsTheBodiesTheyStandAs()
        {
            foreach (string body in new[] { "earth", "gas_giant", "moon", "red_planet" })
                Assert.IsTrue(Rules.Names("planet", new Rules.Subject { Asset = body, Group = "g1" }), body);
            Assert.IsTrue(Rules.Names("jupiter", new Rules.Subject { Asset = "gas_giant", Group = "g1" }));
            Assert.IsFalse(Rules.Names("moon", new Rules.Subject { Asset = "earth", Group = "g1" }));
            Assert.IsFalse(Rules.Names("planet", new Rules.Subject { Asset = "rocket", Group = "g1" }));
        }
    }
}
