using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The lights the shaders know: told once for each image, of what is so as it is drawn.</summary>
    public sealed class LightsTests
    {
        GameObject _root, _head, _rigObject, _eye;
        World _world;
        Vehicle _vehicle;
        Camera _camera;
        RenderTexture _image;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            rig.Cam.enabled = false;        // an image is drawn when the test says so, and only then
            _world.Head = rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            _vehicle.Init(rig, _world, null);
            _world.Vehicle = _vehicle;
            _eye = new GameObject("Eye");
            _camera = _eye.AddComponent<Camera>();
            _camera.enabled = false;
            _image = new RenderTexture(64, 64, 24);
            _camera.targetTexture = _image;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_eye);
            Object.DestroyImmediate(_rigObject);
            if (_root != null) Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            _image.Release();
            Object.DestroyImmediate(_image);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        Prop Give(string asset)
        {
            Play("{\"op\":\"give\",\"asset\":\"" + asset + "\"}");
            return _world.Props.All.Last(p => p != null && p.Def.Id == asset);
        }

        static void Press(Prop p) => p.GetComponent<HeldItemRuntime>().Use(true, true, Vector3.zero, Vector3.forward);

        /// <summary>Draws an image, and says how often the shaders were told of the lights for it.</summary>
        int Draw() { int before = Lights.Writes; _camera.Render(); return Lights.Writes - before; }

        static Vector4[] Told(string what) => Shader.GetGlobalVectorArray("_ImHeldLight" + what);

        /// <summary>The places that are lit, as the shaders have them.</summary>
        static List<int> Lit() { Vector4[] c = Told("Colors"); return Enumerable.Range(0, c.Length).Where(i => c[i] != Vector4.zero).ToList(); }

        static void IsAt(Vector3 at, float range, int place, string what)
        {
            Vector4 told = Told("Positions")[place];
            Assert.Less(((Vector3)told - at).magnitude, 1e-3f, what + ": told " + told + ", is at " + at);
            Assert.AreEqual(range, told.w, 1e-3f, what);
        }

        static Vector3 Tip(Prop p) => p.Visual.position + p.Visual.up * p.Length;

        [UnityTest]
        public IEnumerator HoweverManyAreHeldAnImageIsToldOfThemOnce()
        {
            Play("{\"op\":\"sky\",\"preset\":\"night_stars\",\"t\":0.1}");
            Play("{\"op\":\"spawn\",\"id\":\"campfire\",\"asset\":\"campfire\",\"light\":{\"range\":9},\"at\":[1,0,5]}");
            Play("{\"op\":\"ride\",\"asset\":\"car\"}");
            for (int i = 0; i < 90; i++) yield return null;
            Draw();
            Assert.IsTrue(_vehicle.Lamps(out _, out _), "precondition");
            var held = new List<Prop>();
            foreach (int count in new[] { 0, 1, 4 })
            {
                while (held.Count < count) { Prop p = Give(held.Count % 2 == 0 ? "tactical_flashlight" : "lantern"); Press(p); held.Add(p); }
                yield return null;
                int most = 0, idle = Lights.Writes;
                for (int f = 0; f < 12; f++)
                {
                    yield return null;
                    _rigObject.transform.position += new Vector3(0.05f, 0f, 0.1f);
                    // the hands move again after everything has had its turn, just before the image is drawn
                    for (int i = 0; i < held.Count; i++) held[i].transform.SetPositionAndRotation(new Vector3(i, 1f + 0.01f * f, 0.5f), Quaternion.Euler(10f * f, 30f * i, 0f));
                    Assert.AreEqual(idle, Lights.Writes, "nobody is told of anything between images");
                    most = Mathf.Max(most, Draw());
                    idle = Lights.Writes;

                    Assert.AreEqual(12, Told("Positions").Length);
                    for (int i = 0; i < held.Count; i++)
                    {
                        IsAt(Tip(held[i]), i % 2 == 0 ? 10f : 5f, i, "held " + i + ", image " + f);
                        Vector4 way = Told("Directions")[i];
                        Assert.Less(((Vector3)way - held[i].Visual.up).magnitude, 1e-3f);
                        Assert.AreEqual(i % 2 == 0 ? 0.8f : -1f, way.w, 1e-3f);
                    }
                    Assert.IsTrue(_vehicle.Lamps(out Vector3 lamp, out Vector3 ahead));
                    IsAt(lamp, 28f, 4, "the headlights come before what is lit in the world");
                    Assert.Less(((Vector3)Told("Directions")[4] - ahead).magnitude, 1e-3f);
                    LightSource fire = LightSource.All.Single();
                    IsAt(fire.transform.position + fire.transform.rotation * fire.Offset, 9f, 5, "the fire");
                    CollectionAssert.AreEqual(Enumerable.Range(0, count).Concat(new[] { 4, 5 }), Lit());
                }
                Assert.AreEqual(1, most, count + " held");
                Assert.AreEqual(0, Draw(), "a second image of the very same moment has nothing new to be told");
                Debug.Log("Runtime: the lights with " + count + " held: " + RuntimeCostTests.Cost(() => { held.ForEach(p => p.transform.position += Vector3.right * 1e-3f); Lights.Publish(); }, 2000));
            }
            Vector4[] a = Told("Positions"), b = Told("Directions"), c = Told("Colors");
            Debug.Log("Runtime: telling the shaders once: " + RuntimeCostTests.Cost(() =>
            {
                Shader.SetGlobalVectorArray("_ImHeldLightPositions", a);
                Shader.SetGlobalVectorArray("_ImHeldLightDirections", b);
                Shader.SetGlobalVectorArray("_ImHeldLightColors", c);
            }, 2000));
            LightSource flame = LightSource.All.Single();
            Assert.IsTrue(flame.Flickers, "precondition");
            var seen = new HashSet<float>();
            for (int f = 0; f < 20; f++) { yield return null; Draw(); seen.Add(Told("Colors")[5].w); }
            Assert.Greater(seen.Count, 10, "a fire goes on flickering");
        }

        [Test]
        public void AFireNeverStandsStill()
        {
            for (int i = 0; i < 8; i++)
            {
                float last = -1f, low = 2f, high = 0f;
                int same = 0, longest = 0;
                for (int f = 0; f < 72 * 60; f++)       // longer than it takes the noise to come round again
                {
                    float now = Lights.Flicker(f / 72f, i);
                    same = now == last ? same + 1 : 0;
                    longest = Mathf.Max(longest, same);
                    low = Mathf.Min(low, now); high = Mathf.Max(high, now);
                    last = now;
                }
                Assert.Less(longest, 3, "fire " + i + " stood still for " + longest + " images");
                Assert.Greater(high - low, 0.08f, "fire " + i);
                Assert.That(low > 0.8f && high < 1.05f, "fire " + i + " is from " + low + " to " + high);
            }
        }

        [UnityTest]
        public IEnumerator WhatIsPutOutOrTakenAwayIsDarkInTheNextImage()
        {
            var held = new List<Prop>();
            for (int i = 0; i < 4; i++) { held.Add(Give("tactical_flashlight")); Press(held[i]); }
            yield return null;
            Draw();
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, Lit());
            yield return new WaitForSeconds(0.5f);      // a switch wants a moment between presses

            Press(held[1]);
            Assert.IsFalse(held[1].GetComponent<HeldItemRuntime>().LightOn, "precondition");
            Draw();
            CollectionAssert.AreEqual(new[] { 0, 2, 3 }, Lit(), "at once, and the others keep their places");
            Assert.AreEqual(Vector4.zero, Told("Positions")[1]);

            _world.Props.Destroy(held[2]);
            yield return null;
            Draw();
            CollectionAssert.AreEqual(new[] { 0, 3 }, Lit());

            Prop another = Give("lantern");
            Press(another);
            yield return null;
            Draw();
            CollectionAssert.AreEqual(new[] { 0, 1, 3 }, Lit(), "the first free place is taken again");
            IsAt(Tip(another), 5f, 1, "by the new one");

            Play("{\"op\":\"spawn\",\"id\":\"lamp\",\"asset\":\"street_lamp\",\"light\":\"#ffffff\",\"at\":[0,0,4]}");
            for (int i = 0; i < 60; i++) yield return null;
            Draw();
            CollectionAssert.AreEqual(new[] { 0, 1, 3, 4 }, Lit());
            LightSource.All.Single().enabled = false;
            Draw();
            CollectionAssert.AreEqual(new[] { 0, 1, 3 }, Lit(), "not half a second later");
        }

        [UnityTest]
        public IEnumerator AClearedWorldIsDarkAndSoIsTheOneAfterIt()
        {
            Play("{\"op\":\"spawn\",\"id\":\"campfire\",\"asset\":\"campfire\",\"light\":true,\"at\":[0,0,4]}");
            Press(Give("lantern"));
            for (int i = 0; i < 60; i++) yield return null;
            Draw();
            CollectionAssert.AreEqual(new[] { 0, 4 }, Lit());
            _world.ResetEverything(0.2f);
            for (int i = 0; i < 60; i++) yield return null;
            Draw();
            CollectionAssert.IsEmpty(Lit());

            Play("{\"op\":\"spawn\",\"id\":\"campfire\",\"asset\":\"campfire\",\"light\":true,\"at\":[0,0,4]}");
            Press(Give("lantern"));
            for (int i = 0; i < 60; i++) yield return null;
            Draw();
            Assert.AreEqual(2, Lit().Count, "precondition");
            Object.DestroyImmediate(_root);
            CollectionAssert.IsEmpty(Lit(), "it goes with its lights, though nothing more is drawn of it");

            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            yield return null;
            Draw();
            CollectionAssert.IsEmpty(Lit());
            Press(Give("lantern"));
            yield return null;
            Assert.AreEqual(1, Draw());
            CollectionAssert.AreEqual(new[] { 0 }, Lit(), "and the next one has its own");
        }
    }
}
