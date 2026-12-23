using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// shared/frame-cases.json: the very lines the server sends (test_frames.py), played, and where
    /// everything then stands. A clear brings the user home and what follows is placed from there; and
    /// a place the model is shown from elsewhere, and writes back, is the same place.
    /// </summary>
    public sealed class FrameTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head, _rigObject, _hudObject;
        World _world;
        Rig _rig;
        Vehicle _vehicle;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            TMP_FontAsset font = Resources.Load<TMP_FontAsset>("Fonts/ImagineMono");
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, font);
            _world.Roads = new RoadSystem(_world);
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            _vehicle.Init(_rig, _world, null);
            _world.Vehicle = _vehicle;
            _hudObject = new GameObject("TestHud");
            Hud hud = _hudObject.AddComponent<Hud>();
            hud.Build(_rig.Head, font, _world.Play, _world);
            _world.Play.Hud = hud;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_hudObject);
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        static List<object> Cases(string kind) =>
            (List<object>)MiniJson.ParseObject(File.ReadAllText(Path.Combine(Application.dataPath, "..", "..", "shared", "frame-cases.json")))[kind];

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        void Play(object lines) { foreach (object line in (List<object>)lines) Play(MiniJson.Serialize(line)); }

        IEnumerator Settle()
        {
            yield return null;
            for (int i = 0; i < 1500 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            for (int i = 0; i < 20; i++) yield return null;
        }

        static float Number(object v) => (float)(double)v;
        static void Near(Vector3 want, Vector3 got, float within, string what) =>
            Assert.Less(Vector3.Distance(want, got), within, what + ": wanted " + want.ToString("F2") + ", got " + got.ToString("F2"));

        [UnityTest]
        public IEnumerator AfterAClearThingsStandRoundTheUserWhoIsHome()
        {
            foreach (object item in Cases("turns"))
            {
                var c = (Dictionary<string, object>)item;
                string why = (string)c["why"];
                Play("{\"op\":\"clear\",\"everything\":true}");
                Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"size\":\"wide\",\"t\":0.2}");
                yield return Settle();
                var pose = (List<object>)c["pose"];
                _vehicle.PlaceAt(new Vector3(Number(pose[0]), 0f, Number(pose[1])), Number(pose[2]));

                Play(c["sent"]);
                yield return Settle();
                foreach (KeyValuePair<string, object> thing in (Dictionary<string, object>)c["stands"])
                {
                    var at = (List<object>)thing.Value;
                    Group g = _world.Objects.Get(thing.Key);
                    Assert.IsNotNull(g, why + ": " + thing.Key);
                    Vector3 stands = g.Items[0].Position;
                    Near(new Vector3(Number(at[0]), 0f, Number(at[2])), new Vector3(stands.x, 0f, stands.z), 0.05f, why + ": " + thing.Key);
                }
                // and to the user it is where the model meant it, cleared or not: four metres ahead
                Vector3 seen = _rig.Head.InverseTransformPoint(_world.Objects.Get("box").Items[0].Position);
                Near(new Vector3(0f, 0f, 4f), new Vector3(seen.x, 0f, seen.z), 0.1f, why + ": from the user");
            }
        }

        /// <summary>Points and directions, by what they are of.</summary>
        Dictionary<string, List<Vector3>> Measured()
        {
            var found = new Dictionary<string, List<Vector3>>();
            foreach (Group g in _world.Objects.Groups)
            {
                var of = found[g.Id] = new List<Vector3>();
                foreach (Placement p in g.Items) { of.Add(p.Position); of.Add(p.Rotation * Vector3.forward); }
            }
            foreach (Transform t in _root.GetComponentsInChildren<Transform>())
                if (t.name.StartsWith("Board_")) found[t.name] = new List<Vector3> { t.position, t.forward };
            var stretches = new List<Vector4>();
            _world.Roads.Near(0f, 0f, 1000f, stretches, new List<float>());
            var road = found["roads"] = new List<Vector3>();
            foreach (Vector4 v in stretches) { road.Add(new Vector3(v.x, 0f, v.y)); road.Add(new Vector3(v.z, 0f, v.w)); }
            if (_world.Play.ZoneCentre("belt", out Vector3 middle))
            {
                var zone = found["belt"] = new List<Vector3> { middle };
                // its push, and where it reaches: longer one way than the other
                foreach (Vector3 off in new[] { Vector3.zero, Vector3.right * 3f, Vector3.forward * 3f }) zone.Add(_world.Play.Zones.At(middle + off, middle + off).Push);
            }
            return found;
        }

        [UnityTest]
        public IEnumerator APlaceWrittenBackFromElsewhereIsTheSamePlace()
        {
            foreach (object item in Cases("places"))
            {
                var c = (Dictionary<string, object>)item;
                string why = (string)c["why"];
                yield return Begin(c["sent"]);
                Dictionary<string, List<Vector3>> was = Measured();
                Assert.Greater(was.Count, 1, why);
                foreach (object seen in (List<object>)c["views"])
                {
                    var view = (Dictionary<string, object>)seen;
                    string from = why + ", from " + MiniJson.Serialize(view["pose"]);
                    yield return Begin(view["sent"]);
                    Dictionary<string, List<Vector3>> now = Measured();
                    CollectionAssert.AreEquivalent(was.Keys, now.Keys, from);
                    foreach (string what in was.Keys)
                    {
                        Assert.AreEqual(was[what].Count, now[what].Count, from + ": " + what);
                        for (int i = 0; i < was[what].Count; i++) Near(was[what][i], now[what][i], 0.12f, from + ": " + what + " " + i);
                    }
                }
            }
        }

        /// <summary>What is said without a frame was said from home, after a clear that kept the ground. In a save it must not pass for said from where the ground was.</summary>
        [Test]
        public void GroundEditedAfterAClearIsSavedWhereItWasMade()
        {
            string Ground(params string[] lines)
            {
                var ledger = new Ledger();
                foreach (string line in lines) { Assert.IsTrue(Statement.TryParse(line, out Statement s), line); ledger.Record(s); }
                return ledger.Lines()[0];
            }
            const string Away = "{\"op\":\"terrain\",\"type\":\"flat\",\"regions\":[{\"at\":[0,0,10],\"radius\":5}],\"frame\":[100,30,90]}";
            const string Clear = "{\"op\":\"clear\",\"keep\":[\"terrain\"]}";
            string home = Ground(Away, Clear, "{\"op\":\"terrain\",\"regions\":[{\"at\":[0,0,20],\"radius\":5}]}");
            StringAssert.Contains("20", home);
            StringAssert.DoesNotContain("frame", home);
            // a word about anything else leaves the place alone, and so where it was said from
            StringAssert.Contains("\"frame\":[100", Ground(Away, Clear, "{\"op\":\"terrain\",\"tint\":\"#FF0000\"}"));
            string board = Ground("{\"op\":\"hud\",\"board\":{\"id\":\"b\",\"at\":[0,2,8]},\"frame\":[100,30,90]}", "{\"op\":\"hud\",\"objective\":\"Win\"}");
            StringAssert.Contains("\"frame\":[100", board);
            StringAssert.Contains("Win", board);
        }

        IEnumerator Begin(object lines)
        {
            Play("{\"op\":\"clear\",\"everything\":true}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"size\":\"wide\",\"t\":0.2}");
            yield return Settle();
            Play(lines);
            yield return Settle();
        }
    }
}
