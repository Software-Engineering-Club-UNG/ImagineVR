using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// What already stands, changed by exactly what was asked for (`edits-v1`): and the same after a `reset`, an undo and a
    /// save as it was in front of the user.
    /// </summary>
    public sealed class ExactTests : PlayedWorld
    {
        Saves _saves;
        string _folder;
        readonly List<string> _notes = new List<string>();

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Application.temporaryCachePath, "exact-test-" + System.Guid.NewGuid().ToString("N"));
            Start();
        }

        void Start()
        {
            Bare();
            _world.Font = TMP_Settings.defaultFontAsset;
            _world.Roads = new RoadSystem(_world);
            _world.Noted += _notes.Add;
            _saves = _world.gameObject.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
            _notes.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            Sweep();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        /// <summary>A line as the conductor plays it. `{'op':...}`: with the quotes the other way about.</summary>
        Statement Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
            return s;
        }

        IEnumerator Made()
        {
            for (int i = 0; i < 3000 && _world.Terrain.Busy; i++) yield return null;
            Assert.IsFalse(_world.Terrain.Busy);
            yield return Seconds(0.3f);
        }

        IEnumerator Ground(string type = "flat")
        {
            Play("{'op':'terrain','type':'" + type + "','material':'grass','height':0.6,'seed':4,'t':0.2}");
            yield return Made();
        }

        IEnumerator Loaded()
        {
            for (int i = 0; i < 4000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            yield return Made();
        }

        /// <summary>Saved, the app started again, and the save loaded in it.</summary>
        IEnumerator Restart()
        {
            Assert.IsTrue(_saves.Save("place"));
            _saves.Flush();
            Sweep();
            yield return null;
            Start();
            Assert.IsTrue(_saves.Load("place"));
            yield return Loaded();
        }

        IEnumerator Undone()
        {
            Assert.IsTrue(_saves.Undo());
            yield return Loaded();
        }

        /// <summary>A turn that changes the place begins: what stands now is what an undo goes back to.</summary>
        void Turn() { _saves.BeginTurn("a change"); _saves.Mark(); }

        // ------------------------------------------------------------------ #194: a label, a sign, a light taken off

        /// <summary>Everything that wears what a statement gave this thing.</summary>
        List<GameObject> Hosts(string id)
        {
            var hosts = new List<GameObject>();
            Group g = _world.Objects.Get(id);
            if (g != null) hosts.AddRange(g.Extras.Where(e => e != null && (e.name.StartsWith("Look_") || e.GetComponent<Mover>() != null)));
            hosts.AddRange(_world.Props.All.Where(p => p != null && p.GroupId == id).Select(p => p.gameObject));
            hosts.AddRange(Creature.All.Where(c => c != null && c.GroupId == id).Select(c => c.gameObject));
            return hosts.Distinct().ToList();
        }

        string Worn(string id)
        {
            var worn = new List<string>();
            List<GameObject> hosts = Hosts(id);
            if (hosts.Exists(h => h.transform.Find("Label") != null)) worn.Add("label " + hosts.Find(h => h.transform.Find("Label") != null).transform.Find("Label").GetComponent<TextMeshPro>().text);
            if (hosts.Exists(h => h.transform.Find("Sign") != null)) worn.Add("sign " + hosts.Find(h => h.transform.Find("Sign") != null).transform.Find("Sign").GetComponent<TextMeshPro>().text);
            if (hosts.Exists(h => h.TryGetComponent(out LightSource l) && LightSource.All.Contains(l))) worn.Add("light");
            return string.Join(", ", worn);
        }

        const string Look = "'label':'Bob','sign':'OPEN','light':{'color':'#FFD9A0','range':8,'intensity':1},'tint':'#CC4040'";
        static readonly string[] Dressed =
        {
            "{'op':'spawn','id':'it','asset':'barn','at':[0,0,12],'solid':true," + Look + "}",
            "{'op':'spawn','id':'it','asset':'crate','at':[0,0,4],'physics':true," + Look + "}",
            "{'op':'spawn','id':'it','asset':'person','at':[0,0,5],'persona':'A baker.','name':'Bob'," + Look + "}",
            "{'op':'spawn','id':'it','asset':'car','path':[[5,0,5],[5,0,20]],'speed':1," + Look + "}",
        };

        [UnityTest]
        public IEnumerator EachPartOfALookComesOffByItselfAndTheThingStays([ValueSource(nameof(Dressed))] string line)
        {
            yield return Ground();
            Play(line);
            yield return Seconds(0.2f);
            Assert.AreEqual("label Bob, sign OPEN, light", Worn("it"));
            int hosts = Hosts("it").Count;
            Color tint = _world.Objects.Get("it")?.Tint ?? Color.clear;

            Play("{'op':'modify','id':'it','label':null}");
            Assert.AreEqual("sign OPEN, light", Worn("it"));
            Play("{'op':'modify','id':'it','light':null}");
            Assert.AreEqual("sign OPEN", Worn("it"));
            Play("{'op':'modify','id':'it','light':null,'label':null}");
            Assert.AreEqual("sign OPEN", Worn("it"), "taking off what is not there");
            Play("{'op':'modify','id':'it','label':'Bill','sign':null}");
            Assert.AreEqual("label Bill", Worn("it"), "put on again, and another taken off in the same breath");
            Play("{'op':'modify','id':'it','light':'#40FF40','sign':'SHUT'}");
            Assert.AreEqual("label Bill, sign SHUT, light", Worn("it"));
            Play("{'op':'modify','id':'it','light':null,'label':null,'sign':null,'health':null,'wobble':null}");
            Assert.AreEqual("", Worn("it"));
            Assert.AreEqual(hosts, Hosts("it").Count, "the thing itself is still there");
            Assert.AreEqual(tint, _world.Objects.Get("it")?.Tint ?? Color.clear, "the colour it was painted is not the light's");
        }

        [UnityTest]
        public IEnumerator WhatWasTakenOffStaysOffThroughAResizeAResetASaveAndAnUndo()
        {
            yield return Ground();
            Play(Dressed[0]);
            Play("{'op':'scatter','id':'posts','asset':'crate','count':3,'area':'front','radius':[5,8]," + Look + "}");
            Play("{'op':'modify','id':'it','label':null,'light':null}");
            Play("{'op':'modify','id':'posts','sign':null}");
            yield return Seconds(0.2f);
            Play("{'op':'modify','id':'it','scale':1.5}");
            Play("{'op':'modify','id':'posts','count':5}");
            Assert.AreEqual("sign OPEN", Worn("it"), "made bigger");
            Assert.AreEqual("label Bob, light", Worn("posts"), "and made again");
            _world.Play.Reset("it");
            yield return Seconds(0.2f);
            Assert.AreEqual("sign OPEN", Worn("it"), "and stood back where it began");
            yield return Restart();
            Assert.AreEqual("sign OPEN", Worn("it"), "and after a save");
            Assert.AreEqual("label Bob, light", Worn("posts"));

            Turn();
            Play("{'op':'modify','id':'it','sign':null,'light':'#FFFFFF'}");
            Assert.AreEqual("light", Worn("it"));
            yield return Undone();
            Assert.AreEqual("sign OPEN", Worn("it"), "and as it was, when that is taken back");
        }

        // ------------------------------------------------------------------ #192: moved and turned by so much

        Placement The(string id)
        {
            Group g = _world.Objects.Get(id);
            Assert.IsNotNull(g, id);
            Assert.AreEqual(1, g.Items.Count, id);
            return g.Items[0];
        }

        GameObject Extra(string id, string name) => _world.Objects.Get(id).Extras.Find(e => e != null && e.name.StartsWith(name));

        /// <summary>It stands there, turned so: what is drawn, its body and its label, and no body is met where it was.</summary>
        void Stands(string id, Vector3 at, float yaw, string when)
        {
            Placement p = The(id);
            Assert.Less(Vector3.Distance(at, p.Position), 0.01f, when + ": it is at " + p.Position.ToString("F3"));
            Assert.Less(Mathf.Abs(Mathf.DeltaAngle(yaw, p.Rotation.eulerAngles.y)), 0.1f, when + ": it is turned to " + p.Rotation.eulerAngles.y);
            var foot = new Vector3(at.x, _world.SurfaceHeight(at.x, at.z) + at.y, at.z);
            foreach (string part in new[] { "Solid", "Look_", "Turning_" })
            {
                GameObject extra = Extra(id, part);
                if (extra == null) continue;
                Assert.Less(Vector3.Distance(foot, extra.transform.position), 0.011f, when + ": " + extra.name);
                Assert.Less(Quaternion.Angle(p.Rotation, extra.transform.rotation), 0.1f, when + ": " + extra.name);
            }
        }

        bool Met(float x, float z, float from = 8f) => Physics.RaycastAll(new Vector3(x, _world.SurfaceHeight(x, z) + from, z), Vector3.down, from - 0.05f).Any(h => h.collider.name == "Solid");

        const string Sign = "{'op':'spawn','id':'sign','asset':'cube','at':[2,0,6],'scale':[2,1,0.1],'solid':true,'health':4," + Look + "}";

        [UnityTest]
        public IEnumerator HalfAMetreToTheLeftOfSomeoneTurnedIsThatInTheWorldAndSaidTwiceIsAMetre()
        {
            yield return Ground();
            Play(Sign);
            Play("{'op':'var','name':'hits'}");
            Play("{'op':'when','id':'r','event':'hit','target':'sign','do':[{'act':'add','var':'hits','by':1}]}");
            Play("{'op':'fx','id':'smoke','kind':'smoke','on':'sign'}");
            yield return Seconds(0.2f);
            GameObject body = Extra("sign", "Solid");
            int number = The("sign").Number;
            Assert.IsTrue(Met(2f, 6f));

            const string left = "{'op':'modify','id':'sign','move':[-0.5,0,0],'turn':15,'frame':[5,3,90]}";
            Turn();
            Play(left);
            Stands("sign", new Vector3(2f, 0f, 6.5f), 15f, "once");
            Assert.IsTrue(Met(2f, 6.5f));
            Assert.IsFalse(Met(2f, 6f), "its body is met where it was");
            Play(left);
            Stands("sign", new Vector3(2f, 0f, 7f), 30f, "twice");
            yield return Seconds(0.3f);
            Assert.AreSame(body, Extra("sign", "Solid"));
            Assert.AreEqual("sign", body.GetComponent<Hittable>().Group);
            Assert.AreEqual(number, The("sign").Number, "to the rules it is the one it was");
            Assert.AreEqual("label Bob, sign OPEN, light", Worn("sign"));
            Assert.Less(Vector3.Distance(GameObject.Find("Fx_smoke").transform.position, body.transform.position), 2f);
            StringAssert.Contains("\"k\":\"thing:sign\",\"by\":[0,0],\"did\":\"placed\",\"at\":[2,0,7],\"rot\":30}", _world.Outcomes.Header(1, "a"));
            string kept = string.Join("\n", _saves.Ledger.Lines());
            StringAssert.DoesNotContain("move", kept);
            StringAssert.DoesNotContain("turn", kept);
            Assert.IsTrue(Statement.TryParse(_saves.Ledger.Lines().First(l => l.Contains("\"id\":\"sign\"")), out Statement sign));
            Assert.Less(Vector3.Distance(new Vector3(2f, 0f, 7f), sign.Vec("at", Vector3.zero)), 0.01f, "kept as where it came to");
            Assert.AreEqual(30f, sign.Num("rot_y"), 0.1f);

            _world.Play.Reset("sign");
            yield return Seconds(0.2f);
            Stands("sign", new Vector3(2f, 0f, 7f), 30f, "after a reset");
            yield return Undone();
            Stands("sign", new Vector3(2f, 0f, 6f), 0f, "taken back");
            Play(left);
            Turn();
            Play("{'op':'modify','id':'sign','tint':'#112233'}");
            yield return Undone();
            Stands("sign", new Vector3(2f, 0f, 6.5f), 15f, "with a later change taken back");
            yield return Restart();
            Stands("sign", new Vector3(2f, 0f, 6.5f), 15f, "saved and loaded");
            Assert.AreEqual("label Bob, sign OPEN, light", Worn("sign"));
            Play("{'op':'modify','id':'sign','turn':-40}");
            yield return Restart();
            Stands("sign", new Vector3(2f, 0f, 6.5f), -25f, "turned, and once more");
            Assert.IsTrue(Met(2f, 6.5f));
            Assert.IsFalse(Met(2f, 6f));
        }

        [UnityTest]
        public IEnumerator WhatTurnedToFaceTheUserKeepsItsHeadingAndWhatStandsOnASlopeItsHeightOverIt()
        {
            yield return Ground("hills");
            Play("{'op':'spawn','id':'barn','asset':'barn','place':'left','distance':14,'solid':true}");
            Play("{'op':'spawn','id':'tilted','asset':'car','at':[8,0.4,9],'rot':[10,30,5],'rot_y':20,'frame':[1,2,33],'label':'X'}");
            Placement barn = The("barn"), tilted = The("tilted");
            Play("{'op':'modify','id':'barn','move':[0,0.5,14]}");
            Stands("barn", new Vector3(-14f, 0.5f, 14f), 90f, "moved");
            // as the server works it out (test_exact.py): it faced them from their left, and from there faces another way than they do
            StringAssert.Contains("\"at\":[-14,0.5,14],\"rot\":-45}", _world.Outcomes.Header(1, "a"));
            Play("{'op':'modify','id':'tilted','move':[3,0,1],'turn':-50,'frame':[0,0,180]}");
            Quaternion turned = Quaternion.Euler(0f, -50f, 0f) * tilted.Rotation;
            Vector3 there = tilted.Position + new Vector3(-3f, 0f, -1f);
            Assert.Less(Quaternion.Angle(turned, The("tilted").Rotation), 0.1f);
            yield return Restart();
            Stands("barn", new Vector3(-14f, 0.5f, 14f), 90f, "loaded");
            Assert.Less(Vector3.Distance(there, The("tilted").Position), 0.01f);
            Assert.Less(Quaternion.Angle(turned, The("tilted").Rotation), 0.1f, "tilted as it was, and turned");
        }

        [UnityTest]
        public IEnumerator InARoomItMovesAsTheUserFacesAndNotThroughTheWall()
        {
            yield return Ground();
            Play("{'op':'structure','id':'home','theme':'house','entry':'hall','frame':[0,12,0],'rot_y':30,'zones':[{'id':'hall','center':[0,0,0],'size':[8,3,8],'openings':[{'side':'south','door':'way'}]}],'doors':[{'id':'way'}]}");
            yield return Seconds(0.5f);
            Assert.IsTrue(_world.Structures.TryRoomPose("hall", out Pose room));
            Play("{'op':'spawn','id':'chair','asset':'chair','room':'hall','at':[1,0,1],'solid':true}");
            Placement was = The("chair");
            Play("{'op':'modify','id':'chair','move':[0,0,1],'turn':10}");
            Vector3 there = was.Position + Vector3.forward;
            Stands("chair", there, 40f, "in the room");
            Vector3 local = Quaternion.Inverse(room.rotation) * (there - new Vector3(room.position.x, 0f, room.position.z));
            StringAssert.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\"at\":[{0:0.##}", local.x), _world.Outcomes.Header(1, "a"), "measured as its room is");
            _notes.Clear();
            Play("{'op':'modify','id':'chair','move':[0,0,20]}");
            Stands("chair", there, 40f, "at the wall");
            StringAssert.Contains("wall", string.Join("|", _notes));
            yield return Restart();
            Stands("chair", there, 40f, "loaded");
        }

        [UnityTest]
        public IEnumerator WhatIsNotOneStillThingStaysWhereItIsAndTheUserIsToldWhy()
        {
            yield return Ground();
            Play("{'op':'spawn','id':'row','asset':'crate','at':[4,0,4],'repeat':3,'step':[2,0,0]}");
            Play("{'op':'spawn','id':'post_1','asset':'crate','at':[-4,0,4]}");
            Play("{'op':'spawn','id':'post_2','asset':'crate','at':[-6,0,4]}");
            Play("{'op':'scatter','id':'trees','asset':'pine_tree','count':5,'area':'front'}");
            Play("{'op':'spawn','id':'bus','asset':'bus','path':[[15,0,5],[15,0,40]],'speed':2}");
            Play("{'op':'spawn','id':'cow','asset':'cow','at':[-9,0,9],'behavior':'wander'}");
            Play("{'op':'spawn','id':'ball','asset':'crate','at':[0,0,9],'physics':true}");
            Play("{'op':'spawn','id':'moon','asset':'cube','at':[0,20,30],'motion':'orbit'}");
            Play("{'op':'spawn','id':'beam','asset':'cube','at':[-12,3,4],'scale':[3,0.2,0.2]}");
            Play("{'op':'spawn','id':'bucket','asset':'crate','at':[-12,1,4],'scale':0.4,'physics':true}");
            Play("{'op':'joint','id':'j','kind':'rope','a':'bucket','to':'beam'}");
            Play("{'op':'spawn','id':'wall','asset':'cube','at':[0,0,3],'scale':[3,2,0.3],'solid':true}");
            yield return Seconds(0.3f);
            List<Vector3> All() => _world.Objects.Groups.Where(g => !g.Id.StartsWith(World.Cover)).SelectMany(g => g.Items.Select(p => p.Position)).ToList();
            List<Vector3> before = All();
            foreach ((string id, string why) in new[] { ("row", "several"), ("post", "2 things"), ("trees", "several"), ("bus", "moves by itself"), ("cow", "moves by itself"), ("ball", "loose"),
                ("moon", "moves by itself"), ("beam", "joined"), ("nothing_such", "nothing of that name"), ("wall", "you are standing there") })
            {
                _notes.Clear();
                Play("{'op':'modify','id':'" + id + "','move':[0,0,-3],'turn':20,'tint':'#112233'}");
                Assert.AreEqual(1, _notes.Count(n => n.Contains(why) && n.Contains(id.Replace('_', ' '))), id + ": " + string.Join("|", _notes));
                CollectionAssert.AreEqual(before, All(), id);
                StringAssert.Contains("\"k\":\"modify:" + id + "\",\"by\":[0,0],\"did\":\"failed\",\"why\":\"it was not moved", _world.Outcomes.Header(1, "a"));
            }
            Assert.AreEqual(new Color32(0x11, 0x22, 0x33, 0xFF), (Color32)_world.Objects.Get("row").Tint, "what else was asked for is done");
            StringAssert.Contains("\"k\":\"thing:wall\",\"by\":[0,0],\"did\":\"placed\",\"at\":[0,0,3]", _world.Outcomes.Header(1, "a"), "and the server knows where it still is");
            _notes.Clear();
            Play("{'op':'modify','id':'wall','move':[0,0,900]}");
            StringAssert.Contains("edge", string.Join("|", _notes));
            CollectionAssert.AreEqual(before, All());
        }

        // ------------------------------------------------------------------ #193: put on something

        Prop Loose(string id) => _world.Props.All.FirstOrDefault(p => p != null && p.GroupId == id);

        /// <summary>What is drawn of a thing: its corners in the world.</summary>
        List<Vector3> Drawn(string id)
        {
            Prop loose = Loose(id);
            if (loose != null) return loose.Def.Mesh.vertices.Select(v => loose.transform.TransformPoint(v)).ToList();
            Placement p = The(id);
            Matrix4x4 at = Matrix4x4.TRS(_world.Objects.Foot(p.Position, p.OnWater), p.Rotation, p.Scale * _world.Objects.Get(id).Scale);
            return p.Mesh.vertices.Select(v => at.MultiplyPoint3x4(v)).ToList();
        }

        /// <summary>How high something is drawn under a point, by a ray and a collider made for that; NaN where there is nothing of it.</summary>
        float Top(string id, Vector3 at)
        {
            Placement p = The(id);
            var shape = new GameObject("Drawn");
            shape.transform.SetPositionAndRotation(_world.Objects.Foot(p.Position, p.OnWater), p.Rotation);
            shape.transform.localScale = p.Scale * _world.Objects.Get(id).Scale;
            var body = shape.AddComponent<MeshCollider>();
            body.sharedMesh = p.Mesh;
            Physics.SyncTransforms();
            float top = body.Raycast(new Ray(new Vector3(at.x, shape.transform.position.y + 50f, at.z), Vector3.down), out RaycastHit hit, 100f) ? hit.point.y : float.NaN;
            Object.DestroyImmediate(shape);
            return top;
        }

        /// <summary>One stands on the other: it neither floats nor sinks, and is over it with all its corners.</summary>
        void Touches(string id, string under, string when)
        {
            List<Vector3> drawn = Drawn(id);
            float low = drawn.Min(v => v.y);
            var middle = new Vector3((drawn.Min(v => v.x) + drawn.Max(v => v.x)) * 0.5f, 0f, (drawn.Min(v => v.z) + drawn.Max(v => v.z)) * 0.5f);
            Assert.AreEqual(Top(under, middle), low, 0.01f, when + ": " + id + " on " + under);
            foreach (Vector3 v in drawn.Where(v => v.y < low + 0.02f)) Assert.AreEqual(low, Top(under, Vector3.Lerp(middle, v, 0.9f)), 0.02f, when + ": a corner of " + id + " is over the edge of " + under);
        }

        Vector3 At(string id) => Loose(id) != null ? Loose(id).transform.position : _world.Objects.Foot(The(id).Position, The(id).OnWater);

        /// <summary>Where one stands from the middle of the other, along that one's own sides.</summary>
        Vector2 Off(string id, string under)
        {
            Vector3 off = Quaternion.Inverse(The(under).Rotation) * (At(id) - At(under));
            return new Vector2(off.x, off.z);
        }

        const string Hall = "{'op':'structure','id':'home','theme':'house','entry':'hall','frame':[0,12,0],'rot_y':30,'zones':[{'id':'hall','center':[0,0,0],'size':[8,3,8],'openings':[{'side':'south','door':'way'}]}],'doors':[{'id':'way'}]}";

        [UnityTest]
        public IEnumerator WhatIsPutOnATableTouchesItAndStaysWithIt([Values(false, true)] bool indoors)
        {
            yield return Ground(indoors ? "flat" : "hills");
            string room = indoors ? ",'room':'hall'" : "";
            if (indoors) { Play(Hall); yield return Seconds(0.5f); }
            Play("{'op':'spawn','id':'table','asset':'table','at':[" + (indoors ? "1,0,1" : "3,0,6") + "],'rot_y':35,'scale':1.6,'solid':true" + room + "}");
            Play("{'op':'spawn','id':'mug','asset':'mug','on':'table','offset':[0.3,0,0.2],'frame':[3,-2,120]" + room + "}");
            Play("{'op':'spawn','id':'cup','asset':'mug','on':'table','offset':[-0.3,0,0.2],'physics':true,'frame':[-1,4,250]" + room + "}");
            Touches("mug", "table", "at once");
            Touches("cup", "table", "at once");
            yield return Seconds(2f);
            void There(string when)
            {
                Touches("mug", "table", when);
                Touches("cup", "table", when);
                Assert.Less(Vector2.Distance(new Vector2(0.3f, 0.2f), Off("mug", "table")), 0.03f, when + ": the mug is at " + Off("mug", "table"));
                Assert.Less(Vector2.Distance(new Vector2(-0.3f, 0.2f), Off("cup", "table")), 0.03f, when + ": the cup is at " + Off("cup", "table"));
            }
            There("after a while");
            StringAssert.Contains("\"k\":\"thing:mug\",\"by\":[0,0],\"did\":\"placed\",\"at\":[", _world.Outcomes.Header(1, "a"));
            Turn();
            Play("{'op':'modify','id':'table','move':[-1,0,0.5],'turn':50,'frame':[0,0,20]}");
            There("moved with it");
            yield return Seconds(1f);
            There("moved with it, a while later");
            yield return Restart();
            yield return Seconds(1f);
            There("saved and loaded");
            Play("{'op':'modify','id':'table','scale':2.2}");
            There("on a bigger one");
            yield return Seconds(1f);
            There("on a bigger one, a while later");
            yield return Restart();
            yield return Seconds(1f);
            There("on a bigger one, saved and loaded");
        }

        [UnityTest]
        public IEnumerator ItStandsOnWhatIsDrawnAndGoesOnTouchingWhenThatIsMadeAnew()
        {
            yield return Ground();
            Play("{'op':'make','name':'stand','parts':[{'shape':'cube','size':[2,0.7,1.2],'at':[0,0.35,0]}]}");
            Play("{'op':'spawn','id':'stand','asset':'stand','at':[5,0,5]}");
            Play("{'op':'spawn','id':'shelf','asset':'bookshelf','at':[-4,0,5],'scale':[1.2,1,1.5]}");
            Play("{'op':'spawn','id':'picnic','asset':'picnic_table','at':[0,0,9]}");
            Play("{'op':'spawn','id':'block','asset':'cylinder','at':[8,0.5,9],'scale':[1,0.6,2]}");
            foreach (string under in new[] { "stand", "shelf", "picnic", "block" })
            {
                Play("{'op':'spawn','id':'on_" + under + "','asset':'mug','on':'" + under + "'}");
                Touches("on_" + under, under, "put there");
            }
            Assert.Greater(At("on_picnic").y, At("picnic").y + 0.6f, "on the table, and not on its bench");
            Play("{'op':'spawn','id':'plate','asset':'cube','scale':[0.2,0.02,0.2],'rot_y':30,'on':'on_stand'}");
            Assert.IsNull(_world.Objects.Get("plate"), "a mug is no table");
            Play("{'op':'spawn','id':'tray','asset':'cube','scale':[0.6,0.05,0.4],'rot_y':30,'on':'stand','offset':[0.5,0,0]}");
            Play("{'op':'spawn','id':'top','asset':'mug','on':'tray'}");
            Touches("top", "tray", "a stack");
            // on the seat of what has a back to it, and on one of two posts and not between them
            Play("{'op':'make','name':'settle','parts':[{'shape':'cube','size':[1,0.4,0.6],'at':[0,0.2,0]},{'shape':'cube','size':[1,1,0.04],'at':[0,0.5,-0.3]}]}");
            Play("{'op':'make','name':'posts','parts':[{'shape':'cube','size':[0.4,0.8,0.6],'at':[-0.5,0.4,0]},{'shape':'cube','size':[0.4,0.8,0.6],'at':[0.5,0.4,0]}]}");
            Play("{'op':'spawn','id':'settle','asset':'settle','at':[-8,0,8]}");
            Play("{'op':'spawn','id':'posts','asset':'posts','at':[-8,0,12]}");
            Play("{'op':'spawn','id':'on_settle','asset':'mug','on':'settle'}");
            Touches("on_settle", "settle", "on its seat");
            Play("{'op':'spawn','id':'lid','asset':'cube','scale':0.3,'on':'posts'}");
            Assert.AreEqual(Top("posts", At("lid")), At("lid").y, 0.01f, "nothing is under it");
            // the detailed one comes, and is higher
            Play("{'op':'make','name':'stand','parts':[{'shape':'cube','size':[0.2,0.9,0.2],'at':[0,0.45,0]},{'shape':'cube','size':[2.2,0.1,1.4],'at':[0,0.95,0]}]}");
            foreach (string id in new[] { "on_stand", "tray" }) Touches(id, "stand", "made anew");
            Touches("top", "tray", "made anew");
            yield return Restart();
            foreach (string id in new[] { "on_stand", "tray" }) Touches(id, "stand", "loaded");
            Touches("top", "tray", "loaded");
            Touches("on_shelf", "shelf", "loaded");
            // what it stood on is gone, and a save has it where it was
            Vector3 there = At("on_shelf");
            Play("{'op':'remove','id':'shelf'}");
            yield return Seconds(1.5f);
            yield return Restart();
            Assert.Less(Vector3.Distance(there, At("on_shelf")), 0.01f, "loaded, with nothing under it");
            yield return Ground("hills");
            foreach (string id in new[] { "on_stand", "tray" }) Touches(id, "stand", "on other ground");
            Touches("top", "tray", "on other ground");
        }

        [UnityTest]
        public IEnumerator WhatHasNowhereToStandIsNotPutAnywhereAndTheUserIsToldWhy()
        {
            yield return Ground();
            Play("{'op':'spawn','id':'table','asset':'table','at':[0,0,5]}");
            Play("{'op':'spawn','id':'ramp','asset':'cube','at':[4,0,5],'rot':[20,0,0]}");
            Play("{'op':'spawn','id':'cart','asset':'cube','at':[6,0,5],'physics':true}");
            Play("{'op':'spawn','id':'row','asset':'table','at':[-6,0,5],'repeat':3,'step':[-3,0,0]}");
            Play("{'op':'spawn','id':'peak','asset':'cone','at':[0,0,12],'scale':2}");
            yield return Seconds(0.3f);
            void Nowhere(string item, string on, string why)
            {
                _notes.Clear();
                Play("{'op':'spawn','id':'new'," + item + ",'on':'" + on + "'}");
                Assert.IsNull(_world.Objects.Get("new"), on);
                Assert.IsNull(Loose("new"), on);
                Assert.AreEqual(1, _notes.Count(n => n.Contains(why)), on + ": " + string.Join("|", _notes));
                StringAssert.Contains("{\"k\":\"thing:new\",\"by\":[0,0],\"did\":\"skipped\",\"why\":\"it was not put on the " + on, _world.Outcomes.Header(1, "a"));
            }
            Nowhere("'asset':'mug'", "desk", "nothing of that name");
            Nowhere("'asset':'mug'", "ramp", "tilted");
            Nowhere("'asset':'mug'", "cart", "loose");
            Nowhere("'asset':'mug'", "row", "several");
            Nowhere("'asset':'crate'", "peak", "no flat top");
            Play("{'op':'spawn','id':'post','asset':'cube','at':[-2,0,12],'scale':[0.3,1,0.2]}");
            Play("{'op':'make','name':'posts','parts':[{'shape':'cube','size':[0.45,0.8,0.6],'at':[-0.475,0.4,0]},{'shape':'cube','size':[0.45,0.8,0.6],'at':[0.475,0.4,0]}]}");
            Play("{'op':'spawn','id':'posts','asset':'posts','at':[-8,0,12]}");
            Nowhere("'asset':'cube','scale':[0.8,0.5,0.5]", "posts", "nowhere on top of it is flat enough, for something of 0.8 by 0.5 m");
            Nowhere("'asset':'cube','scale':0.8", "post", "too small: 0.3 by 0.2 m, for something of 0.8 by 0.8 m");
            Nowhere("'asset':'cube','scale':[9,0.1,9]", "table", "too small");
            Nowhere("'asset':'cube','scale':[9,0.1,9],'physics':true", "table", "too small");
            Nowhere("'asset':'person','persona':'A baker.'", "table", "walks about");
            Play("{'op':'make','name':'settle','parts':[{'shape':'cube','size':[1,0.4,0.6],'at':[0,0.2,0]},{'shape':'cube','size':[1,1,0.04],'at':[0,0.5,-0.3]}]}");
            Play("{'op':'spawn','id':'settle','asset':'settle','at':[-3,0,12]}");
            Nowhere("'asset':'mug','physics':true", "settle", "would not lie on it");
            // what names nothing at all is as if it had not been said
            Play("{'op':'spawn','id':'odd','asset':'crate','at':[0,0,20],'on':[['x'],1]}");
            Assert.Less(Vector3.Distance(new Vector3(0f, 0f, 20f), The("odd").Position), 0.01f);
            // one after another, each beside the others, until there is no more room
            int put = 0;
            for (; put < 60; put++)
            {
                _notes.Clear();
                Play("{'op':'spawn','id':'box_" + put + "','asset':'cube','scale':0.3,'on':'table'}");
                if (_world.Objects.Get("box_" + put) == null) break;
                Touches("box_" + put, "table", "box " + put);
                for (int i = 0; i < put; i++)
                {
                    Vector2 off = Off("box_" + i, "table") - Off("box_" + put, "table");
                    Assert.Greater(Mathf.Max(Mathf.Abs(off.x), Mathf.Abs(off.y)), 0.29f, i + " and " + put + " stand in one another");
                }
            }
            Assert.That(put, Is.InRange(3, 40));
            StringAssert.Contains("no room left", string.Join("|", _notes));
            Nowhere("'asset':'cube','scale':0.3,'physics':true", "table", "no room left");
        }

        [UnityTest]
        public IEnumerator WhatIsPutOnAFloorTheUserStandsOnGoesBesideThem()
        {
            yield return Ground();
            Play("{'op':'spawn','id':'floor','asset':'cube','at':[0,0,0],'scale':[5,0.2,5],'solid':true}");
            yield return Seconds(0.3f);
            Play("{'op':'spawn','id':'post','asset':'cube','scale':[0.4,1.5,0.4],'solid':true,'on':'floor'}");
            Touches("post", "floor", "beside them");
            Vector3 off = At("post") - _rig.Head.position;
            Assert.Greater(new Vector2(off.x, off.z).magnitude, 0.45f);
        }

        // ------------------------------------------------------------------ #195: a row, evenly spaced

        /// <summary>How far apart things stand along the way from the first to the last, each from the next: from what is drawn of them.</summary>
        List<float> Gaps(params string[] ids)
        {
            List<Vector2> Seen(string id) => Drawn(id).Select(v => new Vector2(v.x, v.z)).ToList();
            Vector2 Middle(string id) { List<Vector2> d = Seen(id); return new Vector2(d.Min(v => v.x) + d.Max(v => v.x), d.Min(v => v.y) + d.Max(v => v.y)) * 0.5f; }
            Vector2 way = (Middle(ids[ids.Length - 1]) - Middle(ids[0])).normalized;
            var gaps = new List<float>();
            for (int i = 1; i < ids.Length; i++) gaps.Add(Seen(ids[i]).Min(v => Vector2.Dot(v, way)) - Seen(ids[i - 1]).Max(v => Vector2.Dot(v, way)));
            return gaps;
        }

        static readonly string[] Five = { "stand_1", "stand_2", "stand_3", "stand_4", "stand_5" };

        IEnumerator Stalls(string type)
        {
            yield return Ground(type);
            // of all sizes and turned all ways, on the slant from one end to the other and nowhere near even
            Play("{'op':'spawn','id':'stand_1','asset':'cube','at':[-6,0,4],'scale':[1,1,1],'solid':true,'label':'one'}");
            Play("{'op':'spawn','id':'stand_2','asset':'cube','at':[-5,0,6],'scale':[2,1,0.5],'rot_y':30,'solid':true,'label':'two','tint':'#FF0000'}");
            Play("{'op':'spawn','id':'stand_3','asset':'table','at':[2,0.5,7],'scale':1.5,'rot_y':70,'label':'three'}");
            Play("{'op':'spawn','id':'stand_4','asset':'cube','at':[3,0,11],'scale':[0.6,2,0.6],'rot_y':10,'solid':true,'label':'four'}");
            Play("{'op':'spawn','id':'stand_5','asset':'cube','at':[6,0,13],'scale':[1.5,1,1.5],'rot_y':45,'solid':true,'label':'five'}");
            yield return Seconds(0.2f);
        }

        [UnityTest]
        public IEnumerator ARowIsSpacedEvenlyBetweenItsEndsAndComesBackAsOne([Values("flat", "hills")] string ground)
        {
            yield return Stalls(ground);
            Play("{'op':'spawn','id':'mug','asset':'mug','on':'stand_3'}");
            List<Placement> was = Five.Select(The).ToList();
            GameObject body = Extra("stand_2", "Solid");
            Turn();
            Play("{'op':'arrange','ids':['stand_1','stand_2','stand_3','stand_4','stand_5']}");
            void Even(string when)
            {
                List<float> gaps = Gaps(Five);
                Assert.Greater(gaps.Min(), 0.1f, when);
                Assert.Less(gaps.Max() - gaps.Min(), 0.02f, when + ": " + string.Join(", ", gaps));
                for (int i = 0; i < 5; i++)
                {
                    Placement p = The(Five[i]);
                    if (i == 0 || i == 4) Assert.Less(Vector3.Distance(was[i].Position, p.Position), 0.001f, when + ": an end moved");
                    Assert.AreEqual(was[i].Position.y, p.Position.y, 0.001f, when);
                    Stands(Five[i], p.Position, was[i].Rotation.eulerAngles.y, when);
                }
                Touches("mug", "stand_3", when);
                Assert.AreEqual("label two", Worn("stand_2"), when);
                Assert.AreEqual(new Color32(0xFF, 0, 0, 0xFF), (Color32)_world.Objects.Get("stand_2").Tint, when);
            }
            Even("lined up");
            for (int i = 0; i < 5; i++) Assert.AreEqual(was[i].Number, The(Five[i]).Number, "to the rules it is the one it was");
            Assert.AreSame(body, Extra("stand_2", "Solid"));
            Assert.AreEqual("stand_2", _world.Objects.Get("stand_2").Id);
            foreach (int i in new[] { 2, 3, 4 }) StringAssert.Contains("{\"k\":\"thing:stand_" + i + "\",\"by\":[0,0],\"did\":\"placed\",\"at\":[", _world.Outcomes.Header(1, "a"));
            List<Vector3> there = Five.Select(id => The(id).Position).ToList();
            Play("{'op':'modify','id':'stand_4','tint':'#00FF00'}");
            yield return Restart();
            Even("saved and loaded");
            for (int i = 0; i < 5; i++) Assert.Less(Vector3.Distance(there[i], The(Five[i]).Position), 0.01f, Five[i]);
            // said again, it is as it is
            Turn();
            Play("{'op':'arrange','ids':['stand_1','stand_2','stand_3','stand_4','stand_5']}");
            Even("once more");
            yield return Undone();
            Even("the second taken back");
        }

        [UnityTest]
        public IEnumerator TakenBackARowIsWhereItAllWas()
        {
            yield return Stalls("flat");
            List<Vector3> was = Five.Select(id => The(id).Position).ToList();
            Turn();
            Play("{'op':'arrange','ids':['stand_1','stand_2','stand_3','stand_4','stand_5']}");
            Assert.Greater(Vector3.Distance(was[2], The("stand_3").Position), 0.3f);
            yield return Undone();
            for (int i = 0; i < 5; i++) Assert.Less(Vector3.Distance(was[i], The(Five[i]).Position), 0.001f, Five[i]);
        }

        [UnityTest]
        public IEnumerator ARowThatCannotBeLeavesEveryOneWhereItIsAndTheUserIsToldWhy()
        {
            yield return Stalls("flat");
            Play("{'op':'spawn','id':'cow','asset':'cow','at':[-9,0,9],'behavior':'wander'}");
            Play("{'op':'spawn','id':'ball','asset':'crate','at':[0,0,15],'physics':true}");
            Play("{'op':'spawn','id':'far','asset':'cube','at':[-3,0,-2],'solid':true}");
            Play("{'op':'spawn','id':'near','asset':'cube','at':[3,0,2],'solid':true}");
            yield return Seconds(0.2f);
            List<Vector3> was = Five.Select(id => The(id).Position).ToList();
            void Not(string ids, string why)
            {
                _notes.Clear();
                Play("{'op':'arrange','ids':[" + ids + "]}");
                Assert.AreEqual(1, _notes.Count(n => n.StartsWith("nothing was lined up") && n.Contains(why)), ids + ": " + string.Join("|", _notes));
                for (int i = 0; i < 5; i++) Assert.AreEqual(was[i], The(Five[i]).Position, ids + ": " + Five[i]);
                StringAssert.Contains("{\"k\":\"arrange:\",\"by\":[0,0],\"did\":\"failed\",\"why\":\"", _world.Outcomes.Header(1, "a"));
            }
            Not("'stand_1','stand_5'", "something between");
            Not("'stand_1','stand_2','stand_9','stand_5'", "the stand 9: there is nothing of that name");
            Not("'stand_1','stand_2','stand_3','stand_2','stand_5'", "the stand 2: it was named twice");
            Not("'stand_1','stand_2','cow','stand_5'", "the cow: it moves by itself");
            Not("'stand_1','stand_2','ball','stand_5'", "the ball: it is loose");
            Not("'stand_1','stand_4','stand_3','stand_5','stand_2'", "m more between");
            Not("'far','stand_4','near'", "the stand 4: you are standing there");
            // and the row is made shorter until it does not fit
            for (int i = 0; i < 12; i++)
            {
                Play("{'op':'modify','id':'stand_5','move':[-1,0,-0.75]}");
                was = Five.Select(id => The(id).Position).ToList();
                _notes.Clear();
                Play("{'op':'arrange','ids':['stand_1','stand_2','stand_3','stand_4','stand_5']}");
                if (_notes.Count > 0) break;
                List<float> gaps = Gaps(Five);
                Assert.GreaterOrEqual(gaps.Min(), -0.001f);
                Assert.Less(gaps.Max() - gaps.Min(), 0.02f, string.Join(", ", gaps));
            }
            StringAssert.Contains("m more between", string.Join("|", _notes));
            for (int i = 0; i < 5; i++) Assert.AreEqual(was[i], The(Five[i]).Position, Five[i]);
        }
    }
}
