using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What a friend at the Mac sends the wearer to see (#288): how it looks. The pictures are left in $CHECK_OUT/play-along, to be looked at.</summary>
    public sealed class PlayAlongTests
    {
        static readonly string[] Field =
        {
            "{'op':'sky','preset':'clear_noon','t':0.1}",
            "{'op':'terrain','type':'flat','material':'grass','t':0.1}",
        };

        World _world;

        [TearDown]
        public void Over()
        {
            Library.ForgetMade();
            if (_world != null) Object.DestroyImmediate(_world.gameObject);
            _world = null;
        }

        /// <summary>A world by itself, with nobody in it, which goes on by the engine's own clock.</summary>
        IEnumerator Build(IEnumerable<string> lines)
        {
            _world = new GameObject("World").AddComponent<World>();
            _world.Init(null, null);
            _world.Roads = new RoadSystem(_world);
            foreach (string line in lines)
            {
                for (int i = 0; i < 2000 && _world.Terrain.Generating; i++) yield return null;
                Says(line);
            }
            for (int i = 0; i < 2000 && _world.Terrain.Generating; i++) yield return null;
            yield return Passes(2.5f);
        }

        void Says(string line)
        {
            Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Passes(float seconds) { for (float until = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < until;) yield return null; }

        /// <summary>A picture of the world from there, `down` degrees down.</summary>
        static void Photo(string name, World world, Vector3 from, Vector3 to, float wide = 60f, int w = 1280, int h = 720)
        {
            var target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            Camera camera = new GameObject("Photographer").AddComponent<Camera>();
            try
            {
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.Skybox;
                camera.farClipPlane = 900f;
                camera.nearClipPlane = 0.05f;
                camera.fieldOfView = wide;
                camera.transform.position = from;
                camera.transform.LookAt(to);
                camera.targetTexture = target;
                camera.Render();
                RenderTexture was = RenderTexture.active;
                RenderTexture.active = target;
                var into = new Texture2D(w, h, TextureFormat.RGB24, false);
                into.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                into.Apply();
                RenderTexture.active = was;
                if (Environment.GetEnvironmentVariable("CHECK_OUT") is string kept)
                {
                    Directory.CreateDirectory(Path.Combine(kept, "play-along"));
                    File.WriteAllBytes(Path.Combine(kept, "play-along", name + ".png"), into.EncodeToPNG());
                }
                Object.DestroyImmediate(into);
            }
            finally
            {
                camera.targetTexture = null;
                Object.DestroyImmediate(camera.gameObject);
                target.Release();
            }
        }

        static Effect Sends(string kind, uint seed, int ms, int i = 0, params Vector3[] points)
        {
            var e = new Effect { Id = Guid.NewGuid().ToString("N").Substring(0, 16), Kind = kind, G = 1, Seed = seed, Ms = ms, I = i };
            e.Points.AddRange(points);
            return e;
        }

        [UnityTest]
        public IEnumerator PicturesOfEachOfThem()
        {
            string[] wear = { "horse", "dog", "cat", "chicken", "oak_tree", "pine_tree", "car", "street_lamp", "table", "boulder", "snowman", "barrel", "cow", "giraffe", "person", "rabbit", "elephant", "mailbox" };
            yield return Build(Field.Concat(wear.Select((asset, k) => "{'op':'spawn','id':'w" + k + "','asset':'" + asset + "','at':[" + ((k % 6 - 2.5f) * 3.2f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ",0," + (8 + k / 6 * 8) + "]" + "}")));
            var along = new PlayAlong(_world);
            var log = new List<string>();
            Effect parade = Sends(Effect.Ducks, 7, 15000, 0, new Vector3(-2.2f, 0f, 3f), new Vector3(2.2f, 0f, 3f));
            along.Show(parade);
            Sight ducks = along.LooksOf(parade.Id);
            log.Add("ducks " + ducks.Triangles + " triangles " + ducks.Draws + " draws");
            foreach (float t in new[] { 0.5f, 2f, 5f, 6.5f, 7.5f, 9f, 10f, 13.5f })
            {
                ducks.Show(t, 15f);
                yield return null;
                ducks.Show(t, 15f);
                Photo("ducks-" + t.ToString("00.0").Replace(',', '.'), _world, new Vector3(0f, 1.6f, 0f), new Vector3(0f, 0.1f, 3f), 62f);
            }
            ducks.Show(6.5f, 15f);
            Photo("ducks-close", _world, new Vector3(0f, 0.7f, 1.5f), new Vector3(0f, 0.15f, 3f), 50f);
            along.Clear();

            for (int k = 0; k < Hat.Kinds.Length; k++)
            {
                uint seed = 0;
                while (Hat.KindOf(seed) != Hat.Kinds[k]) seed++;
                var hats = new List<Effect>();
                var here = new List<Vector3>();
                for (int j = 0; j < wear.Length; j++)
                {
                    int number = 0;
                    Group g = _world.Objects.Get("w" + j);
                    if (g != null && g.Items.Count > 0) number = g.Items[0].Number;
                    else number = Creature.All.First(c => c.GroupId == "w" + j).Number;
                    Effect hat = Sends(Effect.Hat, seed, 15000, number);
                    along.Show(hat);
                    hats.Add(hat);
                }
                foreach (Effect hat in hats) along.LooksOf(hat.Id).Show(3f, 15f);
                Sight one = along.LooksOf(hats[0].Id);
                log.Add("hat " + Hat.Kinds[k] + " " + one.Triangles + " triangles " + one.Draws + " draws");
                Photo("hats-" + Hat.Kinds[k] + "-1", _world, new Vector3(-3.2f, 1.9f, 3f), new Vector3(-3.2f, 1.3f, 8f), 70f, 1600, 700);
                Photo("hats-" + Hat.Kinds[k] + "-2", _world, new Vector3(0f, 2.2f, 10f), new Vector3(0f, 1.6f, 16f), 88f, 1600, 700);
                Photo("hats-" + Hat.Kinds[k] + "-3", _world, new Vector3(0f, 2.2f, 18f), new Vector3(0f, 1.8f, 24f), 88f, 1600, 700);
                along.Clear();
                yield return null;
            }

            foreach (bool night in new[] { false, true })
            {
                if (night)
                {
                    Says("{'op':'sky','preset':'starry_night','t':0.1}");
                    yield return Passes(2.5f);
                }
                string when = night ? "night" : "day";
                Effect trail = Sends(Effect.Fireflies, 81321, 14000, 0, new Vector3(0.2f, 0f, 1f), new Vector3(-1f, 0f, 3.5f), new Vector3(0.6f, 0f, 5.5f), new Vector3(1.5f, 0f, 11f));
                along.Show(trail);
                Sight flies = along.LooksOf(trail.Id);
                log.Add("fireflies " + flies.Triangles + " triangles " + flies.Draws + " draws");
                foreach (float t in new[] { 1.5f, 3f, 5.5f, 12.6f })
                {
                    flies.Show(t, 14f);
                    Photo("flies-" + when + "-" + t.ToString("00.0").Replace(',', '.'), _world, new Vector3(0f, 1.6f, 0f), new Vector3(0f, 0.4f, 5f), 70f);
                }
                along.Clear();
                Effect light = Sends(Effect.Fireflies, 5, 12000, 0, new Vector3(1.5f, 0f, 12f));
                along.Show(light);
                along.LooksOf(light.Id).Show(4f, 12f);
                Photo("beacon-" + when, _world, new Vector3(0f, 1.6f, 0f), new Vector3(0f, 1f, 5f), 70f);
                along.Clear();
            }
            Debug.Log("PLAY ALONG COSTS\n" + string.Join("\n", log));
            if (Environment.GetEnvironmentVariable("CHECK_OUT") is string at) File.WriteAllLines(Path.Combine(at, "play-along", "costs.txt"), log);
            along.Dispose();
        }
    }
}
