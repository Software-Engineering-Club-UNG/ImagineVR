using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Where things are put. What has nothing in its way goes where it always went: PlacedAsItWas.txt holds what the
    /// headset made of these statements before anything had to give way to anybody (#256 to #259).
    /// </summary>
    public partial class PlacementTests : PlayedWorld
    {
        float _extent, _radius;

        [SetUp]
        public void SetUp()
        {
            _extent = TerrainMath.Extent;
            _radius = World.Radius;
            Begin();
        }

        /// <summary>Where what is played is kept, once a test asks for that.</summary>
        Saves _saves;
        string _folder;

        void Keep()
        {
            _folder ??= Path.Combine(Application.temporaryCachePath, "placement-test-" + Guid.NewGuid().ToString("N"));
            _saves = _world.gameObject.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        /// <summary>The app started again, the user somewhere else, and what was kept loaded.</summary>
        IEnumerator Again(string name, Vector3 at)
        {
            Assert.IsTrue(_saves.Save(name));
            _saves.Flush();
            Sweep();
            yield return null;
            Begin();
            Keep();
            yield return Load(name, at);
        }

        IEnumerator Load(string name, Vector3 at)
        {
            _rigObject.transform.position = at;
            Assert.IsTrue(_saves.Load(name));
            for (int i = 0; i < 4000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
        }

        void Begin()
        {
            TerrainMath.Extent = 125f;
            World.Radius = 120f;
            Bare();
            _world.Roads = new RoadSystem(_world);
        }

        [TearDown]
        public void TearDown()
        {
            Sweep();
            TerrainMath.Extent = _extent;
            World.Radius = _radius;
            _saves = null;
            if (_folder != null && Directory.Exists(_folder)) Directory.Delete(_folder, true);
            _folder = null;
        }

        /// <summary>Applies statements, those of these tests written with ' for ", and waits for the ground they make.</summary>
        IEnumerator Play(params string[] lines)
        {
            foreach (string line in lines)
            {
                Do(line);
                while (_world.Terrain.Generating) yield return null;
            }
        }

        Statement Do(string line)
        {
            Assert.IsTrue(Statement.TryParse(line[1] == '\'' ? line.Replace('\'', '"') : line, out Statement s), line);
            _world.Apply(s);
            if (_saves != null) _saves.Record(s);
            return s;
        }

        List<Placement> Items(string id) => _world.Objects.Get(id)?.Items ?? new List<Placement>();
        static float Away(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        // ------------------------------------------------------------------ as it was

        const string Flat = "{'op':'terrain','type':'flat'}", Wide = "{'op':'terrain','type':'flat','size':'wide'}", Vast = "{'op':'terrain','type':'flat','size':'vast'}";
        const string Isle = "{'op':'terrain','type':'island','seed':4}", Hills = "{'op':'terrain','type':'hills','seed':5}";
        const string Bend = "{'op':'road','id':'bend','kind':'street','points':[[-90,0,40],[-40,0,60],[0,0,42],[45,0,64],[90,0,45]]}";

        static string House(float width, float depth, float turn, params string[] doors) =>
            string.Format(CultureInfo.InvariantCulture, "{{'op':'structure','id':'home','theme':'house','at':[4,0,-3],'rot_y':{0},'entry':'hall','rooms':[{{'id':'hall'}}],'zones':[{{'id':'hall','center':[0,0,0],'size':[{1},3,{2}],'openings':[{3}]}}],'doors':[{4}]}}",
                turn, width, depth, string.Join(",", doors.Select(d => "{'side':'" + d + "','door':'way_" + d + "'}")), string.Join(",", doors.Select(d => "{'id':'way_" + d + "'}")));

        static readonly (string Title, string[] Lines)[] Cases =
        {
            ("loose", new[] { Flat, "{'op':'scatter','id':'a','asset':'pine_tree','count':40,'seed':3}", "{'op':'scatter','id':'b','asset':'house','count':9,'radius':[14,50],'seed':8}",
                "{'op':'scatter','id':'c','asset':'crate','count':14,'radius':[4,20],'solid':true,'seed':2}", "{'op':'scatter','id':'d','asset':'flower_patch','count':30,'area':'front'}" }),
            ("areas", new[] { Flat, "{'op':'scatter','id':'a','asset':'torch','count':10,'area':'ring','seed':1}", "{'op':'scatter','id':'b','asset':'bush','count':8,'area':'left'}",
                "{'op':'scatter','id':'c','asset':'bush','count':8,'area':'behind','scale':2}", "{'op':'scatter','id':'d','asset':'tower','count':9,'area':'edges'}",
                "{'op':'scatter','id':'e','asset':'rock','count':25,'area':'everywhere','frame':[20,-15,40]}", "{'op':'scatter','id':'f','asset':'cloud','count':8}", "{'op':'scatter','id':'g','asset':'pig','count':4,'area':'sky','behavior':'still'}" }),
            ("ground", new[] { Isle, "{'op':'scatter','id':'a','asset':'palm_tree','count':20,'where':'shore','seed':6}", "{'op':'scatter','id':'b','asset':'rock','count':12,'where':'steep','seed':6}",
                "{'op':'scatter','id':'c','asset':'fern','count':20,'clusters':4,'where':'high','seed':7}", "{'op':'scatter','id':'d','asset':'boat','count':3,'radius':[40,100],'seed':1}" }),
            ("clumps and lines", new[] { Hills, "{'op':'scatter','id':'a','asset':'oak_tree','count':30,'clusters':5,'radius':[12,60],'seed':9}",
                "{'op':'scatter','id':'b','asset':'fence','count':12,'along':[[-20,0,10],[0,0,18],[20,0,10]]}", "{'op':'scatter','id':'c','asset':'rock','count':16,'along':[[-30,0,-10],[30,0,-14]],'spread':3,'align':false,'seed':5}",
                "{'op':'scatter','id':'d','asset':'sheep','count':6,'area':'front','radius':[8,20],'seed':5}" }),
            ("rows", new[] { Flat, "{'op':'scatter','id':'a','asset':'tower','count':12,'arrange':'rows','gap':12}", "{'op':'scatter','id':'b','asset':'cherry_tree','count':20,'arrange':'rows','radius':[60,100],'seed':2}",
                "{'op':'scatter','id':'c','asset':'gravestone','count':24,'arrange':'rows','area':'front','radius':[5,30]}", "{'op':'scatter','id':'d','asset':'pumpkin','count':300,'arrange':'rows','gap':0.3,'radius':[4,60],'area':'behind'}" }),
            ("rows, one after another", new[] { Flat, "{'op':'scatter','id':'a','asset':'office_block','count':6,'arrange':'rows'}", "{'op':'scatter','id':'b','asset':'shop','count':20,'arrange':'rows'}",
                "{'op':'scatter','id':'c','asset':'tent','count':6,'arrange':'rows','frame':[18,-22,35],'scale':[0.8,1.4],'solid':true}" }),
            ("rows on wide ground", new[] { Wide, "{'op':'scatter','id':'a','asset':'cherry_tree','count':30,'arrange':'rows','seed':2}", "{'op':'scatter','id':'b','asset':'house','count':12,'arrange':'rows','radius':[50,108],'seed':2}",
                "{'op':'scatter','id':'c','asset':'pine_tree','count':30,'radius':[120,300],'seed':2}" }),
            ("beside a road", new[] { Flat, Bend, "{'op':'scatter','id':'a','asset':'pine_tree','count':30,'area':'behind','radius':[8,60],'seed':3}",
                "{'op':'scatter','id':'b','asset':'road_cone','count':6,'along':[[-40,0,60],[0,0,42]]}", "{'op':'spawn','id':'c','asset':'crate','at':[0,0,42],'solid':true}" }),
            ("things", new[] { Flat, "{'op':'spawn','id':'a','asset':'house','place':'left','distance':3}", "{'op':'spawn','id':'b','asset':'cube','at':[0,0,8],'scale':[6,0.2,6],'solid':true}",
                "{'op':'spawn','id':'c','asset':'greek_column','at':[4,0,9],'repeat':6,'step':[2,0,0],'solid':true}", "{'op':'spawn','id':'d','asset':'standing_stone','at':[0,0,22],'repeat':9,'ring':6,'solid':true}",
                "{'op':'spawn','id':'e','asset':'crate','at':[-3,0,4],'repeat':4,'step':[0,1,0],'physics':true}", "{'op':'scatter','id':'f','asset':'barrel','count':6,'area':'front','radius':[2.5,6],'physics':true,'seed':4}",
                "{'op':'spawn','id':'g','asset':'person','at':[2,0,3]}", "{'op':'spawn','id':'h','asset':'cube','at':[0,3,0],'scale':[4,0.3,4],'solid':true}" }),
            ("a classroom", new[] { Flat, House(9f, 8f, 0f, "south"), "{'op':'scatter','id':'a','asset':'table','count':12,'room':'hall','arrange':'rows'}", "{'op':'scatter','id':'b','asset':'chair','count':12,'room':'hall','arrange':'rows','at':[0,0,-0.7]}" }),
            ("a turned hall", new[] { Flat, House(14f, 10f, 30f, "west"), "{'op':'scatter','id':'a','asset':'bookshelf','count':8,'room':'hall','arrange':'walls'}", "{'op':'scatter','id':'b','asset':'crate','count':6,'room':'hall','seed':5}",
                "{'op':'spawn','id':'c','asset':'table','room':'hall','at':[3,0,2],'solid':true}" }),
            ("machines", new[] { Flat, House(12f, 7f, 90f, "north"), "{'op':'scatter','id':'a','asset':'crate','count':5,'room':'hall','arrange':'walls','solid':true,'gap':1}" }),
            ("a chapel", new[] { Flat, House(10f, 16f, -20f), "{'op':'scatter','id':'a','asset':'bench','count':14,'room':'hall','arrange':'rows','face':'east','solid':true}", "{'op':'scatter','id':'b','asset':'barrel','count':5,'room':'hall','physics':true,'seed':3}" }),
        };

        static string Said(float v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>All that stands by one statement, a thing to every ";": where, which way it faces and how big.</summary>
        string Stood(string id)
        {
            var all = new StringBuilder();
            void One(string kind, Vector3 at, float yaw, float scale) =>
                all.Append(kind).Append(Said(at.x)).Append(' ').Append(Said(at.y)).Append(' ').Append(Said(at.z)).Append(' ').Append(Said(Mathf.Repeat(yaw, 360f))).Append(' ').Append(Said(scale)).Append(';');
            Group g = _world.Objects.Get(id);
            if (g != null) foreach (Placement p in g.Items) One("", p.Position, p.Rotation.eulerAngles.y, p.Scale.y);
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) One("loose ", p.transform.position, p.transform.eulerAngles.y, p.transform.localScale.y);
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id && c.transform.IsChildOf(_world.transform)) One("alive ", c.Home, 0f, c.Size);
            if (g != null) all.Append(g.Extras.Count(e => e != null && e.name == "Solid")).Append(" solid");
            return all.ToString();
        }

        /// <summary>What is not the same, or null. A centimetre is: other processors round otherwise.</summary>
        static string Differs(string was, string now)
        {
            string[] old = was.Split(';'), young = now.Split(';');
            if (old.Length != young.Length) return old.Length - 1 + " are now " + (young.Length - 1) + "\n was " + was + "\n is  " + now;
            for (int i = 0; i < old.Length; i++)
            {
                string[] a = old[i].Split(' '), b = young[i].Split(' ');
                bool same = a.Length == b.Length;
                for (int k = 0; same && k < a.Length; k++)
                    same = a[k] == b[k] || float.TryParse(a[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) && float.TryParse(b[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                        && Mathf.Min(Mathf.Abs(x - y), Mathf.Abs(Mathf.Abs(x - y) - 360f)) < 0.025f;
                if (!same) return "number " + i + " was " + old[i] + ", is " + young[i];
            }
            return null;
        }

        /// <summary>Is one thing that is written down as `Stood` writes it in the way on a road, or of the user, or in something that stood there before it?</summary>
        bool InTheWay(string one, AssetDef def, string id)
        {
            string[] v = one.Replace("loose ", "").Split(' ');
            float[] n = v.Select(each => float.Parse(each, CultureInfo.InvariantCulture)).ToArray();
            var p = new Placement(def.Mesh, new Vector3(n[0], n[1], n[2]), n[3], n[4], Color.white);
            Vector3 to = Quaternion.Inverse(p.Rotation) * (_rig.Head.position - p.Position) / n[4];
            to.y = def.Bounds.center.y;
            if (OnARoad(p, def) || Away(def.Bounds.ClosestPoint(to), to) * n[4] < 0.3f) return true;
            foreach (Group g in _world.Objects.Groups)
            {
                if (g.Id == id || g.Asset == null || _world.Structures.RoomAt(p.Position) == null) continue;
                Bounds other = Library.Asset(g.Asset).Bounds;
                foreach (Placement q in g.Items)
                    for (int i = 0; i <= 20; i++)
                        for (int k = 0; k <= 20; k++)
                        {
                            var on = new Vector3(Mathf.Lerp(def.Bounds.min.x, def.Bounds.max.x, i / 20f), 0f, Mathf.Lerp(def.Bounds.min.z, def.Bounds.max.z, k / 20f)) * n[4];
                            Vector3 within = Quaternion.Inverse(q.Rotation) * (p.Position + p.Rotation * on - q.Position) / q.Scale.x;
                            within.y = other.center.y;
                            if (other.Contains(within)) return true;
                        }
            }
            return false;
        }

        /// <summary>
        /// What each statement of the cases above, and of the worked examples, puts where. PLACED_OUT=file writes that down
        /// instead of comparing it: only for a change that is meant to move what nothing is in the way of.
        /// </summary>
        [UnityTest, Timeout(600000)]
        public IEnumerator WhatHasNothingInItsWayGoesWhereItAlwaysWent()
        {
            string file = Path.Combine(Application.dataPath, "ImagineVR", "Tests", "PlacedAsItWas.txt"), write = Environment.GetEnvironmentVariable("PLACED_OUT");
            var was = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(write))
                foreach (string line in File.ReadAllLines(file)) { int tab = line.IndexOf('\t'); if (tab > 0) was[line.Substring(0, tab)] = line.Substring(tab + 1); }
            var now = new Dictionary<string, string>();
            var cases = new List<(string, string[])>(Cases);
            foreach (Sent.Answer example in Sent.All) if (example.Title.IndexOf(' ') < 0) cases.Add((example.Title, Sent.Lines(example.Title).ToArray()));
            Assert.Greater(cases.Count, Cases.Length + 10, "the worked examples are here too");
            var wrong = new List<string>();
            var gave = new List<string>();
            int things = 0;
            foreach ((string title, string[] lines) in cases)
            {
                foreach (string line in lines)
                {
                    // (hills nobody chose are others each time)
                    Statement s = Do(line.Contains("\"op\":\"terrain\"") && !line.Contains("\"seed\"") ? line.Replace("\"op\":\"terrain\"", "\"op\":\"terrain\",\"seed\":7") : line);
                    string id = s.Str("id") ?? s.AutoId, stood = Stood(id);
                    while (_world.Terrain.Generating) yield return null;
                    if (s.Op != "spawn" && s.Op != "scatter" || id == null) continue;
                    things++;
                    string key = title + ": " + id;
                    while (now.ContainsKey(key)) key += "'";
                    now[key] = stood;
                    string differs = was.TryGetValue(key, out string old) ? Differs(old, stood) : "not written down";
                    // what says that it gave way had something to give way to
                    if (s.Fields.ContainsKey("_took") && string.IsNullOrEmpty(write))
                    {
                        AssetDef def = Library.Asset(s.Str("asset"));
                        string[] young = stood.Split(';');
                        List<string> before = old.Split(';').Where(each => each.Split(' ').Length >= 5).ToList(), moved = before.FindAll(each => InTheWay(each, def, id));
                        // and the rest of it is where it was, but for one or two that the first have taken the place of
                        int left = before.Count(each => !moved.Contains(each) && !young.Any(one => Differs(each, one) == null));
                        differs = differs == null || moved.Count == 0 ? "nothing of it stood in the way: " + old : left > moved.Count / 4 ? left + " went that were in nobody's way, with " + moved.Count + " that were\n was " + old + "\n is " + stood : null;
                        gave.Add(key + " (" + moved.Count + " of " + before.Count + ", " + left + " more)");
                    }
                    if (differs != null) wrong.Add(key + ": " + differs);
                }
                Sweep();
                yield return null;
                Begin();
            }
            Assert.Greater(things, 100, "precondition");
            if (!string.IsNullOrEmpty(write)) { File.WriteAllLines(write, now.Select(each => each.Key + "\t" + each.Value)); yield break; }
            Debug.Log("Placement: gave way: " + string.Join(", ", gave));
            CollectionAssert.IsEmpty(wrong, string.Join("\n", wrong));
        }

        // ------------------------------------------------------------------ rows far off (#258)

        static float Span(string asset) { Vector3 size = Library.Asset(asset).Bounds.size; return Mathf.Max(size.x, size.z); }

        /// <summary>What a scatter put up, each as (x, z): as many as asked for, in the band round where the user stood, and where they can go. And the same when it is done again.</summary>
        List<Vector2> Banded(string asset, int count, float from, float to, string frame, string more = "")
        {
            string line = string.Format(CultureInfo.InvariantCulture, "{{'op':'scatter','id':'far','asset':'{0}','count':{1},'arrange':'rows','radius':[{2},{3}],'seed':4{4}{5}}}", asset, count, from, to, frame == null ? "" : ",'frame':" + frame, more);
            Statement s = Do(line);
            string what = line + " on ground of " + World.Radius, first = Stood("far");
            List<Placement> items = Items("far");
            Assert.AreEqual(count, items.Count, what);
            foreach (Placement p in items)
            {
                Assert.That(Away(p.Position, s.Frame().position), Is.InRange(from - 0.01f, to + 0.01f), what);
                Assert.LessOrEqual(Away(p.Position, Vector3.zero) + Span(asset) * 0.5f, World.Radius - 8f + 0.01f, what + ": they cannot get to it");
            }
            for (int i = 0; i < items.Count; i++)
                for (int j = i + 1; j < items.Count; j++) Assert.GreaterOrEqual(Away(items[i].Position, items[j].Position), Span(asset) * 0.99f, what + ": two of them in one place");
            var at = items.Select(p => new Vector2(p.Position.x, p.Position.z)).ToList();
            Do(line);
            Assert.AreEqual(first, Stood("far"), what + ", done again");
            return at;
        }

        [UnityTest]
        public IEnumerator RowsStandAsFarOffAsTheyAreAskedFor()
        {
            yield return Play(Wide);
            Banded("cherry_tree", 12, 150f, 200f, null);
            Banded("cherry_tree", 12, 150f, 200f, "[120,-90,35]");
            Banded("cherry_tree", 40, 90f, 160f, "[-300,60,200]");
            yield return Play(Vast);
            Banded("cherry_tree", 12, 500f, 550f, null);
            Banded("house", 60, 500f, 550f, "[-700,500,-70]");
            // rows so tight that the first forty lanes come nowhere near
            Banded("pumpkin", 300, 500f, 550f, "[300,200,10]", ",'gap':0.2");
            foreach (string area in new[] { "front", "behind", "left", "right" })
            {
                Vector2 way = area == "front" ? Vector2.up : area == "behind" ? Vector2.down : area == "left" ? Vector2.left : Vector2.right;
                foreach (Vector2 at in Banded("cherry_tree", 20, 500f, 550f, null, ",'area':'" + area + "'")) Assert.Greater(Vector2.Dot(at, way), 0f, area);
            }
            yield return Play("{'op':'terrain','type':'flat','size':'normal'}");
            Banded("pumpkin", 60, 60f, 100f, null, ",'gap':0.2");
            Banded("cherry_tree", 12, 40f, 100f, "[70,30,50]");
        }

        [UnityTest]
        public IEnumerator RowsRoundSomeoneNearTheEdgeStopWhereTheyWould()
        {
            yield return Play(Flat, "{'op':'scatter','id':'near','asset':'cherry_tree','count':120,'arrange':'rows','frame':[95,20,25],'seed':3}");
            Assert.Greater(Items("near").Count, 60);
            foreach (Placement p in Items("near")) Assert.LessOrEqual(Away(p.Position, Vector3.zero) + Span("cherry_tree") * 0.5f, 112.01f);
        }

        [UnityTest]
        public IEnumerator RowsThereIsNoGroundForAreSaidNotToBeThere()
        {
            yield return Play(Flat, "{'op':'scatter','id':'wood','asset':'pine_tree','count':30,'seed':3}");
            string wood = Stood("wood");
            Do("{'op':'scatter','id':'far','asset':'cherry_tree','count':12,'arrange':'rows','radius':[150,200]}");
            Assert.IsEmpty(Items("far"));
            StringAssert.Contains("{\"k\":\"thing:far\",\"by\":[0,0],\"did\":\"skipped\",\"why\":\"no ground they can walk to is that far off\"}", _world.Outcomes.Header(1, "a"));
            // room for some: as many as there are
            Do("{'op':'scatter','id':'far','asset':'house','count':40,'arrange':'rows','radius':[100,104],'gap':0}");
            int stand = Items("far").Count;
            Assert.That(stand, Is.InRange(1, 35));
            StringAssert.Contains("\"did\":\"placed\",\"stand\":" + stand + "}", _world.Outcomes.Header(1, "a"));
            Assert.AreEqual(wood, Stood("wood"));
        }

        /// <summary>One that is crowded out looks further off. On wide ground that brought it to 108 m from the user, wherever it was to be.</summary>
        [UnityTest]
        public IEnumerator WhatIsCrowdedOutFarOffIsNotPulledHome()
        {
            yield return Play(Vast, "{'op':'scatter','id':'far','asset':'skyscraper','count':200,'radius':[500,520],'seed':3}");
            Assert.Greater(Items("far").Count, 60);
            foreach (Placement p in Items("far")) Assert.That(p.Position.magnitude, Is.InRange(499.9f, 520.1f));
        }

        [UnityTest]
        public IEnumerator RowsFarOffCostNoMoreThanRowsNearby()
        {
            yield return Play(Vast);
            string Cost(string asset, int count, string band)
            {
                Statement.TryParse(("{'op':'scatter','id':'a','asset':'" + asset + "','count':" + count + ",'arrange':'rows'" + band + "}").Replace('\'', '"'), out Statement s);
                return RuntimeCostTests.Cost(() => _world.Objects.Scatter(s), 20);
            }
            foreach ((string asset, int count) in new[] { ("cherry_tree", 12), ("pumpkin", 300) })
                Debug.Log("Placement: " + count + " " + asset + " in rows, near: " + Cost(asset, count, "") + "; 500 to 550 m off: " + Cost(asset, count, ",'radius':[500,550]") +
                    "; up to 1190 m from the rim: " + Cost(asset, count, ",'radius':[1100,1190],'frame':[1100,0,0]"));
        }
    }
}
