using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `finish` (what a surface is made of) and `pattern` (what is drawn on it), for a part of a made
    /// thing or for a plain shape. Both travel with the mesh as one whole number in UV1.y, a channel
    /// Lit.shader never reads, and LitPlus.shader unpacks it. 0 is no finish and no pattern, which is
    /// what every mesh without them holds.
    ///
    /// It is a UV and not vertex colour alpha because a UV is certain to stay a 32-bit float through
    /// CombineMeshes; a colour may be cut to 8 bits. Every number packed here stays under 2^23, so
    /// adding a half before cutting it back to a whole number is exact.
    ///
    ///     packed = finish + 16 * (pattern + 16 * (step + 60 * ink))
    ///     step   0..59: metres per repeat, 0.02 to 20, evenly spaced as ratios
    ///     ink    0: worked out from the surface's own colour; else 1 + r + 8g + 64b, each 0..7
    /// </summary>
    public static class Finishes
    {
        // The order is the number in the mesh: LitPlus.shader has the same lists.
        public static readonly string[] Names = { "", "matte", "metal", "chrome", "glass", "paint", "gloss", "wood", "rubber", "cloth", "stone", "skin", "glow" };
        public static readonly string[] Patterns = { "", "stripes", "checker", "bricks", "planks", "tiles", "panels", "windows", "dots", "noise", "scales", "camo", "grid", "grain" };
        // metres per repeat when none is given: a brick, a plank's width, a tile, a storey
        static readonly float[] Usual = { 1f, 0.3f, 0.5f, 0.25f, 0.15f, 0.4f, 1f, 2.5f, 0.2f, 0.6f, 0.12f, 1f, 0.4f, 0.25f };

        const int Steps = 60;
        const float Least = 0.02f, Most = 20f;

        public static float Pack(string finish, string pattern, Color? ink = null, float scale = 0f)
        {
            int f = Mathf.Max(0, Array.IndexOf(Names, finish ?? "")), p = Mathf.Max(0, Array.IndexOf(Patterns, pattern ?? ""));
            if (p == 0) return Dull(f) ? 0f : f;   // nothing to draw: it stays with the cheaper shader
            if (!(scale > 0f)) scale = Usual[p];
            int step = Mathf.Clamp(Mathf.RoundToInt(Mathf.Log(Mathf.Clamp(scale, Least, Most) / Least) / Mathf.Log(Most / Least) * (Steps - 1)), 0, Steps - 1);
            int code = 0;
            if (ink.HasValue) code = 1 + Seventh(ink.Value.r) + 8 * Seventh(ink.Value.g) + 64 * Seventh(ink.Value.b);
            return f + 16 * (p + 16 * (step + Steps * code));
        }

        static bool Dull(int finish) => Names[finish] == "matte" || Names[finish] == "cloth" || Names[finish] == "glow";
        static int Seventh(float v) => Mathf.RoundToInt(Mathf.Clamp01(v) * 7f);

        /// <summary>What LitPlus.shader does with the number, for the tests. `ink` is null when it follows the surface.</summary>
        public static void Unpack(float packed, out string finish, out string pattern, out Color? ink, out float scale)
        {
            uint k = (uint)(packed + 0.5f);
            uint f = k & 15u, p = (k >> 4) & 15u;
            k >>= 8;
            uint step = k % Steps, code = k / Steps;
            finish = f < Names.Length ? Names[f] : "";
            pattern = p < Patterns.Length ? Patterns[p] : "";
            scale = Least * Mathf.Pow(Most / Least, step / (float)(Steps - 1));
            ink = null;
            if (code > 0) { code--; ink = new Color((code & 7u) / 7f, ((code >> 3) & 7u) / 7f, ((code >> 6) & 7u) / 7f); }
        }

        /// <summary>The same finish with nothing drawn on it: the trim of a brick house is not brick.</summary>
        public static float Plain(float packed) => (uint)(packed + 0.5f) & 15u;

        /// <summary>The look a part or a plain shape asks for. `extent` is its longest side: a small thing gets a small pattern.</summary>
        public static float Of(Statement s, float extent)
        {
            string finish = s.Str("finish", ""), pattern = s.Str("pattern", "");
            Color? ink = null;
            if (pattern.Length == 0)
            {
                // wood has a grain and stone a mottle without being asked
                if (finish == "wood") pattern = "grain";
                else if (finish == "stone") pattern = "noise";
            }
            else if (s.TryColor("pattern_color", out Color c)) ink = c;
            float scale = s.Num("pattern_scale", 0f);
            if (!(scale > 0f)) scale = Mathf.Min(Usual[Mathf.Max(0, Array.IndexOf(Patterns, pattern))], Mathf.Max(extent, 0.08f) * 0.25f);
            return Pack(finish, pattern, ink, scale);
        }

        /// <summary>How brightly it shines of itself: as told, and a `glow` finish does without being told.</summary>
        public static float Emission(Statement s) => Mathf.Clamp(s.Num("emission", s.Str("finish") == "glow" ? 1f : 0f), 0f, 3f);

        // ------------------------------------------------------------------ plain shapes

        static readonly Dictionary<string, AssetDef> Dressed = new Dictionary<string, AssetDef>();

        /// <summary>A plain shape with the look its spawn asks for. Anything else, and any spawn that asks for none, comes back as it was.</summary>
        public static AssetDef Dress(AssetDef def, Statement s)
        {
            def = Library.Heavenly(def, s);     // a body in the sky: which one, and in what shades
            if (def == null || !def.Primitive || !s.Has("finish") && !s.Has("pattern")) return def;
            Vector3 size = s.Scale("scale", 1f);
            float look = Of(s, Mathf.Max(size.x, Mathf.Max(size.y, size.z))), glow = s.Str("finish") == "glow" ? 1f : 0f;
            if (look == 0f && glow == 0f) return def;
            string key = def.Id + "|" + (int)look + "|" + (int)glow;
            if (!Dressed.TryGetValue(key, out AssetDef dressed)) Dressed[key] = dressed = def.WithLook(look, glow);
            return dressed;
        }

        // ------------------------------------------------------------------ which meshes need the other shader

        static readonly HashSet<int> Meshes = new HashSet<int>();

        /// <summary>Remembers that something in this mesh has a finish or a pattern.</summary>
        public static void Note(Mesh mesh) { Meshes.Add(mesh.GetInstanceID()); }
        public static bool On(Mesh mesh) => mesh != null && Meshes.Contains(mesh.GetInstanceID());
    }
}
