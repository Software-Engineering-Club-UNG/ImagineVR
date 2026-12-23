using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>A seat asked for by a `ride` is that ride's own: the library's definition is left as it was (#52).</summary>
    public sealed class SeatTests
    {
        GameObject _head, _root, _rigObject;
        World _world;
        Vehicle _vehicle;

        [SetUp]
        public void SetUp()
        {
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            _world.Head = rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            _vehicle.Init(rig, _world, null);
            _world.Vehicle = _vehicle;
        }

        [TearDown]
        public void TearDown()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        /// <summary>Where the body sits under the rider on a ride asked for like this; then off again.</summary>
        Vector3 Sit(string asset, string seat = null)
        {
            Play("{\"op\":\"ride\",\"asset\":\"" + asset + "\"" + (seat != null ? ",\"seat\":" + seat : "") + "}");
            Assert.IsTrue(_vehicle.Riding, asset);
            Vector3 rest = _vehicle.BodyRest;
            Play("{\"op\":\"ride\",\"asset\":\"none\"}");
            return rest;
        }

        [Test]
        public void ASeatAskedForLastsOnlyAsLongAsThatRide()
        {
            const string elsewhere = "[0.7,2.4,-0.9]";
            foreach (string asset in new[] { "car", "horse" })
            {
                AssetDef def = Library.FindAsset(asset);
                Assert.IsNotNull(def, asset);
                Vector3 seat = def.Seat;
                bool has = def.HasSeat;

                Vector3 authored = Sit(asset);
                Assert.Greater((Sit(asset, elsewhere) - authored).magnitude, 0.3f, asset + ": the seat asked for moves the rider");
                Assert.AreEqual(has, def.HasSeat, asset);
                Assert.AreEqual(seat, def.Seat, asset);
                Assert.Less((Sit(asset) - authored).magnitude, 0.001f, asset + ": the next ride has its own seat");

                Sit(asset, elsewhere);
                _world.ResetEverything(0f);
                Assert.Less((Sit(asset) - authored).magnitude, 0.001f, asset + ": and after starting over");
                Assert.AreEqual(seat, Library.FindAsset(asset).Seat, asset);
                Assert.AreEqual(has, Library.FindAsset(asset).HasSeat, asset);
            }
        }
    }
}
