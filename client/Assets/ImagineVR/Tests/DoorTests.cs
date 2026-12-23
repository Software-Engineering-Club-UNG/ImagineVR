using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>A door asks physics about its way only while it has somewhere to go (#99).</summary>
    public sealed class DoorTests
    {
        GameObject _root, _head;
        World _world;
        StructureDoor _door;
        GameObject _obstacle;    // gone with the test even when it fails: it stands in the next one's doorway

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("TestWorld");
            _head = new GameObject("Head");
            _head.transform.position = Vector3.up * 1.6f;
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            Assert.IsTrue(Statement.TryParse("{\"op\":\"structure\",\"id\":\"test\",\"theme\":\"dungeon\",\"entry\":\"entry\",\"zones\":[{\"id\":\"entry\",\"center\":[0,0,0],\"size\":[6,3,8],\"openings\":[{\"side\":\"south\",\"door\":\"exit\"}]}],\"doors\":[{\"id\":\"exit\"}]}", out Statement plan));
            Assert.IsTrue(_world.Structures.Build(plan));
            _door = _world.Structures.Doors.Single();
        }

        [TearDown]
        public void TearDown()
        {
            if (_obstacle != null) Object.DestroyImmediate(_obstacle);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        float Swung => Quaternion.Angle(_door.transform.localRotation, _shut);
        Quaternion _shut;

        static int Checks => (int)typeof(StructureDoor).GetField("Checks", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

        /// <summary>How many checks a few frames cost.</summary>
        IEnumerator Cost(System.Action<int> count)
        {
            yield return new WaitForSeconds(0.1f);   // the last fraction of a swing, finer than an angle can be measured
            int before = Checks;
            yield return Frames(10);
            count(Checks - before);
        }

        IEnumerator Arrives(float degrees)
        {
            float end = Time.time + 3f;
            while (Mathf.Abs(Swung - degrees) > 0.1f) { Assert.Less(Time.time, end, "stuck at " + Swung); yield return null; }
        }

        bool Passable()
        {
            Physics.SyncTransforms();
            float floor = _world.Structures.FloorAt(Vector3.zero);
            return !Physics.Raycast(new Vector3(0, floor + 1, 0), Vector3.back, 5);
        }

        Color Tint()
        {
            var block = new MaterialPropertyBlock();
            _door.GetComponent<MeshRenderer>().GetPropertyBlock(block);
            return block.GetColor("_Tint");
        }

        [UnityTest]
        public IEnumerator ASettledDoorAsksNothingAndAMovingOneStillStopsForWhatIsThere()
        {
            _shut = _door.transform.localRotation;
            yield return Frames(3);
            int cost = -1;
            yield return Cost(n => cost = n);
            Assert.AreEqual(0, cost, "shut");

            _door.Set("open");
            yield return Arrives(90);
            Assert.IsTrue(_door.Open && Passable());
            yield return Cost(n => cost = n);
            Assert.AreEqual(0, cost, "open");

            // someone in the doorway: it waits, asking again, and goes on when they have left
            var player = _obstacle = new GameObject("PlayerProbe");
            var body = player.AddComponent<CharacterController>();
            body.height = 1.6f; body.radius = 0.3f; body.center = Vector3.up * 0.8f;
            player.transform.position = new Vector3(0, _world.Structures.FloorAt(Vector3.zero), -4);
            _door.Set("close");
            yield return new WaitForSeconds(1.2f);   // long enough to reach them
            float held = Swung;
            Assert.Greater(held, 1f, "held open");
            yield return Cost(n => cost = n);
            Assert.AreEqual(10, cost, "a blocked door keeps trying");
            Assert.AreEqual(held, Swung, 0.1f);

            // asked for the other way part way through
            _door.Set("open");
            yield return Arrives(90);
            _door.Set("close");
            Object.Destroy(player);
            yield return Arrives(0);
            Assert.IsFalse(_door.Open || Passable());
            yield return Cost(n => cost = n);
            Assert.AreEqual(0, cost, "shut again");

            // and blocked on the way open
            var crate = _obstacle = GameObject.CreatePrimitive(PrimitiveType.Cube);
            crate.AddComponent<Rigidbody>().isKinematic = true;
            crate.transform.position = new Vector3(0, _world.Structures.FloorAt(Vector3.zero) + 1f, -4.6f);
            _door.Set("open");
            yield return new WaitForSeconds(1.2f);
            Assert.Less(Swung, 89f, "the crate is in the way");
            Object.Destroy(crate);
            yield return Arrives(90);
        }

        [UnityTest]
        public IEnumerator HighlightLockAndRestoringStayRight()
        {
            _shut = _door.transform.localRotation;
            yield return null;
            Assert.AreEqual(Color.white, Tint());
            _door.Highlight();
            yield return null;
            Assert.AreNotEqual(Color.white, Tint());
            yield return new WaitForSeconds(0.2f);
            yield return null;
            Assert.AreEqual(Color.white, Tint(), "the highlight runs out");

            _world.Structures.KeepDoors(new System.Collections.Generic.List<string> { "exit" }, new System.Collections.Generic.List<string>());
            Assert.AreEqual(90f, Swung, 0.1f, "a saved open door is open at once");
            Assert.IsTrue(Passable());
            int cost = -1;
            yield return Cost(n => cost = n);
            Assert.AreEqual(0, cost);

            Assert.IsTrue(Statement.TryParse("{\"op\":\"door\",\"id\":\"exit\",\"state\":\"lock\"}", out Statement shut));
            _world.Structures.Door(shut);
            yield return Arrives(0);
            Assert.IsFalse(Passable());
            Assert.IsTrue(Statement.TryParse("{\"op\":\"door\",\"id\":\"exit\",\"state\":\"unlock\"}", out Statement free));
            _world.Structures.Door(free);
            _door.Set("open");
            yield return Arrives(90);
        }
    }
}
