using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Guns that aim: how the parts of a turret are gathered, and that it turns, tilts and shoots where it is told to.</summary>
    public sealed class TurretTests
    {
        const string Hull = "{\"shape\":\"cube\",\"position\":[0,0.8,0],\"scale\":[3,0.8,6]}";
        const string Dome = "{\"shape\":\"cube\",\"role\":\"turret\",\"turret\":\"main\",\"position\":[0,1.5,-0.5],\"scale\":[2,0.6,2]}";
        const string Gun = "{\"shape\":\"cylinder\",\"role\":\"gun\",\"turret\":\"main\",\"position\":[0,1.5,2],\"rotation\":[90,0,0],\"scale\":[0.2,3,0.2]}";
        const string Brake = "{\"shape\":\"cylinder\",\"role\":\"gun\",\"turret\":\"main\",\"position\":[0,1.5,3.6],\"rotation\":[90,0,0],\"scale\":[0.3,0.4,0.3]}";

        GameObject _root, _head, _rigObject;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            if (_rigObject != null) Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        AssetDef Make(params string[] parts)
        {
            Play("{\"op\":\"make\",\"name\":\"test_gun\",\"kind\":\"vehicle\",\"fires\":{\"sound\":\"boom\",\"speed\":60},\"parts\":[" + string.Join(",", parts) + "]}");
            return Library.FindAsset("test_gun");
        }

        Articulated Stand(AssetDef def)
        {
            var host = new GameObject("Host");
            host.transform.SetParent(_root.transform, false);
            return Articulated.Attach(host, def, Color.white);
        }

        [Test]
        public void ATurretIsTwoPiecesAndKnowsItsMuzzle()
        {
            AssetDef def = Make(Hull, Dome, Gun, Brake);
            Articulated parts = Stand(def);
            Assert.AreEqual(2, def.Parts.Count, "the turret and its barrels, however many parts they are written as");
            Assert.AreEqual(1, parts.Turrets.Length);
            TurretRig gun = parts.Turrets[0];
            Assert.AreEqual(1, gun.MuzzleCount, "a barrel and its muzzle brake are one gun");
            Assert.AreEqual(0f, Vector3.Distance(new Vector3(0f, 1.5f, 3.8f), gun.Muzzle(0)), 0.05f, "shots leave the front end");
            Assert.AreEqual(-0.5f, gun.Def.Pivot.z, 0.02f, "it turns about its own middle");
        }

        [Test]
        public void ItTurnsAtItsOwnPaceAndHoldsItsAim()
        {
            Articulated parts = Stand(Make(Hull, Dome, Gun));
            TurretRig gun = parts.Turrets[0];
            Vector3 target = new Vector3(60f, 1.5f, -0.5f);
            gun.Step(0.1f, true, target, 0f);
            Assert.AreEqual(gun.Def.Rate * 0.1f, gun.Heading, 0.01f, "it does not snap round");
            for (int i = 0; i < 100; i++) gun.Step(0.1f, true, target, 0f);
            Assert.IsTrue(gun.Settled);
            Assert.Greater(Vector3.Dot(gun.Direction, Vector3.right), 0.999f);
            parts.transform.rotation = Quaternion.Euler(0f, 30f, 0f);
            gun.Step(0.0001f, true, target, 0f);
            Assert.Greater(Vector3.Dot(gun.Direction, Vector3.right), 0.99f, "the hull turned under it and it stayed on");
            for (int i = 0; i < 100; i++) gun.Step(0.1f, true, new Vector3(5f, -40f, 0f), 0f);
            Assert.AreEqual(-10f, gun.Elevation, 0.1f, "it cannot point through its own hull");
        }

        [Test]
        public void ItHoldsOverForTheFallOfTheShot()
        {
            Vector3 keep = Physics.gravity;
            Physics.gravity = new Vector3(0f, -9.81f, 0f);
            float angle = TurretRig.Elevate(100f, 5f, 60f);
            float t = 100f / (60f * Mathf.Cos(angle));
            Assert.AreEqual(5f, 60f * Mathf.Sin(angle) * t - 0.5f * 9.81f * t * t, 0.05f);
            Assert.AreEqual(45f, TurretRig.Elevate(5000f, 0f, 60f) * Mathf.Rad2Deg, 0.01f, "out of range: as far as it will go");
            Assert.AreEqual(0f, TurretRig.Elevate(100f, 0f, 0f), 1e-5f);
            Physics.gravity = keep;
        }

        [Test]
        public void MirroredTurretsAreTwoAndATailGunFacesBack()
        {
            string side = "{\"shape\":\"sphere\",\"role\":\"turret\",\"turret\":\"side\",\"position\":[2,1,0],\"scale\":[0.8,0.8,0.8],\"mirror\":\"x\"}";
            string sideGun = "{\"shape\":\"cylinder\",\"role\":\"gun\",\"turret\":\"side\",\"position\":[2,1,0.8],\"rotation\":[90,0,0],\"scale\":[0.1,1,0.1],\"mirror\":\"x\"}";
            Articulated two = Stand(Make(Hull, side, sideGun));
            Assert.AreEqual(2, two.Turrets.Length);
            Assert.AreEqual(2f, Mathf.Abs(two.Turrets[0].Muzzle(0).x), 0.05f);
            Assert.AreEqual(-two.Turrets[0].Muzzle(0).x, two.Turrets[1].Muzzle(0).x, 0.05f);

            string tailGun = "{\"shape\":\"cylinder\",\"role\":\"gun\",\"turret\":\"main\",\"position\":[0,1.5,-3],\"rotation\":[90,0,0],\"scale\":[0.2,3,0.2]}";
            TurretRig tail = Stand(Make(Hull, Dome, tailGun)).Turrets[0];
            Assert.Less(tail.Direction.z, -0.99f);
            Assert.AreEqual(-4.5f, tail.Muzzle(0).z, 0.05f);
        }

        [Test]
        public void WhatHasNoTurretIsAsItWas()
        {
            AssetDef def = Make(Hull, "{\"shape\":\"cylinder\",\"role\":\"gun\",\"position\":[0,1,3],\"scale\":[0.1,1,0.1]}");
            Assert.AreEqual(0, def.Parts.Count);
            Assert.AreEqual(1, def.Marks.FindAll(m => m.Key == "gun").Count);
            Assert.AreEqual(1, Stand(Library.FindAsset("tank")).Turrets.Length, "the library's tank aims");
        }

        [UnityTest]
        public IEnumerator TheRidersTurretFollowsTheirLook()
        {
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            _world.Head = rig.Head;
            Vehicle vehicle = _rigObject.AddComponent<Vehicle>();
            vehicle.Init(rig, _world, null);
            _world.Vehicle = vehicle;
            Play("{\"op\":\"ride\",\"asset\":\"tank\"}");
            rig.DesktopLookAt(90f, 0f);
            for (int i = 0; i < 72 * 6; i++) yield return null;
            TurretRig gun = _rigObject.GetComponentInChildren<Articulated>().Turrets[0];
            Assert.AreEqual(90f, gun.Heading, 4f);
            Assert.IsNotNull(_root.transform.Find("Reticle"));
            vehicle.Dismount();
            yield return null;
            Assert.IsNull(_root.transform.Find("Reticle"), "the ring goes with the ride");
        }

        [UnityTest]
        public IEnumerator AFriendlyTurretAndAWreckLeaveTheUserAlone()
        {
            Play("{\"op\":\"spawn\",\"id\":\"ally\",\"asset\":\"tank\",\"path\":[[30,0,-10],[30,0,40]],\"speed\":1,\"behavior\":\"shoot\",\"sight\":100,\"health\":5,\"team\":\"player\"}");
            Play("{\"op\":\"spawn\",\"id\":\"foe\",\"asset\":\"tank\",\"path\":[[-30,0,-10],[-30,0,40]],\"speed\":1,\"behavior\":\"shoot\",\"sight\":100,\"health\":5}");
            yield return null;
            foreach (Gunner g in _root.GetComponentsInChildren<Gunner>()) if (g.GetComponent<Health>().Team != "player") g.GetComponent<Health>().Dead = true;
            for (int i = 0; i < 72 * 3; i++) yield return null;
            Gunner[] all = _root.GetComponentsInChildren<Gunner>();
            Assert.AreEqual(2, all.Length);
            foreach (Gunner g in all) Assert.IsFalse(g.GetComponent<Articulated>().Aiming, g.name);
        }

        [UnityTest]
        public IEnumerator SomethingThatShootsTurnsItsTurretOnTheUser()
        {
            Play("{\"op\":\"spawn\",\"id\":\"foe\",\"asset\":\"tank\",\"path\":[[30,0,-10],[30,0,40]],\"speed\":1,\"behavior\":\"shoot\",\"sight\":100,\"health\":5}");
            for (int i = 0; i < 72 * 8; i++) yield return null;
            Gunner foe = _root.GetComponentInChildren<Gunner>();
            Assert.IsNotNull(foe);
            TurretRig gun = foe.GetComponent<Articulated>().Turrets[0];
            Vector3 to = _head.transform.position - gun.Pitch.position;
            Assert.Greater(Vector3.Dot(gun.Direction, to.normalized), 0.99f);
            Assert.AreEqual(5f, foe.GetComponent<Health>().Hp, "its own shots do not hit it");
        }
    }
}
