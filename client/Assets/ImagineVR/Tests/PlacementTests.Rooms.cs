using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What is arranged in a room leaves its doors and the ways between them free (#257).</summary>
    public partial class PlacementTests
    {
        static string Rows(string id, string asset, int count, string more = "", string arrange = "rows") =>
            "{'op':'scatter','id':'" + id + "','asset':'" + asset + "','count':" + count + ",'room':'hall','arrange':'" + arrange + "','solid':true,'seed':5" + more + "}";

        Vector3 InHall(float x, float z)
        {
            Assert.IsTrue(_world.Structures.TryRoomPose("hall", out Pose room));
            return room.position + room.rotation * new Vector3(x, 0f, z);
        }

        static Vector3 Side(string side, float width, float depth, float inside) =>
            side == "north" ? new Vector3(0f, 0f, depth / 2f - inside) : side == "south" ? new Vector3(0f, 0f, inside - depth / 2f) : side == "east" ? new Vector3(width / 2f - inside, 0f, 0f) : new Vector3(inside - width / 2f, 0f, 0f);

        /// <summary>
        /// Someone as wide as the user goes from one doorway to the other, feeling their way with physics and nothing else:
        /// all places a tenth of a metre apart where a body fits are tried. True when they get there.
        /// </summary>
        bool Walks(Vector3 from, Vector3 to, float width, float depth)
        {
            Physics.SyncTransforms();
            const float step = 0.1f;
            var seen = new HashSet<(int, int)>();
            var next = new Queue<(int, int)>();
            (int, int) start = (Mathf.RoundToInt(from.x / step), Mathf.RoundToInt(from.z / step)), end = (Mathf.RoundToInt(to.x / step), Mathf.RoundToInt(to.z / step));
            bool Fits((int x, int z) at)
            {
                if (Mathf.Abs(at.x * step) > width / 2f || Mathf.Abs(at.z * step) > depth / 2f) return false;
                Vector3 feet = InHall(at.x * step, at.z * step);
                return !Physics.OverlapCapsule(feet + Vector3.up * 0.35f, feet + Vector3.up * 1.5f, 0.3f, ~0, QueryTriggerInteraction.Ignore).Any(c => !c.transform.IsChildOf(_rigObject.transform) && c.GetComponent<StructureDoor>() == null);
            }
            if (!Fits(start)) return false;
            seen.Add(start);
            next.Enqueue(start);
            while (next.Count > 0)
            {
                (int x, int z) = next.Dequeue();
                if ((x, z) == end) return true;
                foreach ((int, int) to2 in new[] { (x - 1, z), (x + 1, z), (x, z - 1), (x, z + 1) })
                    if (!seen.Contains(to2) && Fits(to2)) { seen.Add(to2); next.Enqueue(to2); }
            }
            return false;
        }

        /// <summary>All that is furnished stands in the room, nothing in anything else, every door opens and shuts, and there is a way from each to the next.</summary>
        IEnumerator Usable(string what, float width, float depth, string[] doors, params string[] ids)
        {
            foreach (string id in ids) InTheRoom(id, width, depth);
            Physics.SyncTransforms();
            var bodies = new List<(string Of, BoxCollider Box)>();
            foreach (string id in ids) foreach (GameObject extra in _world.Objects.Get(id).Extras) if (extra != null && extra.name == "Solid") bodies.Add((id, extra.GetComponent<BoxCollider>()));
            Assert.AreEqual(ids.Sum(id => Items(id).Count), bodies.Count, what);
            for (int i = 0; i < bodies.Count; i++)
                for (int j = 0; j < i; j++)
                    if (Physics.ComputePenetration(bodies[i].Box, bodies[i].Box.transform.position, bodies[i].Box.transform.rotation, bodies[j].Box, bodies[j].Box.transform.position, bodies[j].Box.transform.rotation, out _, out float deep))
                        Assert.Less(deep, 0.05f, what + ": one of " + bodies[i].Of + " is in one of " + bodies[j].Of);
            foreach (string side in doors)
            {
                Do("{'op':'door','id':'way_" + side + "','state':'open'}");
                StructureDoor door = UnityEngine.Object.FindObjectsByType<StructureDoor>(FindObjectsSortMode.None).Single(d => d.Id == "way_" + side);
                yield return Seconds(1.2f);
                Assert.IsTrue(door.Open, what + ": the door " + side + " opens");
                Assert.IsTrue(door.Advance(0f), what);
                // nor is anything in the leaf of it, open or on the way
                Physics.SyncTransforms();
                BoxCollider leaf = door.GetComponent<BoxCollider>();
                foreach ((string of, BoxCollider box) in bodies)
                    Assert.IsFalse(Physics.ComputePenetration(leaf, leaf.transform.position, leaf.transform.rotation, box, box.transform.position, box.transform.rotation, out _, out float into) && into > 0.03f, what + ": one of " + of + " is in the door " + side);
            }
            for (int i = 0; i < doors.Length; i++)      // (of the first: that they can come in by it)
                Assert.IsTrue(Walks(Side(doors[0], width, depth, 0.45f), Side(doors[i], width, depth, 0.45f), width, depth), what + ": no way from " + doors[0] + " to " + doors[i]);
        }

        [UnityTest]
        public IEnumerator AShiftedClassroomKeepsBothItsDoorsAndTheWayBetweenThem()
        {
            foreach ((float width, float depth, float turn, string[] doors, string shift) in new[]
            {
                (9f, 8f, 0f, new[] { "south", "north" }, "[1.4,0,0]"), (9f, 8f, 0f, new[] { "west", "east" }, "[0,0,0.9]"), (9f, 8f, 0f, new[] { "south", "east" }, "[-1.2,0,-0.8]"),
                (9f, 8f, 60f, new[] { "east" }, "[0.7,0,0]"),
                (6f, 5.5f, 37f, new[] { "south", "north" }, "[0.9,0,0.3]"), (6f, 5.5f, -110f, new[] { "west", "north", "east" }, "[0,0,0.5]"),
            })
            {
                string what = width + " by " + depth + ", doors " + string.Join(" and ", doors) + ", moved " + shift;
                yield return Play(Flat, House(width, depth, turn, doors));
                _rigObject.transform.position = new Vector3(40f, 0f, 40f);
                Do(Rows("desks", "table", 12, ",'at':" + shift));
                yield return Usable(what, width, depth, doors, "desks");
                Assert.Greater(Items("desks").Count, width > 8f ? 9 : 3, what);
                // the seats go with the same shift, a little behind: no nearer than there is room for
                string desks = Stood("desks");
                Do(Rows("seats", "chair", 12, ",'at':" + shift));
                yield return Usable(what + ", with seats", width, depth, doors, "desks", "seats");
                Assert.Greater(Items("seats").Count, 3, what);
                Assert.AreEqual(desks, Stood("desks"), "what stood there stays");
                // loose things on the floor, and shelves against the walls
                Do(Rows("boxes", "crate", 8, ",'scale':0.6", "loose"));
                Do(Rows("shelves", "bookshelf", 10, "", "walls"));
                yield return Usable(what + ", with all", width, depth, doors, "desks", "seats", "boxes", "shelves");
                // the same again is the same again
                string[] ids = { "desks", "seats", "boxes", "shelves" };
                string[] was = ids.Select(Stood).ToArray();
                yield return Play(House(width, depth, turn, doors));
                _rigObject.transform.position = new Vector3(40f, 0f, 40f);
                Do(Rows("desks", "table", 12, ",'at':" + shift));
                Assert.AreEqual(was[0], Stood("desks"), what);
                foreach (string id in ids) Do("{'op':'remove','id':'" + id + "'}");
            }
        }

        [UnityTest]
        public IEnumerator MoreThanARoomHoldsIsReducedAndCounted()
        {
            var notes = new List<string>();
            _world.Noted += notes.Add;
            foreach ((string asset, string more, string arrange) in new[] { ("table", ",'at':[1.5,0,1],'rot_y':35", "rows"), ("sofa", ",'at':[0,0,-1.2]", "walls"), ("crate", ",'at':[1.6,0,0],'scale':0.9", "loose"), ("bed", ",'scale':1.4,'rot_y':90", "rows") })
            {
                yield return Play(Flat, House(5f, 5f, 25f, "south", "north"));
                _rigObject.transform.position = new Vector3(40f, 0f, 40f);
                notes.Clear();
                Do(Rows("many", asset, 40, more, arrange));
                int stand = Items("many").Count;
                Assert.That(stand, Is.InRange(1, 30), asset);
                yield return Usable(asset + ", " + arrange, 5f, 5f, new[] { "south", "north" }, "many");
                StringAssert.Contains("\"k\":\"thing:many\",\"by\":[0,0],\"did\":\"placed\",\"stand\":" + stand, _world.Outcomes.Header(1, "a"), asset);
                StringAssert.Contains(" room for " + stand + " of the 40 (" + asset + ")", notes.Single(n => n.Contains(" of the ")));
            }
            // loose things are as many as are said to be there
            yield return Play(Flat, House(4f, 4f, 0f, "south", "north"));
            Do("{'op':'scatter','id':'balls','asset':'crate','count':20,'room':'hall','physics':true,'seed':3,'at':[0.8,0,0]}");
            int loose = _world.Props.All.Count(p => p != null && p.GroupId == "balls");
            Assert.That(loose, Is.InRange(1, 14));
            StringAssert.Contains("\"k\":\"thing:balls\",\"by\":[0,0],\"did\":\"placed\",\"stand\":" + loose, _world.Outcomes.Header(1, "a"));
        }

        /// <summary>A door swings out of the room it belongs to: where two rooms meet, into the other.</summary>
        [UnityTest]
        public IEnumerator ADoorThatSwingsIntoARoomHasTheFloorForIt()
        {
            yield return Play(Flat, "{'op':'structure','id':'home','theme':'house','at':[4,0,-3],'rot_y':20,'entry':'hall','rooms':[{'id':'hall'},{'id':'store'}],'zones':[" +
                "{'id':'hall','center':[0,0,0],'size':[7,3,6],'openings':[{'side':'south','door':'way_south'},{'side':'north'}]},{'id':'store','center':[0,0,4.5],'size':[4,3,3],'openings':[{'side':'south','door':'way_store'}]}],'doors':[{'id':'way_south'},{'id':'way_store'}]}");
            _rigObject.transform.position = new Vector3(40f, 0f, 40f);
            Assert.IsTrue(_world.Structures.SwingsInto(InHall(0f, 3f), InHall(0f, 0f) - InHall(0f, 1f)), "precondition");
            Do(Rows("lone", "table", 1, ",'at':[1.15,0,1.8]"));
            Do(Rows("desks", "table", 9, ",'at':[0.5,0,1.1]"));
            Do(Rows("shelves", "bookshelf", 12, "", "walls"));
            Assert.AreEqual(1, Items("lone").Count);
            Assert.Greater(Items("desks").Count, 4);
            Do("{'op':'door','id':'way_store','state':'open'}");
            StructureDoor door = UnityEngine.Object.FindObjectsByType<StructureDoor>(FindObjectsSortMode.None).Single(d => d.Id == "way_store");
            BoxCollider leaf = door.GetComponent<BoxCollider>();
            for (float t = 0f; t < 1.2f; t += Frame)
            {
                yield return null;
                Physics.SyncTransforms();
                foreach (string id in new[] { "lone", "desks", "shelves" })
                    foreach (GameObject extra in _world.Objects.Get(id).Extras)
                        Assert.IsFalse(Physics.ComputePenetration(leaf, leaf.transform.position, leaf.transform.rotation, extra.GetComponent<BoxCollider>(), extra.transform.position, extra.transform.rotation, out _, out float into) && into > 0.03f, "the door goes through one of the " + id);
            }
            Assert.IsTrue(door.Open);
            Assert.IsTrue(Walks(Side("south", 7f, 6f, 0.45f), Side("north", 7f, 6f, 0.45f), 7f, 6f));
        }

        [UnityTest]
        public IEnumerator ARoomThatWasRearrangedComesBackAsItWas()
        {
            Keep();
            string[] lines = { Rows("desks", "table", 12, ",'at':[1.4,0,0]"), Rows("seats", "chair", 12, ",'at':[1.4,0,-0.4]"), Rows("boxes", "crate", 6, ",'scale':0.6", "loose") }, ids = { "desks", "seats", "boxes" };
            yield return Play(Flat, House(9f, 8f, 30f, "south", "north"));
            foreach (string line in lines) Do(line);
            Dictionary<string, string> was = ids.ToDictionary(id => id, Stood);
            Assert.IsTrue(_world.Objects.Get("desks").Source.Fields.ContainsKey("_took") && _world.Objects.Get("seats").Source.Fields.ContainsKey("_took"), "precondition");
            foreach (string id in ids) _world.Play.Reset(id);
            foreach (string id in ids) Assert.IsNull(Differs(was[id], Stood(id)), "reset: " + id);
            StringAssert.DoesNotContain("_took", _saves.ForServer());
            yield return Again("classroom", Vector3.zero);
            foreach (string id in ids) Assert.IsNull(Differs(was[id], Stood(id)), "loaded: " + id + ": " + Differs(was[id], Stood(id)));
            Do("{'op':'modify','id':'seats','count':5}");
            was = ids.ToDictionary(id => id, Stood);
            yield return Again("classroom", Vector3.zero);
            foreach (string id in ids) Assert.IsNull(Differs(was[id], Stood(id)), "fewer, and loaded: " + id + ": " + Differs(was[id], Stood(id)));
        }

        [UnityTest]
        public IEnumerator FurnishingARoomCostsLittle()
        {
            string Cost(string line)
            {
                Statement.TryParse(line.Replace('\'', '"'), out Statement s);
                return RuntimeCostTests.Cost(() => _world.Objects.Scatter(s), 5);
            }
            yield return Play(Flat, House(9f, 8f, 0f, "south", "north"));
            _rigObject.transform.position = new Vector3(40f, 0f, 40f);
            string plain = Rows("a", "table", 12).Replace("'solid':true,", ""), moved = Rows("a", "table", 12, ",'at':[1.4,0,0]").Replace("'solid':true,", "");
            Debug.Log("Placement: a classroom: 12 desks " + Cost(plain) + "; 12 of them shifted into the way " + Cost(moved));
            yield return Play(Flat, House(30f, 30f, 0f, "south", "north", "east", "west"));
            Do(Rows("seats", "chair", 200).Replace("'solid':true,", ""));
            Debug.Log("Placement: a hall 30 m wide with 200 seats: 200 more " + Cost(Rows("a", "chair", 200).Replace("'solid':true,", "")) + "; 60 tables " + Cost(Rows("a", "table", 60).Replace("'solid':true,", "")));
        }
    }
}
