using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What a `tint` recolours. A tint that only multiplied made a red car asked to be blue nearly
    /// black. So when a mesh is built its paint is picked out (the biggest area of one colour, not
    /// counting trim, glass, tyres, skin, trunks and what glows) and noted in vertex colour alpha,
    /// which ImPaint in ImagineCommon.hlsl reads. A strong tint replaces the paint, keeping its light
    /// and dark, and leaves the rest alone; a pale one still multiplies everything, so scatters varied
    /// with near-white tints look as they did. White or no tint changes nothing.
    ///
    ///     alpha 1         no paint on this mesh: the tint multiplies, whatever its strength
    ///     alpha 0.95      not the paint: a strong tint leaves it alone
    ///     alpha 0..0.9    paint, holding half its brightness compared with the rest of the paint
    /// </summary>
    public static class Paintwork
    {
        const float Kept = 0.95f;
        const int Hues = 24, Reach = 2, Neutral = Hues;

        static readonly Color[] LeftAlone = { Pal.Skin, Pal.Trunk, Pal.TrunkDark, Pal.Glass, Pal.GlassDark };
        static readonly float[] Weight = new float[Hues];

        /// <summary>The colour a vertex shows under a tint: ImPaint, for what colours pieces on the CPU. Linear colours.</summary>
        public static Color Tinted(Color c, Color tint)
        {
            var times = new Color(c.r * tint.r, c.g * tint.g, c.b * tint.b, 1f);
            if (c.a > 0.98f) return times;
            float k = c.a * 2f;
            Color own = c.a > 0.92f ? c : new Color(tint.r * k, tint.g * k, tint.b * k);
            Color mixed = Color.Lerp(times, own, (1f - Mathf.Min(tint.r, Mathf.Min(tint.g, tint.b))) * 3.33f - 1.67f);
            mixed.a = 1f;
            return mixed;
        }

        /// <summary>-1: never paint. 0..23: a hue. 24: white to mid grey.</summary>
        static int Kind(Color stored, Vector2 emission, float look, bool linear)
        {
            if (Mathf.Max(emission.x, emission.y) >= 0.6f) return -1;
            int finish = (int)(look + 0.5f) & 15;
            string on = finish < Finishes.Names.Length ? Finishes.Names[finish] : "";
            if (on == "chrome" || on == "glass" || on == "rubber" || on == "skin" || on == "glow") return -1;
            Color c = linear ? stored.gamma : stored;
            // within the little that faces of one colour are shaded apart
            foreach (Color other in LeftAlone)
                if (Mathf.Abs(c.r - other.r) < 0.045f && Mathf.Abs(c.g - other.g) < 0.045f && Mathf.Abs(c.b - other.b) < 0.045f) return -1;
            Color.RGBToHSV(c, out float h, out float s, out float v);
            if (v < 0.22f) return -1;
            return s < 0.25f ? Neutral : (int)(h * Hues) % Hues;
        }

        static bool Of(int kind, int paint) =>
            paint == Neutral || kind == Neutral ? kind == paint : kind >= 0 && Mathf.Min(Mathf.Abs(kind - paint), Hues - Mathf.Abs(kind - paint)) <= Reach;

        static float Bright(Color c) => c.r * 0.2126f + c.g * 0.7152f + c.b * 0.0722f;

        /// <summary>Picks the paint out of a mesh being built and writes it into the alpha of its solid vertices.</summary>
        public static void Mark(List<Vector3> verts, List<Color> colors, List<Vector2> emission, List<Vector2> looks, List<int> solid)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            System.Array.Clear(Weight, 0, Hues);
            float neutral = 0f, all = 0f;
            var kinds = new int[solid.Count / 3];
            var areas = new float[kinds.Length];
            for (int t = 0; t < kinds.Length; t++)
            {
                int a = solid[t * 3], b = solid[t * 3 + 1], c = solid[t * 3 + 2];
                areas[t] = Vector3.Cross(verts[b] - verts[a], verts[c] - verts[a]).magnitude;
                kinds[t] = Kind(colors[a], emission[a], looks[a].y, linear);
                all += areas[t];
                if (kinds[t] == Neutral) neutral += areas[t];
                else if (kinds[t] >= 0) Weight[kinds[t]] += areas[t];
            }

            int paint = -1;
            float most = 0f;
            for (int h = 0; h < Hues; h++)
            {
                float near = 0f;
                for (int d = -Reach; d <= Reach; d++) near += Weight[(h + d + Hues) % Hues];
                // of the windows that hold the same area, the one centred on the most of it
                near += Weight[h] * 0.001f;
                if (near > most) { most = near; paint = h; }
            }
            // white and grey are mostly trim: they are the paint only where they far outweigh any colour
            if (neutral * 0.6f > most) { paint = Neutral; most = neutral; }
            if (paint < 0 || most < all * 0.08f) return;     // nothing that is clearly it: the tint multiplies

            float sum = 0f, area = 0f;
            for (int t = 0; t < kinds.Length; t++)
            {
                if (!Of(kinds[t], paint)) continue;
                sum += Bright(colors[solid[t * 3]]) * areas[t];
                area += areas[t];
            }
            float usual = Mathf.Max(sum / Mathf.Max(area, 1e-9f), 0.001f);
            for (int t = 0; t < kinds.Length; t++)
                for (int i = t * 3; i < t * 3 + 3; i++)
                {
                    Color c = colors[solid[i]];
                    c.a = Of(kinds[t], paint) ? Mathf.Clamp(Bright(c) / usual, 0.15f, 1.8f) * 0.5f : Kept;
                    colors[solid[i]] = c;
                }
        }
    }
}
