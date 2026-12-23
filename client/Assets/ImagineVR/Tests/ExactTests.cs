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
    }
}
