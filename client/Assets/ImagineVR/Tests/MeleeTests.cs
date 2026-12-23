using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>A blow lands on whoever is within reach, and not through a wall, a floor or a closed door.</summary>
    public class MeleeTests
    {
        const float Frame = 1f / 72f;
        const string House = "{\"op\":\"structure\",\"id\":\"house\",\"entry\":\"entry\",\"zones\":[{\"id\":\"entry\",\"center\":[0,0,0],\"size\":[6,3,8]," +
            "\"openings\":[{\"side\":\"south\",\"door\":\"way\"}]}],\"doors\":[{\"id\":\"way\"}]}";
        GameObject _root, _head, _rigObject;
        readonly List<GameObject> _built = new List<GameObject>();
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            Random.InitState(7);
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            Play("{\"op\":\"player\",\"health\":1000}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            foreach (GameObject wall in _built) Object.DestroyImmediate(wall);
            _built.Clear();
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
            if (_rigObject != null) Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        void Wall(Vector3 at, Vector3 size, bool trigger = false)
        {
            var wall = new GameObject("TestWall");
            wall.transform.position = at;
            BoxCollider box = wall.AddComponent<BoxCollider>();
            box.size = size;
            box.isTrigger = trigger;
            _built.Add(wall);
            Physics.SyncTransforms();
        }

        static Creature Of(string id) => Creature.All.Single(c => c.GroupId == id);

        /// <summary>One that attacks, there and ready to. It goes where a test then puts it, and stays as long as it is close enough.</summary>
        IEnumerator Fighter(string id, string asset = "knight", string more = "", float height = 0f, float z = 20f)
        {
            Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"" + asset + "\",\"behavior\":\"attack\",\"speed\":0.1,\"damage\":10,\"at\":[0," + height + "," + z + "]" + more + "}");
            yield return Seconds(4f);
        }

        void Put(Creature c, Vector3 at) => c.transform.position = new Vector3(at.x, c.transform.position.y, at.z);
        float Lost => 1000f - _world.Play.PlayerHealth;

        [UnityTest]
        public IEnumerator TheUserIsStruckByWhoeverCanReachThem([Values("nothing", "wall", "trigger", "low wall", "floor", "ledge", "too high", "in a rig")] string between)
        {
            yield return Fighter("foe");
            float up = between == "floor" || between == "ledge" ? 2.6f : between == "too high" ? 5f : 0f;
            _head.transform.position = new Vector3(0f, 1.6f + up, 0f);
            if (between == "wall") Wall(new Vector3(0f, 1.5f, 0.5f), new Vector3(4f, 3f, 0.1f));
            if (between == "trigger") Wall(new Vector3(0f, 1.5f, 0.5f), new Vector3(4f, 3f, 0.6f), true);
            if (between == "low wall") Wall(new Vector3(0f, 0.4f, 0.5f), new Vector3(4f, 0.8f, 0.1f));
            if (between == "floor") Wall(new Vector3(0f, 2.5f, 0f), new Vector3(6f, 0.2f, 6f));
            if (between == "in a rig")
            {
                _rigObject = new GameObject("Rig");
                Rig rig = _rigObject.AddComponent<Rig>();
                rig.Build();
                _rigObject.AddComponent<CharacterController>();     // as they are when they walk
                _world.Head = rig.Head;
                yield return null;
            }
            Vector3 user = _world.Head.position;
            Creature foe = Of("foe");
            Put(foe, new Vector3(user.x, 0f, user.z + (up > 0f ? 0.6f : 1f)));
            yield return Seconds(5f);
            bool struck = between != "wall" && between != "floor" && between != "too high";
            Assert.AreEqual(struck, Lost > 0f, between + ": " + Lost + " lost");
            // every 1.65 seconds: the arm is raised for 0.45 and rests for 1.2
            if (struck) Assert.That(Lost, Is.InRange(20f, 40f), "no more often than before, and as hard");
        }

        [UnityTest]
        public IEnumerator SoIsAnotherCreature([Values("nothing", "wall", "trigger")] string between)
        {
            yield return Fighter("a", "knight", ",\"team\":\"red\",\"health\":100");
            yield return Fighter("b", "knight", ",\"team\":\"blue\",\"health\":100", 0f, 35f);
            _head.transform.position = new Vector3(0f, 1.6f, -40f);
            Creature a = Of("a"), b = Of("b");
            if (between != "nothing") Wall(new Vector3(0f, 1.5f, 10.5f), new Vector3(4f, 3f, 0.1f), between == "trigger");
            Put(a, new Vector3(0f, 0f, 10f));
            Put(b, new Vector3(0f, 0f, 11f));
            yield return Seconds(5f);
            Assert.Less(Vector3.Distance(a.transform.position, b.transform.position), 2.5f, "precondition: they are still close");
            float hurt = 200f - a.GetComponent<Health>().Hp - b.GetComponent<Health>().Hp;
            Assert.AreEqual(between != "wall", hurt > 0f, between + ": " + hurt + " lost");
        }

        [UnityTest]
        public IEnumerator OnABridgeNobodyIsStruckFromUnderIt()
        {
            _world.Roads = new RoadSystem(_world);
            Play("{\"op\":\"road\",\"id\":\"flyover\",\"kind\":\"street\",\"shape\":\"straight\",\"at\":[0,0,20],\"rot_y\":90,\"length\":60,\"height\":3}");
            yield return Seconds(1f);
            yield return Fighter("over", "knight", ",\"team\":\"blue\",\"health\":100", 3.2f);
            _head.transform.position = new Vector3(0f, 1.6f, -40f);
            yield return Fighter("under", "knight", ",\"team\":\"red\",\"health\":100", 0f, 40f);
            Creature under = Of("under"), over = Of("over");
            for (int i = 0; i < 5; i++)
            {
                Put(under, over.transform.position + Vector3.forward * 0.8f);
                yield return Seconds(1f);
            }
            Assert.Greater(over.transform.position.y - under.transform.position.y, 2f, "precondition: one is on it and one is under it");
            Assert.Less(Vector2.Distance(new Vector2(over.transform.position.x, over.transform.position.z), new Vector2(under.transform.position.x, under.transform.position.z)), 1.2f, "precondition: close on the map");
            Assert.AreEqual(100f, over.GetComponent<Health>().Hp);
            Assert.AreEqual(100f, under.GetComponent<Health>().Hp);
        }

        [UnityTest]
        public IEnumerator WhatFliesStillStrikesButNotThroughARoof([Values(false, true)] bool roof)
        {
            yield return Fighter("bird", "bird", ",\"scale\":3", 4f);
            Creature bird = Of("bird");
            Assert.Greater(bird.transform.position.y, 1.4f, "precondition: it is up there");
            if (roof) Wall(new Vector3(0f, 2.3f, 0f), new Vector3(12f, 0.1f, 12f));
            for (int i = 0; i < 5; i++) { Put(bird, new Vector3(0f, 0f, 1f)); yield return Seconds(1f); }
            Assert.AreEqual(!roof, Lost > 0f, Lost + " lost, from " + bird.transform.position.y + " m up");
        }

        /// <summary>The user on one side of the door and the fighter on the other, half a metre from it.</summary>
        IEnumerator AtTheDoor(bool open)
        {
            yield return Fighter("foe");
            Play(House);
            yield return Seconds(1f);
            Assert.AreEqual(1, _world.Structures.DoorCount);
            StructureDoor door = _world.Structures.Doors.First();
            door.Snap(false);
            Vector3 middle = door.transform.TransformPoint(new Vector3(0.6f, 0f, 0f)), way = door.transform.forward;
            door.Snap(open);
            Physics.SyncTransforms();
            _head.transform.position = middle - way * 0.5f + Vector3.up * 1.6f;
            Put(Of("foe"), middle + way * 0.5f);
        }

        [UnityTest]
        public IEnumerator ADoorKeepsThemOutWhileItIsClosed([Values(false, true)] bool open)
        {
            yield return AtTheDoor(open);
            yield return Seconds(5f);
            Assert.AreEqual(open, Lost > 0f, Lost + " lost");
            if (open) Assert.That(Lost, Is.InRange(20f, 40f));
        }

        [UnityTest]
        public IEnumerator ABlowThatIsOnItsWayIsStoppedByADoorOrAStepBack([Values("nothing", "door", "step")] string how)
        {
            yield return AtTheDoor(true);
            for (int i = 0; i < 400 && Lost <= 0f; i++) yield return null;
            Assert.AreEqual(10f, Lost, 0.01f, "one blow");
            yield return Seconds(1.45f);        // the next is raised at 1.2 and falls at 1.65
            Assert.AreEqual(10f, Lost, 0.01f);
            if (how == "door") _world.Structures.Doors.First().Snap(false);
            if (how == "step") _head.transform.position += (_head.transform.position - Of("foe").transform.position).normalized * 3f;
            Physics.SyncTransforms();
            yield return Seconds(0.5f);
            Assert.AreEqual(how == "nothing" ? 20f : 10f, Lost, 0.01f, how);
        }
    }
}
