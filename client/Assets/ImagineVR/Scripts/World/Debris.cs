using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The pieces of things that broke. They are not props: nothing counts them, grabs them or
    /// trips over them, and a game's rules never hear of them. There are never more than MaxPieces,
    /// the oldest giving way to the newest, and all of them are one mesh and one draw, written only
    /// while something is still moving. They bounce off what is solid, lie a while, and shrink away.
    /// </summary>
    public sealed class Debris
    {
        public const int MaxPieces = 48;
        const int BoxVerts = 24, BoxIndices = 36;

        struct Piece
        {
            public bool Alive, Still;
            public string Group;
            public Vector3 At, Velocity, Half, Axis;
            public Quaternion Turn;
            public float Spin, Age, Life;
            public Color Color;
        }

        // the six faces of a box: which way each looks, and the two sides that span it
        static readonly Vector3[] Out = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        static readonly List<Color> Paint = new List<Color>();

        readonly World _world;
        readonly Piece[] _pieces = new Piece[MaxPieces];
        readonly Vector3[] _verts = new Vector3[MaxPieces * BoxVerts], _normals = new Vector3[MaxPieces * BoxVerts];
        readonly Color[] _colors = new Color[MaxPieces * BoxVerts];
        Mesh _mesh;
        MeshRenderer _renderer;
        ParticleSystem _dust;
        int _next;
        bool _dirty;

        /// <summary>How many pieces are lying or flying about.</summary>
        public int Count { get; private set; }

        public Debris(World world) { _world = world; }

        void Make()
        {
            var go = new GameObject("Debris");
            go.transform.SetParent(_world.transform, false);
            _mesh = _world.Own(new Mesh { name = "Debris" });
            _mesh.MarkDynamic();
            _mesh.vertices = _verts;
            _mesh.normals = _normals;
            _mesh.colors = _colors;
            _mesh.uv = _mesh.uv2 = new Vector2[_verts.Length];      // no glow, no sway
            var tris = new int[MaxPieces * BoxIndices];
            for (int f = 0, t = 0; f < MaxPieces * 6; f++)
            {
                int a = f * 4;
                tris[t++] = a; tris[t++] = a + 1; tris[t++] = a + 2;
                tris[t++] = a; tris[t++] = a + 2; tris[t++] = a + 3;
            }
            _mesh.triangles = tris;
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = _world.Objects.LitMaterial;
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _dust = Fx.Stream("Fx_debris", go.transform, 120);
        }

        /// <summary>
        /// Something filling `where` breaks up: pieces in its own colours, cut as its material breaks
        /// (shards, splinters, lumps), and a cloud of dust. `push` is how it was moving.
        /// </summary>
        public void Break(string group, string kind, Bounds where, AssetDef def, Color tint, Vector3 push)
        {
            if (_mesh == null) Make();
            float size = Mathf.Clamp(where.size.magnitude, 0.1f, 12f);
            int pieces = Mathf.Clamp(Mathf.RoundToInt(4f + size * 2f), 5, 10);
            Paint.Clear();
            Mesh skin = def != null ? def.Mesh : null;
            if (skin != null && skin.isReadable) skin.GetColors(Paint);
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (linear) tint = tint.linear;
            Color plain = Material(kind);
            if (linear) plain = plain.linear;
            for (int i = 0; i < pieces; i++)
            {
                Vector3 offset = Vector3.Scale(Random.insideUnitSphere * 0.45f, where.size);
                float s = Mathf.Clamp(size * Random.Range(0.07f, 0.16f), 0.03f, 0.7f);
                Vector3 half;
                switch (kind)
                {
                    case "glass": half = new Vector3(s, Mathf.Min(s * 0.12f, 0.02f), s * Random.Range(0.4f, 0.9f)); break;
                    case "wood": case "crate": half = new Vector3(s * 0.35f, s * 0.15f, s * Random.Range(1f, 1.6f)); break;
                    case "metal": half = new Vector3(s, s * 0.15f, s * Random.Range(0.6f, 1f)); break;
                    default: half = new Vector3(s * Random.Range(0.6f, 1f), s * Random.Range(0.45f, 0.8f), s * Random.Range(0.6f, 1f)); break;
                }
                Color own = Paint.Count > 0 ? Paintwork.Tinted(Paint[Random.Range(0, Paint.Count)], tint) : plain;
                Color c = Color.Lerp(own, plain, Paint.Count == 0 || kind == "any" ? 0f : kind == "glass" ? 0.6f : 0.3f) * Random.Range(0.85f, 1.1f);
                c.a = 1f;
                _pieces[_next] = new Piece
                {
                    Alive = true, Group = group, At = where.center + offset, Turn = Random.rotation, Half = half, Color = c,
                    Velocity = push + (offset.sqrMagnitude > 0.0001f ? offset.normalized : Vector3.up) * Random.Range(1.2f, 3.5f) + Vector3.up * Random.Range(0.8f, 2.2f),
                    Axis = Random.onUnitSphere, Spin = Random.Range(180f, 720f), Life = Random.Range(4f, 7f),
                };
                _next = (_next + 1) % MaxPieces;
            }
            Color dust = Color.Lerp(kind == "glass" ? Color.white : Material(kind), new Color(0.8f, 0.76f, 0.7f), 0.6f);
            dust.a = kind == "glass" ? 0.25f : 0.5f;
            for (int i = 0; i < 12; i++)
                _dust.Emit(new ParticleSystem.EmitParams
                {
                    position = where.center + Vector3.Scale(Random.insideUnitSphere * 0.5f, where.size), velocity = Random.insideUnitSphere * 0.8f + Vector3.up * 0.3f,
                    startColor = dust, startSize = Mathf.Clamp(size * Random.Range(0.2f, 0.4f), 0.1f, 1.8f), startLifetime = Random.Range(0.6f, 1.3f),
                }, 1);
            _renderer.enabled = true;
            _dirty = true;
        }

        static Color Material(string kind)
        {
            switch (kind)
            {
                case "glass": return new Color(0.75f, 0.9f, 1f);
                case "stone": return new Color(0.6f, 0.58f, 0.55f);
                case "metal": return new Color(0.55f, 0.58f, 0.62f);
                case "any": return new Color(0.62f, 0.58f, 0.52f);
                default: return new Color(0.6f, 0.42f, 0.25f);
            }
        }

        /// <summary>The pieces of one group go: it was reset or removed.</summary>
        public void Sweep(string id)
        {
            if (Count == 0 && !_dirty || string.IsNullOrEmpty(id)) return;
            for (int i = 0; i < MaxPieces; i++)
            {
                string g = _pieces[i].Group;
                if (!_pieces[i].Alive || g == null || g != id && !(g.Length > id.Length && g[id.Length] == '.' && g.StartsWith(id, System.StringComparison.Ordinal))) continue;
                _pieces[i].Alive = false;
                _dirty = true;
            }
        }

        public void Clear()
        {
            for (int i = 0; i < MaxPieces; i++) _pieces[i].Alive = false;
            _dirty = true;
        }

        public void Tick(float dt)
        {
            if (_mesh == null || Count == 0 && !_dirty) return;
            Count = 0;
            float gravity = 9.81f * _world.Props.Gravity;
            for (int i = 0; i < MaxPieces; i++)
            {
                if (!_pieces[i].Alive) continue;
                ref Piece p = ref _pieces[i];
                p.Age += dt;
                if (p.Age >= p.Life) { p.Alive = false; _dirty = true; continue; }
                Count++;
                if (p.Life - p.Age < Shrink) _dirty = true;
                if (p.Still) continue;
                _dirty = true;
                Fly(ref p, dt, gravity);
            }
            if (!_dirty) return;
            _dirty = false;
            Write();
        }

        const float Shrink = 0.6f;

        void Fly(ref Piece p, float dt, float gravity)
        {
            p.Velocity += Vector3.down * (gravity * dt);
            Vector3 step = p.Velocity * dt;
            float far = step.magnitude, thick = Mathf.Min(p.Half.x, p.Half.y);
            p.Turn = Quaternion.AngleAxis(p.Spin * dt, p.Axis) * p.Turn;
            Vector3 normal = Vector3.up;
            bool met = false;
            // what is solid and still turns it back; living and loose things it falls past
            if (far > 1e-5f && Physics.Raycast(p.At, step / far, out RaycastHit hit, far + thick, ~0, QueryTriggerInteraction.Ignore) && hit.rigidbody == null && !(hit.collider is CharacterController))
            {
                met = true;
                normal = hit.normal;
                p.At = hit.point + normal * thick;
            }
            else p.At += step;
            float ground = _world.Terrain.HasGround || _world.Structures.Active ? _world.SurfaceHeight(p.At.x, p.At.z) : float.NegativeInfinity;
            if (p.At.y < ground + thick) { met = true; normal = Vector3.up; p.At.y = ground + thick; }
            if (!met) return;
            float into = Vector3.Dot(p.Velocity, normal);
            if (into < 0f) p.Velocity -= normal * (into * 1.3f);
            p.Velocity *= 0.6f;
            p.Spin *= 0.5f;
            if (normal.y < 0.5f || p.Velocity.sqrMagnitude > 0.25f) return;
            // at rest it lies on its flat side
            p.Still = true;
            p.Turn = Quaternion.FromToRotation(p.Turn * Vector3.up, normal) * p.Turn;
            p.At += normal * (p.Half.y - thick + 0.003f);
        }

        void Write()
        {
            var bounds = new Bounds();
            bool any = false;
            for (int i = 0; i < MaxPieces; i++)
            {
                int v = i * BoxVerts;
                if (!_pieces[i].Alive)
                {
                    for (int k = 0; k < BoxVerts; k++) _verts[v + k] = Vector3.zero;
                    continue;
                }
                ref Piece p = ref _pieces[i];
                Vector3 half = p.Half * Mathf.Clamp01((p.Life - p.Age) / Shrink);
                for (int f = 0; f < 6; f++)
                {
                    Vector3 o = Out[f], a = new Vector3(o.y, o.z, o.x), b = Vector3.Cross(o, a);
                    Vector3 n = p.Turn * o;
                    Vector3 middle = p.At + p.Turn * Vector3.Scale(o, half), u = p.Turn * Vector3.Scale(a, half), w = p.Turn * Vector3.Scale(b, half);
                    _verts[v] = middle - u - w;
                    _verts[v + 1] = middle + u - w;
                    _verts[v + 2] = middle + u + w;
                    _verts[v + 3] = middle - u + w;
                    for (int k = 0; k < 4; k++, v++) { _normals[v] = n; _colors[v] = p.Color; }
                }
                var room = new Bounds(p.At, Vector3.one * (p.Half.magnitude * 2f));
                if (any) bounds.Encapsulate(room); else bounds = room;
                any = true;
            }
            _renderer.enabled = any;
            if (!any) return;
            _mesh.SetVertices(_verts);
            _mesh.SetNormals(_normals);
            _mesh.SetColors(_colors);
            _mesh.bounds = bounds;
        }
    }
}
