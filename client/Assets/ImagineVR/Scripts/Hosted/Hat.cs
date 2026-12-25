using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A silly hat on one thing of the world, as wide as the top of it. It drops onto it, sits a little askew, goes where the thing goes and leaves with a hop.
    /// It is drawn as if it were a part of the thing: in the same place, and moved by the same shader in the same way, so that a tree in the wind and a dog that sits down keep it on.
    /// </summary>
    public sealed class Hat : Sight
    {
        public static readonly string[] Kinds = { "party", "top", "propeller", "sombrero", "chef", "wizard" };
        public static string KindOf(uint seed) => Kinds[(int)(Chance(seed, 1) * Kinds.Length) % Kinds.Length];

        /// <summary>Seconds that it falls, wobbles after, and takes to leave.</summary>
        const float Falls = 0.45f, Wobbles = 1.4f, Leaves = 0.45f;

        static readonly int TintId = Shader.PropertyToID("_Tint"), AppearId = Shader.PropertyToID("_Appear"), MotionId = Shader.PropertyToID("_Motion"), SwayId = Shader.PropertyToID("_Sway");

        readonly World _world;
        readonly int _i;
        readonly string _kind;
        readonly float _askew, _way;
        readonly Mesh _mesh;
        readonly MeshRenderer _looks;
        readonly Vector3[] _shape, _facing, _verts, _normals;
        readonly int _spins;        // from this corner on it is the propeller
        readonly Vector2[] _sways;
        readonly MaterialPropertyBlock _props = new MaterialPropertyBlock();
        readonly Finder _finder;
        Crown _crown;
        Mesh _of;

        public Hat(World world, Effect of, Transform under) : base("Hat", under)
        {
            _world = world;
            _i = of.I;
            _finder = new Finder(world);
            _kind = KindOf(of.Seed);
            _askew = Mathf.Lerp(7f, 13f, Chance(of.Seed, 2)) * (Chance(of.Seed, 3) < 0.5f ? -1f : 1f);
            _way = Chance(of.Seed, 4) * 360f;
            MeshBuilder mb = Make(_kind, out _spins);
            _mesh = Own(mb.Build("Hat"));
            _mesh.MarkDynamic();
            (_shape, _facing, _verts, _normals) = (_mesh.vertices, _mesh.normals, _mesh.vertices, _mesh.normals);
            _sways = new Vector2[_shape.Length];
            _looks = Part("Hat", _mesh, world.Objects.LitMaterial);
            Speaks(1);
            Cues.Add(new Cue { At = Falls, Name = "plop", Volume = 0.14f, Pitch = Mathf.Lerp(0.9f, 1.15f, Chance(of.Seed, 5)) });
        }

        protected override bool Where(int who, out Vector3 at) { at = Rim; return On; }

        /// <summary>Whether there is a hat to be seen: not while the thing is not there, or in a hand.</summary>
        public bool On => _looks.enabled;
        /// <summary>The middle of its rim in the world, how wide it is there, and which way it stands up, but for being askew.</summary>
        public Vector3 Rim { get; private set; }
        public float Wide { get; private set; }
        public Vector3 Upright { get; private set; }

        public override void Show(float t, float length)
        {
            bool there = _finder.Find(_i, out Thing thing) && !thing.Held && !thing.Ridden && thing.Mesh != null;
            _looks.enabled = there;
            if (!there) return;
            if (_of != thing.Mesh)
            {
                _of = thing.Mesh;
                _crown = Crown.Of(thing);
                for (int k = 0; k < _sways.Length; k++) _sways[k] = new Vector2(_crown.Sway, 0f);
                _mesh.uv2 = _sways;
            }
            float r = _crown.Wide, high, flat = 1f, size = 1f, tilt = _askew, turn = _way;
            if (t < Falls)
            {
                float u = t / Falls;
                high = (1f - u * u) * (r * 2.5f + 0.3f);
                size = Pop(u * 1.6f);
                turn += (1f - u) * 200f;
            }
            else
            {
                float since = t - Falls;
                high = 0f;
                flat = 1f - 0.34f * Mathf.Exp(-since * 7f) * Mathf.Cos(since * 19f);
                if (since < Wobbles) tilt += 11f * Mathf.Exp(-since * 3.2f) * Mathf.Sin(since * 13f);
            }
            float ends = length - t;
            if (ends < Leaves)
            {
                float u = 1f - ends / Leaves;
                high = Mathf.Sin(u * Mathf.PI * 0.6f) * (r * 1.6f + 0.15f);
                size = 1f - u * u * u;
                turn += u * 260f;
            }
            float wide = r * size;
            Vector3 back = new Vector3(1f / thing.Scale.x, 1f / thing.Scale.y, 1f / thing.Scale.z);
            Quaternion up = Quaternion.FromToRotation(Vector3.up, _crown.Up) * Quaternion.AngleAxis(turn, Vector3.up) * Quaternion.AngleAxis(tilt, Vector3.right);
            Vector3 at = _crown.At + _crown.Up * high;
            Quaternion whirl = Quaternion.AngleAxis(t * 500f, Vector3.up);
            var squash = new Vector3(wide / Mathf.Sqrt(flat), wide * flat, wide / Mathf.Sqrt(flat));
            for (int k = 0; k < _shape.Length; k++)
            {
                Vector3 p = _shape[k], n = _facing[k];
                if (k >= _spins) (p, n) = (whirl * p, whirl * n);
                _verts[k] = Vector3.Scale(at + up * Vector3.Scale(p, squash), back);
                _normals[k] = Vector3.Scale(up * n, back);
            }
            _mesh.vertices = _verts;
            _mesh.normals = _normals;
            _mesh.RecalculateBounds();
            Bounds box = _mesh.bounds;
            box.Expand(1f);     // what the shader moves it by
            _mesh.bounds = box;
            _looks.transform.SetPositionAndRotation(thing.At, thing.Turn);
            _looks.transform.localScale = thing.Scale;
            (Rim, Wide, Upright) = (thing.At + thing.Turn * at, wide, thing.Turn * _crown.Up);
            thing.Moves(_props);
            _props.SetColor(TintId, Color.white);
            _looks.SetPropertyBlock(_props);
            Says(_world, t);
        }

        // ------------------------------------------------------------------ the thing that wears it

        /// <summary>One thing with a number, wherever the world has it: loose, alive, on its way, or standing with others of its group.</summary>
        public struct Thing
        {
            public int I;
            public string Of;
            public AssetDef Def;
            public Mesh Mesh;
            public Vector3 At, Scale;
            public Quaternion Turn;
            /// <summary>In somebody's hand, or what the wearer rides.</summary>
            public bool Held, Ridden;
            public Prop Prop;
            public Creature Creature;
            public Mover Mover;
            public Group Group;
            internal Renderer Looks;

            /// <summary>What its shader is told of how it moves.</summary>
            internal void Moves(MaterialPropertyBlock into)
            {
                if (Looks != null) { Looks.GetPropertyBlock(into); return; }
                into.Clear();
                into.SetFloat(AppearId, Group.Appear);
                into.SetVector(MotionId, Group.Motion);
                into.SetFloat(SwayId, Group.Sway);
            }
        }

        /// <summary>Finds a thing by its number again and again, and looks through everything only when it is not where it was.</summary>
        public sealed class Finder
        {
            readonly World _world;
            Prop _prop;
            Creature _creature;
            Mover _mover;
            Group _group;
            int _index;

            public Finder(World world) { _world = world; }

            public bool Find(int i, out Thing thing)
            {
                thing = default;
                if (i <= 0) return false;
                if (!Still(i)) Look(i);
                if (_prop != null) { thing = Of(_prop); return true; }
                if (_creature != null) { thing = Of(_creature); return thing.Creature.Up; }
                if (_mover != null) { thing = Of(_mover); thing.Ridden = _mover == _world.Ridden; return true; }
                if (_group != null) { thing = Of(_world, _group, _index); return true; }
                Vehicle ride = _world.Vehicle;
                if (ride == null || ride.HostedNumber != i) return false;
                (thing.I, thing.Ridden) = (i, true);
                return true;
            }

            bool Still(int i) =>
                _prop != null && _prop.Number == i || _creature != null && _creature.Number == i || _mover != null && _mover.Number == i ||
                _group != null && !_group.Removing && _index < _group.Items.Count && _group.Items[_index].Number == i;

            void Look(int i)
            {
                (_prop, _creature, _mover, _group) = (null, null, null, null);
                foreach (Prop p in _world.Props.All) if (p != null && p.Number == i) { _prop = p; return; }
                foreach (Creature c in Creature.All) if (c.Number == i && HostedState.Of(_world, c)) { _creature = c; return; }
                foreach (Group g in _world.Objects.Groups)
                {
                    int at = g.IndexOf(i);
                    if (at >= 0) { (_group, _index) = (g, at); return; }
                    foreach (GameObject extra in g.Extras) if (extra != null && extra.TryGetComponent(out Mover m) && m.Number == i) { _mover = m; return; }
                }
            }

            static Thing From(Transform at, Renderer looks, AssetDef def) =>
                new Thing { At = at.position, Turn = at.rotation, Scale = at.lossyScale, Looks = looks, Def = def, Mesh = def.Mesh };

            public static Thing Of(Prop p)
            {
                Thing thing = From(p.Visual, p.Visual.GetComponent<Renderer>(), p.Def);
                (thing.I, thing.Of, thing.Prop, thing.Held) = (p.Number, p.GroupId, p, p.Held);
                return thing;
            }

            public static Thing Of(Creature c)
            {
                Transform body = c.transform.Find("Visual");
                Thing thing = From(body, body.GetComponent<Renderer>(), c.Def);
                (thing.I, thing.Of, thing.Creature) = (c.Number, c.GroupId, c);
                return thing;
            }

            public static Thing Of(Mover m)
            {
                Thing thing = From(m.transform, m.GetComponent<Renderer>(), m.Def);
                (thing.I, thing.Mover) = (m.Number, m);
                return thing;
            }

            public static Thing Of(World world, Group g, int index)
            {
                Placement p = g.Items[index];
                return new Thing
                {
                    I = p.Number, Of = g.Id, Group = g, Def = g.Asset != null ? Library.FindAsset(g.Asset) : null, Mesh = p.Mesh, At = p.Grounded ? world.Objects.Foot(p.Position, p.OnWater) : p.Position,
                    Turn = p.Rotation, Scale = p.Scale * g.Scale
                };
            }
        }

        /// <summary>Where on a thing the hat sits, in metres from the thing's own middle and turned as it is: what is up there, how wide that is, and how much the wind moves it.</summary>
        public struct Crown
        {
            public Vector3 At, Up;
            public float Wide, Sway;

            static readonly List<Vector3> Verts = new List<Vector3>();
            static readonly List<Vector2> Uv = new List<Vector2>();
            static readonly List<int> Tris = new List<int>();

            public static Crown Of(in Thing thing) => Of(thing.Mesh, thing.Scale, Quaternion.Inverse(thing.Turn) * Vector3.up, thing.Def != null && thing.Def.Category is "animals" or "sea");

            /// <param name="up">Which way is up for the thing as it lies: the nearest of its six sides is taken, so that both apps take the same.</param>
            /// <param name="faces">It has a head, which is in front: whatever else sticks up, a tail or a sail, is not where a hat goes.</param>
            static Crown Of(Mesh mesh, Vector3 scale, Vector3 up, bool faces)
            {
                Vector3 a = new Vector3(Mathf.Abs(up.x), Mathf.Abs(up.y) + 0.05f, Mathf.Abs(up.z));
                up = a.y >= a.x && a.y >= a.z ? new Vector3(0f, Mathf.Sign(up.y), 0f) : a.x >= a.z ? new Vector3(Mathf.Sign(up.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(up.z));
                mesh.GetVertices(Verts);
                mesh.GetUVs(1, Uv);
                mesh.GetTriangles(Tris, 0);     // (the halos, which are the rest, stand on nothing)
                if (Tris.Count == 0) return new Crown { Up = up, Wide = 0.1f };
                Vector3 low = Vector3.one * float.MaxValue, high = -low;
                foreach (int k in Tris) (low, high) = (Vector3.Min(low, Vector3.Scale(Verts[k], scale)), Vector3.Max(high, Vector3.Scale(Verts[k], scale)));
                Vector3 size = high - low;
                Vector3 x = up.y != 0f || up.z != 0f ? Vector3.right : Vector3.up, z = up.y != 0f || up.x != 0f ? Vector3.forward : Vector3.up;
                float tall = Mathf.Abs(Vector3.Dot(size, up)), narrow = Mathf.Min(Vector3.Dot(size, x), Vector3.Dot(size, z)), all = Mathf.Max((tall + narrow) * 0.5f, 0.01f);
                float front = faces && up.y > 0f ? (low.z + high.z) * 0.5f : float.MinValue;
                float top = float.MinValue;
                foreach (int k in Tris) if (Verts[k].z * scale.z >= front) top = Mathf.Max(top, Vector3.Dot(Vector3.Scale(Verts[k], scale), up));

                // how wide the thing is up there, by its narrower side: a muzzle or a beak is under the rim, and not in the hat
                float deep = Mathf.Min(tall, all) * 0.14f, wide = 0f;
                Vector3 middle = Vector3.zero;
                float sway = 0f;
                for (int pass = 0; pass < 2; pass++)
                {
                    (Vector3 least, Vector3 most) = (Vector3.one * float.MaxValue, Vector3.one * float.MinValue);
                    int n = 0;
                    (middle, sway) = (Vector3.zero, 0f);
                    foreach (int k in Tris)
                    {
                        Vector3 p = Vector3.Scale(Verts[k], scale);
                        if (p.z < front || Vector3.Dot(p, up) < top - deep) continue;
                        (least, most) = (Vector3.Min(least, p), Vector3.Max(most, p));
                        middle += p;
                        if (Uv.Count == Verts.Count) sway += Uv[k].x;
                        n++;
                    }
                    middle /= n;
                    sway /= n;
                    float across = Mathf.Min(Vector3.Dot(most - least, x), Vector3.Dot(most - least, z)) * 0.5f, share = Mathf.Lerp(0.3f, 0.2f, Mathf.InverseLerp(1.5f, 5f, all));
                    wide = Mathf.Clamp(across * 1.15f, all * 0.11f, Mathf.Max(all * share, 0.05f));
                    deep = wide * 0.7f;
                }
                // what sticks up may be ears or horns with the head lower between them: it sits on what is under its own middle, and those stick out beside it
                middle += up * (top - Vector3.Dot(middle, up));
                Under(scale, middle, x, z, up, wide, front);
                // the middle of the head, which is not always the middle of what is highest: where most of it is up there
                (float best, int spot) = (float.MinValue, -1);
                for (int k = 0; k < Across * Across; k++)
                {
                    (int i, int j) = (k % Across - Reach, k / Across - Reach);
                    if (faces && i != 0) continue;     // (a head is the same on both sides, and between its ears)
                    if (i * i + j * j > 16 || float.IsNaN(Ground[k]) || Vector3.Dot(middle + x * (i * wide / 4f) + z * (j * wide / 4f), Vector3.forward) < front) continue;
                    float much = 0f;
                    for (int di = -2; di <= 2; di++) for (int dj = -2; dj <= 2; dj++) if (di * di + dj * dj <= 5) much += Mathf.Clamp(High(i + di, j + dj) / wide, -1f, 0f);
                    much -= 0.05f * (i * i + j * j);
                    if (much > best + 0.001f) (best, spot) = (much, k);
                }
                if (spot < 0) return new Crown { At = middle - up * (wide * 0.1f), Up = up, Wide = wide * 1.1f, Sway = sway };
                middle += x * ((spot % Across - Reach) * wide / 4f) + z * ((spot / Across - Reach) * wide / 4f);
                Under(scale, middle, x, z, up, wide, front);
                float on = float.IsNaN(Ground[Middle]) ? 0f : Ground[Middle];
                for (int k = 0; k < Below.Length; k++)
                {
                    Vector2 there = Spot(k, wide) * (4f / wide);
                    Below[k] = High(Mathf.RoundToInt(there.x), Mathf.RoundToInt(there.y));
                }
                // it leans with what it sits on, as far as both sides tell the same slope
                float xx = 0.3f, xz = 0f, zz = 0.3f, gx = 0f, gz = 0f;
                for (int k = 1; k < Below.Length; k++)
                {
                    if ((k - 1) % 8 >= 4) continue;
                    Vector2 there = Spot(k, wide);
                    float far = there.magnitude, one = Below[k] - on, other = Below[k + 4] - on;
                    if (!(Mathf.Abs(one) <= far && Mathf.Abs(other) <= far)) continue;     // (nor where there is nothing)
                    Vector2 way = there / far;
                    float slope = (one - other) / (2f * far);
                    (xx, xz, zz) = (xx + way.x * way.x, xz + way.x * way.y, zz + way.y * way.y);
                    (gx, gz) = (gx + slope * way.x, gz + slope * way.y);
                }
                float det = xx * zz - xz * xz;
                Vector2 lean = Vector2.ClampMagnitude(new Vector2(zz * gx - xz * gz, xx * gz - xz * gx) / det, Leans);
                // and goes down over what is narrower than it is, until the rim is on it all round, more or less
                int sides = 0;
                for (int k = 9; k < Below.Length; k++)
                {
                    float down = float.IsNegativeInfinity(Below[k]) ? wide : on + Vector2.Dot(lean, Spot(k, wide)) - Below[k];
                    if (down >= wide * -0.35f) Downs[sides++] = Mathf.Clamp(down, 0f, wide * 0.6f);     // (else it is an ear)
                }
                System.Array.Sort(Downs, 0, sides);
                // three sides of it carry a hat
                float sinks = 0f;
                for (int k = 0; k < Mathf.Min(sides, 3); k++) sinks += Downs[k] / Mathf.Min(sides, 3);
                Vector3 upright = (up - x * lean.x - z * lean.y).normalized;
                // (it sits askew, and the side that is up is not to show what is under it)
                return new Crown { At = middle + up * on - upright * (sinks + wide * 0.16f), Up = upright, Wide = wide * 1.1f, Sway = sway };
            }

            /// <summary>How steep it may lean, as a slope.</summary>
            const float Leans = 0.5f;
            /// <summary>How high the thing is under and round a hat, from the middle's own height, in steps of a quarter of its width. NaN where nothing is.</summary>
            const int Reach = 7, Across = Reach * 2 + 1, Middle = Reach * Across + Reach;
            static readonly float[] Ground = new float[Across * Across];
            /// <summary>The same under the middle, at eight spots halfway to the rim, and at eight at the rim.</summary>
            static readonly float[] Below = new float[17], Downs = new float[8];

            static float High(int i, int j)
            {
                if (Mathf.Abs(i) > Reach || Mathf.Abs(j) > Reach) return float.NegativeInfinity;
                float high = Ground[(j + Reach) * Across + i + Reach];
                return float.IsNaN(high) ? float.NegativeInfinity : high;
            }

            static Vector2 Spot(int k, float wide)
            {
                if (k == 0) return Vector2.zero;
                float a = (k - 1) % 8 * Mathf.PI / 4f, r = wide * (k < 9 ? 0.5f : 1f);
                return new Vector2(Mathf.Round(Mathf.Cos(a) * r * 4f / wide), Mathf.Round(Mathf.Sin(a) * r * 4f / wide)) * (wide / 4f);
            }

            static void Under(Vector3 scale, Vector3 middle, Vector3 x, Vector3 z, Vector3 up, float wide, float front)
            {
                for (int k = 0; k < Ground.Length; k++) Ground[k] = float.NaN;
                float step = wide / 4f;
                for (int t = 0; t + 2 < Tris.Count; t += 3)
                {
                    Vector3 a = Vector3.Scale(Verts[Tris[t]], scale), b = Vector3.Scale(Verts[Tris[t + 1]], scale), c = Vector3.Scale(Verts[Tris[t + 2]], scale);
                    if (a.z < front && b.z < front && c.z < front) continue;
                    (a, b, c) = ((a - middle) / step, (b - middle) / step, (c - middle) / step);
                    float ax = Vector3.Dot(a, x), az = Vector3.Dot(a, z), bx = Vector3.Dot(b, x), bz = Vector3.Dot(b, z), cx = Vector3.Dot(c, x), cz = Vector3.Dot(c, z);
                    int i0 = Mathf.Max(-Reach, Mathf.CeilToInt(Mathf.Min(ax, Mathf.Min(bx, cx)) - 0.001f)), i1 = Mathf.Min(Reach, Mathf.FloorToInt(Mathf.Max(ax, Mathf.Max(bx, cx)) + 0.001f));
                    int j0 = Mathf.Max(-Reach, Mathf.CeilToInt(Mathf.Min(az, Mathf.Min(bz, cz)) - 0.001f)), j1 = Mathf.Min(Reach, Mathf.FloorToInt(Mathf.Max(az, Mathf.Max(bz, cz)) + 0.001f));
                    float area = (bx - ax) * (cz - az) - (cx - ax) * (bz - az);
                    if (i0 > i1 || j0 > j1 || Mathf.Abs(area) < 1e-7f) continue;     // (it stands upright)
                    float ah = Vector3.Dot(a, up) * step, bh = Vector3.Dot(b, up) * step, ch = Vector3.Dot(c, up) * step;
                    for (int j = j0; j <= j1; j++)
                        for (int i = i0; i <= i1; i++)
                        {
                            float v = ((i - ax) * (cz - az) - (cx - ax) * (j - az)) / area, w = ((bx - ax) * (j - az) - (i - ax) * (bz - az)) / area;
                            if (v < -0.001f || w < -0.001f || v + w > 1.001f) continue;
                            int k = (j + Reach) * Across + i + Reach;
                            float high = ah + (bh - ah) * v + (ch - ah) * w;
                            if (!(Ground[k] >= high)) Ground[k] = high;
                        }
                }
            }
        }

        // ------------------------------------------------------------------ how they are made: one unit wide inside, the rim at nought

        static MeshBuilder Make(string kind, out int spins)
        {
            var mb = new MeshBuilder().NoSway();
            spins = int.MaxValue;
            // nobody looks up into it
            mb.Col("#3A2E3F").Disc(V(0f, 0.1f, 0f), 0.98f, 12, true);
            switch (kind)
            {
                case "party":
                {
                    string[] rings = { "#FF5D8F", "#FFD23F", "#FF5D8F", "#3BCEAC", "#FF5D8F" };
                    for (int k = 0; k < rings.Length; k++) mb.Col(rings[k]).Cyl(V(0f, k * 0.56f, 0f), 1f - k * 0.19f, 1f - (k + 1) * 0.19f, 0.56f, 12, false);
                    mb.Col("#FFF4D6").Torus(V(0f, 0.03f, 0f), 1f, 0.11f, 12, 5);
                    mb.Col("#FFD23F").Blob(V(0f, 2.9f, 0f), 0.36f, 0.25f, 3, 1);
                    break;
                }
                case "top":
                    mb.Col("#26242E").Cyl(V(0f, -0.04f, 0f), 1.75f, 1.75f, 0.12f, 16).Cyl(V(0f, 0.08f, 0f), 0.98f, 1.2f, 1.95f, 14);
                    mb.Col("#E63946").Cyl(V(0f, 0.08f, 0f), 1.03f, 1.07f, 0.42f, 14, false);
                    mb.Col("#FFD23F").BevelBox(V(0f, 0.3f, 1.08f), V(0.42f, 0.34f, 0.1f), 0.04f);
                    break;
                case "propeller":
                {
                    string[] wedge = { "#E63946", "#FFD23F", "#2A9D8F", "#3A86FF" };
                    for (int k = 0; k < 12; k++)
                        for (int ring = 0; ring < 4; ring++)
                        {
                            float a0 = k * Mathf.PI / 6f, a1 = (k + 1) * Mathf.PI / 6f, e0 = ring * Mathf.PI / 8f, e1 = (ring + 1) * Mathf.PI / 8f;
                            Vector3 P(float a, float e) => V(Mathf.Cos(a) * Mathf.Cos(e) * 1.05f, Mathf.Sin(e) * 0.95f, Mathf.Sin(a) * Mathf.Cos(e) * 1.05f);
                            mb.Col(wedge[k / 3 % 4]);
                            if (ring < 3) mb.Quad(P(a0, e0), P(a1, e0), P(a1, e1), P(a0, e1), P((a0 + a1) / 2f, (e0 + e1) / 2f));
                            else mb.Tri(P(a0, e0), P(a1, e0), V(0f, 0.95f, 0f), Vector3.up);
                        }
                    mb.Col("#3A86FF").Push(V(0f, 0.02f, 0.95f), V(8f, 0f, 0f), V(1f, 0.1f, 1f)).Sphere(Vector3.zero, V(0.8f, 1f, 0.75f), 1).Pop();
                    mb.Col("#F1F1F1").Cyl(V(0f, 0.9f, 0f), 0.07f, 0.07f, 0.42f, 6);
                    spins = Corners(mb);
                    mb.Col("#FF5D8F").Sphere(V(0f, 1.34f, 0f), 0.14f, 0);
                    foreach (float s in new[] { -1f, 1f }) mb.Col(s < 0f ? "#FFD23F" : "#E63946").Push(V(s * 0.6f, 1.34f, 0f), V(s * 22f, 0f, 0f)).BevelBox(Vector3.zero, V(1f, 0.05f, 0.34f), 0.02f).Pop();
                    break;
                }
                case "sombrero":
                    mb.Col("#E9B949").Lathe(Vector3.zero, new[] { new Vector2(0.9f, 0f), new Vector2(1.9f, -0.12f), new Vector2(2.6f, 0.2f), new Vector2(2.75f, 0.55f), new Vector2(2.55f, 0.32f), new Vector2(1.85f, 0.04f), new Vector2(1.02f, 0.14f) }, 18);
                    mb.Col("#E9B949").Cyl(V(0f, 0f, 0f), 1.05f, 0.62f, 1.15f, 14).Dome(V(0f, 1.15f, 0f), 0.62f, 0.32f, 14, 3);
                    mb.Col("#D62839").Cyl(V(0f, 0.12f, 0f), 1.06f, 0.95f, 0.28f, 14, false);
                    for (int k = 0; k < 10; k++) mb.Col(k % 2 == 0 ? "#2A9D8F" : "#D62839").Sphere(V(Mathf.Cos(k * Mathf.PI / 5f) * 2.72f, 0.5f, Mathf.Sin(k * Mathf.PI / 5f) * 2.72f), 0.15f, 0);
                    break;
                case "chef":
                    mb.Col("#FFFFFF").Cyl(V(0f, 0f, 0f), 1.03f, 1.1f, 0.85f, 14, false);
                    mb.Shade(0.06f).Col("#FFFFFF");
                    for (int k = 0; k < 6; k++) mb.Sphere(V(Mathf.Cos(k * Mathf.PI / 3f) * 0.72f, 1.2f, Mathf.Sin(k * Mathf.PI / 3f) * 0.72f), V(0.66f, 0.58f, 0.66f), 1);
                    mb.Sphere(V(0f, 1.5f, 0f), V(0.85f, 0.5f, 0.85f), 1);
                    break;
                default:
                    mb.Col("#5B3FA8").Lathe(Vector3.zero, new[] { new Vector2(0.95f, 0.02f), new Vector2(1.95f, -0.06f), new Vector2(1.9f, 0.05f), new Vector2(1.02f, 0.14f) }, 16);
                    mb.Col("#6A4BC4").Cyl(V(0f, 0.05f, 0f), 1.02f, 0.62f, 1.25f, 12, false);
                    mb.Push(V(0f, 1.3f, 0f), V(14f, 0f, 0f)).Cyl(Vector3.zero, 0.64f, 0.3f, 0.95f, 12, false).Push(V(0f, 0.94f, 0f), V(34f, 0f, 0f)).Cone(Vector3.zero, 0.31f, 0.95f, 10).Pop().Pop();
                    mb.Col("#FFD23F").Cyl(V(0f, 0.1f, 0f), 1.05f, 0.97f, 0.24f, 12, false);
                    foreach (Vector3 star in new[] { V(0.35f, 0.85f, 0.78f), V(-0.62f, 0.7f, 0.62f), V(0.1f, 1.7f, 0.68f), V(-0.55f, 1.0f, -0.62f), V(0.7f, 0.75f, -0.45f), V(0.6f, 1.5f, -0.1f) })
                        mb.Sphere(star, 0.12f, 0);
                    break;
            }
            return mb;
        }

        /// <summary>How many corners there are by now.</summary>
        static int Corners(MeshBuilder mb) => mb.TriangleCount * 3;
    }
}
