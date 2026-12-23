using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Interiors as the server sends them (RoomsSent.txt, which test_structures.py holds to what it sends today): each is
    /// built, and walked through from its first room to every other and out of its outer door.
    /// </summary>
    public class RoomPlanTests
    {
        GameObject _root, _head, _walker;
        World _world;
        Statement _plan;
        float _extent, _radius;

        [SetUp]
        public void SetUp()
        {
            _extent = TerrainMath.Extent;
            _radius = World.Radius;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _walker = new GameObject("Walker");
            var body = _walker.AddComponent<CharacterController>();
            body.radius = 0.3f; body.height = 1.6f; body.center = Vector3.up * 0.8f;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_walker);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            TerrainMath.Extent = _extent;
            World.Radius = _radius;
        }

        IEnumerator Build(string title)
        {
            bool mine = false;
            foreach (string line in File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "RoomsSent.txt")))
            {
                if (line.StartsWith("#", StringComparison.Ordinal)) { mine = line == "# " + title; continue; }
                if (!mine) continue;
                Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
                _world.Apply(s);
                for (int i = 0; s.Op == "terrain" && i < 1500 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
                if (s.Op == "structure") _plan = s;
            }
            Assert.IsNotNull(_plan, title + " is not in RoomsSent.txt");
            Assert.AreEqual(_plan.Str("id"), _world.Structures.Id, "it was not built");
            Assert.AreEqual(_plan.ObjList("zones").Count, _world.Structures.ZoneCount);
            yield return null;
        }

        /// <summary>Walks straight from one place in the structure to another. How far short of it they were stopped.</summary>
        float Walk(Pose place, Vector3 from, Vector3 to)
        {
            var body = _walker.GetComponent<CharacterController>();
            body.enabled = false;
            _walker.transform.position = Statement.InWorld(place, from) + Vector3.up * 0.05f;
            body.enabled = true;
            Physics.SyncTransforms();
            Vector3 end = Statement.InWorld(place, to), way = end - Statement.InWorld(place, from);
            for (float gone = 0; gone < way.magnitude; gone += 0.1f) body.Move(way.normalized * Mathf.Min(0.1f, way.magnitude - gone) + Vector3.down * 0.01f);
            Vector3 left = end - _walker.transform.position;
            return new Vector2(left.x, left.z).magnitude;
        }

        void Doors(bool open) { foreach (StructureDoor door in _world.Structures.Doors) door.Snap(open); }

        void WalkedThrough()
        {
            Pose place = Whole();
            List<Statement> rooms = _plan.ObjList("rooms").Select(Statement.Wrap).ToList();
            Assert.Greater(rooms.Count, 2);
            for (int i = 1; i < rooms.Count; i++)
            {
                Vector3 from = rooms[_plan.Str("layout") == "hub" ? 0 : i - 1].Vec("center", Vector3.zero), to = rooms[i].Vec("center", Vector3.zero);
                bool door = rooms[i].ObjList("openings").Any(o => Statement.Wrap(o).Has("door") && !Statement.Wrap(o).Str("door").EndsWith("_exit", StringComparison.Ordinal));
                Doors(false);
                if (door) Assert.Greater(Walk(place, from, to), 1f, rooms[i].Str("id") + " has a door, and it is shut");
                Doors(true);
                Assert.Less(Walk(place, from, to), 0.05f, "the way to " + rooms[i].Str("id"));
            }
            // and out: the outer door has ground in front of it, where the user may stand
            foreach (Statement room in rooms)
                foreach (Statement opening in room.ObjList("openings").Select(Statement.Wrap).Where(o => o.Str("door", "").EndsWith("_exit", StringComparison.Ordinal)))
                {
                    Vector3 size = room.Vec("size", Vector3.zero), centre = room.Vec("center", Vector3.zero);
                    Vector3 way = opening.Str("side") == "north" ? Vector3.forward : opening.Str("side") == "south" ? Vector3.back : opening.Str("side") == "east" ? Vector3.right : Vector3.left;
                    Vector3 outside = centre + way * (Mathf.Abs(Vector3.Dot(way, size)) / 2 + 1.5f);
                    Assert.Less(Walk(place, centre, outside), 0.05f, "the way out");
                    Vector3 stood = _walker.transform.position;
                    Assert.LessOrEqual(new Vector2(stood.x, stood.z).magnitude, World.Radius - 8f, "outside the door is still ground they may walk on");
                }
        }

        /// <summary>Where the plan's own coordinates are measured from.</summary>
        Pose Whole()
        {
            Statement first = Statement.Wrap(_plan.ObjList("rooms")[0]);
            Assert.IsTrue(_world.Structures.TryRoomPose(first.Str("id"), out Pose room));
            return new Pose(room.position - room.rotation * first.Vec("center", Vector3.zero), room.rotation);
        }

        [UnityTest]
        public IEnumerator WingsRoundASmallMiddleRoomAreAllReached(
            [Values("a small lobby and two large wings", "a small lobby and two large wings, no halls", "four unequal wings", "four unequal wings, no halls")] string title)
        {
            yield return Build(title);
            WalkedThrough();
        }

        [UnityTest]
        public IEnumerator EightLongRoomsStandOnTheGroundThereIsAndAreWalkedFromEndToEnd(
            [Values("eight long rooms", "eight long rooms by the edge", "eight long rooms on wide ground", "eight long rooms by the edge of wide ground")] string title)
        {
            yield return Build(title);
            Assert.AreEqual(8, _plan.ObjList("rooms").Count);
            Assert.AreEqual(title.Contains("wide") ? 395f : 120f, World.Radius, 0.01f);
            Pose place = Whole();
            foreach (Statement zone in _plan.ObjList("zones").Select(Statement.Wrap))
                for (int corner = 0; corner < 4; corner++)
                {
                    Vector3 at = Statement.InWorld(place, zone.Vec("center", Vector3.zero) + Vector3.Scale(zone.Vec("size", Vector3.zero), new Vector3(corner % 2 - 0.5f, 0, corner / 2 - 0.5f)));
                    Assert.LessOrEqual(new Vector2(at.x, at.z).magnitude, World.Radius - 8f, zone.Str("id"));
                }
            WalkedThrough();
        }
    }
}
