using System.Collections;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Faults found by playing the worked examples.</summary>
    public class FoundTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head, _rigObject, _hudObject;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, Resources.Load<TMP_FontAsset>("Fonts/ImagineMono"));
            _world.Roads = new RoadSystem(_world);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            if (_hudObject != null) Object.DestroyImmediate(_hudObject);
            if (_rigObject != null) Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Ground(string material)
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"" + material + "\",\"t\":0.2}");
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            yield return Seconds(0.3f);
        }

        Prop Only(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            Assert.Fail("no prop " + id);
            return null;
        }

        [UnityTest]
        public IEnumerator OnlyWhatTouchesTheGroundIsDraggedByIt()
        {
            yield return Ground("sand");
            Play("{\"op\":\"spawn\",\"id\":\"high\",\"asset\":\"sphere\",\"at\":[0,6,8],\"physics\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"low\",\"asset\":\"sphere\",\"at\":[4,0,8],\"physics\":true}");
            yield return Seconds(0.2f);
            Only("high").Body.linearVelocity = new Vector3(5f, 0f, 0f);
            Only("low").Body.linearVelocity = new Vector3(5f, 0f, 0f);
            yield return Seconds(0.3f);
            Assert.AreEqual(Only("high").Def.Drag, Only("high").Body.linearDamping, 0.001f, "in the air");
            Assert.AreEqual(4f, Only("low").Body.linearDamping, 0.001f, "rolling on sand");
        }

        [UnityTest]
        public IEnumerator ARepeatedSpawnOfSomethingAliveMakesThemAll()
        {
            yield return Ground("grass");
            Play("{\"op\":\"spawn\",\"id\":\"cows\",\"asset\":\"cow\",\"at\":[-8,0,12],\"repeat\":6,\"step\":[3,0,0],\"behavior\":\"wander\"}");
            Play("{\"op\":\"spawn\",\"id\":\"ring\",\"asset\":\"sheep\",\"at\":[0,0,30],\"repeat\":5,\"ring\":5,\"behavior\":\"wander\"}");
            Play("{\"op\":\"spawn\",\"id\":\"cars\",\"asset\":\"car\",\"repeat\":3,\"step\":[4,0,0],\"path\":[[-20,0,20],[-20,0,60]]}");
            Play("{\"op\":\"spawn\",\"id\":\"herd\",\"asset\":\"cow\",\"at\":[0,0,50],\"repeat\":40,\"step\":[1,0,1],\"behavior\":\"wander\"}");
            int cows = 0, ring = 0;
            foreach (Creature c in Creature.All) { if (c.GroupId == "cows") cows++; if (c.GroupId == "ring") ring++; }
            Assert.AreEqual(6, cows);
            Assert.AreEqual(5, ring);
            Assert.AreEqual(Creature.MaxLive, Creature.All.Count, "up to the usual limit");
            Assert.AreEqual(3, _root.GetComponentsInChildren<Mover>().Length);
        }

        [UnityTest]
        public IEnumerator AnEnterRuleThatNamesNobodyIsAboutTheUser()
        {
            yield return Ground("grass");
            Play("{\"op\":\"var\",\"name\":\"mine\",\"value\":0}");
            Play("{\"op\":\"var\",\"name\":\"theirs\",\"value\":0}");
            Play("{\"op\":\"zone\",\"id\":\"spot\",\"at\":[0,1,8],\"radius\":2}");
            Play("{\"op\":\"when\",\"event\":\"enter\",\"zone\":\"spot\",\"do\":[{\"act\":\"add\",\"var\":\"mine\"}]}");
            Play("{\"op\":\"when\",\"event\":\"enter\",\"zone\":\"spot\",\"target\":\"ball\",\"do\":[{\"act\":\"add\",\"var\":\"theirs\"}]}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[0,0.5,8],\"physics\":true}");
            yield return Seconds(0.5f);
            Assert.AreEqual(0.0, _world.Play.Number("mine"), 0.01, "a ball is not the user");
            Assert.AreEqual(1.0, _world.Play.Number("theirs"), 0.01);
            _head.transform.position = new Vector3(0f, 1.6f, 8f);
            yield return Seconds(0.3f);
            Assert.AreEqual(1.0, _world.Play.Number("mine"), 0.01);
        }

        [UnityTest]
        public IEnumerator InAJetTheObjectiveAndBannersStayWithTheRider()
        {
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            _world.Head = rig.Head;
            Vehicle vehicle = _rigObject.AddComponent<Vehicle>();
            vehicle.Init(rig, _world, null);
            _world.Vehicle = vehicle;
            _hudObject = new GameObject("TestHud");
            Hud hud = _hudObject.AddComponent<Hud>();
            hud.Build(rig.Head, Resources.Load<TMP_FontAsset>("Fonts/ImagineMono"), _world.Play, _world);
            _world.Play.Hud = hud;
            Play("{\"op\":\"terrain\",\"type\":\"archipelago\",\"material\":\"sand\",\"size\":\"vast\",\"t\":0.2}");
            Play("{\"op\":\"ride\",\"asset\":\"fighter_jet\",\"drive\":\"plane\",\"altitude\":220,\"speed\":1.4}");
            Play("{\"op\":\"hud\",\"objective\":\"Splash the four bandits\",\"banner\":\"Bandits ahead\",\"seconds\":10}");
            yield return Seconds(4f);
            Assert.Greater(vehicle.transform.position.magnitude, 250f, "it has flown a long way");
            Transform water = GameObject.Find("Water").transform;
            Assert.GreaterOrEqual(water.lossyScale.x * 0.5f, World.Radius, "the water reaches wherever the jet can");
            hud.Place();
            Assert.IsTrue(hud.Strip.gameObject.activeSelf);
            Vector3 to = rig.Head.InverseTransformPoint(hud.Strip.position);
            RideView view = RideView.Of(vehicle.Body, vehicle.Body.InverseTransformPoint(rig.Head.position), vehicle.Def.Parts);
            Vector3 way = vehicle.Body.InverseTransformPoint(hud.Strip.position) - vehicle.Body.InverseTransformPoint(rig.Head.position);
            float room = view.Room(Quaternion.LookRotation(way), new Vector2(0.3f, 0.1f), way.magnitude, 0f, 1);     // as the jet is now
            Debug.Log("DIAG strip " + to + " room " + room + " away " + way.magnitude);
            Assert.Greater(to.z, 0.5f, "in front");
            Assert.Less(Vector3.Angle(Vector3.forward, to), 45f, "in view");
            Assert.GreaterOrEqual(room, way.magnitude - 0.05f, "not behind the cockpit");
            Transform banner = _hudObject.transform.Find("HudBanner");
            Assert.Less(Vector3.Distance(banner.position, rig.Head.position), 4f, "the banner came too");
        }

        [UnityTest]
        public IEnumerator NothingGrowsOnARoadOrAPavedPatchWhicheverComesFirst()
        {
            Play("{\"op\":\"road\",\"id\":\"first\",\"shape\":\"straight\",\"at\":[12,0,0],\"length\":60,\"width\":8}");
            Play("{\"op\":\"terrain\",\"type\":\"rolling\",\"material\":\"grass\",\"regions\":[{\"material\":\"asphalt\",\"at\":[-14,0],\"size\":[10,50]}],\"t\":0.2}");
            yield return Seconds(0.3f);
            Assert.AreEqual(0, OnBare(), "laid after the road and the patch");
            Play("{\"op\":\"road\",\"id\":\"second\",\"shape\":\"straight\",\"at\":[0,0,20],\"length\":60,\"width\":10}");
            yield return null;
            Assert.AreEqual(0, OnBare(), "taken up where a road came later");
        }

        int Count(string id) { int n = 0; foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) n++; return n; }

        [UnityTest]
        public IEnumerator WhatFallsOverMayMakeAndRemoveThings()
        {
            yield return Ground("concrete");
            Play("{\"op\":\"spawn\",\"id\":\"post\",\"asset\":\"cube\",\"at\":[0,0,6],\"scale\":[0.3,1.4,0.3],\"repeat\":3,\"step\":[2,0,0],\"physics\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"other\",\"asset\":\"cube\",\"at\":[0,0,12],\"physics\":true}");
            Play("{\"op\":\"when\",\"id\":\"fell\",\"event\":\"tip\",\"target\":\"post\",\"do\":[{\"act\":\"spawn\",\"id\":\"made\",\"asset\":\"cube\",\"at\":[0,0,16],\"physics\":true},{\"act\":\"remove\",\"target\":\"other\"}]}");
            yield return Seconds(0.5f);
            Only("post").transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            yield return Seconds(1.5f);      // an exception in here fails the test
            Assert.Greater(Count("made"), 0, "the rule ran");
            Assert.AreEqual(0, Count("other"));
        }

        [UnityTest]
        public IEnumerator DominoesLeaningOnOneAnotherHaveFallen()
        {
            yield return Ground("concrete");
            Play("{\"op\":\"spawn\",\"id\":\"row\",\"asset\":\"cube\",\"at\":[-2,0,8],\"scale\":[0.2,1.2,0.6],\"repeat\":6,\"step\":[0.6,0,0],\"physics\":true}");
            yield return Seconds(1f);
            var row = new System.Collections.Generic.List<string> { "row" };
            Assert.AreEqual(0, _world.Play.World("tipped", row), 0.01, "they stand");
            Prop first = null;
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == "row" && (first == null || p.transform.position.x < first.transform.position.x)) first = p;
            first.Body.WakeUp();
            first.Body.angularVelocity = new Vector3(0f, 0f, -3f);
            yield return Seconds(5f);
            Assert.AreEqual(6, _world.Play.World("tipped", row), 0.01, "every one is down");
            Assert.AreEqual(0, _world.Play.World("standing", row), 0.01);
        }

        int OnBare()
        {
            int bare = 0, all = 0;
            foreach (string id in new[] { "near", "far", "extra", "stones" })
            {
                Group g = _world.Objects.Get(ImagineVR.World.Cover + id);
                Assert.IsNotNull(g, id);
                foreach (Placement p in g.Items) { all++; if (_world.Bare(p.Position)) bare++; }
            }
            Assert.Greater(all, 100, "the grass still grows elsewhere");
            return bare;
        }
    }
}
