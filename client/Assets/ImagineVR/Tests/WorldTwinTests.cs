using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The server's world and the headset's after the same edits (#269). WorldsSent.txt holds seeded sequences as the server
    /// sends them, with what it holds after every step (openrouter-api/tests/test_worlds.py writes it and holds it to what the
    /// server does today). They are played here and compared after every step, so that the first step they part at is the
    /// one named. Where things knocked about or alive have got to is the headset's own and is not compared.
    ///
    /// A difference leaves the steps up to it in $CHECK_OUT/worlds/seed-N.ndjson; IMAGINE_WORLDS_SCRIPT=that file plays only it.
    /// </summary>
    public sealed class WorldTwinTests
    {
        sealed class Step
        {
            public string Line;
            public Dictionary<string, object> Held;
        }

        sealed class Case
        {
            public int Seed;
            public readonly List<Step> Steps = new List<Step>();
        }

        const float Metres = 0.05f, Size = 0.01f, Degrees = 0.5f;

        GameObject _head, _root;
        World _world;
        Saves _saves;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            Open();
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Close();
        }

        void Open()
        {
            _folder = Path.Combine(Path.GetTempPath(), "imaginevr-twin-" + Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        void Close()
        {
            _world.ResetEverything(0.2f);
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        static List<Case> Read(string path)
        {
            var all = new List<Case>();
            string line = null;
            foreach (string text in File.ReadAllLines(path))
            {
                if (text.StartsWith("# seed ", StringComparison.Ordinal)) all.Add(new Case { Seed = int.Parse(text.Substring(7), CultureInfo.InvariantCulture) });
                else if (text.StartsWith("? ", StringComparison.Ordinal)) all[all.Count - 1].Steps.Add(new Step { Line = line, Held = MiniJson.ParseObject(text.Substring(2)) });
                else if (text.Length > 0) line = text;
            }
            return all;
        }

        static List<Case> Sent() => Read(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "WorldsSent.txt"));

        void Apply(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        // ------------------------------------------------------------------ what stands here

        sealed class Here
        {
            public string Asset;
            public int Count;
            public bool Still = true;       // all of it is scenery: where it is was decided, and nothing has moved it since
            public Vector3 At;
            public float Yaw;
            public Color Tint = Color.white;
            public readonly List<Vector3> Sizes = new List<Vector3>();
        }

        Dictionary<string, Here> Stands()
        {
            var all = new Dictionary<string, Here>();
            Here Of(string id, string asset)
            {
                if (!all.TryGetValue(id, out Here h)) all[id] = h = new Here { Asset = asset };
                h.Count++;
                return h;
            }
            foreach (Group g in _world.Objects.Groups)
            {
                if (g.Id.StartsWith(World.Cover, StringComparison.Ordinal)) continue;
                foreach (Placement p in g.Items)
                {
                    Here h = Of(g.Id, g.Asset);
                    h.At = p.Position;
                    h.Yaw = p.Rotation.eulerAngles.y;
                    h.Tint = g.Tint;
                    h.Sizes.Add(p.Scale);
                }
            }
            foreach (Prop p in _world.Props.All)
            {
                if (p == null || p.GroupId == "shot") continue;
                Here h = Of(p.GroupId, p.Def.Id);
                h.Still = false;
                h.Tint = p.Tint;
            }
            foreach (Creature c in Creature.All)
            {
                if (c == null || string.IsNullOrEmpty(c.GroupId)) continue;
                Of(c.GroupId, c.Def.Id).Still = false;
            }
            return all;
        }

        static float Number(object value) => Convert.ToSingle(value, CultureInfo.InvariantCulture);

        static List<float> Numbers(object value)
        {
            var all = new List<float>();
            foreach (object one in (List<object>)value) all.Add(Number(one));
            return all;
        }

        /// <summary>The first fact the two do not agree on, or null.</summary>
        static string Differs(Dictionary<string, object> server, Dictionary<string, Here> here)
        {
            var ids = new List<string>(server.Keys);
            foreach (string id in here.Keys) if (!server.ContainsKey(id)) ids.Add(id);
            ids.Sort(string.CompareOrdinal);
            foreach (string id in ids)
            {
                if (!here.TryGetValue(id, out Here h)) return id + ": is not here, and the server has it";
                if (!server.TryGetValue(id, out object said)) return id + ": is still here (" + h.Count + " of " + h.Asset + "), and the server has no such thing";
                var s = (Dictionary<string, object>)said;
                string Told(string field, object theirs, object ours) => id + ": " + field + ": the server has " + theirs + ", here it is " + ours;
                if ((string)s["asset"] != h.Asset) return Told("asset", s["asset"], h.Asset);
                if ((int)Number(s["count"]) != h.Count) return Told("count", s["count"], h.Count);
                if (s.TryGetValue("tint", out object tint) && ColorUtility.TryParseHtmlString((string)tint, out Color want)
                    && Mathf.Abs(want.r - h.Tint.r) + Mathf.Abs(want.g - h.Tint.g) + Mathf.Abs(want.b - h.Tint.b) > 0.02f)
                    return Told("tint", tint, "#" + ColorUtility.ToHtmlStringRGB(h.Tint));
                if (s.TryGetValue("scale", out object scale))
                {
                    List<float> w = Numbers(scale);
                    foreach (Vector3 size in h.Sizes)
                        if ((size - new Vector3(w[0], w[1], w[2])).magnitude > Size) return Told("scale", MiniJson.Serialize(scale), size.ToString("F3"));
                }
                if (s.TryGetValue("within", out object within))
                {
                    List<float> range = Numbers(within);
                    foreach (Vector3 size in h.Sizes)
                        if (size.x < range[0] - Size || size.x > range[1] + Size) return Told("scale", MiniJson.Serialize(within), size.x.ToString("F3", CultureInfo.InvariantCulture));
                }
                if (h.Still && s.TryGetValue("at", out object at))
                {
                    List<float> p = Numbers(at);
                    if (new Vector2(h.At.x - p[0], h.At.z - p[1]).magnitude > Metres) return Told("at", MiniJson.Serialize(at), h.At.ToString("F3"));
                }
                if (h.Still && s.TryGetValue("yaw", out object yaw) && Mathf.Abs(Mathf.DeltaAngle(Number(yaw), h.Yaw)) > Degrees)
                    return Told("yaw", yaw, h.Yaw.ToString("F2", CultureInfo.InvariantCulture));
            }
            return null;
        }

        // ------------------------------------------------------------------ playing a case

        string _found;

        /// <summary>Plays a case in a new world, to the first difference or the end, and then saves, clears and loads and compares once more.</summary>
        IEnumerator Run(Case c, Func<int, string, bool> heard = null)
        {
            Close();
            yield return null;
            Open();
            _found = null;
            for (int i = 0; i < c.Steps.Count; i++)
            {
                if (heard == null || heard(i, c.Steps[i].Line)) Apply(c.Steps[i].Line);
                yield return null;
                string differs = Differs(c.Steps[i].Held, Stands());
                if (differs != null) { _found = Failed(c, i, "", differs); yield break; }
            }
            Dictionary<string, object> last = c.Steps[c.Steps.Count - 1].Held;
            if (!_saves.Ledger.HasPlace) yield break;
            Assert.IsTrue(_saves.Save("twin"));
            _saves.Flush();
            _world.ResetEverything(0.2f);
            yield return null;
            Assert.IsTrue(_saves.Load("twin"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading, "it did not load");
            yield return null;
            string after = Differs(last, Stands());
            if (after != null) _found = Failed(c, c.Steps.Count - 1, " after saving and loading", after);
        }

        static string Failed(Case c, int step, string when, string differs)
        {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("CHECK_OUT") ?? Path.Combine(Path.GetTempPath(), "imaginevr-check"), "worlds");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "seed-" + c.Seed + ".ndjson");
            var text = new StringBuilder("# seed " + c.Seed + "\n");
            for (int i = 0; i <= step; i++) text.Append(c.Steps[i].Line).Append('\n').Append("? ").Append(MiniJson.Serialize(c.Steps[i].Held)).Append('\n');
            File.WriteAllText(path, text.ToString());
            return "seed " + c.Seed + ", step " + (step + 1) + when + " (" + c.Steps[step].Line + "): " + differs + "\nto run it again: IMAGINE_WORLDS_SCRIPT=" + path;
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator TheSameEditsComeToTheSamePlaceHereAsOnTheServer()
        {
            string only = Environment.GetEnvironmentVariable("IMAGINE_WORLDS_SCRIPT");
            List<Case> cases = string.IsNullOrEmpty(only) ? Sent() : Read(only);
            if (string.IsNullOrEmpty(only)) Assert.AreEqual(8, cases.Count, "the seeds");
            var found = new List<string>();
            int compared = 0;
            foreach (Case c in cases)
            {
                Assert.IsNotEmpty(c.Steps, "seed " + c.Seed);
                yield return Run(c);
                compared += c.Steps.Count;
                if (_found != null) found.Add(_found);
            }
            if (string.IsNullOrEmpty(only)) Assert.AreEqual(8 * 30, compared);
            Assert.IsEmpty(found, string.Join("\n\n", found));
        }

        // ------------------------------------------------------------------ the comparison is not one that cannot fail

        static Dictionary<string, object> Copy(Dictionary<string, object> held) => MiniJson.ParseObject(MiniJson.Serialize(held));

        /// <summary>The first step of the first seed with a thing that stands still and says where.</summary>
        static (Case, int, string) Still()
        {
            foreach (Case c in Sent())
                for (int i = 0; i < c.Steps.Count; i++)
                    foreach (KeyValuePair<string, object> thing in c.Steps[i].Held)
                        if (((Dictionary<string, object>)thing.Value).ContainsKey("yaw")) return (c, i, thing.Key);
            Assert.Fail("nothing sent says where it stands and which way it faces");
            return default;
        }

        [UnityTest]
        public IEnumerator AWrongCountPlaceOrSizeIsFoundWithItsSeedStepAndFact([Values("count", "at", "yaw", "scale")] string field)
        {
            (Case c, int step, string id) = Still();
            var held = Copy(c.Steps[step].Held);
            var thing = (Dictionary<string, object>)held[id];
            if (field == "count") thing[field] = 7.0;
            else if (field == "yaw") thing[field] = Number(thing[field]) + 3.0;
            else
            {
                var values = (List<object>)thing[field];
                values[0] = Number(values[0]) + 0.5;
            }
            c.Steps[step].Held = held;
            yield return Run(c);
            Assert.IsNotNull(_found, "it was not found");
            StringAssert.StartsWith("seed " + c.Seed + ", step " + (step + 1), _found);
            StringAssert.Contains(id + ": " + field, _found);
            // and what was left runs again to the same
            string first = _found, script = first.Substring(first.IndexOf("IMAGINE_WORLDS_SCRIPT=", StringComparison.Ordinal) + 22);
            yield return Run(Read(script)[0]);
            Assert.AreEqual(first, _found);
            File.Delete(script);
        }

        [UnityTest]
        public IEnumerator ARemovalThatNeverArrivesIsFoundAsAThingStillHere()
        {
            Case c = Sent().Find(each => each.Steps.Exists(s => s.Line.StartsWith("{\"op\":\"remove\"", StringComparison.Ordinal)));
            Assert.IsNotNull(c, "nothing sent removes anything");
            int step = c.Steps.FindIndex(s => s.Line.StartsWith("{\"op\":\"remove\"", StringComparison.Ordinal));
            yield return Run(c, (i, line) => i != step);
            Assert.IsNotNull(_found, "it was not found");
            StringAssert.StartsWith("seed " + c.Seed + ", step " + (step + 1), _found);
            StringAssert.Contains("is still here", _found);
            File.Delete(_found.Substring(_found.IndexOf("IMAGINE_WORLDS_SCRIPT=", StringComparison.Ordinal) + 22));
        }

        [UnityTest]
        public IEnumerator TheSameFactsInAnotherOrderAndAHairOffPass()
        {
            (Case c, int step, _) = Still();
            var upTo = new Case { Seed = c.Seed };
            upTo.Steps.AddRange(c.Steps.GetRange(0, step + 1));
            yield return Run(upTo);
            Assert.IsNull(_found);
            var turned = new Dictionary<string, object>();
            var ids = new List<string>(c.Steps[step].Held.Keys);
            ids.Reverse();
            foreach (string id in ids)
            {
                var thing = (Dictionary<string, object>)Copy(c.Steps[step].Held)[id];
                var fields = new Dictionary<string, object>();
                var names = new List<string>(thing.Keys);
                names.Reverse();
                foreach (string name in names) fields[name] = name == "yaw" ? Number(thing[name]) + 360.2 : thing[name];
                if (fields.TryGetValue("at", out object at)) ((List<object>)at)[0] = Number(((List<object>)at)[0]) + 0.01;
                turned[id] = fields;
            }
            Assert.IsNull(Differs(turned, Stands()));
        }
    }
}
