using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>`finish` and `pattern`: packed into a mesh, carried through combining, and drawn by LitPlus.</summary>
    public sealed class FinishTests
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

        static IEnumerator Settle() { for (int i = 0; i < 12; i++) yield return null; }

        static List<float> Looks(Mesh mesh)
        {
            var uv = new List<Vector2>();
            mesh.GetUVs(1, uv);
            return uv.Select(v => v.y).ToList();
        }

        [Test]
        public void WhatIsPackedIsWhatIsUnpacked()
        {
            foreach (string finish in Finishes.Names)
                foreach (string pattern in Finishes.Patterns.Skip(1))
                    foreach (float scale in new[] { 0.02f, 0.3f, 20f })
                        foreach (Color? ink in new Color?[] { null, Color.black, Color.white, new Color(1f, 0f, 3f / 7f) })
                        {
                            float packed = Finishes.Pack(finish, pattern, ink, scale);
                            Assert.Less(packed, 8388608f, "a half can still be added to it exactly");
                            Assert.AreEqual(packed, Mathf.Floor(packed));
                            Finishes.Unpack(packed, out string f, out string p, out Color? i, out float s);
                            Assert.AreEqual(finish, f);
                            Assert.AreEqual(pattern, p);
                            Assert.AreEqual(scale, s, scale * 0.07f);
                            Assert.AreEqual(ink.HasValue, i.HasValue);
                            if (ink.HasValue) Assert.Less(((Vector4)(ink.Value - i.Value)).magnitude, 0.001f);
                        }
        }

        [Test]
        public void NothingAskedForAndNonsenseAreNothing()
        {
            Assert.AreEqual(0f, Finishes.Pack("", ""));
            Assert.AreEqual(0f, Finishes.Pack(null, null));
            Assert.AreEqual(0f, Finishes.Pack("velvet", "paisley"));
            Assert.AreEqual(0f, Finishes.Pack("matte", ""), "there is nothing to draw");
            Assert.AreEqual(Finishes.Pack("paint", ""), Finishes.Plain(Finishes.Pack("paint", "bricks", Color.white, 1f)));
        }

        [UnityTest]
        public IEnumerator AMadeThingCarriesItsFinishIntoTheScenery()
        {
            Play("{\"op\":\"make\",\"name\":\"booth\",\"parts\":[{\"shape\":\"cube\",\"finish\":\"chrome\",\"pattern\":\"checker\",\"pattern_color\":\"#FFFFFF\",\"pattern_scale\":0.2},{\"shape\":\"sphere\"}]}");
            List<float> looks = Looks(Library.FindAsset("booth").Mesh);
            float want = Finishes.Pack("chrome", "checker", Color.white, 0.2f);
            Assert.IsTrue(looks.Contains(want));
            Assert.IsTrue(looks.Contains(0f), "a part that asked for nothing has nothing");

            Play("{\"op\":\"spawn\",\"id\":\"b\",\"asset\":\"booth\",\"at\":[2,0,5]}");
            yield return Settle();
            MeshRenderer[] drawn = Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None).Where(r => r.transform.parent != null && r.transform.parent.name == "Group_b" && r.name == "Solid").ToArray();
            Assert.AreEqual(1, drawn.Length);
            CollectionAssert.AreEquivalent(looks, Looks(drawn[0].GetComponent<MeshFilter>().sharedMesh), "combining changes none of them");
            Shader plus = Shader.Find("ImagineVR/LitPlus");
            Assert.IsNotNull(plus, "it is in Resources, so it is in the build");
            Assert.AreEqual(plus.isSupported ? "ImagineVR/LitPlus" : "ImagineVR/Lit", drawn[0].sharedMaterial.shader.name);
            Assert.IsTrue(drawn[0].sharedMaterial.IsKeywordEnabled("IM_BAKED"));
        }

        [Test]
        public void APlainShapeIsDressedAndTheLibraryOneIsLeftAlone()
        {
            AssetDef cube = Library.Asset("cube");
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"asset\":\"cube\",\"scale\":[6,3,0.3],\"finish\":\"gloss\",\"pattern\":\"tiles\"}", out Statement s));
            AssetDef dressed = Finishes.Dress(cube, s);
            Assert.AreNotSame(cube, dressed);
            Assert.AreSame(dressed, Finishes.Dress(cube, s), "the same look is one mesh");
            Assert.AreEqual("cube", dressed.Id);
            Assert.AreEqual(cube.Mesh.vertexCount, dressed.Mesh.vertexCount);
            Assert.IsTrue(Finishes.On(dressed.Mesh));
            Assert.IsFalse(Finishes.On(cube.Mesh));
            Assert.IsTrue(Looks(cube.Mesh).All(v => v == 0f));
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"asset\":\"cube\"}", out Statement bare));
            Assert.AreSame(cube, Finishes.Dress(cube, bare));
        }
    }
}
