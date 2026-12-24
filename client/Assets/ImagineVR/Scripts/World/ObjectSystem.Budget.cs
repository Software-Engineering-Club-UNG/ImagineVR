using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What keeps a scene drawable on the headset. Scenery is counted in triangles; under the limit
    /// nothing here does anything. Over it, what is far from the user is drawn more simply (the small
    /// detail thinned out), and if that is not enough the farthest of the things there are crowds of
    /// (a scatter, a row, a street's buildings) are left undrawn until the user comes nearer. Nothing
    /// close by is ever left out, and nothing is taken out of the world: only out of the picture.
    /// </summary>
    public sealed partial class ObjectSystem
    {
        public const int MaxTriangles = 200000;
        /// <summary>Within this of the user (to the near side of the thing) everything is drawn.</summary>
        public const float NearAlways = 30f;
        const float FullAlways = 18f, Moved = 12f;
        /// <summary>A group this numerous can spare its farthest; one thing put somewhere on its own cannot.</summary>
        const int Crowd = 8;
        const byte Full = 0, Plainer = 1, Left = 2;
        /// <summary>Is this placement not drawn at all, for the scene's being over its budget?</summary>
        internal static bool NotDrawn(Group g, int item) => g.Detail != null && item < g.Detail.Length && g.Detail[item] == Left;

        struct Entry
        {
            public Group Group;
            public int Index, Full, Plain;
            public float Distance;
        }

        static readonly Comparison<Entry> Nearest = (a, b) => a.Distance.CompareTo(b.Distance);
        static readonly Dictionary<int, Mesh> Plainly = new Dictionary<int, Mesh>();
        readonly List<Entry> _entries = new List<Entry>();
        bool _replan, _over;
        Vector3 _plannedAt;

        static int TrianglesIn(Mesh mesh)
        {
            int n = 0;
            for (int sub = 0; sub < mesh.subMeshCount && sub < 2; sub++) n += (int)(mesh.GetIndexCount(sub) / 3);
            return n;
        }

        /// <summary>
        /// The same thing with less on it, for seeing from far off: every large face, and one in four
        /// of the small ones (windows, sills, trim), so a far tower still has some lights in it. Null
        /// when that would save too little to matter (a tree is all faces of one size).
        /// </summary>
        static Mesh Simpler(Mesh mesh)
        {
            int key = mesh.GetInstanceID();
            if (Plainly.TryGetValue(key, out Mesh plain) && (plain != null || ReferenceEquals(plain, null))) return plain;
            plain = null;
            if (mesh.GetIndexCount(0) >= 180)
            {
                int[] indices = mesh.GetIndices(0);
                Vector3[] verts = mesh.vertices;
                Vector3 size = mesh.bounds.size;
                float side = Mathf.Max(size.x, size.y, size.z) * 0.06f, small = side * side * 0.5f;
                var kept = new List<int>(indices.Length);
                int seen = 0;
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    Vector3 a = verts[indices[i]];
                    bool large = Vector3.Cross(verts[indices[i + 1]] - a, verts[indices[i + 2]] - a).magnitude * 0.5f >= small;
                    // two at a time: the halves of one pane stay together
                    if (!large && seen++ / 2 % 4 != 0) continue;
                    kept.Add(indices[i]); kept.Add(indices[i + 1]); kept.Add(indices[i + 2]);
                }
                if (kept.Count < indices.Length * 0.8f) plain = Cut(mesh, kept, mesh.name + "_far");
            }
            Plainly[key] = plain;
            return plain;
        }

        void Budget()
        {
            bool changed = _replan;
            foreach (Group g in _order) changed |= g.Changed;
            Vector3 user = _world.Player.Eyes;      // (with nobody here, all is as fine as it was for whoever was last)
            // an over-full world is looked at again as the user moves through it
            if (!changed && !(_over && Flat(user - _plannedAt).sqrMagnitude > Moved * Moved)) return;
            _replan = false;
            _plannedAt = user;
            int total = 0;
            foreach (Group g in _order)
            {
                g.Changed = false;
                foreach (Placement p in g.Items) if (p.Mesh != null) total += TrianglesIn(p.Mesh);
            }
            _over = total > MaxTriangles;
            if (!_over)
            {
                foreach (Group g in _order) if (g.Detail != null) { g.Detail = null; g.Dirty = true; g.Changed = false; }
                return;
            }

            _entries.Clear();
            int spent = 0;
            foreach (Group g in _order)
                for (int i = 0; i < g.Items.Count; i++)
                {
                    Placement p = g.Items[i];
                    if (p.Mesh == null) continue;
                    Bounds b = p.Mesh.bounds;
                    float wide = Mathf.Max(b.extents.x * p.Scale.x, b.extents.z * p.Scale.z) * g.Scale;
                    var e = new Entry { Group = g, Index = i, Full = TrianglesIn(p.Mesh), Distance = Mathf.Max(0f, Flat(p.Position - user).magnitude - wide) };
                    Mesh plain = e.Distance > FullAlways ? Simpler(p.Mesh) : null;
                    e.Plain = plain != null ? e.Full - (int)(p.Mesh.GetIndexCount(0) - plain.GetIndexCount(0)) / 3 : e.Full;
                    spent += e.Plain;
                    _entries.Add(e);
                }
            _entries.Sort(Nearest);

            // first everything as plain as it can be; if that is still too much, the far crowds thin out
            var detail = new byte[_entries.Count];
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                detail[i] = e.Plain < e.Full ? Plainer : Full;
                if (spent <= MaxTriangles || e.Distance <= NearAlways || e.Group.Items.Count < Crowd) continue;
                detail[i] = Left;
                spent -= e.Plain;
            }
            // then what is left over goes on drawing the nearest in full
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (detail[i] != Plainer || spent + e.Full - e.Plain > MaxTriangles) continue;
                detail[i] = Full;
                spent += e.Full - e.Plain;
            }

            // only the groups that would now look different are combined again
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                Group g = e.Group;
                if (g.Detail == null || g.Detail.Length != g.Items.Count)
                {
                    g.Detail = new byte[g.Items.Count];
                    if (g.Drawn > 0) { g.Dirty = true; g.Changed = false; }
                }
                if (g.Detail[e.Index] == detail[i]) continue;
                g.Detail[e.Index] = detail[i];
                g.Dirty = true;
                g.Changed = false;
            }
            _entries.Clear();
        }
    }
}
