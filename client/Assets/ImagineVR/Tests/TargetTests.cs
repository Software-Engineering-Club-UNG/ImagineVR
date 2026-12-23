using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// shared/target-cases.json: which things a `modify` changes. The server (targets.py) is held to
    /// the same table, so what it tells the model afterwards is what the user sees.
    /// </summary>
    public sealed class TargetTests
    {
        const float Frame = 1f / 72f;
        static readonly Color Red = new Color(1f, 0f, 0f);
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
            _world.Init(_head.transform, TMP_Settings.defaultFontAsset);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
        }

        static Dictionary<string, object> Table() =>
            MiniJson.ParseObject(File.ReadAllText(Path.Combine(Application.dataPath, "..", "..", "shared", "target-cases.json")));

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerable<Prop> Loose(string id) => _world.Props.All.Where(p => p != null && p.GroupId == id);
        Statement Source(string id) => _world.Objects.Get(id)?.Source ?? _world.Play.Source(id);

        SortedSet<string> There()
        {
            var ids = new SortedSet<string>(_world.Objects.Groups.Select(g => g.Id));
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId != null) ids.Add(p.GroupId);
            return ids;
        }

        bool IsRed(string id)
        {
            Group g = _world.Objects.Get(id);
            return g != null && g.Tint == Red || Loose(id).Any(p => p.Tint == Red);
        }

        static string[] Ids(Dictionary<string, object> c, string key) =>
            c.TryGetValue(key, out object v) ? ((List<object>)v).Cast<string>().OrderBy(i => i, System.StringComparer.Ordinal).ToArray() : new string[0];

        [Test]
        public void ANameStandsForTheAssetTheServerThinksItDoes()
        {
            foreach (KeyValuePair<string, object> pair in (Dictionary<string, object>)Table()["meant"])
                Assert.AreEqual((string)pair.Value, Library.Meant(pair.Key)?.Id, pair.Key);
        }

        [UnityTest]
        public IEnumerator AModifyChangesWhatTheServerSaysItDoes()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            foreach (object item in (List<object>)Table()["cases"])
            {
                var c = (Dictionary<string, object>)item;
                string why = (string)c["why"];
                Play("{\"op\":\"clear\",\"keep\":[\"sky\",\"terrain\"],\"t\":0.2}");
                foreach (string given in There()) Play("{\"op\":\"remove\",\"id\":\"" + given + "\"}");      // what is in the hands outlasts a clear
                Library.ForgetMade();
                yield return Seconds(1f);
                Assert.IsEmpty(There(), why + ": the last case is still there");

                foreach (object line in (List<object>)c["world"]) Play(MiniJson.Serialize(line));
                yield return Seconds(0.2f);
                SortedSet<string> before = There();
                var change = new Dictionary<string, object>((Dictionary<string, object>)c["modify"]) { ["op"] = "modify", ["tint"] = "#FF0000" };
                Play(MiniJson.Serialize(change));
                yield return null;

                SortedSet<string> after = There();
                CollectionAssert.AreEquivalent(Ids(c, "changed"), after.Where(IsRed).ToArray(), why);
                CollectionAssert.AreEquivalent(Ids(c, "gone"), before.Except(after).ToArray(), why);
                if (!c.TryGetValue("after", out object wanted)) continue;
                foreach (KeyValuePair<string, object> thing in (Dictionary<string, object>)wanted)
                    foreach (KeyValuePair<string, object> field in (Dictionary<string, object>)thing.Value)
                        Same(field.Value, Source(thing.Key), field.Key, why + ": " + thing.Key);
            }
        }

        static void Same(object want, Statement s, string key, string why)
        {
            Assert.IsNotNull(s, why);
            if (want == null) { Assert.IsFalse(s.Has(key), why); return; }
            object got = s.Fields[key];
            if (want is List<object> wanted)
            {
                var list = (List<object>)got;
                Assert.AreEqual(wanted.Count, list.Count, why);
                for (int i = 0; i < wanted.Count; i++) Assert.AreEqual((double)wanted[i], (double)list[i], 1e-3, why);
            }
            else if (want is double number) Assert.AreEqual(number, (double)got, 1e-3, why);
            else Assert.AreEqual(want, got, why);
        }
    }
}
