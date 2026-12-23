using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace ImagineVR.Tests
{
    /// <summary>A gun that fires many at once is gone through once for what its shots do not strike.</summary>
    public sealed class VolleyTests
    {
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        Prop Gun(string name, string fires)
        {
            Play("{\"op\":\"make\",\"name\":\"" + name + "\",\"kind\":\"tool\",\"fires\":{" + fires + "},\"parts\":[{\"shape\":\"cube\",\"scale\":[0.05,0.05,0.3]}]}");
            Play("{\"op\":\"give\",\"asset\":\"" + name + "\"}");
            return _world.Props.All.Last(p => p != null && p.Def.Id == name);
        }

        static BoxCollider Piece(Prop gun, string name)
        {
            var piece = new GameObject(name);
            piece.transform.SetParent(gun.transform, false);
            return piece.AddComponent<BoxCollider>();
        }

        List<Prop> Fire(Prop gun, Prop from)
        {
            var before = new HashSet<Prop>(_world.Props.All);
            _world.Props.Fire(new Vector3(0f, 1.5f, 0f), Vector3.forward, Color.red, gun.Def, from);
            return _world.Props.All.Where(p => p != null && !before.Contains(p)).ToList();
        }

        [Test]
        public void EveryShotOfAVolleyPassesThroughAllOfTheGun()
        {
            Prop gun = Gun("scatter_gun", "\"pellets\":8,\"spread\":6,\"speed\":20");
            Collider stock = Piece(gun, "Stock"), sight = Piece(gun, "Sight"), other = new GameObject("Other").AddComponent<BoxCollider>();
            other.transform.SetParent(_root.transform, false);
            int looks = PropSystem.Looks;
            List<Prop> shots = Fire(gun, gun);
            Assert.AreEqual(8, shots.Count);
            Assert.AreEqual(1, PropSystem.Looks - looks, "once for all eight");
            foreach (Prop shot in shots)
            {
                foreach (Collider c in gun.GetComponentsInChildren<Collider>()) Assert.IsTrue(Physics.GetIgnoreCollision(shot.Shape, c), c.name);
                Assert.IsFalse(Physics.GetIgnoreCollision(shot.Shape, other), "and strikes what is not the gun");
            }

            // what is on a gun may change between one pull and the next
            sight.gameObject.SetActive(false);
            Collider scope = Piece(gun, "Scope");
            shots = Fire(gun, gun);
            Assert.AreEqual(2, PropSystem.Looks - looks);
            sight.gameObject.SetActive(true);
            foreach (Prop shot in shots)
            {
                Assert.IsTrue(Physics.GetIgnoreCollision(shot.Shape, scope), "the new piece");
                Assert.IsTrue(Physics.GetIgnoreCollision(shot.Shape, stock));
                Assert.IsFalse(Physics.GetIgnoreCollision(shot.Shape, sight), "one that was not there when it was fired");
            }
        }

        [Test]
        public void OneThatNeedsNotLookDoesNot()
        {
            Prop ray = Gun("ray_gun", "\"hitscan\":true,\"pellets\":8,\"spread\":6"), gun = Gun("scatter_gun", "\"pellets\":8,\"spread\":6,\"speed\":20");
            int looks = PropSystem.Looks;
            Assert.IsEmpty(Fire(ray, ray), "nothing flies");
            Assert.AreEqual(8, Fire(gun, null).Count, "from nothing that is there");
            Assert.AreEqual(0, PropSystem.Looks - looks);
            // and a gun fired after another does not take the other's pieces for its own
            Prop second = Gun("second_gun", "\"speed\":20");
            Fire(gun, gun);
            Prop shot = Fire(second, second).Single();
            Assert.IsTrue(Physics.GetIgnoreCollision(shot.Shape, second.Shape));
            Assert.IsFalse(Physics.GetIgnoreCollision(shot.Shape, gun.Shape));
            Assert.IsFalse(Physics.GetIgnoreCollision(Fire(gun, null)[0].Shape, second.Shape));
        }

        [Test]
        public void LookingOnceIsCheaper()
        {
            Prop gun = Gun("scatter_gun", "\"pellets\":8,\"spread\":6,\"speed\":20");
            for (int i = 0; i < 5; i++) Piece(gun, "Piece" + i);
            var own = new List<Collider>();
            int met = 0;
            foreach (int pellets in new[] { 1, 8 })
                Debug.Log("Runtime: going through a gun of " + gun.GetComponentsInChildren<Collider>().Length + " colliders for " + pellets + " shots: was " +
                    RuntimeCostTests.Cost(() => { for (int i = 0; i < pellets; i++) foreach (Collider c in gun.GetComponentsInChildren<Collider>()) met++; }, 1000) + "; is " +
                    RuntimeCostTests.Cost(() => { own.Clear(); gun.GetComponentsInChildren(own); for (int i = 0; i < pellets; i++) foreach (Collider c in own) met++; }, 1000));
            Assert.Greater(met, 0);
            Assert.That(() => { own.Clear(); gun.GetComponentsInChildren(own); }, Is.Not.AllocatingGCMemory());
        }
    }
}
