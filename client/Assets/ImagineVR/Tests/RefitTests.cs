using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// A thing made again under the same name (the modeller's version of a rough one) is what already
    /// stands in the world from then on, wherever it is and whatever it is doing: seen, solid and one
    /// thing as before, with nothing of what it was left behind (#40).
    /// </summary>
    public sealed class RefitTests
    {
        const float Frame = 1f / 72f;

        // two that nobody could take for one another: a low red block, and a tall blue frame on wheels with a mast that turns
        const string Rough = "\"parts\":[{\"shape\":\"cube\",\"position\":[0,0.5,0],\"scale\":[1,1,2],\"color\":\"#C02020\"}]";
        const string Fine = "\"parts\":[{\"shape\":\"cube\",\"position\":[-0.9,0.9,0],\"scale\":[0.3,1.8,3],\"color\":\"#2040C0\"},{\"shape\":\"cube\",\"position\":[0.9,0.9,0],\"scale\":[0.3,1.8,3],\"color\":\"#2040C0\"}," +
            "{\"shape\":\"cube\",\"position\":[0,2.2,0],\"scale\":[2.1,0.8,3],\"color\":\"#2040C0\"}," +
            "{\"shape\":\"cube\",\"position\":[0,2.9,0],\"scale\":[1.6,0.1,0.1],\"color\":\"#F0F0F0\",\"pivot\":[0,2.9,0],\"anim\":{\"spin\":[0,60,0]}}," +
            "{\"shape\":\"cylinder\",\"role\":\"wheel\",\"position\":[1.1,0.3,1.2],\"rotation\":[0,0,90],\"scale\":[0.6,0.2,0.6],\"mirror\":\"x\"}]";

        GameObject _root, _head, _rigObject;
        World _world;
        Rig _rig;
        Vehicle _vehicle;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;     // no grip is really squeezed: they would let go at once
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            _vehicle.Init(_rig, _world, null);
            _world.Vehicle = _vehicle;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_rigObject);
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

        IEnumerator Ground()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(0.5f);
        }

        AssetDef Make(string parts, string kind = "thing", string more = "")
        {
            Play("{\"op\":\"make\",\"name\":\"contraption\",\"kind\":\"" + kind + "\"," + parts + more + "}");
            return Library.Asset("contraption");
        }

        /// <summary>Everything drawn under a thing, as one box.</summary>
        static Bounds Drawn(IEnumerable<Renderer> all)
        {
            List<Renderer> seen = all.Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy && r.GetComponent<TextMesh>() == null).ToList();
            Assert.IsNotEmpty(seen, "something is drawn");
            Bounds b = seen[0].bounds;
            foreach (Renderer r in seen) b.Encapsulate(r.bounds);
            return b;
        }

        static void Near(Vector3 wanted, Vector3 got, float slack, string what) =>
            Assert.Less((wanted - got).magnitude, slack, what + ": " + got.ToString("F3") + " where " + wanted.ToString("F3") + " was wanted");

        GameObject[] Extras(string id, string name) => _world.Objects.Get(id).Extras.Where(e => e != null && e.name == name).ToArray();

        /// <summary>The box round all the solid pieces of a body.</summary>
        static Bounds Solid(GameObject body)
        {
            Physics.SyncTransforms();
            Collider[] all = body.GetComponents<Collider>().Where(c => c.enabled).ToArray();
            Bounds b = all[0].bounds;
            foreach (Collider c in all) b.Encapsulate(c.bounds);
            return b;
        }

        // ------------------------------------------------------------------ scenery

        [UnityTest]
        public IEnumerator WhatStandsThereIsTheNewOneAndStillItself()
        {
            yield return Ground();
            AssetDef rough = Make(Rough);
            Play("{\"op\":\"spawn\",\"id\":\"it\",\"asset\":\"contraption\",\"at\":[-6,0,8],\"scale\":1.5,\"rot_y\":30,\"repeat\":2,\"step\":[8,0,0],\"solid\":true,\"health\":5,\"light\":\"#FFC060\"}");
            yield return Seconds(1.5f);
            Group g = _world.Objects.Get("it");
            GameObject[] bodies = Extras("it", "Solid");
            Assert.AreEqual(2, bodies.Length, "precondition");
            bodies[0].GetComponent<Health>().Hp = 2f;
            int before = g.Triangles;
            Vector3[] stood = g.Items.Select(p => p.Position).ToArray();

            for (int time = 0; time < 3; time++)
            {
                bool detailed = time != 1;      // and back, and again
                AssetDef now = Make(detailed ? Fine : Rough);
                Assert.AreNotSame(rough, now);
                yield return Seconds(0.2f);
                string when = "made " + (time + 2) + " times";
                Assert.AreSame(g, _world.Objects.Get("it"), when);
                Assert.IsFalse(g.Removing);
                Assert.AreEqual(1f, g.Appear, 0.001f, when + ": it does not grow out of nothing again");
                Assert.AreEqual(stood, g.Items.Select(p => p.Position).ToArray(), when);
                Assert.IsTrue(g.Items.All(p => p.Mesh == now.SceneryMesh), when + ": what is drawn");
                if (detailed) Assert.Greater(g.Triangles, before, when);
                else Assert.AreEqual(before, g.Triangles, when);

                // exactly as one put there now, but for being where and what it was
                GameObject[] after = Extras("it", "Solid");
                Assert.AreEqual(bodies, after, when + ": the same bodies, and no others");
                Assert.AreEqual(2f, after[0].GetComponent<Health>().Hp, when + ": what it had lost");
                Assert.AreEqual(5f, after[1].GetComponent<Health>().Hp, when);
                Play("{\"op\":\"spawn\",\"id\":\"new\",\"asset\":\"contraption\",\"at\":[-6,0,30],\"scale\":1.5,\"rot_y\":30,\"repeat\":2,\"step\":[8,0,0],\"solid\":true,\"light\":\"#FFC060\"}");
                yield return Seconds(1.2f);
                GameObject[] fresh = Extras("new", "Solid");
                for (int i = 0; i < 2; i++)
                {
                    Quaternion turn = Quaternion.Inverse(fresh[i].transform.rotation) * after[i].transform.rotation;
                    Assert.AreEqual(fresh[i].GetComponents<BoxCollider>().Length, after[i].GetComponents<BoxCollider>().Length, when + ": boxes");
                    foreach (BoxCollider box in fresh[i].GetComponents<BoxCollider>())
                        Assert.IsTrue(after[i].GetComponents<BoxCollider>().Any(b => b.enabled && (b.center - box.center).sqrMagnitude < 1e-6f && (b.size - box.size).sqrMagnitude < 1e-6f), when + ": a box at " + box.center);
                    Assert.AreEqual(fresh[i].GetComponent<Footing>().Boxes, after[i].GetComponent<Footing>().Boxes, when);
                    Assert.AreSame(now, after[i].GetComponent<MadeOf>().Def, when + ": what it sounds like");
                }
                GameObject[] turning = Extras("it", "Turning_it"), lights = Extras("it", "Look_it");
                Assert.AreEqual(detailed ? 2 : 0, turning.Length, when + ": the mast turns, once each");
                Assert.AreEqual(2, lights.Length, when);
                Assert.AreEqual(Extras("new", "Look_new")[0].GetComponent<LightSource>().Offset.y, lights[0].GetComponent<LightSource>().Offset.y, 0.001f, when + ": its light");
                Assert.AreEqual(2, Hittable.All.Count(h => h != null && h.Group == "it"), when);
                Assert.AreEqual(2, (int)_world.Play.World("count", new List<string> { "it" }), when + ": counted");
                Play("{\"op\":\"remove\",\"id\":\"new\"}");
                yield return Seconds(1f);
            }
            // it is one thing to a rule and a `remove` as well
            Play("{\"op\":\"remove\",\"id\":\"it\"}");
            yield return Seconds(1.2f);
            Assert.IsEmpty(Object.FindObjectsByType<Footing>(FindObjectsSortMode.None), "nothing of it is left");
        }

        // ------------------------------------------------------------------ loose and held

        [UnityTest]
        public IEnumerator WhatIsLooseOrInTheHandIsTheNewOneAndStillThere()
        {
            yield return Ground();
            Make(Rough);
            Play("{\"op\":\"spawn\",\"id\":\"loose\",\"asset\":\"contraption\",\"at\":[3,0,6],\"scale\":0.5,\"physics\":true,\"tint\":\"#80FF80\"}");
            Play("{\"op\":\"spawn\",\"id\":\"tied\",\"asset\":\"contraption\",\"at\":[-3,2,6],\"scale\":0.3,\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"rope\",\"kind\":\"rope\",\"a\":\"tied\",\"to\":[-3,4,6]}");
            Play("{\"op\":\"spawn\",\"id\":\"held\",\"asset\":\"contraption\",\"at\":[0.5,0,1],\"scale\":0.12,\"physics\":true,\"health\":4}");
            yield return Seconds(2f);
            Prop loose = Only("loose"), tied = Only("tied"), held = Only("held");
            held.GetComponent<Health>().Hp = 1f;
            typeof(Grabber).GetMethod("Grab", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_rig.RightGrabber, new object[] { held, "test" });
            yield return null;
            Joint rope = tied.GetComponent<Joint>();
            Assert.IsNotNull(rope, "precondition");
            Assert.IsTrue(held.Held, "precondition");
            Vector3 lay = loose.transform.position, hand = held.transform.position;
            Quaternion turned = loose.transform.rotation;
            float light = loose.Body.mass;

            AssetDef now = Make(Fine);
            Assert.IsTrue(held.Held, "still in the hand");
            Assert.AreSame(held, _rig.RightGrabber.Held);
            Near(hand, held.transform.position, 0.02f, "where the hand has it");
            yield return Seconds(1.5f);
            foreach (Prop p in new[] { loose, tied, held })
            {
                Assert.IsTrue(p != null && _world.Props.All.Contains(p), "the same thing");
                Assert.AreSame(now, p.Def, p.GroupId);
                MeshFilter[] drawn = p.GetComponentsInChildren<MeshFilter>();
                Assert.AreEqual(1, drawn.Length, p.GroupId + " is drawn once");
                Assert.AreSame(now.Mesh, drawn[0].sharedMesh, p.GroupId);
                BoxCollider box = p.GetComponents<Collider>().Single() as BoxCollider;
                Assert.IsNotNull(box);
                Near(now.Bounds.size, box.size, 0.001f, p.GroupId + "'s body");
                Near(now.Bounds.center, box.center, 0.001f, p.GroupId + "'s body");
                Assert.AreSame(box, p.Shape);
                Assert.AreEqual(now.Bounds.max.y * p.transform.localScale.y, p.Length, 0.11f, p.GroupId);
            }
            Assert.AreEqual(CollisionDetectionMode.Discrete, held.Body.collisionDetectionMode, "no longer a small thing");
            Assert.AreEqual(1f, held.GetComponent<Health>().Hp, "what it had lost");
            Assert.AreSame(rope, tied.GetComponent<Joint>(), "still tied");
            Assert.IsTrue(rope != null);
            Near(new Vector3(lay.x, 0f, lay.z), new Vector3(loose.transform.position.x, 0f, loose.transform.position.z), 0.1f, "it lies where it lay");
            Assert.Less(Quaternion.Angle(turned, loose.transform.rotation), 3f, "as it lay");
            Physics.SyncTransforms();
            Assert.AreEqual(_world.SurfaceHeight(lay.x, lay.z), loose.Shape.bounds.min.y, 0.05f, "on the ground, not in it");
            Assert.Greater(loose.Body.mass, light * 1.5f, "and weighs what the new one does");
            Assert.AreEqual(new Color(0.502f, 1f, 0.502f).g, loose.Tint.g, 0.01f);
            Play("{\"op\":\"spawn\",\"id\":\"new\",\"asset\":\"contraption\",\"at\":[8,0,6],\"scale\":0.5,\"physics\":true}");
            Assert.AreEqual(Only("new").Body.mass, loose.Body.mass, 0.01f);
        }

        Prop Only(string id) => _world.Props.All.Single(p => p != null && p.GroupId == id);

        /// <summary>A door hung in a made frame swings through the frame however often the frame is made.</summary>
        [UnityTest]
        public IEnumerator WhatHangsInAMadeFrameIsNotPushedOutOfTheNewOne()
        {
            yield return Ground();
            Make(Rough);
            Play("{\"op\":\"spawn\",\"id\":\"frame\",\"asset\":\"contraption\",\"at\":[0,0,6],\"solid\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"leaf\",\"asset\":\"cube\",\"at\":[0,0.3,6],\"scale\":[1.2,1,0.1],\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"hinge\",\"kind\":\"hinge\",\"a\":\"leaf\",\"to\":\"frame\",\"axis\":[0,1,0]}");
            yield return Seconds(1f);
            Prop leaf = Only("leaf");
            Assert.IsNotNull(leaf.GetComponent<Joint>(), "precondition");
            Make(Fine);
            yield return Seconds(0.1f);
            BoxCollider[] boxes = Extras("frame", "Solid").Single().GetComponents<BoxCollider>();
            Assert.Greater(boxes.Length, 1, "precondition: a frame can be gone through");
            foreach (BoxCollider box in boxes) Assert.IsTrue(Physics.GetIgnoreCollision(leaf.Shape, box), "it passes through the box at " + box.center);
        }

        // ------------------------------------------------------------------ alive, and travelling

        [UnityTest]
        public IEnumerator WhatIsAliveOrTravellingIsTheNewOneAndGoesOn()
        {
            yield return Ground();
            Make(Rough, "animal");
            Play("{\"op\":\"spawn\",\"id\":\"beast\",\"asset\":\"contraption\",\"at\":[4,0,9],\"behavior\":\"guard\",\"health\":6,\"team\":\"red\",\"name\":\"Bo\"}");
            Play("{\"op\":\"spawn\",\"id\":\"cart\",\"asset\":\"contraption\",\"path\":[[-20,0,15],[20,0,15],[20,0,30],[-20,0,30]],\"speed\":3,\"health\":6,\"tint\":\"#80FF80\"}");
            yield return Seconds(2f);
            Creature beast = Creature.All.Single(c => c.GroupId == "beast");
            Mover cart = _world.Objects.Get("cart").Extras.Single(e => e != null && e.GetComponent<Mover>() != null).GetComponent<Mover>();
            beast.GetComponent<Health>().Hp = 2f;
            cart.GetComponent<Health>().Hp = 3f;
            Vector3 stood = beast.transform.position, went = cart.transform.position;
            float yaw = beast.transform.eulerAngles.y;

            AssetDef now = Make(Fine, "animal");
            Near(stood, beast.transform.position, 0.01f, "where it stood");
            Near(went, cart.transform.position, 0.01f, "where it had got to");
            yield return Seconds(0.5f);
            Assert.AreSame(beast, Creature.All.Single(c => c.GroupId == "beast"), "the same one");
            Assert.IsTrue(beast.Up, "on its feet");
            Assert.AreSame(now, beast.Def);
            Assert.IsTrue(beast.Talks);
            Assert.AreEqual("red", beast.Side);
            Assert.AreEqual(2f, beast.GetComponent<Health>().Hp, "what it had lost");
            Near(stood, beast.transform.position, 0.2f, "where it stood");
            Assert.Less(Mathf.Abs(Mathf.DeltaAngle(yaw, beast.transform.eulerAngles.y)), 30f, "as it faced");
            Assert.AreSame(now.Mesh, beast.GetComponentsInChildren<MeshFilter>().Single().sharedMesh);
            Assert.AreEqual(now.Bounds.max.y, beast.Height, 0.01f);
            Assert.AreEqual(beast.Height, beast.GetComponent<CapsuleCollider>().height, 0.01f, "its body is as tall as it is");

            Assert.IsTrue(cart != null);
            Assert.Greater(cart.transform.position.x, went.x + 0.8f, "it goes on along its way");
            Assert.AreEqual(3f, cart.GetComponent<Health>().Hp, "what it had lost");
            Assert.AreEqual(3f, cart.Speed);
            Is(cart.gameObject, now, "the cart");
            BoxCollider box = cart.GetComponents<BoxCollider>().Single();
            Near(now.Bounds.size, box.size, 0.001f, "the cart's body");
            var block = new MaterialPropertyBlock();
            foreach (MeshRenderer r in cart.GetComponentsInChildren<MeshRenderer>()) { r.GetPropertyBlock(block); Assert.AreEqual(0.5f, block.GetColor("_Tint").r, 0.02f, r.name + " has its colour"); }

            // and back to something with nothing on it that moves
            now = Make(Rough, "animal");
            yield return Seconds(0.2f);
            Is(cart.gameObject, now, "the cart");
            Assert.AreEqual(now.Bounds.max.y, beast.Height, 0.01f);
            Assert.AreEqual(1, _world.Objects.Get("cart").Extras.Count(e => e != null && e.GetComponent<Mover>() != null));
        }

        /// <summary>A gun is part of the shape, and what it is for is not: something told to shoot does so with whatever gun it now has, or none.</summary>
        [UnityTest]
        public IEnumerator WhatWasToldToShootUsesTheGunItNowHas()
        {
            yield return Ground();
            const string dome = ",{\"shape\":\"cube\",\"role\":\"turret\",\"turret\":\"main\",\"position\":[0,1.5,0],\"scale\":[1.4,0.6,1.4]}";
            string armed = Rough.TrimEnd(']') + dome + ",{\"shape\":\"cube\",\"role\":\"gun\",\"turret\":\"main\",\"position\":[0,1.5,1.5],\"scale\":[0.2,0.2,3]}]";
            string backwards = Rough.TrimEnd(']') + dome + ",{\"shape\":\"cube\",\"role\":\"gun\",\"turret\":\"main\",\"position\":[0,1.6,-2],\"scale\":[0.3,0.3,4]}]";
            Make(Rough, "vehicle", ",\"climb\":true");
            Play("{\"op\":\"spawn\",\"id\":\"foe\",\"asset\":\"contraption\",\"path\":[[25,0,-10],[25,0,60]],\"speed\":0.5,\"behavior\":\"shoot\",\"sight\":100,\"health\":50}");
            yield return Seconds(0.5f);
            GameObject foe = _world.Objects.Get("foe").Extras.Single(e => e != null && e.GetComponent<Mover>() != null);
            Assert.IsNull(foe.GetComponent<Gunner>(), "precondition: nothing to shoot with");

            AssetDef now = Make(armed, "vehicle", ",\"climb\":true");
            Assert.IsNotNull(foe.GetComponent<Gunner>(), "it has a gun now, and was told to shoot");
            Assert.Less(foe.GetComponent<Climbable>().Distance(foe.transform.TransformPoint(now.Bounds.max)), 0.05f, "climbed as far as it now reaches");
            yield return Seconds(5f);
            TurretRig gun = foe.GetComponent<Articulated>().Turrets[0];
            float heading = gun.Heading;
            Assert.Greater(Mathf.Abs(Mathf.DeltaAngle(0f, heading)), 30f, "precondition: turned on the user");

            now = Make(backwards, "vehicle", ",\"climb\":true");
            yield return null;
            Is(foe, now, "the foe");
            Assert.AreEqual(1, foe.GetComponents<Gunner>().Length);
            gun = foe.GetComponent<Articulated>().Turrets.Single();
            Assert.AreEqual(0f, Mathf.DeltaAngle(heading, gun.Heading), 5f, "on the user still, whichever way its gun is drawn");
            Assert.AreEqual(1, foe.GetComponentsInChildren<Transform>().Count(t => t.name == "Turret"));
            yield return Seconds(3f);
            Assert.AreEqual(50f, foe.GetComponent<Health>().Hp, "its own shots do not hit it");

            now = Make(Rough, "vehicle", ",\"climb\":true");
            yield return Seconds(1f);
            Is(foe, now, "the foe");
            Assert.IsNull(foe.GetComponent<Gunner>(), "nothing to shoot with again");
        }

        /// <summary>A thing drawn by itself, with its moving pieces, is drawn as that asset is and nothing else is on it.</summary>
        static void Is(GameObject host, AssetDef def, string what)
        {
            var wanted = new List<Mesh> { def.Parts.Count > 0 ? def.BodyMesh : def.Mesh };
            foreach (PartDef part in def.Parts) wanted.Add(part.Mesh);
            Mesh[] drawn = host.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name != "GrabBar").Select(f => f.sharedMesh).ToArray();
            CollectionAssert.AreEquivalent(wanted, drawn, what + " is drawn once, as it is now");
            Articulated[] moving = host.GetComponents<Articulated>();
            Assert.AreEqual(def.Parts.Count > 0 ? 1 : 0, moving.Length, what);
            if (moving.Length > 0) Assert.AreSame(def, moving[0].Def, what);
        }

        // ------------------------------------------------------------------ ridden

        [UnityTest]
        public IEnumerator WhatIsBeingDrivenIsTheNewOneUnderItsDriver()
        {
            yield return Ground();
            const string gun = ",\"drive\":\"car\",\"seat\":[0,1.9,-0.3],\"fires\":{\"sound\":\"boom\",\"every\":0.2,\"ammo\":3,\"reload\":5}";
            Make(Rough, "vehicle", gun);
            Play("{\"op\":\"ride\",\"asset\":\"contraption\",\"tint\":\"#80FF80\"}");
            _vehicle.Autopilot = Vector2.up;
            yield return Seconds(2.5f);
            Assert.IsTrue(_vehicle.Riding, "precondition");
            float speed = _vehicle.Speed;
            Assert.Greater(speed, 3f, "precondition");
            Transform body = _vehicle.Body;
            DriveModel model = _vehicle.Model;
            FieldInfo hold = typeof(Vehicle).GetField("_magazine", BindingFlags.Instance | BindingFlags.NonPublic);
            object magazine = hold.GetValue(_vehicle);
            Vector3 eyes = _rig.Head.position;
            int mounted = 0;
            _vehicle.Mounted += _ => mounted++;

            AssetDef now = Make(Fine, "vehicle", gun);
            Assert.IsTrue(_vehicle.Riding, "still in it");
            Near(eyes, _rig.Head.position, 1.2f, "no further off than the new seat is");
            yield return null;
            Assert.AreSame(now, _vehicle.Def);
            Assert.IsTrue(body != null && body == _vehicle.Body, "the same ride");
            Assert.AreSame(model, _vehicle.Model, "driving as it was");
            Assert.AreSame(magazine, hold.GetValue(_vehicle), "with the shots it had left");
            Assert.AreEqual(speed, _vehicle.Speed, 1.5f, "as fast as it was going");
            Assert.AreEqual(0, mounted, "nobody got in");
            Is(body.gameObject, now, "the ride");
            Assert.LessOrEqual(_vehicle.transform.Cast<Transform>().Count(t => t.name.StartsWith("Vehicle_")), 1, "one body round the driver");
            Assert.LessOrEqual(body.Cast<Transform>().Count(t => t.name == "GrabBar"), 1);
            var block = new MaterialPropertyBlock();
            body.GetComponent<MeshRenderer>().GetPropertyBlock(block);
            Assert.AreEqual(0.5f, block.GetColor("_Tint").r, 0.02f, "in its colour");
            _vehicle.Autopilot = Vector2.zero;
            yield return Seconds(4f);
            Vector3 rest = _vehicle.BodyRest;
            Assert.AreEqual(_world.SurfaceHeight(body.position.x, body.position.z), body.position.y, 0.12f, "its wheels are on the ground");
            float sat = _rig.Head.position.y;

            // as if they had got into it new, and what they leave standing is the new one too
            Play("{\"op\":\"ride\",\"asset\":\"none\"}");
            yield return null;
            Group parked = _world.Objects.Get("parked_contraption");
            Assert.IsNotNull(parked);
            now = Make(Rough, "vehicle", gun);
            Assert.IsTrue(parked.Items.All(p => p.Mesh == now.SceneryMesh), "parked, it is made again as well");
            now = Make(Fine, "vehicle", gun);
            Assert.IsTrue(parked.Items.All(p => p.Mesh == now.SceneryMesh));
            Play("{\"op\":\"ride\",\"asset\":\"contraption\"}");
            yield return Seconds(2f);
            Near(_vehicle.BodyRest, rest, 0.06f, "where the driver sits in it");
            Assert.AreEqual(sat, _rig.Head.position.y, 0.06f, "how high they sit");
        }

        // ------------------------------------------------------------------ what the server really sends

        [UnityTest]
        public IEnumerator WhatTheServerSendsTwiceIsOnceInTheWorld()
        {
            yield return Ground();
            string[] lines = File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR/Tests/Refined.txt"));
            for (int i = 0; i + 1 < lines.Length; i += 2)
            {
                Play(lines[i]);
                Statement.TryParse(lines[i], out Statement make);
                string name = make.Str("name");
                Play("{\"op\":\"spawn\",\"id\":\"still\",\"asset\":\"" + name + "\",\"at\":[-5,0,9],\"solid\":true}");
                Play("{\"op\":\"give\",\"id\":\"given\",\"asset\":\"" + name + "\"}");
                yield return Seconds(1f);
                Prop given = Only("given");
                Play(lines[i + 1]);
                yield return null;
                AssetDef now = Library.Asset(name);
                Assert.IsTrue(_world.Objects.Get("still").Items.All(p => p.Mesh == now.SceneryMesh), name);
                Assert.AreSame(given, Only("given"), name);
                Assert.AreSame(now.Mesh, given.Visual.GetComponent<MeshFilter>().sharedMesh, name);
                Assert.IsTrue(given.Floating, name + " still waits to be taken");
                Bounds solid = Solid(Extras("still", "Solid").Single());
                Near(now.Bounds.size, new Vector3(solid.size.x, solid.size.y, solid.size.z), now.Bounds.size.magnitude * 0.45f, name);
                Play("{\"op\":\"remove\",\"id\":\"still\"}");
                Play("{\"op\":\"remove\",\"id\":\"given\"}");
                yield return Seconds(0.5f);
            }
        }
    }
}
