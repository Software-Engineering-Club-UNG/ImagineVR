using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>"Change it" changes it: every field, on every kind of thing it makes sense for.</summary>
    public sealed class ChangeTests
    {
        const float Frame = 1f / 72f;
        const string Path = "\"path\":[[-20,0,20],[20,0,20]],\"speed\":2";
        static readonly Color Blue = new Color(0f, 0f, 1f);
        GameObject _root, _head, _rigObject;
        World _world;
        Vehicle _vehicle;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, TMP_Settings.defaultFontAsset);
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            _world.Head = rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, rig.Head);
            _vehicle.Init(rig, _world, terminal);
            _world.Vehicle = _vehicle;
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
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

        void Modify(string id, string fields) => Play("{\"op\":\"modify\",\"id\":\"" + id + "\"," + fields + "}");
        void Spawn(string id, string asset, string more = "") => Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"" + asset + "\",\"at\":[0,0,8]" + more + "}");

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        GameObject Extra(string id, string name)
        {
            GameObject found = _world.Objects.Get(id).Extras.Find(e => e != null && e.name.StartsWith(name));
            Assert.IsNotNull(found, name + " of " + id);
            return found;
        }

        Prop Loose(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            return null;
        }

        static Creature Alive(string id)
        {
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id) return c;
            return null;
        }

        static string Written(GameObject host, string name)
        {
            Transform t = host.transform.Find(name);
            Assert.IsNotNull(t, name);
            return t.GetComponent<TextMeshPro>().text;
        }

        static Color Painted(GameObject host)
        {
            var block = new MaterialPropertyBlock();
            host.GetComponentInChildren<MeshFilter>().GetComponent<MeshRenderer>().GetPropertyBlock(block);
            return block.GetColor("_Tint");
        }

        const string Everything = "\"bounce\":0.9,\"friction\":0.05,\"surface\":\"ice\",\"health\":7,\"label\":\"Bo\",\"sign\":\"OPEN\",\"light\":{\"color\":\"#0000FF\"}";

        void Has(GameObject host, bool feel = true, GameObject labelled = null)
        {
            if (feel)
            {
                PhysicsMaterial m = host.GetComponent<Collider>().sharedMaterial;
                Assert.AreEqual(0.9f, m.bounciness, 0.03f, "bounce");
                Assert.AreEqual(0.05f, m.dynamicFriction, 0.01f, "friction");
                Assert.AreEqual("ice", host.GetComponent<SurfaceTag>().Name);
            }
            Assert.AreEqual(7f, host.GetComponent<Health>().Max, "health");
            Assert.AreEqual("Bo", Written(labelled != null ? labelled : host, "Label"));
        }

        [Test]
        public void StillSceneryTakesEveryField()
        {
            Spawn("block", "cube");
            Modify("block", Everything);
            GameObject look = Extra("block", "Look_");
            Has(Extra("block", "Solid"), true, look);
            Assert.AreEqual("OPEN", Written(look, "Sign"));
            Assert.AreEqual(Blue, look.GetComponent<LightSource>().Color);
            Modify("block", "\"sign\":\"SHUT\",\"tint\":\"#00FF00\"");
            Assert.AreEqual("SHUT", Written(look, "Sign"));
            Assert.AreEqual("Bo", Written(look, "Label"));
            Assert.AreEqual(1, _world.Objects.Get("block").Extras.FindAll(e => e != null && e.name.StartsWith("Look_")).Count);
            Assert.AreEqual(Color.green, _world.Objects.Get("block").Tint);
        }

        [Test]
        public void LoosePropsAndHeldThingsTakeEveryField()
        {
            Spawn("box", "cube", ",\"physics\":true");
            Play("{\"op\":\"give\",\"id\":\"mine\",\"asset\":\"cube\"}");
            foreach (string id in new[] { "box", "mine" })
            {
                Modify(id, Everything + ",\"mass\":12,\"tint\":\"#0000FF\"");
                Prop p = Loose(id);
                Has(p.gameObject);
                Assert.AreEqual(12f, p.Body.mass, 0.01f);
                Assert.AreEqual("OPEN", Written(p.gameObject, "Sign"));
                Assert.AreEqual(Blue, p.GetComponent<LightSource>().Color);
                Assert.AreEqual(Blue, p.Tint);
            }
        }

        [UnityTest]
        public IEnumerator CreaturesAndTravellersTakeEveryField()
        {
            Spawn("ewe", "sheep", ",\"behavior\":\"wander\"");
            Spawn("cab", "car", "," + Path);
            yield return null;
            Modify("ewe", Everything);
            Modify("cab", Everything + ",\"speed\":11,\"tint\":\"#0000FF\"");
            Has(Alive("ewe").gameObject, false);
            GameObject cab = Extra("cab", "Mover_");
            Has(cab);
            Assert.AreEqual("OPEN", Written(cab, "Sign"));
            Assert.AreEqual(11f, cab.GetComponent<Mover>().Speed);
            Assert.AreEqual(Blue, Painted(cab));
        }

        [UnityTest]
        public IEnumerator ScaleGrowsCreaturesAndTravellersAndKeepsAShape()
        {
            Spawn("ewe", "sheep", ",\"behavior\":\"wander\"");
            Spawn("cab", "car", "," + Path + ",\"scale\":2");
            Spawn("plank", "cube", ",\"physics\":true,\"scale\":[2,0.2,0.5]");
            Spawn("wall", "cube", ",\"scale\":[4,2,0.5]");
            yield return Seconds(1f);
            float tall = Alive("ewe").Height;
            Modify("ewe", "\"scale\":2");
            Modify("cab", "\"scale\":3");
            Modify("plank", "\"scale\":2");
            Modify("wall", "\"scale\":2");
            Assert.AreEqual(tall * 2f, Alive("ewe").Height, 0.01f);
            Assert.AreEqual(3f, Extra("cab", "Mover_").transform.localScale.x, 0.01f);
            Assert.Less(Vector3.Distance(new Vector3(4f, 0.4f, 1f), Loose("plank").transform.localScale), 0.01f, "stretched still");
            Assert.AreEqual(8f, _world.Objects.Get("wall").Items[0].Scale.x, 0.01f);
            Modify("cab", "\"scale\":3");
            Assert.AreEqual(3f, Extra("cab", "Mover_").transform.localScale.x, 0.01f, "a number is a size, not a step");
        }

        [Test]
        public void AGroupIsChangedTogetherAndKeepsTheChange()
        {
            Play("{\"op\":\"scatter\",\"id\":\"pins_1\",\"asset\":\"cube\",\"count\":3,\"physics\":true}");
            Play("{\"op\":\"scatter\",\"id\":\"pins_2\",\"asset\":\"cube\",\"count\":3,\"physics\":true}");
            Modify("pins", "\"mass\":9");
            foreach (Prop p in _world.Props.All) Assert.AreEqual(9f, p.Body.mass, 0.01f);
            Modify("pins_1", "\"count\":5");
            int n = 0;
            foreach (Prop p in _world.Props.All) if (p.GroupId == "pins_1" && p.Body.mass > 8.9f) n++;
            Assert.AreEqual(5, n, "more of them, as heavy");
        }

        [UnityTest]
        public IEnumerator SceneryComesAliveAndCallsOut()
        {
            var said = new List<string>();
            _world.Play.Spoke += (id, text, voice) => said.Add(id + ": " + text);
            Spawn("guard", "knight");
            Modify("guard", "\"name\":\"Ned\",\"says\":[\"Halt!\"]");
            Assert.IsNotNull(Alive("guard"));
            Assert.AreEqual(0, _world.Objects.Get("guard").Items.Count);
            _vehicle.PlaceAt(new Vector3(0f, 0f, 6f), 0f);    // the user walks up
            yield return Seconds(2f);
            CollectionAssert.AreEqual(new[] { "guard: Halt!" }, said);
        }

        [UnityTest]
        public IEnumerator RuleActionsReachPlainScenery()
        {
            Spawn("block", "cube");
            Play("{\"op\":\"when\",\"id\":\"w\",\"event\":\"start\",\"do\":[{\"act\":\"scale\",\"target\":\"block\",\"by\":2},{\"act\":\"modify\",\"target\":\"block\",\"label\":\"Big\"}]}");
            yield return Seconds(0.5f);
            Assert.AreEqual(2f, _world.Objects.Get("block").Items[0].Scale.x, 0.01f);
            Assert.AreEqual("Big", Written(Extra("block", "Look_"), "Label"));
            Group before = _world.Objects.Get("block");
            Play("{\"op\":\"when\",\"id\":\"again\",\"event\":\"start\",\"do\":[{\"act\":\"respawn\",\"target\":\"block\"}]}");
            yield return Seconds(0.5f);
            Assert.AreNotSame(before, _world.Objects.Get("block"), "stood up afresh");
        }

        [Test]
        public void TheRideIsRepainted()
        {
            Play("{\"op\":\"ride\",\"asset\":\"car\"}");
            Play("{\"op\":\"modify\",\"id\":\"ride\",\"tint\":\"#0000FF\"}");
            Assert.AreEqual(Blue, Painted(GameObject.Find("Vehicle_car")));
        }

        [UnityTest]
        public IEnumerator AVehiclesGunRunsDryAndReloads()
        {
            var gun = new AssetDef { Magazine = 2, ReloadSeconds = 1f, Recoil = 1f };
            var magazine = new Magazine();
            Assert.IsTrue(magazine.Take(gun, Vector3.zero));
            Assert.Less(magazine.Rock(gun).x, 0f, "kicks");
            Assert.IsTrue(magazine.Take(gun, Vector3.zero));
            Assert.IsFalse(magazine.Take(gun, Vector3.zero), "reloading");
            yield return Seconds(1.2f);
            Assert.IsTrue(magazine.Take(gun, Vector3.zero));
        }
    }
}
