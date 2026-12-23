using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace ImagineVR
{
    public enum GroundEdit { Dig, Raise, Flatten, Smooth, Crater }

    public sealed partial class TerrainData
    {
        public const float MostMoved = 8f;          // how far from the ground as made any point may be taken
        public const float CraterDeepest = 1.2f;    // and no number of explosions digs further than this
        public const int MaxCraters = 64;

        [StructLayout(LayoutKind.Sequential)]
        struct GroundVertex { public Vector3 Position, Normal; public Color Color; }

        float[] _madeHeights, _scratch;             // the ground as generated, kept from the first edit on
        Color[] _madeColors;
        GroundVertex[] _buffer;
        Mesh _laidOut;                              // the mesh already given a vertex layout that takes part uploads
        readonly List<Vector3> _craters = new List<Vector3>();   // x, z, radius

        public bool Sculpted => _madeHeights != null;
        /// <summary>The changes made to this ground since it was made, in order, for a save: mode, x, z, radius, depth.</summary>
        public readonly List<float[]> Journal = new List<float[]>();
        public const int MaxJournal = 160;

        /// <summary>The finest thing the grid can show at this point: the width of its cell there.</summary>
        public float Spacing(float x, float z)
        {
            int i = Cell(x), j = Cell(z);
            return Mathf.Max(Coords[i + 1] - Coords[i], Coords[j + 1] - Coords[j]);
        }

        /// <summary>Room for one more crater here? Not on top of another, and only so many to a ground.</summary>
        public bool TakeCrater(float x, float z, float radius)
        {
            if (_craters.Count >= MaxCraters) return false;
            foreach (Vector3 c in _craters)
                if (new Vector2(c.x - x, c.y - z).magnitude < Mathf.Max(c.z, radius) * 0.6f) return false;
            _craters.Add(new Vector3(x, z, radius));
            return true;
        }

        void Keep()
        {
            if (_madeHeights != null) return;
            _madeHeights = (float[])Heights.Clone();
            _madeColors = (Color[])Colors.Clone();
            _scratch = new float[Heights.Length];
        }

        /// <summary>The grid lines an edit inside these bounds can move. The outermost ring is never touched.</summary>
        public void Range(float x0, float z0, float x1, float z1, out int i0, out int i1, out int j0, out int j1)
        {
            int last = TerrainMath.N - 2;
            i0 = Mathf.Clamp(Cell(x0), 1, last); i1 = Mathf.Clamp(Cell(x1) + 1, 1, last);
            j0 = Mathf.Clamp(Cell(z0), 1, last); j1 = Mathf.Clamp(Cell(z1) + 1, 1, last);
        }

        static float Fade(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        /// <param name="keep">Footprints nothing may move under.</param>
        /// <param name="roads">Stretches of road (x, z, x, z), with half their widths.</param>
        /// <param name="built">Is there an interior floor here? Or null.</param>
        public void Edit(GroundEdit mode, float x, float z, float radius, float depth, List<Rect> keep, List<Vector4> roads, List<float> widths, Func<float, float, bool> built)
        {
            Keep();
            int n = TerrainMath.N;
            float reach = mode == GroundEdit.Crater ? radius * 1.5f : radius;
            Range(x - reach, z - reach, x + reach, z + reach, out int i0, out int i1, out int j0, out int j1);
            float level = HeightAt(x, z);
            int passes = mode == GroundEdit.Smooth ? 4 : 1;
            for (int pass = 0; pass < passes; pass++)
            {
                for (int j = j0; j <= j1; j++)
                {
                    float pz = Coords[j];
                    for (int i = i0; i <= i1; i++)
                    {
                        int k = j * n + i;
                        float px = Coords[i], h = Heights[k], next = h;
                        _scratch[k] = h;
                        float d = Mathf.Sqrt((px - x) * (px - x) + (pz - z) * (pz - z)) / radius;
                        if (d * radius >= reach) continue;
                        float soft = d < 1f ? (1f - d * d) * (1f - d * d) : 0f;
                        switch (mode)
                        {
                            case GroundEdit.Dig: next = h - depth * soft; break;
                            case GroundEdit.Raise: next = h + depth * soft; break;
                            case GroundEdit.Flatten: next = Mathf.Lerp(h, level, Fade((1f - d) / 0.3f)); break;
                            case GroundEdit.Smooth:
                                next = Mathf.Lerp(h, (Heights[k - 1] + Heights[k + 1] + Heights[k - n] + Heights[k + n]) * 0.25f, Fade((1f - d) / 0.4f));
                                break;
                            case GroundEdit.Crater:
                            {
                                float bowl = d < 1f ? d * d - 1f : 0f;
                                float rim = 0.3f * Mathf.Exp(-((d - 1f) / 0.22f) * ((d - 1f) / 0.22f)) * Fade((1.5f - d) / 0.2f);
                                next = Mathf.Clamp(h + depth * (bowl + rim),
                                    Mathf.Min(h, _madeHeights[k] - CraterDeepest), Mathf.Max(h, _madeHeights[k] + 0.6f));
                                break;
                            }
                        }
                        if (next == h) continue;
                        next = Mathf.Lerp(h, next, Free(px, pz, keep, roads, widths, built));
                        _scratch[k] = Mathf.Clamp(next, _madeHeights[k] - MostMoved, _madeHeights[k] + MostMoved);
                    }
                }
                for (int j = j0; j <= j1; j++) Array.Copy(_scratch, j * n + i0, Heights, j * n + i0, i1 - i0 + 1);
            }
        }

        /// <summary>How much of an edit a point takes: none under something that stands or runs there, all of it some way off.</summary>
        static float Free(float x, float z, List<Rect> keep, List<Vector4> roads, List<float> widths, Func<float, float, bool> built)
        {
            if (built != null && built(x, z)) return 0f;
            float free = 1f;
            for (int i = 0; i < keep.Count; i++)
            {
                Rect r = keep[i];
                float dx = Mathf.Max(r.xMin - x, 0f, x - r.xMax), dz = Mathf.Max(r.yMin - z, 0f, z - r.yMax);
                free = Mathf.Min(free, Fade((Mathf.Sqrt(dx * dx + dz * dz) - 0.5f) / 2f));
            }
            for (int i = 0; i < roads.Count; i++)
            {
                Vector4 s = roads[i];
                float ax = s.z - s.x, az = s.w - s.y;
                float t = Mathf.Clamp01(((x - s.x) * ax + (z - s.y) * az) / Mathf.Max(ax * ax + az * az, 0.0001f));
                float dx = x - s.x - ax * t, dz = z - s.y - az * t;
                free = Mathf.Min(free, Fade((Mathf.Sqrt(dx * dx + dz * dz) - widths[i] - 0.5f) / 2f));
            }
            return free;
        }

        /// <summary>
        /// This is the ground `before` was, painted anew: what was done to that has been done to this, to the very height. Or
        /// some of it has been given another form since; then this is left as it was made, and those of the changes are
        /// returned that are to be made again: all but the ones in the middle of what is now `shaped` otherwise. Null when
        /// there is nothing to make.
        /// </summary>
        public List<float[]> Follow(TerrainData before, List<TerrainRegion> shaped)
        {
            float[] made = before._madeHeights;
            if (made == null || made.Length != Heights.Length) return null;
            List<float[]> again = before.Journal.FindAll(e => !shaped.Exists(r => r.Weight(e[1], e[2]) > 0.5f));
            if (again.Count < before.Journal.Count) return again;
            int n = TerrainMath.N, i0 = n, i1 = -1, j0 = n, j1 = -1;
            for (int k = 0; k < made.Length; k++)
            {
                if (Mathf.Abs(Heights[k] - made[k]) > 0.0005f) return again;
                if (before.Heights[k] == made[k]) continue;
                i0 = Mathf.Min(i0, k % n); i1 = Mathf.Max(i1, k % n);
                j0 = Mathf.Min(j0, k / n); j1 = Mathf.Max(j1, k / n);
            }
            _craters.AddRange(before._craters);
            Journal.AddRange(before.Journal);
            if (i1 < 0) return null;
            Keep();
            Array.Copy(before.Heights, Heights, Heights.Length);
            Redraw(null, i0, i1, j0, j1);
            return null;
        }

        /// <summary>The ground as it was made.</summary>
        public void Unsculpt()
        {
            _craters.Clear();
            Journal.Clear();
            if (_madeHeights == null) return;
            Array.Copy(_madeHeights, Heights, Heights.Length);
            Array.Copy(_madeColors, Colors, Colors.Length);
        }

        /// <summary>
        /// Brings the vertices, normals and colours of a block of the grid (and the ring round it,
        /// whose normals lean on it) up to date with the heights, and uploads that run of the mesh.
        /// </summary>
        public void Redraw(Mesh mesh, int i0, int i1, int j0, int j1)
        {
            Keep();
            int n = TerrainMath.N;
            i0 = Mathf.Max(i0 - 1, 0); j0 = Mathf.Max(j0 - 1, 0); i1 = Mathf.Min(i1 + 1, n - 1); j1 = Mathf.Min(j1 + 1, n - 1);
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    int k = j * n + i;
                    float y = Heights[k];
                    Vertices[k].y = y;
                    int il = Mathf.Max(i - 1, 0), ir = Mathf.Min(i + 1, n - 1), jd = Mathf.Max(j - 1, 0), ju = Mathf.Min(j + 1, n - 1);
                    float dx = (Heights[j * n + ir] - Heights[j * n + il]) / (Coords[ir] - Coords[il]);
                    float dz = (Heights[ju * n + i] - Heights[jd * n + i]) / (Coords[ju] - Coords[jd]);
                    Normals[k] = new Vector3(-dx, 1f, -dz).normalized;
                    // what has been dug out shows darker earth; worked out from the ground as made, so it never piles up
                    Color c = _madeColors[k];
                    float shade = 1f - 0.45f * Mathf.Clamp01((_madeHeights[k] - y) / 0.8f);
                    Colors[k] = new Color(c.r * shade, c.g * shade, c.b * shade, c.a);
                    if (y < Min) Min = y;
                    if (y > Max) Max = y;
                }
            }
            if (mesh == null) return;
            int first = j0 * n + i0, last = j1 * n + i1;
            if (_laidOut != mesh)
            {
                _laidOut = mesh;
                _buffer = new GroundVertex[n * n];
                mesh.MarkDynamic();
                mesh.SetVertexBufferParams(n * n,
                    new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                    new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                    new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4));
                first = 0; last = n * n - 1;
            }
            for (int k = first; k <= last; k++) _buffer[k] = new GroundVertex { Position = Vertices[k], Normal = Normals[k], Color = Colors[k] };
            mesh.SetVertexBufferData(_buffer, first, first, last - first + 1, 0, MeshUpdateFlags.DontRecalculateBounds);
        }
    }

    /// <summary>
    /// Changing the ground after it is made: `sculpt`. Edits are queued and made together once a
    /// frame, when no worker is reading the heights; the drawn mesh and every height query change
    /// at once, and a new collider is made off the main thread and swapped in a few frames on.
    /// </summary>
    public sealed partial class TerrainSystem
    {
        const int MaxQueued = 32;
        /// <summary>Metres a second the ground under the user moves: it carries them, at a steady speed they can bear.</summary>
        public const float LiftSpeed = 1.2f;
        const float Gentle = 0.1f;                  // a change under their feet smaller than this is made at once

        struct Queued { public GroundEdit Mode; public float X, Z, Radius, Depth; public bool AtOnce; }

        readonly List<Queued> _edits = new List<Queued>();
        readonly List<Rect> _keep = new List<Rect>();
        readonly List<Vector4> _roads = new List<Vector4>();
        readonly List<float> _roadWidths = new List<float>();
        bool _restore, _solidDirty, _reshaping;
        Rect _waiting, _sampled;            // edited ground the collider does not show yet; and what the one being made will
        float[] _from, _to;                 // the heights a slow change goes between
        Rect _easing;
        float _eased, _easeSeconds;

        /// <summary>Is the ground still on its way, under the user's feet?</summary>
        public bool Lifting { get; private set; }
        /// <summary>Moving, or moved and the collider not yet made to match.</summary>
        public bool Unsettled => Lifting || _solidDirty || _reshaping;

        /// <summary>About to change the heights inside this area; and then, changed.</summary>
        public event Action<Rect> Editing, Edited;
        /// <summary>Physics now has the changed ground inside this area.</summary>
        public event Action<Rect> Reshaped;

        /// <summary>Has the ground been changed since it was made? Then even the middle of the world may not be at zero.</summary>
        public bool Sculpted
        {
            get
            {
                Layer layer = _pending ?? _current;
                return layer != null && layer.Data != null && layer.Data.Sculpted;
            }
        }

        /// <summary>
        /// While the collider is behind the ground it would push them aside: they stand on the heights alone.
        /// Unity forgets this when the collider is next switched off and on.
        /// </summary>
        public void PassThrough(Collider walker)
        {
            foreach (MeshCollider c in _colliders) if (c != null && c.enabled) Physics.IgnoreCollision(walker, c);
        }

        /// <summary>The changes made to the ground there is now.</summary>
        public List<float[]> Changes
        {
            get
            {
                Layer layer = _pending ?? _current;
                var all = new List<float[]>();
                if (layer != null && layer.Data != null && (_job == null || _carry)) all.AddRange(layer.Data.Journal);       // or they were made to ground that is on its way out
                foreach (Queued q in _edits) all.Add(new[] { (float)q.Mode, q.X, q.Z, q.Radius, q.Depth });     // asked for, not yet made
                return all;
            }
        }

        /// <summary>Is the ground, or what things stand on, still being made or changed?</summary>
        public bool Settling => _job != null || _edits.Count > 0 || _restore || Unsettled;

        /// <summary>A change that was saved, made again: all of them go in together, however many.</summary>
        public void Redo(GroundEdit mode, float x, float z, float radius, float depth)
        {
            if (_edits.Count >= TerrainData.MaxJournal || float.IsNaN(x + z + radius + depth)) return;
            Layer layer = _pending ?? _current;
            if (mode == GroundEdit.Crater && layer != null && layer.Data != null) layer.Data.TakeCrater(x, z, radius);
            _edits.Add(new Queued { Mode = mode, X = x, Z = z, Radius = Mathf.Clamp(radius, 0.5f, 60f), Depth = Mathf.Clamp(depth, 0.01f, TerrainData.MostMoved), AtOnce = true });
        }

        /// <summary>`sculpt`: a change to the ground at a place, written as the user saw it.</summary>
        public void Sculpt(Statement s)
        {
            Vector3 at = Statement.InWorld(s.Frame(), s.Vec("at", new Vector3(0f, 0f, 5f)));
            Sculpt(ModeOf(s.Str("mode")), at.x, at.z, s.Num("radius", 3f), s.Num("depth", 1f));
        }

        public static GroundEdit ModeOf(string name)
        {
            switch (name)
            {
                case "raise": return GroundEdit.Raise;
                case "flatten": return GroundEdit.Flatten;
                case "smooth": return GroundEdit.Smooth;
                case "crater": return GroundEdit.Crater;
                default: return GroundEdit.Dig;
            }
        }

        public void Sculpt(GroundEdit mode, float x, float z, float radius, float depth)
        {
            if (_edits.Count >= MaxQueued || float.IsNaN(x + z + radius + depth)) return;
            _edits.Add(new Queued { Mode = mode, X = x, Z = z, Radius = Mathf.Clamp(radius, 0.5f, 30f), Depth = Mathf.Clamp(Mathf.Abs(depth), 0.05f, TerrainData.MostMoved) });
        }

        /// <summary>An explosion of this reach went off here: a small hollow, if it was on open, dry ground.</summary>
        public void Crater(Vector3 at, float blast)
        {
            Layer layer = _pending ?? _current;
            if (!HasGround || _job != null || layer == null) return;
            float ground = HeightAt(at.x, at.z);
            if (at.y - ground > 1.2f || (!float.IsNaN(layer.Data.WaterY) && ground < layer.Data.WaterY)) return;
            if (World.Instance != null && !float.IsNaN(World.Instance.Structures.FloorAt(at))) return;
            // not smaller than the collider's cells can show, and not on ground too coarse to draw it
            float radius = Mathf.Clamp(blast * 0.6f, 2.2f, 4f);
            if (layer.Data.Spacing(at.x, at.z) > radius * 0.8f || !layer.Data.TakeCrater(at.x, at.z, radius)) return;
            Sculpt(GroundEdit.Crater, at.x, at.z, radius, radius * 0.16f);
        }

        /// <summary>Takes back every change made since the ground was.</summary>
        public void Restore()
        {
            _edits.Clear();
            _restore = Sculpted;
        }

        void ForgetEdits()
        {
            _edits.Clear();
            _restore = false;
            Lifting = false;
        }

        void FlushEdits()
        {
            if (_edits.Count == 0 && !_restore && !Lifting) return;
            if (_job != null) return;                                                   // they are for the ground on its way
            if (_solidWork != null && !_baking && !_solidWork.IsCompleted) return;      // a worker is reading the heights
            Layer layer = _pending ?? _current;
            if (layer == null || layer.Data == null || layer.Data.Shape == TerrainShape.None) { ForgetEdits(); return; }
            TerrainData data = layer.Data;
            if (Lifting) { Lift(layer); return; }     // what has been asked since waits its turn

            // never finer than the grid can show
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            for (int e = 0; e < _edits.Count; e++)
            {
                Queued q = _edits[e];
                q.Radius = Mathf.Max(q.Radius, data.Spacing(q.X, q.Z) * 1.6f);
                _edits[e] = q;
                float reach = q.Radius * 1.5f;
                x0 = Mathf.Min(x0, q.X - reach); x1 = Mathf.Max(x1, q.X + reach);
                z0 = Mathf.Min(z0, q.Z - reach); z1 = Mathf.Max(z1, q.Z + reach);
            }
            if (_restore) { x0 = z0 = -TerrainMath.Extent; x1 = z1 = TerrainMath.Extent; }
            Rect area = Rect.MinMaxRect(x0, z0, x1, z1);
            Editing?.Invoke(area);
            if (_from == null || _from.Length != data.Heights.Length) { _from = new float[data.Heights.Length]; _to = new float[data.Heights.Length]; }
            Array.Copy(data.Heights, _from, _from.Length);
            Vector2 user = UserAt();
            float stood = data.HeightAt(user.x, user.y);

            if (_restore) data.Unsculpt();
            _restore = false;
            foreach (Queued q in _edits) Make(data, q.Mode, q.X, q.Z, q.Radius, q.Depth);
            bool atOnce = _edits.Exists(q => q.AtOnce);     // a saved place going back up: the user is put on it afterwards
            _edits.Clear();
            // ground moving under the user goes there gradually, and takes them with it
            float moved = Mathf.Abs(data.HeightAt(user.x, user.y) - stood);
            if (moved > Gentle && !atOnce)
            {
                Array.Copy(data.Heights, _to, _to.Length);
                Array.Copy(_from, data.Heights, _from.Length);
                _easing = area;
                _eased = 0f;
                _easeSeconds = moved / LiftSpeed;
                Lifting = true;
            }
            // the collider waits for the end: a worker reading the heights would stop the ground on its way
            Show(layer, area, !Lifting);
        }

        void Make(TerrainData data, GroundEdit mode, float x, float z, float radius, float depth)
        {
            Protected(x, z, radius * 1.5f + 3f, out Func<float, float, bool> built);
            data.Edit(mode, x, z, radius, depth, _keep, _roads, _roadWidths, built);
            if (data.Journal.Count >= TerrainData.MaxJournal) data.Journal.RemoveAt(0);
            data.Journal.Add(new[] { (float)mode, x, z, radius, depth });
        }

        /// <summary>
        /// The ground there is has been made again, with something about it changed: what was dug and raised is there from the
        /// start. What is still asked for, or on its way under the user's feet, goes on in the new one.
        /// </summary>
        void Carry(TerrainData before, TerrainData after)
        {
            List<float[]> again = after.Follow(before, _shaped);
            if (again == null) return;
            Lifting = false;        // the heights it was going between are not these
            if (_restore) return;   // it is all to go
            foreach (float[] e in again)
            {
                if ((GroundEdit)e[0] == GroundEdit.Crater) after.TakeCrater(e[1], e[2], e[3]);
                Make(after, (GroundEdit)e[0], e[1], e[2], e[3], e[4]);
            }
            if (again.Count > 0) after.Redraw(null, 0, TerrainMath.N - 1, 0, TerrainMath.N - 1);
        }

        void Lift(Layer layer)
        {
            TerrainData data = layer.Data;
            Editing?.Invoke(_easing);
            _eased = Mathf.Min(1f, _eased + Time.deltaTime / _easeSeconds);
            data.Range(_easing.xMin, _easing.yMin, _easing.xMax, _easing.yMax, out int i0, out int i1, out int j0, out int j1);
            for (int j = j0; j <= j1; j++)
                for (int k = j * TerrainMath.N + i0; k <= j * TerrainMath.N + i1; k++) data.Heights[k] = Mathf.Lerp(_from[k], _to[k], _eased);
            Lifting = _eased < 1f;
            Show(layer, _easing, !Lifting);
        }

        /// <summary>The heights inside `area` have changed: draws them, settles what stands there and, if `solid`, remakes the collider.</summary>
        void Show(Layer layer, Rect area, bool solid)
        {
            TerrainData data = layer.Data;
            float x0 = area.xMin, z0 = area.yMin, x1 = area.xMax, z1 = area.yMax;
            Mesh mesh = layer.Root != null && layer.Root.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
            data.Range(x0, z0, x1, z1, out int i0, out int i1, out int j0, out int j1);
            data.Redraw(mesh, i0, i1, j0, j1);
            Edited?.Invoke(area);
            if (!solid) return;

            // the collider's triangles reach a cell beyond what was moved
            var around = Rect.MinMaxRect(x0 - SolidCell, z0 - SolidCell, x1 + SolidCell, z1 + SolidCell);
            if (_live >= 0 && (InSquare(around, _centre) || (_solidWork != null && InSquare(around, _nextCentre))))
            {
                _waiting = _solidDirty ? Join(_waiting, around) : around;
                _solidDirty = true;
            }
            else Reshaped?.Invoke(around);
        }

        static bool InSquare(Rect area, Vector2 centre) =>
            area.Overlaps(new Rect(centre.x - SolidHalf, centre.y - SolidHalf, SolidHalf * 2f, SolidHalf * 2f));

        static Rect Join(Rect a, Rect b) =>
            Rect.MinMaxRect(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin), Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax));

        /// <summary>What near here would be left in the air or buried by moving the ground: solid scenery, roads, interiors.</summary>
        void Protected(float x, float z, float reach, out Func<float, float, bool> built)
        {
            _keep.Clear();
            _roads.Clear();
            _roadWidths.Clear();
            built = null;
            World world = World.Instance;
            if (world == null) return;
            GroundSettle.Footprints(world, x, z, reach, _keep);
            if (world.Roads != null) world.Roads.Near(x, z, reach, _roads, _roadWidths);
            StructureSystem structures = world.Structures;
            if (structures.Active)
                built = (px, pz) =>
                {
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dz = -1; dz <= 1; dz++)
                            if (!float.IsNaN(structures.FloorAt(new Vector3(px + dx * 1.5f, 0f, pz + dz * 1.5f)))) return true;
                    return false;
                };
        }
    }
}
