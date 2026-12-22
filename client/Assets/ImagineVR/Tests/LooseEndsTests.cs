using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Things the language said and the headset quietly did not do.</summary>
    public sealed class LooseEndsTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head, _rigObject;
        World _world;
        Rig _rig;
        Vehicle _vehicle;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, _rig.Head);
            _vehicle.Init(_rig, _world, terminal);
            _world.Vehicle = _vehicle;
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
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

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        Creature OnlyCreature(string id)
        {
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id) return c;
            return null;
        }

        // ------------------------------------------------------------------ respawn

        IEnumerator DiesAndReturns(string delay, float wait)
        {
            Play("{\"op\":\"when\",\"id\":\"again\",\"event\":\"die\",\"target\":\"ghoul\",\"do\":[{\"act\":\"respawn\"" + delay + "}]}");
            Play("{\"op\":\"spawn\",\"id\":\"ghoul\",\"asset\":\"zombie\",\"health\":2,\"speed\":0.1,\"at\":[0,0,12]}");
            yield return Seconds(2f);
            Creature c = OnlyCreature("ghoul");
            _world.Rules.Fire("hit", Rules.Of(c));
            _world.Rules.Fire("hit", Rules.Of(c));
            yield return Seconds(wait);
            Assert.IsTrue(c != null, "the same creature, not destroyed");
            Assert.IsTrue(c.Up, "back on its feet");
            Health h = c.GetComponent<Health>();
            Assert.IsFalse(h.Dead);
            Assert.AreEqual(2f, h.Hp);
        }

        [UnityTest]
        public IEnumerator ACreatureWithHealthComesBackFromADieRule() { yield return DiesAndReturns("", 5f); }

        [UnityTest]
        public IEnumerator ACreatureWithHealthComesBackFromADelayedRespawn() { yield return DiesAndReturns(",\"delay\":4", 9f); }

        // ------------------------------------------------------------------ a zone's push

        [UnityTest]
        public IEnumerator ACurrentCarriesTheUserAndLetsGo()
        {
            yield return Seconds(0.5f);
            Play("{\"op\":\"zone\",\"id\":\"river\",\"at\":[0,0,0],\"size\":[60,4,60],\"effect\":{\"push\":[2,0,0]}}");
            float from = _rigObject.transform.position.x;
            yield return Seconds(2f);
            Assert.AreEqual(3.75f, _rigObject.transform.position.x - from, 0.4f, "carried at the current's speed");
            Play("{\"op\":\"remove\",\"id\":\"river\"}");
            yield return Seconds(0.5f);
            float there = _rigObject.transform.position.x;
            yield return Seconds(0.5f);
            Assert.AreEqual(there, _rigObject.transform.position.x, 0.02f);
        }

        [UnityTest]
        public IEnumerator AWindNeverPushesTheUserThroughAWall()
        {
            var wall = new GameObject("Wall");
            wall.transform.SetParent(_root.transform, false);
            wall.transform.position = new Vector3(2f, 1.5f, 0f);
            wall.AddComponent<BoxCollider>().size = new Vector3(0.3f, 3f, 20f);
            yield return Seconds(0.5f);
            Play("{\"op\":\"zone\",\"id\":\"gale\",\"at\":[0,0,0],\"size\":[60,4,60],\"effect\":{\"push\":[8,0,0]}}");
            yield return Seconds(2f);
            Assert.Less(_rig.Head.position.x, 1.85f);
            Assert.Greater(_rig.Head.position.x, 1f, "carried up to it");
        }
    }
}
