using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What has a body does not come up round the user (#256).</summary>
    public partial class PlacementTests
    {
        Vector3 Body => new Vector3(_rig.Head.position.x, _rigObject.transform.position.y, _rig.Head.position.z);

        /// <summary>What there is, but for the ground and themselves, in the room the user takes up.</summary>
        string InTheUser(float from = 0.36f)
        {
            Physics.SyncTransforms();
            float top = _rig.Head.position.y - 0.2f;
            return string.Join(", ", Physics.OverlapCapsule(Body + Vector3.up * (from + 0.28f), new Vector3(Body.x, top, Body.z), 0.28f, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => !c.transform.IsChildOf(_rigObject.transform) && !(c is MeshCollider)).Select(c => c.name));
        }

        /// <summary>Applies a statement where the user stands: they are where they were, with nothing in them, then and a while later.</summary>
        IEnumerator Clear(string line, string what = null)
        {
            Pose head = new Pose(_rig.Head.position, _rig.Head.rotation), rig = new Pose(_rigObject.transform.position, _rigObject.transform.rotation);
            Do(line);
            Assert.AreEqual(head, new Pose(_rig.Head.position, _rig.Head.rotation), line);
            Assert.AreEqual(rig, new Pose(_rigObject.transform.position, _rigObject.transform.rotation), line);
            Assert.AreEqual("", InTheUser(), line);
            yield return Seconds(1f);
            Assert.AreEqual("", InTheUser(), line + ", a while later");
            Assert.Less(Away(rig.position, _rigObject.transform.position), 0.02f, line + ": it pushed them away");
            if (what != null) Do("{'op':'remove','id':'" + what + "'}");
        }

        int Count(string id) => Items(id).Count + _world.Props.All.Count(p => p != null && p.GroupId == id);

        [UnityTest]
        public IEnumerator WhatHasABodyDoesNotComeUpRoundTheUser()
        {
            yield return Play(Flat);
            foreach (string where in new[] { "'at':[0,0,0]", "'place':'center'", "'at':[0.2,0,-0.1],'scale':1.6", "'at':[0,0,0],'rot':[20,30,10]", "'at':[0,0.9,0]", "'at':[0,0,0],'physics':true" })
            {
                yield return Clear("{'op':'spawn','id':'box','asset':'crate','solid':true," + where + "}");
                Assert.AreEqual(1, Count("box"), where);
                StringAssert.Contains("{\"k\":\"thing:box\",\"by\":[0,0],\"did\":\"placed\",\"at\":[", _world.Outcomes.Header(1, "a"), where);
                // beside them, and not at the other end of the place
                Vector3 at = Items("box").Count > 0 ? Items("box")[0].Position : _world.Props.All.First(p => p.GroupId == "box").transform.position;
                Assert.That(Away(at, Body), Is.InRange(0.5f, 2.5f), where);
            }
            Do("{'op':'remove','id':'box'}");
            // a run of them moves as one
            yield return Clear("{'op':'spawn','id':'run','asset':'crate','at':[-3,0,0],'repeat':7,'step':[1,0,0],'solid':true}");
            Assert.AreEqual(7, Items("run").Count);
            for (int i = 1; i < 7; i++) Assert.AreEqual(1f, Items("run")[i].Position.x - Items("run")[i - 1].Position.x, 0.2f);
            yield return Clear("{'op':'spawn','id':'wall','asset':'cube','at':[0,0,0],'scale':[8,2.5,0.4],'solid':true}");
            yield return Clear("{'op':'scatter','id':'boxes','asset':'crate','count':14,'area':'around','radius':[0,4],'height':[0,0.1],'solid':true,'seed':2}");
            yield return Clear("{'op':'scatter','id':'loose','asset':'crate','count':20,'area':'around','radius':[0.6,3],'physics':true,'seed':2}");
            Assert.Greater(Count("boxes"), 3);
            Assert.Greater(Count("loose"), 10);
            // the user goes on while a reply comes in: what counts is where they are when it does
            for (int i = 0; i < 4; i++)
            {
                _rigObject.transform.position = new Vector3(20f + i * 7f, 0f, 10f - i * 5f);
                yield return Clear("{'op':'spawn','id':'post" + i + "','asset':'crate','frame':[" + (20 + i * 7) + "," + (10 - i * 5) + ",40],'at':[0,0,0.1],'solid':true}");
                Assert.AreEqual(1, Items("post" + i).Count);
            }
        }

        [UnityTest]
        public IEnumerator WhatTheUserCanStandOnUnderOrInGoesWhereItIsPut()
        {
            yield return Play(Flat);
            Do("{'op':'make','name':'gateway','parts':[{'shape':'arch','position':[0,1.5,0],'size':[3,3,0.8]}]}");
            Assert.IsNotNull(Library.Asset("gateway")?.Shapes, "precondition");
            foreach (string line in new[]
            {
                "{'op':'spawn','id':'floor','asset':'cube','at':[0,0,0],'scale':[6,0.2,6],'solid':true}", "{'op':'spawn','id':'ceiling','asset':'cube','at':[0,2.6,0],'scale':[6,0.2,6],'solid':true}",
                "{'op':'spawn','id':'arch','asset':'gateway','at':[0,0,0],'solid':true}", "{'op':'spawn','id':'near','asset':'crate','at':[1.1,0,0],'solid':true}",
                "{'op':'spawn','id':'ghost','asset':'crate','at':[0,0,0]}",                                      // no body: it shuts nobody in
                "{'op':'spawn','id':'ball','asset':'tennis_ball','at':[0,0,0.1],'physics':true}",                // kicked aside
            })
            {
                Statement s = Do(line);
                Assert.IsFalse(s.Fields.ContainsKey("_took"), line);
                if (Items(s.Str("id")).Count > 0) Assert.AreEqual(s.Vec("at", Vector3.one), Items(s.Str("id")).Single().Position, line);
                Assert.AreEqual(1, Count(s.Str("id")), line);
            }
            Assert.AreEqual("{\"turn\":1,\"played\":[0,0],\"of\":[]}", _world.Outcomes.Header(1, "a"));
            yield return Seconds(1f);
            Assert.AreEqual("", InTheUser());
            // nor does anything give way to someone who rides: they are in a body of their own
            Do("{'op':'ride','asset':'horse'}");
            Assert.IsTrue(_vehicle.Riding, "precondition");
            Do("{'op':'spawn','id':'jump','asset':'crate','at':[0,0,0.4],'solid':true}");
            Assert.AreEqual(new Vector3(0f, 0f, 0.4f), Items("jump").Single().Position);
        }

        static string Entered(float width, float depth, float turn) => House(width, depth, turn, "south").Replace("'entry'", "'enter':true,'entry'");

        /// <summary>Is all of each of them within the walls?</summary>
        void InTheRoom(string id, float width, float depth)
        {
            Assert.IsTrue(_world.Structures.TryRoomPose("hall", out Pose room));
            AssetDef def = Library.Asset(_world.Objects.Get(id).Asset);
            foreach (Placement p in Items(id))
                for (int i = 0; i < 4; i++)
                {
                    Vector3 corner = p.Position + p.Rotation * Vector3.Scale(new Vector3(i < 2 ? def.Bounds.min.x : def.Bounds.max.x, 0f, i % 2 == 0 ? def.Bounds.min.z : def.Bounds.max.z), p.Scale);
                    Vector3 local = Quaternion.Inverse(room.rotation) * (corner - room.position);
                    Assert.IsTrue(Mathf.Abs(local.x) <= width / 2f - 0.05f && Mathf.Abs(local.z) <= depth / 2f - 0.05f, id + " is not in its room: a corner is at " + local);
                }
        }

        [UnityTest]
        public IEnumerator WhatGivesWayInARoomStaysInItAndIsToldByItsMeasure()
        {
            yield return Play(Flat, Entered(5f, 7f, 30f));
            Assert.IsNotNull(_world.Structures.RoomAt(Body), "precondition: they are in it");
            yield return Clear("{'op':'scatter','id':'desks','asset':'table','count':6,'room':'hall','arrange':'rows','solid':true}");
            Assert.IsTrue(_world.Objects.Get("desks").Source.Fields.ContainsKey("_took"), "precondition: some of them were in the way");
            Assert.AreEqual(6, Items("desks").Count);
            InTheRoom("desks", 5f, 7f);
            for (int i = 0; i < 6; i++) for (int j = 0; j < i; j++) Assert.Greater(Away(Items("desks")[i].Position, Items("desks")[j].Position), 0.85f, "one in another");
            Do("{'op':'remove','id':'desks'}");
            yield return Seconds(1f);
            Do("{'op':'scatter','id':'shelves','asset':'bookshelf','count':8,'room':'hall','arrange':'walls','solid':true}");
            yield return Clear("{'op':'spawn','id':'counter','asset':'table','room':'hall','at':[0,0,0],'solid':true}");
            InTheRoom("counter", 5f, 7f);
            Placement counter = Items("counter").Single();
            Assert.IsTrue(_world.Structures.TryRoomPose("hall", out Pose room));
            Vector3 local = Quaternion.Inverse(room.rotation) * (counter.Position - room.position);
            StringAssert.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, "\"k\":\"thing:counter\",\"by\":[0,0],\"did\":\"placed\",\"at\":[{0:0.##},0,{1:0.##}]", local.x, local.z), _world.Outcomes.Header(1, "a"));
            foreach (Placement shelf in Items("shelves")) Assert.Greater(Away(shelf.Position, counter.Position), 0.5f, "in a shelf");
        }

        [UnityTest]
        public IEnumerator WhatThereIsNoRoomForIsLeftOutAndNamed()
        {
            var notes = new List<string>();
            yield return Play(Flat, Entered(2.2f, 2.2f, 0f));
            _world.Noted += notes.Add;
            yield return Clear("{'op':'spawn','id':'safe','asset':'crate','room':'hall','at':[0,0,0],'scale':1.8,'solid':true}");
            Assert.AreEqual(0, Count("safe"));
            StringAssert.Contains("crate", notes.Single());
            StringAssert.Contains("{\"k\":\"thing:safe\",\"by\":[0,0],\"did\":\"skipped\",\"why\":\"the user stands there", _world.Outcomes.Header(1, "a"));
            yield return Clear("{'op':'scatter','id':'safes','asset':'crate','count':3,'room':'hall','arrange':'rows','scale':1.6,'solid':true}");
            StringAssert.Contains("of the 3 (crate)", notes.Last());
            // it does not come back round them either, when that is played again
            Keep();
            Do("{'op':'spawn','id':'safe','asset':'crate','room':'hall','at':[0,0,0],'scale':1.8,'solid':true}");
            _world.Play.Reset("safe");
            Assert.AreEqual(0, Count("safe"));
        }

        [UnityTest]
        public IEnumerator WhatGaveWayToTheUserComesBackBesideWhereTheyWere()
        {
            Keep();
            yield return Play(Flat, Entered(5f, 7f, 30f), "{'op':'scatter','id':'desks','asset':'table','count':6,'room':'hall','arrange':'rows','solid':true}",
                "{'op':'spawn','id':'counter','asset':'crate','room':'hall','at':[0,0,0],'solid':true}");
            Vector3 there = Body;
            _rigObject.transform.position = new Vector3(30f, 0f, 0f);
            yield return Play("{'op':'spawn','id':'statue','asset':'greek_column','frame':[30,0,70],'place':'center','solid':true}",
                "{'op':'scatter','id':'boxes','asset':'crate','count':14,'frame':[30,0,0],'radius':[0,4],'height':[0,0.1],'solid':true,'seed':2}",
                "{'op':'scatter','id':'loose','asset':'crate','count':9,'frame':[30,0,0],'area':'around','radius':[0.6,3],'physics':true,'seed':2}");
            string[] ids = { "desks", "counter", "statue", "boxes" };
            Dictionary<string, string> was = ids.ToDictionary(id => id, Stood);
            StringAssert.DoesNotContain("_took", _saves.ForServer());
            StringAssert.DoesNotContain("\"place\"", _saves.ForServer());
            int loose = Count("loose");
            void Same(string when) { foreach (string id in ids) Assert.IsNull(Differs(was[id], Stood(id)), when + ": " + id + ": " + Differs(was[id], Stood(id))); Assert.AreEqual(loose, Count("loose"), when); }
            foreach (string id in ids) _world.Play.Reset(id);
            Same("reset");
            // with the user in the very place where one of them went, and somewhere else altogether
            yield return Again("shop", Items("counter").Single().Position);
            Same("loaded");
            yield return Again("shop", new Vector3(-20f, 0f, 9f));
            Same("loaded again");
        }
    }
}
