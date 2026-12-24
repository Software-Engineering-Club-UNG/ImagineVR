using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ImagineVR
{
    /// <summary>
    /// The picture behind the host's screens: pines that grow as lines of light, and then the sun comes up behind them on a small
    /// clearing. It is one flat mesh, drawn by hand from a list of trees. There is no world in it: nothing is loaded, nothing can be
    /// walked in or listened to, and it is only made anew while it changes.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class Clearing : Graphic
    {
        struct Pine { public Vector3 At; public float Height, Turn, After; }

        /// <summary>How high the eye is, and how near a thing may be drawn.</summary>
        const float Eye = 2.7f, Near = 4.6f;
        static readonly Vector3 Middle = new Vector3(0f, 0f, 14.5f);
        static readonly Pine[] Pines = Plant();

        float _grown, _light, _solid, _shade;
        Rect _r;
        float _far, _sea;       // the length of the lens, and where the horizon is

        /// <summary>Each from 0 to 1: the lines have grown, it is day, the lines have become trees, and it steps back behind what stands before it.</summary>
        public void Show(float grown, float light, float solid, float shade)
        {
            if (grown == _grown && light == _light && solid == _solid && shade == _shade) return;
            _grown = grown; _light = light; _solid = solid; _shade = shade;
            SetVerticesDirty();
        }

        static Pine[] Plant()
        {
            var random = new System.Random(11);         // the same wood every time
            float Some(float from, float to) => from + (to - from) * (float)random.NextDouble();
            var all = new List<Pine>();
            void Add(float x, float z, float height)
            {
                var at = new Vector3(x, 0f, z);
                all.Add(new Pine { At = at, Height = height, Turn = Some(0f, 1f), After = Mathf.Clamp01(((at - Middle).magnitude - 6f) / 26f) });
            }
            // the wood behind it, low where the sun comes up
            for (int i = 0; i < 42; i++)
            {
                float x = -52f + i * 2.55f + Some(-0.9f, 0.9f);
                Add(x, Some(28f, 40f), Some(6.5f, 10f) * Mathf.Lerp(0.36f, 1f, Mathf.Clamp01((Mathf.Abs(x) - 2.5f) / 11f)));
            }
            // round about it, open towards the eye and towards the sun
            foreach (int side in new[] { -1, 1 })
            {
                for (int i = 0; i < 6; i++)
                {
                    float a = (24f + i * 18f + Some(-5f, 5f)) * Mathf.Deg2Rad, r = Some(7f, 8.8f);
                    Add(side * Mathf.Sin(a) * r * 1.2f, Middle.z + Mathf.Cos(a) * r, Some(4.6f, 6.6f));
                }
                for (int i = 0; i < 6; i++)
                {
                    float a = (34f + i * 14f + Some(-5f, 5f)) * Mathf.Deg2Rad, r = Some(11.5f, 14.5f);
                    Add(side * Mathf.Sin(a) * r * 1.25f, Middle.z + Mathf.Cos(a) * r, Some(6.5f, 9f));
                }
                // and a few close by, which a wide window has more of
                Add(side * (7.6f + Some(0f, 0.5f)), Some(7f, 7.6f), Some(8.6f, 10f));
                Add(side * 11.6f, 8.6f, Some(9f, 10.5f));
                Add(side * 16.5f, 9.4f, Some(9f, 11f));
                Add(side * 22f, 11f, Some(10f, 12f));
            }
            all.Sort((a, b) => b.At.z.CompareTo(a.At.z));
            return all.ToArray();
        }

        // ------------------------------------------------------------------ small things

        static float Ease(float from, float to, float t)
        {
            t = Mathf.Clamp01((t - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        static Color Faded(Color c, float alpha) { c.a = alpha; return c; }

        /// <summary>By night, and by day.</summary>
        Color Lit(string night, string day) => Color.Lerp(Pal.Hex(night), Pal.Hex(day), _light);

        Vector2 On(Vector3 p)
        {
            float z = Mathf.Max(Near, p.z);
            return new Vector2(_r.center.x + _far * p.x / z, _sea + _far * (p.y - Eye) / z);
        }

        static void Tri(VertexHelper vh, Vector2 a, Vector2 b, Vector2 c, Color ca, Color cb, Color cc)
        {
            int n = vh.currentVertCount;
            vh.AddVert(a, ca, Vector4.zero);
            vh.AddVert(b, cb, Vector4.zero);
            vh.AddVert(c, cc, Vector4.zero);
            vh.AddTriangle(n, n + 1, n + 2);
        }

        static void Line(VertexHelper vh, Vector2 a, Vector2 b, float width, Color ca, Color cb)
        {
            Vector2 along = b - a;
            if (along.sqrMagnitude < 0.01f) return;
            Vector2 side = new Vector2(-along.y, along.x).normalized * (width * 0.5f);
            int n = vh.currentVertCount;
            vh.AddVert(a - side, ca, Vector4.zero);
            vh.AddVert(a + side, ca, Vector4.zero);
            vh.AddVert(b + side, cb, Vector4.zero);
            vh.AddVert(b - side, cb, Vector4.zero);
            vh.AddTriangle(n, n + 1, n + 2);
            vh.AddTriangle(n, n + 2, n + 3);
        }

        /// <summary>Across the whole picture, from one height to another.</summary>
        void Band(VertexHelper vh, float low, float high, Color below, Color above)
        {
            int n = vh.currentVertCount;
            vh.AddVert(new Vector2(_r.xMin, low), below, Vector4.zero);
            vh.AddVert(new Vector2(_r.xMin, high), above, Vector4.zero);
            vh.AddVert(new Vector2(_r.xMax, high), above, Vector4.zero);
            vh.AddVert(new Vector2(_r.xMax, low), below, Vector4.zero);
            vh.AddTriangle(n, n + 1, n + 2);
            vh.AddTriangle(n, n + 2, n + 3);
        }

        static void Round(VertexHelper vh, Vector2 middle, float inner, float outer, Color within, Color without, int sides = 48)
        {
            int n = vh.currentVertCount;
            for (int i = 0; i <= sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                vh.AddVert(middle + d * inner, within, Vector4.zero);
                vh.AddVert(middle + d * outer, without, Vector4.zero);
                if (i == 0) continue;
                vh.AddTriangle(n + i * 2 - 2, n + i * 2 - 1, n + i * 2 + 1);
                vh.AddTriangle(n + i * 2 - 2, n + i * 2 + 1, n + i * 2);
            }
        }

        // ------------------------------------------------------------------ the picture

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            _r = GetPixelAdjustedRect();
            if (_r.width < 1f || _r.height < 1f) return;
            _far = _r.height * 0.95f;
            _sea = _r.yMin + _r.height * 0.47f;

            Sky(vh);
            Hills(vh);
            Ground(vh);
            int i = 0;
            for (; i < Pines.Length && Pines[i].At.z > 25f; i++) Grow(vh, Pines[i]);
            Color mist = Pal.Hex("#FFB98C");
            Band(vh, _sea, _sea + _r.height * 0.13f, Faded(mist, 0.42f * _light), Faded(mist, 0f));
            Band(vh, _sea - _r.height * 0.1f, _sea, Faded(mist, 0f), Faded(mist, 0.42f * _light));
            Rays(vh);
            Floor(vh);
            for (int k = i; k < Pines.Length; k++) Shadow(vh, Pines[k]);
            for (; i < Pines.Length; i++) Grow(vh, Pines[i]);
            Shade(vh);
        }

        static readonly (float At, string Night, string Day)[] Heights =
        {
            (0f, "#0C0D13", "#FFD9A0"), (0.05f, "#0B0C12", "#FFB27C"), (0.16f, "#0A0B11", "#E07A6C"), (0.36f, "#090A10", "#83406A"), (0.62f, "#08090E", "#33265A"), (1f, "#07080C", "#0E1433")
        };

        void Sky(VertexHelper vh)
        {
            float high = _r.yMax - _sea;
            for (int i = 1; i < Heights.Length; i++)
                Band(vh, _sea + high * Heights[i - 1].At, _sea + high * Heights[i].At, Lit(Heights[i - 1].Night, Heights[i - 1].Day), Lit(Heights[i].Night, Heights[i].Day));
            if (_light <= 0f) return;
            Vector2 sun = Sun;
            float h = _r.height;
            Color warm = Pal.Hex("#FFC98A");
            Round(vh, sun, 0f, h * 0.13f, Faded(warm, 0.8f * _light), Faded(warm, 0.26f * _light));
            Round(vh, sun, h * 0.13f, h * 0.25f, Faded(warm, 0.26f * _light), Faded(warm, 0.055f * _light));
            Round(vh, sun, h * 0.25f, h * 0.46f, Faded(warm, 0.055f * _light), Faded(warm, 0f));
            Color disc = Faded(Pal.Hex("#FFF4D8"), _light);
            Round(vh, sun, 0f, h * 0.058f, disc, disc);
        }

        /// <summary>It comes up while the light does, and is just clear of the hills when it is day.</summary>
        Vector2 Sun => new Vector2(_r.center.x, _sea + _r.height * Mathf.Lerp(-0.07f, 0.095f, _light));

        void Rays(VertexHelper vh)
        {
            if (_light <= 0f) return;
            Vector2 sun = Sun;
            Color from = Faded(Pal.Hex("#FFE3B4"), 0.11f * _light * _light * _light), to = Faded(Pal.Hex("#FFC98A"), 0f);
            for (int i = 0; i < 11; i++)
            {
                // brightest along its middle, and nothing at its sides
                float a = (194f + i * 15.2f + i * 37 % 7) * Mathf.Deg2Rad, wide = (3.2f + i * 29 % 5 * 1.1f) * Mathf.Deg2Rad, reach = _r.height * (0.5f + i * 13 % 4 * 0.09f);
                Vector2 Out(float angle, float far) => sun + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * far;
                Vector2 half = Out(a, reach * 0.5f), end = Out(a, reach);
                foreach (float side in new[] { a - wide, a + wide })
                {
                    Tri(vh, sun, Out(side, reach * 0.55f), half, from, to, from);
                    Tri(vh, half, Out(side, reach * 0.55f), end, from, to, to);
                }
            }
        }

        void Hills(VertexHelper vh)
        {
            for (int ridge = 0; ridge < 2; ridge++)
            {
                Color top = Lit(ridge == 0 ? "#0C0D13" : "#0B0C11", ridge == 0 ? "#B45F6C" : "#7A4560"), foot = Lit("#0A0B10", ridge == 0 ? "#F0A27C" : "#C87A6A");
                const int Steps = 60;
                int n = vh.currentVertCount;
                for (int i = 0; i <= Steps; i++)
                {
                    float x = Mathf.Lerp(_r.xMin, _r.xMax, i / (float)Steps), u = (x - _r.center.x) / _r.height * (ridge == 0 ? 3.1f : 4.7f) + ridge * 2.4f;
                    float y = (ridge == 0 ? 0.078f : 0.045f) + (ridge == 0 ? 0.03f : 0.02f) * Mathf.Sin(u) + 0.012f * Mathf.Sin(u * 2.3f + 1f);
                    vh.AddVert(new Vector2(x, _sea), foot, Vector4.zero);
                    vh.AddVert(new Vector2(x, _sea + _r.height * y), top, Vector4.zero);
                    if (i == 0) continue;
                    vh.AddTriangle(n + i * 2 - 2, n + i * 2 - 1, n + i * 2 + 1);
                    vh.AddTriangle(n + i * 2 - 2, n + i * 2 + 1, n + i * 2);
                }
            }
        }

        void Ground(VertexHelper vh)
        {
            float low = _r.yMin - _sea;
            Color far = Lit("#0B0C11", "#9A6A4E"), middle = Lit("#0A0B10", "#3F4A33"), near = Lit("#08090D", "#14231D"), foot = Lit("#06070A", "#080D0D");
            Band(vh, _sea + low * 0.14f, _sea, middle, far);
            Band(vh, _sea + low * 0.5f, _sea + low * 0.14f, near, middle);
            Band(vh, _r.yMin, _sea + low * 0.5f, foot, near);
        }

        /// <summary>The clearing itself: rings of light that spread as it grows, then grass with the sun on it.</summary>
        void Floor(VertexHelper vh)
        {
            const int Sides = 40;
            Vector2 middle = On(Middle);
            Color sunlit = Faded(Pal.Hex("#F2C66E"), 0.62f * _light), grass = Faded(Pal.Hex("#8FA652"), 0.5f * _light), gone = Faded(Pal.Hex("#5C7A44"), 0f);
            Vector2 Edge(int i, float r) => On(Middle + new Vector3(Mathf.Sin(i * Mathf.PI * 2f / Sides) * r * 1.2f, 0f, Mathf.Cos(i * Mathf.PI * 2f / Sides) * r));
            for (int i = 0; i < Sides && _light > 0f; i++)
            {
                Vector2 a = Edge(i, 4f), b = Edge(i + 1, 4f), c = Edge(i, 7.4f), d = Edge(i + 1, 7.4f);
                Tri(vh, middle, a, b, sunlit, grass, grass);
                Tri(vh, a, c, d, grass, gone, gone);
                Tri(vh, a, d, b, grass, gone, grass);
            }
            float lines = 0.75f * Ease(0f, 0.25f, _grown) * (1f - _solid);
            if (lines <= 0f) return;
            Color glow = Faded(HostLook.Accent, lines);
            foreach (float ring in new[] { 2f, 4f, 6f })
            {
                float r = ring * Ease(ring * 0.03f, 0.35f + ring * 0.05f, _grown);
                if (r < 0.1f) continue;
                for (int i = 0; i < Sides; i++) Line(vh, Edge(i, r), Edge(i + 1, r), 1.4f, glow, glow);
            }
        }

        /// <summary>From the foot of a tree away from the sun, which is towards the eye.</summary>
        void Shadow(VertexHelper vh, Pine p)
        {
            float a = 0.42f * _solid * _light;
            if (a <= 0f || p.At.z < Near + 1f) return;
            Vector3 away = new Vector3(p.At.x, 0f, p.At.z - 60f).normalized, side = new Vector3(-away.z, 0f, away.x), foot = p.At, tip = p.At + away * (p.Height * 0.95f);
            Color dark = Faded(Pal.Hex("#07100F"), a), none = Faded(dark, 0f);
            Vector2 l = On(foot - side * p.Height * 0.09f), r = On(foot + side * p.Height * 0.09f), lt = On(tip - side * p.Height * 0.2f), rt = On(tip + side * p.Height * 0.2f);
            Tri(vh, l, lt, rt, dark, none, none);
            Tri(vh, l, rt, r, dark, none, dark);
        }

        const int Tiers = 4, Sides6 = 6;
        static readonly Vector2[] Ring = new Vector2[Sides6 + 1];

        /// <summary>One tree: four cones of six sides, from the ground up. Those sides that face the eye are drawn.</summary>
        void Grow(VertexHelper vh, Pine p)
        {
            float grown = Mathf.Clamp01((_grown - p.After * 0.45f) / 0.55f);
            if (grown <= 0f) return;
            float far = Mathf.Pow(Mathf.Clamp01((p.At.z - 7f) / 30f), 1.15f);
            float thick = Mathf.Clamp(20f / p.At.z, 1.15f, 2.3f);
            Color shadeLow = Color.Lerp(Pal.Hex("#0B2120"), Pal.Hex("#B8686A"), far * 0.8f), shadeHigh = Color.Lerp(Pal.Hex("#1D4338"), Pal.Hex("#C87C70"), far * 0.8f), rim = Pal.Hex("#FFBE7C");
            float drawn = Mathf.Lerp(0.95f, 0.17f, _solid) * (1f - 0.6f * far);
            Color low = Faded(HostLook.Accent, drawn), high = Faded(Pal.Hex("#FFDDA6"), drawn);

            float w = p.Height * 0.035f;
            Vector2 footL = On(p.At + new Vector3(-w, 0f, 0f)), footR = On(p.At + new Vector3(w, 0f, 0f)), up = On(p.At + new Vector3(0f, p.Height * 0.2f * Ease(0f, 0.2f, grown), 0f));
            if (_solid > 0f)
            {
                Color trunk = Faded(Color.Lerp(Pal.Hex("#1A1210"), Pal.Hex("#A05E5C"), far * 0.86f), _solid);
                Tri(vh, footL, up + (footL - footR) * 0.5f, up + (footR - footL) * 0.5f, trunk, trunk, trunk);
                Tri(vh, footL, up + (footR - footL) * 0.5f, footR, trunk, trunk, trunk);
            }
            else Line(vh, (footL + footR) * 0.5f, up, thick, low, low);

            for (int tier = 0; tier < Tiers; tier++)
            {
                float g = Ease(tier * 0.17f, 0.42f + tier * 0.19f, grown);
                if (g <= 0f) return;
                float bottom = p.Height * (0.11f + 0.2f * tier), top = bottom + p.Height * (0.38f - 0.03f * tier) * Mathf.Sqrt(g), radius = p.Height * 0.215f * (1f - 0.2f * tier) * Mathf.Sqrt(g);
                Vector2 apex = On(p.At + new Vector3(0f, top, 0f));
                float turn = (p.Turn + tier * 0.31f) * Mathf.PI * 2f / Sides6;
                for (int i = 0; i <= Sides6; i++)
                {
                    float a = turn + i * Mathf.PI * 2f / Sides6;
                    Ring[i] = On(p.At + new Vector3(Mathf.Cos(a) * radius, bottom, Mathf.Sin(a) * radius));
                }
                for (int i = 0; i < Sides6; i++)
                {
                    Vector2 a = Ring[i], b = Ring[i + 1];
                    float facing = (a.x - apex.x) * (b.y - apex.y) - (a.y - apex.y) * (b.x - apex.x);
                    if (facing <= 0f) continue;
                    if (_solid > 0f)
                    {
                        // the sun is behind them: what turns away from the eye has light along it
                        float middle = turn + (i + 0.5f) * Mathf.PI * 2f / Sides6, turned = Mathf.Abs(Mathf.Cos(middle)), sunny = Mathf.Pow(turned, 3f) * 0.34f * _light * (1f - far) * Mathf.Clamp01((p.At.z - 5f) / 8f);
                        float towards = p.At.x * Mathf.Cos(middle) < 0f ? 1f : 0.35f;        // and most on the side of the clearing
                        Color c = Color.Lerp(shadeLow, rim, sunny * towards), d = Color.Lerp(shadeHigh, rim, Mathf.Min(1f, sunny * towards * 1.35f));
                        if (_light < 1f) { c = Color.Lerp(Pal.Hex("#0A0C11"), c, _light); d = Color.Lerp(Pal.Hex("#0C0F14"), d, _light); }
                        c.a = d.a = _solid;
                        Tri(vh, apex, a, b, d, c, c);
                    }
                    Line(vh, apex, a, thick, Faded(high, high.a * g), Faded(low, low.a * g));
                    Line(vh, apex, b, thick, Faded(high, high.a * g), Faded(low, low.a * g));
                    Line(vh, a, b, thick, Faded(low, low.a * g), Faded(low, low.a * g));
                }
            }
        }

        /// <summary>Darker at the edges always, and all over when there is something to be read before it.</summary>
        void Shade(VertexHelper vh)
        {
            Color dark = Pal.Hex("#07080C");
            float h = _r.height;
            Band(vh, _r.yMin, _r.yMin + h * 0.3f, Faded(dark, 0.75f), Faded(dark, 0f));
            Band(vh, _r.yMax - h * 0.3f, _r.yMax, Faded(dark, 0f), Faded(dark, 0.5f));
            if (_shade <= 0f) return;
            Color all = Faded(dark, 0.42f * _shade);
            Band(vh, _r.yMin, _r.yMax, all, all);
        }
    }
}
