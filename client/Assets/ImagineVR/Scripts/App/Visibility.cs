using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR
{
    /// <summary>
    /// How much of a thing the camera really sees. It is drawn white among everything else drawn black, and then by
    /// itself: what is left of it in the first picture, of what it covers in the second, is how much is seen. What can be
    /// looked through (water, glass, particles, halos, shadows) is in neither. Scenery is combined into shared meshes,
    /// so each of the thing's own placements is stood up by itself for the two pictures, at the size and place it is drawn.
    /// </summary>
    public static class Visibility
    {
        public enum Verdict { Seen, Occluded, OffCamera, Absent }

        public struct Result
        {
            public Verdict Verdict;
            public int Visible, InFrame;        // pixels of it that are seen, and that would be with nothing in the way
            public float Coverage, Area;        // Visible of InFrame, and Visible of the whole picture
        }

        /// <summary>Less of it than this seen, or a smaller part of the picture than this, and it is not said to be in view.</summary>
        public const float MinCoverage = 0.25f, MinArea = 0.0002f;

        /// <summary>`instance` is which one of those with the id (from 0), or -1 for all. `picture`: where to leave what was measured.</summary>
        public static Result Measure(World world, Camera camera, string id, int instance = -1, int width = 1280, int height = 720,
            float minCoverage = MinCoverage, float minArea = MinArea, string picture = null)
        {
            Shader shader = Shader.Find("ImagineVR/Mask");
            if (shader == null) throw new InvalidOperationException("the shader ImagineVR/Mask is not there");
            var white = new Material(shader);
            white.SetFloat("_Mask", 1f);
            var black = new Material(shader);
            black.SetFloat("_Mask", 0f);
            var proxies = new List<GameObject>();
            var target = new List<Renderer>();
            var others = new List<Renderer>();
            var worn = new Dictionary<Renderer, Material[]>();
            var off = new List<Renderer>();
            try
            {
                Gather(world, id, instance, proxies, target, off, white, black);
                if (target.Count == 0) return new Result { Verdict = Verdict.Absent };
                foreach (Renderer r in Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                {
                    if (!r.enabled || off.Contains(r)) continue;
                    bool mine = target.Contains(r);
                    Material[] was = r.sharedMaterials;
                    if (!mine && (was.Length == 0 || was[0] == null || was[0].renderQueue >= 2500 || r is ParticleSystemRenderer)) { off.Add(r); r.enabled = false; continue; }
                    if (was.Length > 0 && was[0] != white && was[0] != black)
                    {
                        worn[r] = was;
                        var now = new Material[was.Length];
                        for (int i = 0; i < now.Length; i++) now[i] = mine ? white : black;
                        r.sharedMaterials = now;
                    }
                    if (!mine) others.Add(r);
                }
                var result = new Result();
                result.Visible = Count(camera, width, height, picture);
                foreach (Renderer r in others) r.enabled = false;
                result.InFrame = Count(camera, width, height, null);
                foreach (Renderer r in others) r.enabled = true;
                result.Coverage = result.InFrame > 0 ? result.Visible / (float)result.InFrame : 0f;
                result.Area = result.Visible / (float)(width * height);
                result.Verdict = result.InFrame == 0 ? Verdict.OffCamera
                    : result.Coverage < minCoverage || result.Area < minArea ? Verdict.Occluded : Verdict.Seen;
                return result;
            }
            finally
            {
                foreach (var pair in worn) if (pair.Key != null) pair.Key.sharedMaterials = pair.Value;
                foreach (Renderer r in off) if (r != null) r.enabled = true;
                foreach (GameObject proxy in proxies) Destroy(proxy);
                Destroy(white);
                Destroy(black);
            }
        }

        static void Destroy(Object what)
        {
            if (what is GameObject g) g.SetActive(false);       // gone from the very next picture, not the next frame
            Object.Destroy(what);
        }

        /// <summary>The renderers that are the thing (`target`), with stand-ins for its placements; and in `off` those the stand-ins take the place of.</summary>
        static void Gather(World world, string id, int instance, List<GameObject> proxies, List<Renderer> target, List<Renderer> off, Material white, Material black)
        {
            int number = 0;
            bool Wanted() => instance < 0 || instance == number;
            void Take(Component what)
            {
                foreach (Renderer r in what.GetComponentsInChildren<Renderer>()) if (r.enabled) target.Add(r);
            }

            Group g = world.Objects.Get(id);
            if (g != null)
            {
                // the group's own meshes hold every placement of it in one piece
                foreach (MeshRenderer r in g.Renderers) if (r != null && r.enabled) { off.Add(r); r.enabled = false; }
                for (int i = 0; i < g.Items.Count; i++, number++)
                {
                    Placement p = g.Items[i];
                    if (p.Mesh == null || ObjectSystem.NotDrawn(g, i)) continue;
                    var proxy = new GameObject("Seen_" + id);
                    proxies.Add(proxy);
                    proxy.transform.SetPositionAndRotation(p.Grounded ? world.Objects.Foot(p.Position, p.OnWater) : p.Position, p.Rotation);
                    proxy.transform.localScale = p.Scale * g.Scale;
                    proxy.AddComponent<MeshFilter>().sharedMesh = p.Mesh;
                    var renderer = proxy.AddComponent<MeshRenderer>();
                    var materials = new Material[p.Mesh.subMeshCount];
                    for (int sub = 0; sub < materials.Length; sub++) materials[sub] = Wanted() ? white : black;
                    renderer.sharedMaterials = materials;
                    if (Wanted()) target.Add(renderer);
                }
                foreach (GameObject extra in g.Extras)
                {
                    if (extra == null) continue;
                    bool its = instance < 0;
                    for (int i = 0; !its && i < g.Items.Count; i++) its = i == instance && Footing.For(extra, g.Items[i]);
                    if (its) Take(extra.transform);
                }
            }
            foreach (Prop p in world.Props.All) if (p != null && p.GroupId == id) { if (Wanted()) Take(p); number++; }
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id) { if (Wanted()) Take(c); number++; }
        }

        static int Count(Camera camera, int width, int height, string picture)
        {
            var into = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            RenderTexture before = camera.targetTexture, active = RenderTexture.active;
            CameraClearFlags clear = camera.clearFlags;
            Color background = camera.backgroundColor;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                camera.targetTexture = into;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.Render();
                RenderTexture.active = into;
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                if (picture != null) File.WriteAllBytes(picture, tex.EncodeToPNG());
                int white = 0;
                foreach (Color32 c in tex.GetPixels32()) if (c.r > 200) white++;
                return white;
            }
            finally
            {
                camera.targetTexture = before;
                camera.clearFlags = clear;
                camera.backgroundColor = background;
                RenderTexture.active = active;
                into.Release();
                Object.Destroy(into);
                Object.Destroy(tex);
            }
        }
    }
}
