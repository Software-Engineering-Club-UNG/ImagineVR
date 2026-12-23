using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The bodies in the sky: worlds, a moon, a star. One sphere, painted face by face, so there are
    /// no textures and only a few hundred triangles. Each is 2 m across, centred 1 m up.
    ///
    /// A `tint` multiplies what is painted, and red times blue is nearly black, so a tinted body is
    /// built a second time in shades of grey: the same craters and bands, in the colour asked for.
    /// </summary>
    public static partial class Library
    {
        static partial void RegisterBodies()
        {
            Body("rocky_planet", "A bare grey-brown world covered in craters", "space,sky,orbit,crater,barren,rock", "mercury,cratered planet,rocky world,barren planet,dead planet,pluto");
            Body("cloudy_planet", "A world wrapped in thick pale cloud", "space,sky,orbit,cloud,haze", "venus,cloud planet,cloud world,cloud covered planet");
            Body("earth", "Blue oceans, green continents, white caps and cloud", "space,sky,orbit,ocean,home", "the earth,planet earth,terra,blue marble,home planet");
            Body("red_planet", "A dusty rust-red world with white poles", "space,sky,orbit,red,desert,dust", "mars,planet mars,desert planet,dust world");
            Body("gas_giant", "A huge striped world with a great red storm", "space,sky,orbit,giant,bands,storm", "jupiter,planet jupiter,banded planet,striped planet");
            Body("ice_planet", "A frozen pale blue world split by cracks", "space,sky,orbit,ice,frozen,snow", "neptune,uranus,ice giant,frozen planet,icy planet,ice world,europa");
            Body("moon", "The Moon: grey, with dark seas and craters", "space,sky,orbit,lunar,night,crater", "the moon,luna,full moon,lunar body");
            Body("sun", "A glowing star that shines of itself", "space,sky,star,hot,light,solar", "star,the sun,sol,glowing star,red giant");
        }

        static void Body(string id, string desc, string tags, string aliases) =>
            Add(id, "space", 2f, desc, tags, aliases, BodyRecipe(id, false)).Flies().New();

        static readonly Dictionary<string, AssetDef> Tinted = new Dictionary<string, AssetDef>();

        /// <summary>
        /// The body a spawn means, in the shades its tint needs. A plain `planet` that says which one
        /// it is by its label or id ("Mars", `jupiter`) is that one. Anything else comes back as it was.
        /// </summary>
        public static AssetDef Heavenly(AssetDef def, Statement s)
        {
            if (def == null || def.Made || !IsBody(def.Id)) return def;
            AssetDef named = BodyNamed(s.Str("asset", ""));
            if (named == null && def.Id == "planet") named = BodyNamed(s.Str("label", "")) ?? BodyNamed(s.Str("id", ""));
            if (named != null) def = named;
            if (!s.TryColor("tint", out _)) return def;
            if (!Tinted.TryGetValue(def.Id, out AssetDef grey))
            {
                Tinted[def.Id] = grey = def.WithLook(0f, 0f);
                grey.Recipe = BodyRecipe(def.Id, true);
            }
            return grey;
        }

        internal static bool IsBody(string id) => BodyRecipe(id, false) != null;

        /// <summary>Is this asset one a rule about `named` means? Every body answers to "planet", and to its own name.</summary>
        public static bool Answers(AssetDef named, string asset)
        {
            return named.Id == asset || named.Id == "planet" && asset != null && IsBody(asset);
        }

        /// <summary>The asset a rule's target names: "jupiter" is the body a `planet` called that stands as.</summary>
        public static AssetDef Meant(string name)
        {
            AssetDef def = FindAsset(name);
            return def != null && !def.Made && IsBody(def.Id) ? BodyNamed(name) ?? def : def;
        }

        /// <summary>The whole name, else its last word that is one: "The Sun", "planet_mars", "Earth's moon".</summary>
        static AssetDef BodyNamed(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string[] words = name.ToLowerInvariant().Split(new[] { ' ', '_', '-', '\'', ':', ',', '.' }, StringSplitOptions.RemoveEmptyEntries);
            for (int from = -1; from < words.Length; from++)
            {
                string said = from < 0 ? string.Join(" ", words) : words[words.Length - 1 - from];
                if (said == "planet" || said == "world" || said == "globe") continue;
                // its id, else the body this is the first name of ("jupiter" is the gas giant's, though
                // the older ringed planet answers to it too), else any body that answers to it
                for (int sure = 0; sure < 3; sure++)
                    foreach (AssetDef e in AssetList)
                    {
                        if (e.Made || e.Id == "planet" || !IsBody(e.Id)) continue;
                        if (sure == 0 ? e.Id.Replace('_', ' ') == said : sure == 1 ? e.Aliases.Length > 0 && e.Aliases[0] == said : Array.IndexOf(e.Aliases, said) >= 0) return e;
                    }
            }
            return null;
        }

        static Action<MeshBuilder> BodyRecipe(string id, bool grey)
        {
            switch (id)
            {
                case "planet":
                case "earth": return mb => Globe(mb, grey, 0.45f, EarthFace);
                case "rocky_planet": return mb => Globe(mb, grey, 0.52f, RockyFace);
                case "cloudy_planet": return mb => Globe(mb, grey, 0.8f, CloudFace, 12, 18);
                case "red_planet": return mb => Globe(mb, grey, 0.47f, RedFace);
                case "gas_giant": return mb => Globe(mb, grey, 0.68f, GasFace, 18, 20);
                case "ice_planet": return mb => Globe(mb, grey, 0.8f, IceFace);
                case "moon": return mb => Globe(mb, grey, 0.62f, MoonFace);
                case "sun": return mb =>
                {
                    Globe(mb, grey, 0.7f, SunFace, 12, 18, 1f);
                    mb.Glow(new Vector3(0f, 1f, 0f), 1.7f, grey ? new Color(0.45f, 0.45f, 0.45f) : Pal.Hex("#8A5410"));
                };
                case "ringed_planet": return mb =>
                {
                    Globe(mb, grey, 0.75f, SaturnFace, 14, 20);
                    Rings(mb, grey);
                };
                default: return null;
            }
        }

        // ------------------------------------------------------------------ the one sphere

        /// <summary>The colour of the face looking this way; `lift` raises or sinks it.</summary>
        delegate Color Face(Vector3 dir, out float lift);

        static Color Shade(Color c, bool grey, float usual)
        {
            if (!grey) return c;
            float g = Mathf.Clamp(0.86f * Mathf.Pow((c.r * 0.3f + c.g * 0.6f + c.b * 0.1f) / usual, 1.2f), 0.3f, 1f);
            return new Color(g, g, g);
        }

        static void Globe(MeshBuilder mb, bool grey, float usual, Face face, int rings = 16, int sides = 22, float glow = 0.25f)
        {
            var centre = new Vector3(0f, 1f, 0f);
            // every other ring is turned half a step, so the faces are triangles all the same shape
            Vector3 Dir(int ring, int side)
            {
                float up = Mathf.PI * (ring / (float)rings - 0.5f), round = Mathf.PI * 2f * (side + (ring & 1) * 0.5f) / sides;
                return new Vector3(Mathf.Cos(up) * Mathf.Cos(round), Mathf.Sin(up), Mathf.Cos(up) * Mathf.Sin(round));
            }
            Vector3 At(Vector3 dir)
            {
                face(dir, out float lift);
                return centre + dir * (1f + lift);
            }
            void Tri(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 middle = (a + b + c).normalized;
                mb.Col(Shade(face(middle, out _), grey, usual));
                mb.Tri(At(a), At(b), At(c), middle);
            }
            mb.Emit(glow).Shade(0.035f);
            for (int r = 0; r < rings; r++)
                for (int k = 0; k < sides; k++)
                {
                    int low = (r & 1) == 0 ? 0 : 1, high = 1 - low;
                    // a band between two rings: one face standing on the lower, one hanging from the upper
                    if (r > 0) Tri(Dir(r, k), Dir(r, k + 1), Dir(r + 1, k + low));
                    if (r < rings - 1) Tri(Dir(r + 1, k), Dir(r + 1, k + 1), Dir(r, k + high));
                }
            mb.Emit();
        }

        static void Rings(MeshBuilder mb, bool grey)
        {
            float[] edges = { 1.3f, 1.52f, 1.86f, 1.93f, 2.15f };
            string[] colours = { "#8C7A60", "#E6D6B0", null, "#B8A482" };   // null: the gap
            mb.Emit(0.25f).Push(new Vector3(0f, 1f, 0f), new Vector3(18f, 0f, 8f));
            for (int band = 0; band < colours.Length; band++)
            {
                if (colours[band] == null) continue;
                mb.Col(Shade(Pal.Hex(colours[band]), grey, 0.75f));
                for (int i = 0; i < 28; i++)
                {
                    float a = Mathf.PI * 2f * i / 28f, b = Mathf.PI * 2f * (i + 1) / 28f;
                    var p = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                    var q = new Vector3(Mathf.Cos(b), 0f, Mathf.Sin(b));
                    mb.QuadTwoSided(p * edges[band], p * edges[band + 1], q * edges[band + 1], q * edges[band]);
                }
            }
            mb.Pop().Emit();
        }

        // ------------------------------------------------------------------ what each one looks like

        static float Grain(int x, int y, int z)
        {
            unchecked
            {
                int h = x * 374761393 + y * 668265263 + z * 1274126177;
                h = (h ^ (h >> 13)) * 1103515245;
                return ((h ^ (h >> 16)) & 1023) / 1023f;
            }
        }

        /// <summary>Smooth 0..1 noise over the sphere; `seed` picks another field.</summary>
        static float Field(Vector3 dir, float size, int seed)
        {
            Vector3 p = dir * size + Vector3.one * (seed * 7.31f + 20f);
            int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
            float u = p.x - x, v = p.y - y, w = p.z - z;
            u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v); w = w * w * (3f - 2f * w);
            float Plane(int k) => Mathf.Lerp(Mathf.Lerp(Grain(x, y, k), Grain(x + 1, y, k), u), Mathf.Lerp(Grain(x, y + 1, k), Grain(x + 1, y + 1, k), u), v);
            return Mathf.Lerp(Plane(z), Plane(z + 1), w);
        }

        /// <summary>-1 on a crater's floor, 1 on its rim, 0 clear of all of them.</summary>
        static int Crater(Vector3 dir, int count, int seed)
        {
            for (int i = 0; i < count; i++)
            {
                // spread evenly by the golden angle, then nudged
                float y = 1f - 2f * (i + 0.5f) / count, round = i * 2.39996f + seed, flat = Mathf.Sqrt(1f - y * y);
                var at = new Vector3(Mathf.Cos(round) * flat, y, Mathf.Sin(round) * flat);
                float wide = 0.17f + 0.25f * Grain(i, seed, 3) * Grain(i, seed, 9);
                float d = (dir - at).magnitude;
                if (d < wide * 0.75f) return -1;
                if (d < wide * 1.2f) return 1;
            }
            return 0;
        }

        static Color EarthFace(Vector3 d, out float lift)
        {
            lift = 0f;
            if (Mathf.Abs(d.y) > 0.86f) return Pal.Hex("#EEF4F8");
            if (Field(d, 3.4f, 8) > 0.69f) return Pal.Hex("#E4ECF2");   // cloud
            float land = Field(d, 2.1f, 1) * 0.75f + Field(d, 4.8f, 2) * 0.25f;
            if (land < 0.53f) return land > 0.47f ? Pal.Hex("#3A86C8") : Pal.Hex("#2660A8");
            return Mathf.Abs(d.y) < 0.4f && Field(d, 3f, 3) > 0.58f ? Pal.Hex("#C9A866") : Pal.Hex("#4E9A4A");
        }

        static Color RockyFace(Vector3 d, out float lift)
        {
            int c = Crater(d, 26, 2);
            lift = c * 0.028f;
            if (c < 0) return Pal.Hex("#6E645C");
            if (c > 0) return Pal.Hex("#BCB0A4");
            return Field(d, 2.6f, 4) > 0.55f ? Pal.Hex("#8A7E74") : Pal.Hex("#9C9086");
        }

        static Color MoonFace(Vector3 d, out float lift)
        {
            int c = Crater(d, 18, 5);
            lift = c * 0.018f;
            if (c < 0) return Pal.Hex("#8E9094");
            if (c > 0) return Pal.Hex("#D8D8D6");
            return Field(d, 1.9f, 6) > 0.57f ? Pal.Hex("#73767E") : Pal.Hex("#B6B7B8");
        }

        static Color RedFace(Vector3 d, out float lift)
        {
            lift = 0f;
            if (Mathf.Abs(d.y) > 0.88f) return Pal.Hex("#F0E4DC");
            int c = Crater(d, 9, 11);
            lift = c * 0.018f;
            if (c < 0) return Pal.Hex("#8E3F26");
            if (c > 0) return Pal.Hex("#D9805A");
            float n = Field(d, 2.4f, 7);
            return n > 0.6f ? Pal.Hex("#94452C") : n < 0.38f ? Pal.Hex("#D07848") : Pal.Hex("#BC5A34");
        }

        static Color CloudFace(Vector3 d, out float lift)
        {
            lift = 0f;
            float n = Field(new Vector3(d.x, d.y * 3f + Field(d, 2f, 9) * 1.2f, d.z), 1.8f, 10);
            return n > 0.58f ? Pal.Hex("#F6E6BC") : n < 0.42f ? Pal.Hex("#C9984E") : Pal.Hex("#E2C07A");
        }

        static Color Banded(Vector3 d, string[] bands, float wobble)
        {
            float at = Mathf.Clamp01(d.y * 0.5f + 0.5f + (Field(d, 2.5f, 12) - 0.5f) * wobble);
            return Pal.Hex(bands[Mathf.Min((int)(at * bands.Length), bands.Length - 1)]);
        }

        static readonly string[] Jovian = { "#8E7462", "#C9A27C", "#EBD9B8", "#B0714A", "#F1E4C8", "#D7B088", "#A8623E", "#EFDFC0", "#C69A74", "#8E7462" };
        static readonly string[] Saturnine = { "#A89068", "#D8BC88", "#EBD5A4", "#C8A470", "#F2E2B6", "#D4B482", "#E8D09C", "#B89C72" };

        static Color GasFace(Vector3 d, out float lift)
        {
            lift = 0f;
            Vector3 off = d - new Vector3(0.45f, -0.34f, 0.83f).normalized;
            off.y *= 1.7f;
            float storm = off.magnitude;
            if (storm < 0.3f) return Pal.Hex("#B4432C");
            if (storm < 0.42f) return Pal.Hex("#F1E4C8");
            return Banded(d, Jovian, 0.09f);
        }

        static Color SaturnFace(Vector3 d, out float lift)
        {
            lift = 0f;
            return Banded(d, Saturnine, 0.04f);
        }

        static Color IceFace(Vector3 d, out float lift)
        {
            lift = 0f;
            if (Mathf.Abs(Field(d, 2.2f, 13) - 0.5f) < 0.035f) return Pal.Hex("#4E8CC0");   // cracks
            float n = Field(d, 2f, 14);
            return n > 0.58f ? Pal.Hex("#F0FAFF") : n < 0.4f ? Pal.Hex("#8CC4E4") : Pal.Hex("#BCE2F4");
        }

        static Color SunFace(Vector3 d, out float lift)
        {
            lift = 0f;
            float n = Field(d, 4.5f, 15);
            return n > 0.62f ? Pal.Hex("#FFE070") : n < 0.36f ? Pal.Hex("#E86010") : Pal.Hex("#FFA820");
        }
    }
}
