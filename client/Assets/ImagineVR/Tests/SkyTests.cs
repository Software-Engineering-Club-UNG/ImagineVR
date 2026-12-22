using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Every sky is drawn into a small texture and measured: not blown out, not black, a horizon that reads.</summary>
    public class SkyTests
    {
        const int Size = 96;
        World _world;
        GameObject _root, _head;
        Camera _camera;

        /// <summary>Brightness is of the picture as seen (sRGB), 0..1.</summary>
        struct Measure
        {
            public float Mean, Ground, White, Black, Horizon;
            public override string ToString() => $"mean {Mean:0.00}, ground {Ground:0.00}, white {White:P1}, black ground {Black:P1}, horizon {Horizon:0.000}";
        }

        [SetUp]
        public void SetUp()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Time.captureDeltaTime = 0.1f;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _camera = _head.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.farClipPlane = 3000f;
            _camera.fieldOfView = 60f;
            _camera.allowHDR = false;
            _camera.clearFlags = CameraClearFlags.Skybox;
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.1}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.1}");
            Play("{\"op\":\"spawn\",\"id\":\"house\",\"asset\":\"house\",\"at\":[8,0,30],\"t\":0.1}");
            Play("{\"op\":\"spawn\",\"id\":\"tree\",\"asset\":\"tree\",\"at\":[-8,0,18],\"t\":0.1}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Wind.Reset();
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Settle() { for (int i = 0; i < 25; i++) yield return null; }

        Color[] Shot(float yaw)
        {
            _camera.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            _camera.targetTexture = target;
            _camera.Render();
            RenderTexture.active = target;
            var picture = new Texture2D(Size, Size, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = null;
            _camera.targetTexture = null;
            Color[] pixels = picture.GetPixels();
            Object.DestroyImmediate(picture);
            target.Release();
            Object.DestroyImmediate(target);
            return pixels;
        }

        /// <summary>Looking level, so the horizon runs across the middle. Behind the user the ground is empty.</summary>
        Measure Look()
        {
            var m = new Measure();
            Color[] ahead = Shot(0f);
            foreach (Color[] p in new[] { ahead, Shot(180f) })
                for (int i = 0; i < p.Length; i++)
                {
                    float l = p[i].grayscale;
                    m.Mean += l / (2 * p.Length);
                    if (Mathf.Min(p[i].r, p[i].g, p[i].b) > 0.99f) m.White += 1f / (2 * p.Length);
                    if (i >= p.Length / 2) continue;    // the first rows are the bottom of the picture
                    m.Ground += l / p.Length;
                    if (p[i].maxColorComponent < 0.01f) m.Black += 1f / p.Length;
                }
            // the colour just above the horizon against the colour just below it
            Color[] behind = Shot(180f);
            Vector3 above = Vector3.zero, below = Vector3.zero;
            for (int row = 0; row < 3; row++)
                for (int x = 0; x < Size; x++)
                {
                    Color a = behind[(Size / 2 + row) * Size + x], b = behind[(Size / 2 - 1 - row) * Size + x];
                    above += new Vector3(a.r, a.g, a.b) / (3 * Size);
                    below += new Vector3(b.r, b.g, b.b) / (3 * Size);
                }
            m.Horizon = Vector3.Distance(above, below);
            return m;
        }

        static void Check(List<string> wrong, string what, in Measure m, bool horizon)
        {
            bool bad = m.Mean > 0.8f || m.Ground < 0.08f || m.White > 0.03f || m.Black > 0.05f || horizon && m.Horizon < 0.02f;
            Debug.Log("SkyTests: " + what + ": " + m);
            if (bad) wrong.Add(what + ": " + m);
        }

        [UnityTest, Timeout(300000)]
        public IEnumerator EverySkyIsReadable()
        {
            var wrong = new List<string>();
            foreach (SkyPreset preset in Library.SkyPresets)
            {
                if (preset.Id == "void") continue;
                Play("{\"op\":\"sky\",\"preset\":\"" + preset.Id + "\",\"t\":0.1}");
                yield return Settle();
                Measure m = Look();
                Check(wrong, preset.Id, m, true);
                // night is still night
                if (preset.State.Night >= 1f && m.Mean > 0.4f) wrong.Add(preset.Id + " is not night: " + m);
            }
            Assert.IsEmpty(wrong, string.Join("\n", wrong));
        }

        [UnityTest]
        public IEnumerator TheClockNeverBlacksOut()
        {
            var wrong = new List<string>();
            float noon = 0f, midnight = 0f;
            foreach (string hour in new[] { "0", "6", "12", "18.75" })
            {
                Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"hour\":" + hour + ",\"t\":0.1}");
                yield return Settle();
                Measure m = Look();
                Check(wrong, "hour " + hour, m, true);
                if (hour == "0") midnight = m.Mean;
                if (hour == "12") noon = m.Mean;
            }
            Assert.IsEmpty(wrong, string.Join("\n", wrong));
            Assert.Less(midnight, noon * 0.6f, "midnight is darker than noon");
        }

        [UnityTest]
        public IEnumerator WhatTheModelAsksForNeverBlinds()
        {
            var wrong = new List<string>();
            foreach (string line in new[]
            {
                "{\"op\":\"light\",\"intensity\":2,\"color\":\"#FFFFFF\",\"ambient\":\"#FFFFFF\",\"t\":0.1}",
                "{\"op\":\"light\",\"intensity\":0,\"ambient\":\"#000000\",\"t\":0.1}",
                "{\"op\":\"fog\",\"density\":1,\"color\":\"#FFFFFF\",\"t\":0.1}",
                "{\"op\":\"fog\",\"density\":1,\"color\":\"#000000\",\"t\":0.1}",
                "{\"op\":\"sky\",\"top\":\"#FFFFFF\",\"horizon\":\"#FFFFFF\",\"bottom\":\"#FFFFFF\",\"sun_color\":\"#FFFFFF\",\"clouds\":1,\"sun_size\":1,\"t\":0.1}",
                "{\"op\":\"sky\",\"top\":\"#000000\",\"horizon\":\"#000000\",\"bottom\":\"#000000\",\"sun_elevation\":-60,\"t\":0.1}",
            })
            {
                Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.1}");
                Play("{\"op\":\"fog\",\"density\":0.08,\"color\":\"#BFE0FF\",\"t\":0.1}");
                yield return Settle();
                Play(line);
                yield return Settle();
                Check(wrong, line, Look(), false);
            }
            Assert.IsEmpty(wrong, string.Join("\n", wrong));
        }

        [UnityTest]
        public IEnumerator AGlowingRingShowsAgainstAnySky()
        {
            string[] skies = { "clear_noon", "morning", "dreamy", "white_room", "desert_noon", "candy", "night_stars", "sunset_pink" };
            var without = new List<Color[]>();
            foreach (string sky in skies)
            {
                Play("{\"op\":\"sky\",\"preset\":\"" + sky + "\",\"clouds\":0,\"t\":0.1}");
                yield return Settle();
                without.Add(Shot(0f));
            }
            Play("{\"op\":\"spawn\",\"id\":\"ring\",\"asset\":\"ring_gate\",\"at\":[0,5,60],\"scale\":3,\"tint\":\"#40E0FF\",\"t\":0.1}");
            var wrong = new List<string>();
            for (int i = 0; i < skies.Length; i++)
            {
                Play("{\"op\":\"sky\",\"preset\":\"" + skies[i] + "\",\"clouds\":0,\"t\":0.1}");
                yield return Settle();
                Color[] with = Shot(0f);
                int stands = 0;
                for (int p = 0; p < with.Length; p++)
                {
                    Color d = with[p] - without[i][p];
                    if (new Vector3(d.r, d.g, d.b).magnitude > 0.2f) stands++;
                }
                Debug.Log("SkyTests: ring against " + skies[i] + ": " + stands + " pixels");
                if (stands < 20) wrong.Add(skies[i] + ": " + stands + " pixels");
            }
            Assert.IsEmpty(wrong, string.Join("\n", wrong));
        }
    }
}
