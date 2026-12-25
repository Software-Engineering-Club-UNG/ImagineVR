using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A trail of fireflies along the ground to a spot. A few of them fly ahead and light the others up as they pass, which then fade; where it leads to, some circle.
    /// With one point alone they rise over it in a tall column instead, to be seen over what is in the way. One mesh, moved here in each frame.
    /// </summary>
    public sealed class Fireflies : Sight
    {
        const int Most = 44, Circling = 10, Leading = 5, Rising = 28;
        /// <summary>Metres between two of the trail, if they are enough for it; how fast the ones ahead fly; and how high the column is.</summary>
        const float Between = 0.34f, Pace = 2.6f, Tall = 2.5f;
        /// <summary>How big one is, the light close round it, and the shine further out.</summary>
        const float Body = 0.013f, Core = 0.05f, Halo = 0.15f, Lantern = 5f;

        static readonly Color Warm = new Color(1f, 0.78f, 0.2f), Green = new Color(0.78f, 1f, 0.3f);

        static readonly int BrightId = Shader.PropertyToID("_ImBright");

        struct Fly
        {
            public Vector3 At, Sway;
            public float Phase, Size, Along;
            public Color Of;
        }

        readonly List<Fly> _flies = new List<Fly>();
        readonly List<Vector3> _way = new List<Vector3>();
        readonly List<float> _run = new List<float>();
        readonly float _long;
        readonly uint _seed;
        readonly Mesh _mesh;
        readonly Vector3[] _verts, _body;
        readonly Color[] _colors, _paint;
        readonly int _each;     // corners of one body
        readonly Vector3 _spot;

        public bool Beacon => _way.Count == 1;
        /// <summary>How many there are, for the tests.</summary>
        public int Flies => _flies.Count;

        public Fireflies(World world, Effect of, Transform under) : base("Fireflies", under)
        {
            _seed = of.Seed;
            foreach (Vector3 p in of.Points)
            {
                if (_way.Count > 0) _long += Vector3.Distance(_way[_way.Count - 1], p);
                _way.Add(p);
                _run.Add(_long);
            }
            _spot = _way[_way.Count - 1];
            int n = 0;
            if (!Beacon)
            {
                int trail = Mathf.Clamp(Mathf.CeilToInt(_long / Between), 3, Most);
                for (int k = 0; k < trail; k++, n++)
                {
                    float along = _long * (k + 0.5f) / trail;
                    Vector3 at = On(along, out Vector3 way);
                    at += new Vector3(-way.z, 0f, way.x) * Mathf.Lerp(-0.22f, 0.22f, Chance(of.Seed, n * 7));
                    // the way is straight from one point to the next, and the ground between them is not
                    at.y = Mathf.Max(at.y, Floor(world, at, out _)) + Mathf.Lerp(0.22f, 0.62f, Chance(of.Seed, n * 7 + 1));
                    Add(at, along, n);
                }
                for (int k = 0; k < Leading; k++, n++) Add(Vector3.zero, k * 0.16f, n);
            }
            for (int k = 0, many = Beacon ? Rising : Circling; k < many; k++, n++) Add(_spot, (k + 0.5f) / many, n);
            if (Beacon)
            {
                Add(_spot + Vector3.up * (Tall + 0.2f), 0f, n);
                Fly lantern = _flies[n];
                (lantern.Size, lantern.Of) = (Lantern, Warm);
                _flies[n] = lantern;
            }

            var mb = new MeshBuilder();
            foreach (Fly f in _flies)
            {
                mb.Col(f.Of).Emit(1f);
                for (int k = 0; k < 8; k++)
                {
                    Vector3 x = V(k % 2 == 0 ? Body : -Body, 0f, 0f), y = V(0f, k / 2 % 2 == 0 ? Body : -Body, 0f), z = V(0f, 0f, k / 4 == 0 ? Body : -Body);
                    mb.Tri(x, y, z, x + y + z);
                }
            }
            foreach (Fly f in _flies) mb.Glow(Vector3.zero, Core * f.Size, Color.Lerp(f.Of, Color.white, 0.5f)).Glow(Vector3.zero, Halo * f.Size, f.Of * 0.55f);
            _mesh = Own(mb.Build("Fireflies"));
            _mesh.MarkDynamic();
            _verts = _mesh.vertices;
            _colors = _mesh.colors;
            _body = _mesh.vertices;
            _paint = _mesh.colors;
            _each = _verts.Length / _flies.Count - 8;
            // where it can be: all of the way, and as high as they get
            var box = new Bounds(_spot + Vector3.up * (Beacon ? Tall * 0.5f : 0.8f), new Vector3(2f, Beacon ? Tall + 1f : 2f, 2f));
            foreach (Vector3 p in _way) box.Encapsulate(new Bounds(p + Vector3.up * 0.5f, new Vector3(2f, 3f, 2f)));
            foreach (Fly f in _flies) box.Encapsulate(f.At);
            Part("Flies", _mesh, world.Objects.LitMaterial, world.Objects.GlowMaterial);
            _mesh.bounds = box;
        }

        void Add(Vector3 at, float along, int n)
        {
            _flies.Add(new Fly
            {
                At = at, Along = along, Phase = Chance(_seed, n * 7 + 2) * Mathf.PI * 2f, Size = Mathf.Lerp(0.75f, 1.25f, Chance(_seed, n * 7 + 3)),
                Sway = new Vector3(Mathf.Lerp(0.04f, 0.11f, Chance(_seed, n * 7 + 4)), Mathf.Lerp(0.04f, 0.1f, Chance(_seed, n * 7 + 5)), Mathf.Lerp(0.5f, 1.1f, Chance(_seed, n * 7 + 6))),
                Of = Color.Lerp(Warm, Green, Chance(_seed, n * 11 + 400))
            });
        }

        /// <summary>The point so many metres along the way, and which way it goes there.</summary>
        Vector3 On(float along, out Vector3 way)
        {
            int k = 1;
            while (k < _way.Count - 1 && _run[k] < along) k++;
            Vector3 from = _way[k - 1], to = _way[k];
            way = to - from;
            way.y = 0f;
            way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.forward;
            return Vector3.Lerp(from, to, Mathf.InverseLerp(_run[k - 1], _run[k], along));
        }

        public override void Show(float t, float length)
        {
            // the first flight ends a moment after the last of the trail; after it they come again, for whoever looked away
            float flight = Mathf.Clamp(_long / Pace, 1.2f, 4.5f), round = flight + 2.2f, fades = Mathf.Min(2.5f, length * 0.3f), ends = length - t;
            float flown = Mathf.Repeat(t, round), ahead = flown / flight * _long;
            int trail = Beacon ? 0 : _flies.Count - Leading - Circling;
            // by day it takes more of it to be seen
            float shine = 1f + 1.1f * Shader.GetGlobalFloat(BrightId);
            for (int i = 0; i < _flies.Count; i++)
            {
                Fly f = _flies[i];
                float glow, beat = 0.86f + 0.14f * Mathf.Sin(t * 1.7f + f.Phase);     // (slow, and never out)
                Vector3 at;
                if (i < trail)
                {
                    float u = f.Along / _long, since = t - u * flight, passed = Mathf.Repeat(since, round);
                    float before = since > round ? Lit(passed + round) : 0f;
                    // it goes out from the wearer's end, so that the last of it still points there
                    glow = since < 0f ? 0f : Mathf.Lerp(before, Lit(passed), Ease(passed / 0.35f)) * Ease(ends / (fades * 0.5f) - (1f - u));
                    at = f.At + Sways(f, t);
                }
                else if (!Beacon && i < trail + Leading)
                {
                    float along = Mathf.Clamp(ahead - f.Along * 1.6f, 0f, _long);
                    at = On(along, out Vector3 way) + Vector3.up * 0.45f + Sways(f, t * 1.8f) * 1.4f;
                    at += new Vector3(-way.z, 0f, way.x) * (Mathf.Sin(t * 2.3f + f.Phase) * 0.16f);
                    glow = Ease(flown / 0.4f) * Ease((flight + 0.5f - flown) / 0.5f) * Ease(ends / 0.6f);
                }
                else if (Beacon && i == _flies.Count - 1)
                {
                    // a light over the spot, which the others rise to
                    at = f.At + Vector3.up * (Mathf.Sin(t * 0.9f) * 0.08f);
                    glow = Ease(t / 1.2f) * Ease(ends / fades);
                }
                else if (Beacon)
                {
                    float up = Mathf.Repeat(f.Along + t * 0.075f, 1f), turn = f.Phase + t * 0.7f + up * 5f, wide = Mathf.Lerp(0.5f, 0.12f, up);
                    at = _spot + new Vector3(Mathf.Cos(turn) * wide, 0.15f + up * Tall, Mathf.Sin(turn) * wide);
                    glow = Ease(up / 0.12f) * Ease((1f - up) / 0.25f) * Ease(t / 0.8f - up * 0.4f) * Ease(ends / fades);
                }
                else
                {
                    float turn = f.Phase + t * 0.9f, wide = Mathf.Lerp(0.18f, 0.42f, f.Along);
                    at = _spot + new Vector3(Mathf.Cos(turn) * wide, 0.25f + f.Along * 0.95f, Mathf.Sin(turn) * wide) + Sways(f, t);
                    glow = Ease((t - flight * 0.85f) / 1f) * Ease(ends / 0.9f);
                }
                Draw(i, f, at, glow * beat, shine);
            }
            _mesh.vertices = _verts;
            _mesh.colors = _colors;
        }

        /// <summary>How bright one of the trail is, so long after the ones ahead went by.</summary>
        static float Lit(float passed) => Mathf.Lerp(0.34f, 1f, Mathf.Exp(-passed * 0.9f));

        static Vector3 Sways(in Fly f, float t) =>
            new Vector3(Mathf.Sin(t * f.Sway.z + f.Phase) * f.Sway.x, Mathf.Sin(t * f.Sway.z * 1.3f + f.Phase * 2f) * f.Sway.y, Mathf.Cos(t * f.Sway.z * 0.8f + f.Phase) * f.Sway.x);

        void Draw(int i, in Fly f, Vector3 at, float glow, float shine)
        {
            float size = f.Size * Ease(glow * 2.5f);
            for (int k = i * _each, end = k + _each; k < end; k++) _verts[k] = at + _body[k] * size;
            for (int k = _flies.Count * _each + i * 8, end = k + 8; k < end; k++)
            {
                _verts[k] = at;
                _colors[k] = _paint[k] * (glow * shine);
            }
        }
    }
}
