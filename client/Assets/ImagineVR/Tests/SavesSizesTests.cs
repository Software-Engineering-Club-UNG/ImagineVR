using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Things that were resized are as big after a load, and an undo, as they were before, however often and by whatever name they were resized.</summary>
    public class SavesSizesTests : SavesOnDisk
    {
        void Ground()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
        }

        void Block(string id, float x, string scale) =>
            Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"cube\",\"solid\":true,\"at\":[" + x + ",0,20]" + (scale != null ? ",\"scale\":" + scale : "") + "}");

        void Resize(string id, string scale) => Play("{\"op\":\"modify\",\"id\":\"" + id + "\",\"scale\":" + scale + "}");

        static string Of(Vector3 v) => v.x.ToString("0.00") + "x" + v.y.ToString("0.00") + "x" + v.z.ToString("0.00");

        /// <summary>Everything that was put here: how big each is drawn, how big its body is, and its colour.</summary>
        string Sizes(bool named = true)
        {
            Physics.SyncTransforms();
            var all = new List<string>();
            foreach (Group g in _world.Objects.Groups)
            {
                if (g.Id.StartsWith(World.Cover, System.StringComparison.Ordinal)) continue;
                string bodies = string.Join(" ", g.Extras.Where(e => e != null && e.name == "Solid").SelectMany(e => e.GetComponentsInChildren<BoxCollider>()).Select(b => Of(b.bounds.size)));
                all.Add((named ? g.Id : g.Asset) + ": " + string.Join(" ", g.Items.Select(i => Of(i.Scale))) + " | " + bodies + " | " + ColorUtility.ToHtmlStringRGB(g.Tint));
            }
            all.Sort(System.StringComparer.Ordinal);
            return string.Join("\n", all);
        }

        Vector3 Size(string id) => _world.Objects.Get(id).Items[0].Scale;

        IEnumerator Loaded()
        {
            for (int i = 0; i < 3000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
        }

        /// <summary>Saves the place and loads it, twice over: it is the same each time.</summary>
        IEnumerator StaysAsItIs(bool named = true)
        {
            yield return null;
            string live = Sizes(named);
            for (int round = 1; round <= 2; round++)
            {
                Assert.IsTrue(_saves.Save("place"));
                _saves.Flush();
                _world.ResetEverything(0.2f);
                yield return null;
                Assert.IsTrue(_saves.Load("place"));
                yield return Loaded();
                Assert.AreEqual(live, Sizes(named), "load " + round + "\n" + string.Join("\n", _saves.Ledger.Lines()));
            }
        }

        [UnityTest]
        public IEnumerator APlatformDoubledTwiceIsFourTimesAsBig()
        {
            Ground();
            Block("platform", 0f, "[2,1,3]");
            Resize("platform", "2");
            Resize("platform", "2");
            Assert.AreEqual("8.00x4.00x12.00", Of(Size("platform")));
            // tests/test_restore_sizes.py has the server remember it by this line
            CollectionAssert.Contains(_saves.Ledger.Lines(true).Select(l => l.Replace(" ", "")), "{\"op\":\"modify\",\"id\":\"platform\",\"scale\":[8,4,12]}");
            Assert.AreEqual(4, _saves.Ledger.Count);
            yield return StaysAsItIs();
            Resize("platform", "0.5");
            Assert.AreEqual("4.00x2.00x6.00", Of(Size("platform")), "and it goes on from there");
            yield return StaysAsItIs();
        }

        [UnityTest]
        public IEnumerator AnotherSizeStillReplacesTheOneBefore()
        {
            Ground();
            Block("box", -6f, "2");
            Block("plain", 0f, null);
            Block("wall", 8f, "[4,2,1]");
            Resize("box", "3");
            Resize("box", "1.5");
            Resize("plain", "2");
            Resize("plain", "2");
            Resize("wall", "2");
            Resize("wall", "[1,3,1]");
            Assert.AreEqual("1.50x1.50x1.50", Of(Size("box")));
            Assert.AreEqual("2.00x2.00x2.00", Of(Size("plain")));
            Assert.AreEqual("1.00x3.00x1.00", Of(Size("wall")));
            yield return StaysAsItIs();
            Resize("plain", "[1,2,3]");
            Resize("plain", "2");
            Assert.AreEqual("2.00x4.00x6.00", Of(Size("plain")), "stretched only later");
            yield return StaysAsItIs();
        }

        [UnityTest]
        public IEnumerator ARowAndOneOfItAreEachWhatTheyLastBecame()
        {
            Ground();
            Block("post_1", -12f, "[2,1,3]");
            Block("post_2", -4f, "2");
            Block("post_3", 4f, "[1,2,1]");
            Resize("post", "2");
            Resize("post_1", "0.5");
            Resize("post_2", "3");
            Play("{\"op\":\"modify\",\"id\":\"post_2\",\"tint\":\"#0000FF\"}");
            Block("post_4", 12f, "[1,1,2]");
            Play("{\"op\":\"modify\",\"id\":\"post\",\"scale\":1.5,\"tint\":\"#FF0000\"}");
            Resize("post_3", "2");
            Assert.AreEqual("3.00x1.50x4.50", Of(Size("post_1")));
            Assert.AreEqual("1.50x1.50x1.50", Of(Size("post_2")));
            Assert.AreEqual("6.00x12.00x6.00", Of(Size("post_3")));
            Assert.AreEqual("1.50x1.50x3.00", Of(Size("post_4")));
            yield return StaysAsItIs();
            Play("{\"op\":\"modify\",\"id\":\"post_2\",\"tint\":\"#00FF00\"}");
            Resize("post", "0.5");
            yield return StaysAsItIs();
        }

        [UnityTest]
        public IEnumerator AScatterKeepsItsSpreadOfSizes()
        {
            Ground();
            Play("{\"op\":\"scatter\",\"id\":\"rocks\",\"asset\":\"rock\",\"count\":12,\"radius\":[8,30],\"scale\":[0.5,1.5],\"seed\":3}");
            Play("{\"op\":\"scatter\",\"id\":\"pines\",\"asset\":\"pine\",\"count\":8,\"radius\":[8,30],\"seed\":4}");
            foreach (string id in new[] { "rocks", "pines" }) { Resize(id, "2"); Resize(id, "3"); }
            List<float> sizes = _world.Objects.Get("rocks").Items.Select(i => i.Scale.x).ToList();     // (how tall each is varies by itself)
            Assert.That(sizes.Min(), Is.InRange(1.5f, 3f));
            Assert.That(sizes.Max(), Is.InRange(3f, 4.5f));
            yield return StaysAsItIs();
        }

        [UnityTest]
        public IEnumerator WhatTakesTheNameOfAnotherIsNotResizedWithIt([Values("removed", "replaced", "all removed")] string how)
        {
            string one = "post.1", other = "post.2";
            Ground();
            Block(one, -6f, "[2,1,3]");
            Block(other, 6f, "[2,1,3]");
            Play("{\"op\":\"modify\",\"id\":\"post\",\"scale\":2,\"tint\":\"#FF0000\"}");
            Resize(one, "2");
            if (how == "removed") Remove(one);
            if (how == "all removed") Remove("post");
            Block(one, -6f, "[1,1,2]");
            Assert.AreEqual("1.00x1.00x2.00", Of(Size(one)));
            Assert.AreEqual(how != "all removed", Here(other));
            yield return StaysAsItIs();
            Resize(one, "2");
            Resize(one, "2");
            Assert.AreEqual("4.00x4.00x8.00", Of(Size(one)));
            yield return StaysAsItIs();
        }

        [UnityTest]
        public IEnumerator SoDoThingsThatWereGivenNoName()
        {
            Ground();
            Play("{\"op\":\"spawn\",\"asset\":\"rock\",\"at\":[-6,0,20],\"scale\":[2,1,3]}");
            Play("{\"op\":\"spawn\",\"asset\":\"cube\",\"at\":[6,0,20],\"scale\":[1,1,2]}");
            Resize("cube", "2");
            Resize("cube", "2");
            Resize("rock", "3");
            yield return StaysAsItIs(false);
        }

        [UnityTest]
        public IEnumerator UndoingAResizeGoesBackToTheSizeBeforeIt()
        {
            Ground();
            Block("platform", 0f, "[2,1,3]");
            Resize("platform", "2");
            Resize("platform", "2");
            yield return null;
            string before = Sizes();
            _saves.BeginTurn("bigger");
            _saves.Mark();
            Resize("platform", "2");
            _saves.TurnEnded();
            Assert.AreEqual("16.00x8.00x24.00", Of(Size("platform")));
            Assert.IsTrue(_saves.Undo());
            yield return Loaded();
            Assert.AreEqual(before, Sizes());
        }
    }
}
