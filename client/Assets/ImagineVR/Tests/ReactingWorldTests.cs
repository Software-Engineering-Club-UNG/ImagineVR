using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>A world that reacts at any scale: ground that is solid where the user is, sides that fight each other, things that break.</summary>
    public sealed class ReactingWorldTests
    {
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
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

        IEnumerator Ground(string json)
        {
            Play(json);
            for (float t = 0f; _world.Terrain.Generating && t < 10f; t += Time.unscaledDeltaTime) yield return null;
            Assert.IsTrue(_world.Terrain.Covers(_head.transform.position.x, _head.transform.position.z), "solid under the user as soon as it is there");
        }

        IEnumerator MoveUser(float x, float z)
        {
            _head.transform.position = new Vector3(x, _world.Terrain.HeightAt(x, z) + 1.6f, z);
            for (float t = 0f; !_world.Terrain.Covers(x, z) && t < 5f; t += Time.unscaledDeltaTime) yield return null;
            Assert.IsTrue(_world.Terrain.Covers(x, z), "the solid ground follows the user");
        }

        Prop Only(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            return null;
        }

        [UnityTest]
        public IEnumerator SolidGroundFollowsTheUserAndIsTheHeightItSays()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"hills\",\"size\":\"wide\",\"seed\":5}");
            Assert.IsFalse(_world.Terrain.Covers(200f, 130f));
            yield return MoveUser(200f, 130f);
            Assert.IsFalse(_world.Terrain.Covers(0f, 0f));
            yield return new WaitForFixedUpdate();
            for (int i = 0; i < 8; i++)
            {
                float x = 170.3f + i * 7.9f, z = 101.7f + i * 6.3f;
                Assert.IsTrue(Physics.Raycast(new Vector3(x, 200f, z), Vector3.down, out RaycastHit hit, 400f));
                Assert.AreEqual(hit.point.y, _world.Terrain.SolidHeightAt(x, z), 0.02f);
            }
        }

        [UnityTest]
        public IEnumerator WhatLiesOnTheGroundStaysWhenTheSolidPartLeavesAndComesBack()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\",\"size\":\"wide\"}");
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"crate\",\"physics\":true,\"at\":[4,0,0]}");
            yield return new WaitForSeconds(1.5f);
            Prop box = Only("box");
            Vector3 lay = box.transform.position;
            yield return MoveUser(200f, 0f);
            yield return new WaitForSeconds(0.5f);
            Assert.IsTrue(box.Parked, "held where it lay");
            Assert.Less(Vector3.Distance(lay, box.transform.position), 0.03f);
            yield return MoveUser(0f, 0f);
            Assert.IsFalse(box.Parked, "loose again");
            yield return new WaitForSeconds(0.5f);
            Assert.Less(Vector3.Distance(lay, box.transform.position), 0.05f, "neither dropped nor popped: " + lay.ToString("F3") + " to " + box.transform.position.ToString("F3"));
        }

        [UnityTest]
        public IEnumerator ABallFarFromTheUserLandsOnTheGroundAndComesToRest()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\",\"size\":\"wide\"}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"physics\":true,\"at\":[180,3,0]}");
            Prop ball = Only("ball");
            float lowest = float.MaxValue;
            for (float t = 0f; t < 8f && !ball.Parked; t += Time.deltaTime)
            {
                lowest = Mathf.Min(lowest, ball.Shape.bounds.min.y);
                yield return null;
            }
            Assert.IsTrue(ball.Parked);
            Assert.Greater(lowest, -0.25f, "it never sinks through and is never fished out");
            Assert.AreEqual(0f, ball.Shape.bounds.min.y, 0.05f);
        }

        [UnityTest]
        public IEnumerator TwoArmiesFightWithoutTheUser()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\",\"size\":\"wide\"}");
            for (int i = 0; i < 3; i++)
            {
                Play("{\"op\":\"spawn\",\"id\":\"red_" + i + "\",\"asset\":\"knight\",\"behavior\":\"attack\",\"team\":\"red\",\"health\":2,\"damage\":10,\"speed\":4,\"at\":[" + (i * 2 - 2) + ",0,40]}");
                Play("{\"op\":\"spawn\",\"id\":\"blue_" + i + "\",\"asset\":\"knight\",\"behavior\":\"attack\",\"team\":\"blue\",\"health\":2,\"damage\":10,\"speed\":4,\"at\":[" + (i * 2 - 2) + ",0,52]}");
            }
            Assert.Greater(Creature.All[0].transform.position.z, 30f, "an army stands where it was put");
            float until = Time.time + 25f;
            while (Time.time < until && _world.Play.World("alive", new System.Collections.Generic.List<string> { "red" }) > 0 && _world.Play.World("alive", new System.Collections.Generic.List<string> { "blue" }) > 0) yield return null;
            Assert.Less(Time.time, until, "one side or the other has won");
        }

        [UnityTest]
        public IEnumerator AnAllyFightsWhatAttacksTheUserAndNeverTheUser()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"spawn\",\"id\":\"friend\",\"asset\":\"knight\",\"behavior\":\"attack\",\"team\":\"player\",\"health\":50,\"damage\":50,\"speed\":4,\"at\":[2,0,2]}");
            yield return new WaitForSeconds(3f);
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
            Play("{\"op\":\"spawn\",\"id\":\"foe\",\"asset\":\"zombie\",\"behavior\":\"attack\",\"health\":2,\"speed\":0.1,\"at\":[0,0,14]}");
            float until = Time.time + 15f;
            while (Time.time < until && _world.Play.World("alive", new System.Collections.Generic.List<string> { "foe" }) > 0) yield return null;
            Assert.Less(Time.time, until, "the ally went and dealt with it");
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
        }

        [UnityTest]
        public IEnumerator BreakablesShatterRaiseTheirEventsAndAreMendedByReset()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Play("{\"op\":\"var\",\"name\":\"broken\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"vase\",\"asset\":\"cube\",\"scale\":0.3,\"physics\":true,\"breaks\":\"glass\",\"at\":[0,0,3]}");
            Play("{\"op\":\"when\",\"id\":\"b\",\"event\":\"die\",\"target\":\"vase\",\"do\":[{\"act\":\"add\",\"var\":\"broken\"}]}");
            yield return new WaitForSeconds(1.7f);
            Assert.IsNotNull(Only("vase"), "setting it down does not break it");
            Prop vase = Only("vase");
            vase.Body.position += Vector3.up * 2f;
            vase.Body.WakeUp();
            yield return new WaitForSeconds(1.2f);
            Assert.IsNull(Only("vase"));
            Assert.AreEqual(1.0, _world.Play.Number("broken"));
            Assert.Greater(_world.Props.Debris.Count, 0);
            _world.Play.Reset("vase", 0f);
            yield return null;
            yield return null;
            Assert.IsNotNull(Only("vase"), "whole again");
            Assert.AreEqual(0, _world.Props.Debris.Count, "and its pieces are gone");
        }

        [UnityTest]
        public IEnumerator OneBlockOfAStackBreaksAndPiecesAreCapped()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Play("{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"solid\":true,\"breaks\":\"stone\",\"repeat\":3,\"step\":[0,1,0],\"at\":[0,0,5]}");
            Hittable top = null;
            foreach (Hittable h in Hittable.All) if (top == null || h.transform.position.y > top.transform.position.y) top = h;
            Assert.AreEqual(3, Hittable.All.Count);
            float height = top.transform.position.y;
            _world.Rules.Fire("hit", Rules.Of(top));
            yield return null;
            Assert.AreEqual(2, Hittable.All.Count, "its neighbours keep their bodies");
            foreach (Hittable h in Hittable.All) Assert.Less(h.transform.position.y, height - 0.5f);
            Assert.AreEqual(2, _world.Objects.Get("wall").Items.Count);
            for (int i = 0; i < 20; i++) _world.Props.Debris.Break("x", "wood", new Bounds(Vector3.up * 3f, Vector3.one), Library.Asset("cube"), Color.white, Vector3.zero);
            yield return null;
            Assert.LessOrEqual(_world.Props.Debris.Count, Debris.MaxPieces);
        }

        [UnityTest]
        public IEnumerator AShellBeyondTheSolidGroundStillExplodes()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\",\"size\":\"wide\"}");
            Play("{\"op\":\"make\",\"name\":\"mortar\",\"kind\":\"tool\",\"fires\":{\"blast\":5,\"damage\":20,\"speed\":10},\"parts\":[{\"shape\":\"cube\"}]}");
            Play("{\"op\":\"spawn\",\"id\":\"far\",\"asset\":\"crate\",\"physics\":true,\"at\":[102,0,0],\"health\":3,\"breaks\":\"wood\"}");
            yield return new WaitForSeconds(1f);
            Assert.IsFalse(_world.Terrain.Covers(100f, 0f));
            Assert.IsNotNull(Only("far"));
            _world.Props.Fire(new Vector3(100f, 3f, 0f), Vector3.down, Color.red, Library.Asset("mortar"));
            yield return new WaitForSeconds(1.5f);
            Assert.IsNull(Only("far"), "broken by the blast, not by being hit");
            Assert.IsNull(Only("shot"));
        }

        [UnityTest]
        public IEnumerator AnAreaHealHealsAndDoesNotHurt()
        {
            yield return Ground("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"crate\",\"physics\":true,\"at\":[4,0,0],\"health\":10}");
            yield return null;
            Health h = Only("box").GetComponent<Health>();
            Health.Area(_world, new Vector3(4f, 0f, 0f), 5f, 4f);
            float hurt = h.Hp;
            Assert.Less(hurt, 10f);
            Health.Area(_world, new Vector3(4f, 0f, 0f), 5f, -2f);
            Assert.Greater(h.Hp, hurt);
        }
    }
}
