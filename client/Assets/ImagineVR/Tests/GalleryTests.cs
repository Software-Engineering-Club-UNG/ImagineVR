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
    /// What is furnished into a room stands as the room is turned, whichever way the user faced when they asked: where it is,
    /// how it leans, which way a row of it runs and round what a ring of it stands. So does its body, and so it comes back.
    /// </summary>
    public class GalleryTests
    {
        const float Frame = 1f / 72f;
        // the user stood at (3, -2) turned 25 degrees, and the gallery is turned 90 from there
        const string Gallery = "{\"op\":\"structure\",\"id\":\"museum\",\"theme\":\"plain\",\"entry\":\"hall\",\"frame\":[3,-2,25],\"at\":[6,0,4],\"rot_y\":90,\"rooms\":[{\"id\":\"hall\"},{\"id\":\"gallery\"}],\"zones\":[" +
            "{\"id\":\"hall\",\"center\":[0,0,-7],\"size\":[8,3,8],\"openings\":[{\"side\":\"north\"}]}," +
            "{\"id\":\"gallery\",\"center\":[0,0,4],\"size\":[12,4,10],\"openings\":[{\"side\":\"south\"}]}," +
            "{\"id\":\"corridor_1\",\"center\":[0,0,-2],\"size\":[2,3,2],\"openings\":[{\"side\":\"north\"},{\"side\":\"south\"}]}],\"doors\":[]}";
        const string Panel = "{\"op\":\"make\",\"name\":\"easel\",\"parts\":[{\"shape\":\"cube\",\"scale\":[1,1.2,0.1]},{\"shape\":\"cube\",\"position\":[0.3,1.2,0.2],\"scale\":[0.3,0.3,0.3]}]}";
        const string One = "{\"op\":\"spawn\",\"id\":\"one\",\"asset\":\"easel\",\"room\":\"gallery\",\"at\":[1,0.5,-2],\"rot\":[-20,5,10],\"rot_y\":30,\"solid\":true}";
        const string Row = "{\"op\":\"spawn\",\"id\":\"row\",\"asset\":\"cube\",\"room\":\"gallery\",\"at\":[-4,1.2,4.4],\"scale\":[2,1.2,0.1],\"rot\":[-25,0,8],\"repeat\":4,\"step\":[2.4,0,0],\"solid\":true}";
        const string Ring = "{\"op\":\"spawn\",\"id\":\"ring\",\"asset\":\"easel\",\"room\":\"gallery\",\"at\":[1,0,0.5],\"rot\":[-15,0,0],\"repeat\":6,\"ring\":3}";
        const string Loose = "{\"op\":\"spawn\",\"id\":\"loose\",\"asset\":\"cube\",\"room\":\"gallery\",\"at\":[-3,0,-3],\"scale\":[0.6,0.3,0.4],\"rot_y\":20,\"repeat\":3,\"step\":[0,0,1.5],\"physics\":true}";
        static readonly Pose Room = new Pose(new Vector3(3, 0, -2) + Quaternion.Euler(0, 25, 0) * new Vector3(6, 0, 4) + Quaternion.Euler(0, 115, 0) * new Vector3(0, 0, 4), Quaternion.Euler(0, 115, 0));

        GameObject _head, _root;
        World _world;
        Saves _saves;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _folder = Path.Combine(Application.temporaryCachePath, "gallery-test-" + System.Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Furnished()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            while (_world.Terrain.Generating) yield return null;
            Play(Gallery);
            Assert.IsTrue(_world.Structures.Active);
            Play(Panel);
            Play(One); Play(Row); Play(Ring);
        }

        /// <summary>Where a group's things stand, y being the height over the floor.</summary>
        List<Pose> Stood(string id) => _world.Objects.Get(id).Items.Select(p => new Pose(p.Position, p.Rotation)).ToList();

        static void Same(Pose want, Pose got, string what, float by = 0.01f, float turned = 0.2f)
        {
            Assert.Less(Vector3.Distance(want.position, got.position), by, what + " stands at " + got.position + " and not at " + want.position);
            Assert.Less(Quaternion.Angle(want.rotation, got.rotation), turned, what + " is turned " + got.rotation.eulerAngles + " and not " + want.rotation.eulerAngles);
        }

        static Pose In(Pose frame, Vector3 at, Quaternion turn) => new Pose(frame.position + frame.rotation * at, frame.rotation * turn);

        static List<Pose> WantedRow() => Enumerable.Range(0, 4).Select(i => In(Room, new Vector3(-4 + 2.4f * i, 1.2f, 4.4f), Quaternion.Euler(-25, 0, 8))).ToList();

        static List<Pose> WantedRing() => Enumerable.Range(0, 6).Select(i =>
        {
            Quaternion spoke = Quaternion.Euler(0, 60 * i, 0);
            return In(Room, new Vector3(1, 0, 0.5f) + spoke * Vector3.forward * 3, spoke * Quaternion.Euler(0, 180, 0) * Quaternion.Euler(-15, 0, 0));
        }).ToList();

        /// <summary>What is drawn of a group of plain blocks, and the boxes that stop a hand, are the same blocks.</summary>
        void BodiesAreWhatIsSeen(string id, int count)
        {
            var renderer = _root.GetComponentsInChildren<MeshRenderer>().First(r => r.transform.parent.name == "Group_" + id);
            List<Vector3> drawn = renderer.GetComponent<MeshFilter>().sharedMesh.vertices.Select(v => renderer.transform.TransformPoint(v)).ToList();
            List<BoxCollider> bodies = _world.Objects.Get(id).Extras.Where(e => e != null && e.name == "Solid").Select(e => e.GetComponent<BoxCollider>()).ToList();
            Assert.AreEqual(count, bodies.Count);
            foreach (BoxCollider body in bodies)
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = body.transform.TransformPoint(body.center + Vector3.Scale(body.size / 2, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
                    Assert.Less(drawn.Min(v => Vector3.Distance(v, corner)), 0.05f, "a corner of the body with nothing drawn at it: " + corner);
                }
        }

        [UnityTest]
        public IEnumerator WhatIsPutInATurnedRoomLeansRunsAndStandsRoundAsTheRoomDoes()
        {
            yield return Furnished();
            Same(In(Room, new Vector3(1, 0.5f, -2), Quaternion.Euler(-20, 35, 10)), Stood("one").Single(), "the one panel");
            List<Pose> row = Stood("row"), ring = Stood("ring"), wantedRow = WantedRow(), wantedRing = WantedRing();
            Assert.AreEqual(4, row.Count);
            for (int i = 0; i < 4; i++) Same(wantedRow[i], row[i], "panel " + i + " of the row");
            Assert.AreEqual(6, ring.Count);
            for (int i = 0; i < 6; i++) Same(wantedRing[i], ring[i], "panel " + i + " of the ring");
            Play(Loose);
            List<Prop> loose = _world.Props.All.Where(p => p.GroupId == "loose").ToList();
            Assert.AreEqual(3, loose.Count);
            for (int i = 0; i < 3; i++)
            {
                Pose want = In(Room, new Vector3(-3, 0, -3 + 1.5f * i), Quaternion.Euler(0, 20, 0));
                Vector3 at = loose[i].transform.position;
                Same(want, new Pose(new Vector3(at.x, 0, at.z), loose[i].transform.rotation), "loose block " + i);
            }
            for (int i = 0; i < 15; i++) yield return null;
            BodiesAreWhatIsSeen("row", 4);
        }

        [UnityTest]
        public IEnumerator InTheOpenThingsStandAsTheyDid()
        {
            yield return Furnished();
            var user = new Pose(new Vector3(3, 0, -2), Quaternion.Euler(0, 40, 0));
            const string from = ",\"frame\":[3,-2,40]}";
            Play("{\"op\":\"spawn\",\"id\":\"signs\",\"asset\":\"easel\",\"at\":[-20,0.5,20],\"rot\":[-20,5,10],\"rot_y\":30,\"repeat\":3,\"step\":[2,0,1]" + from);
            Play("{\"op\":\"spawn\",\"id\":\"blocks\",\"asset\":\"cube\",\"at\":[-20,0,-20],\"rot\":[-20,0,0],\"repeat\":3,\"step\":[2,0,1]" + from);
            Play("{\"op\":\"spawn\",\"id\":\"stones\",\"asset\":\"cube\",\"at\":[-30,0,0],\"rot\":[-15,0,0],\"repeat\":6,\"ring\":4" + from);
            float facing = Mathf.Atan2(20, -20) * Mathf.Rad2Deg;       // what is not a plain shape turns to the user
            for (int i = 0; i < 3; i++)
            {
                Same(In(user, new Vector3(-20 + 2 * i, 0.5f, 20 + i), Quaternion.Euler(-20, facing + 35, 10)), Stood("signs")[i], "sign " + i);
                Same(In(user, new Vector3(-20 + 2 * i, 0, -20 + i), Quaternion.Euler(-20, 0, 0)), Stood("blocks")[i], "block " + i);
            }
            for (int i = 0; i < 6; i++)
            {
                Quaternion spoke = Quaternion.Euler(0, 60 * i, 0);
                Same(In(user, new Vector3(-30, 0, 0) + spoke * Vector3.forward * 4, spoke * Quaternion.Euler(0, 180, 0) * Quaternion.Euler(-15, 0, 0)), Stood("stones")[i], "stone " + i);
            }
        }

        [UnityTest]
        public IEnumerator TheGalleryComesBackAsItWasAndAsItWasChanged()
        {
            yield return Furnished();
            Play(Loose);
            yield return Seconds(1.5f);
            var was = new Dictionary<string, List<Pose>>();
            foreach (string id in new[] { "one", "row", "ring" }) was[id] = Stood(id);
            List<Pose> loose = Lying();
            yield return SaveClearLoad();
            foreach (KeyValuePair<string, List<Pose>> group in was) SameAll(group.Value, Stood(group.Key), group.Key);
            for (int i = 0; i < 3; i++) Same(loose[i], Lying()[i], "loose block " + i, 0.05f, 2f);

            // made half as big again, twice, and one of the ring's asset by a number: it leans as it did, and so does its body
            Play("{\"op\":\"modify\",\"id\":\"row\",\"scale\":1.5}");
            Play("{\"op\":\"modify\",\"id\":\"row\",\"scale\":0.8,\"tint\":\"#4060FF\"}");
            Play("{\"op\":\"modify\",\"id\":\"one\",\"scale\":1.4}");
            for (int i = 0; i < 15; i++) yield return null;
            SameAll(was["row"].Select(p => p.rotation).ToList(), Stood("row").Select(p => p.rotation).ToList());
            BodiesAreWhatIsSeen("row", 4);
            foreach (string id in new[] { "one", "row", "ring" }) was[id] = Stood(id);
            Vector3 size = _world.Objects.Get("row").Items[2].Scale;
            Assert.AreEqual(2.4f, size.x, 0.01f);
            yield return SaveClearLoad();
            for (int i = 0; i < 15; i++) yield return null;
            foreach (KeyValuePair<string, List<Pose>> group in was) SameAll(group.Value, Stood(group.Key), group.Key + ", changed");
            Assert.Less(Vector3.Distance(size, _world.Objects.Get("row").Items[2].Scale), 0.01f);
            Assert.AreEqual(1.4f, _world.Objects.Get("one").Items[0].Scale.y, 0.01f);
            BodiesAreWhatIsSeen("row", 4);
        }

        static void SameAll(List<Pose> want, List<Pose> got, string what)
        {
            Assert.AreEqual(want.Count, got.Count, what);
            for (int i = 0; i < want.Count; i++) Same(want[i], got[i], what + " " + i);
        }

        static void SameAll(List<Quaternion> want, List<Quaternion> got)
        {
            Assert.AreEqual(want.Count, got.Count);
            for (int i = 0; i < want.Count; i++) Assert.Less(Quaternion.Angle(want[i], got[i]), 0.2f);
        }

        List<Pose> Lying() => _world.Props.All.Where(p => p != null && p.GroupId == "loose").OrderBy(p => p.transform.position.x).Select(p => new Pose(p.transform.position, p.transform.rotation)).ToList();

        IEnumerator SaveClearLoad()
        {
            Assert.IsTrue(_saves.Save("kept"));
            _saves.Flush();
            _world.ResetEverything(0.2f);
            yield return null;
            Assert.IsFalse(_world.Structures.Active);
            Assert.IsTrue(_saves.Load("kept"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            Assert.IsTrue(_world.Structures.Active);
        }
    }
}
