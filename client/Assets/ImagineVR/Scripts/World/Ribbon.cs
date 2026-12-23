using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The surface of one line of a road: cross-sections a few metres apart, each with its middle and
    /// its two edges. A road's heights are kept here and nowhere else. It is drawn from these, a ride
    /// or a car in traffic goes along these, and what drives, walks or rolls over it is held up by these.
    ///
    /// A road on the ground follows the ground, edge by edge, and what is on it stands on the ground.
    /// A raised one (a bridge, a flyover, a coaster) is a deck: level from side to side, spanning
    /// whatever is low between the points it was drawn through, and never nearer the ground than its `height`.
    /// </summary>
    public sealed class Ribbon
    {
        /// <summary>How far the underside of a deck is below its top.</summary>
        public const float Thick = 0.35f;
        const float Skin = 0.04f;       // drawn this far over the ground, so that the two do not flicker
        const float Low = 0.1f;         // no higher than this is a road on the ground

        /// <summary>The surface as drawn: the middle and the edges of each cross-section, and the way across it.</summary>
        public readonly Vector3[] Mid, Left, Right, Side;
        public readonly bool Loop, Raised;
        /// <summary>From the middle to the edge of the roadway, and to the outer edge of what lies along it.</summary>
        public readonly float Half, Edge;
        readonly float _kerb, _rise, _lift;     // pavements over the roadway; what wheels run on over the bed (rails); `height`
        readonly float[] _over;                 // how high over the ground each cross-section was drawn, `height` and all
        readonly List<Vector3> _through;        // the points it was drawn through; null for a shape
        float _west, _east, _south, _north;

        /// <summary>`line` has the heights it was drawn at over the ground; `through` the points it is a curve through, when it was drawn as points.</summary>
        public Ribbon(List<Vector3> line, bool loop, List<Vector3> through, float half, float edge, float kerb, float rise, float lift, bool spans)
        {
            int n = line.Count;
            Loop = loop;
            Half = half;
            Edge = edge;
            _kerb = kerb;
            _rise = rise;
            _lift = lift;
            _through = through;
            Mid = new Vector3[n];
            Left = new Vector3[n];
            Right = new Vector3[n];
            Side = new Vector3[n];
            _over = new float[n];
            Raised = spans || lift > Low;
            _west = _south = float.MaxValue;
            _east = _north = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                Vector3 c = line[i];
                Vector3 next = line[loop ? (i + 1) % n : Mathf.Min(i + 1, n - 1)], prev = line[loop ? (i - 1 + n) % n : Mathf.Max(i - 1, 0)];
                Vector3 dir = next - prev;
                dir.y = 0f;
                if (dir.sqrMagnitude < 0.0001f) dir = Vector3.forward;
                dir.Normalize();
                Vector3 side = Vector3.Cross(Vector3.up, dir);
                Mid[i] = c;
                Side[i] = side;
                Left[i] = c - side * half;
                Right[i] = c + side * half;
                _over[i] = c.y + lift;
                Raised |= c.y > Low;
                _west = Mathf.Min(_west, c.x - edge);
                _east = Mathf.Max(_east, c.x + edge);
                _south = Mathf.Min(_south, c.z - edge);
                _north = Mathf.Max(_north, c.z + edge);
            }
        }

        // ------------------------------------------------------------------ where it lies

        /// <summary>Works out its heights from the ground as it is now. True when any of them is new.</summary>
        public bool Lay(TerrainSystem terrain)
        {
            bool moved = false;
            float water = Raised ? terrain.WaterY : float.NaN;
            float Ground(Vector3 p)
            {
                float h = terrain.HeightAt(p.x, p.z);
                return float.IsNaN(water) ? h : Mathf.Max(h, water);
            }
            void Set(ref Vector3 p, float y) { if (Mathf.Abs(p.y - y) > 0.005f) moved = true; p.y = y; }

            float[] top = Raised ? Deck(Ground) : null;
            for (int i = 0; i < Mid.Length; i++)
            {
                float l, m, r;
                if (Raised) l = m = r = top[i];
                else { l = Ground(Left[i]) + _lift; m = Ground(Mid[i]) + _lift; r = Ground(Right[i]) + _lift; }
                Set(ref Left[i], l + Skin);
                Set(ref Mid[i], m + Skin);
                Set(ref Right[i], r + Skin);
            }
            return moved;
        }

        /// <summary>
        /// The heights of a deck. Nowhere is it lower over the ground than `height`: not at its
        /// cross-sections, and not between them either, where a steep bank would come up through it.
        /// There both ends of the piece go up by what is wanting.
        /// </summary>
        float[] Deck(System.Func<Vector3, float> ground)
        {
            // the nearer it is to the ground, the closer one has to look
            float look = Mathf.Clamp(_lift, 0.5f, 2f);
            float[] top = Spanned(ground);
            for (int i = 0; i < top.Length; i++) top[i] = Mathf.Max(top[i] + _over[i], Highest(ground, Mid[i], Side[i], look) + _lift);
            for (int i = 0, spans = Spans; i < spans; i++)
            {
                int j = (i + 1) % top.Length, parts = Mathf.CeilToInt(Flat(Mid[j] - Mid[i]) / look);
                float wanting = 0f;
                for (int k = 1; k < parts; k++)
                {
                    float t = k / (float)parts;
                    float high = Highest(ground, Vector3.Lerp(Mid[i], Mid[j], t), Vector3.Lerp(Side[i], Side[j], t), look);
                    wanting = Mathf.Max(wanting, high + _lift - Mathf.Lerp(top[i], top[j], t));
                }
                top[i] += wanting;
                top[j] += wanting;
            }
            return top;
        }

        /// <summary>The highest ground under it from one side to the other.</summary>
        float Highest(System.Func<Vector3, float> ground, Vector3 middle, Vector3 side, float look)
        {
            int parts = Mathf.CeilToInt(2f * Edge / look);
            float high = float.NegativeInfinity;
            for (int k = 0; k <= parts; k++) high = Mathf.Max(high, ground(middle + side * (Edge * (2f * k / parts - 1f))));
            return high;
        }

        /// <summary>
        /// The ground a raised road measures its height from: that at the points it was drawn through,
        /// or at the two ends of a straight, and an even line between them. That is what makes it a
        /// bridge: it does not go down into the valley it crosses.
        /// </summary>
        float[] Spanned(System.Func<Vector3, float> ground)
        {
            int n = Mid.Length;
            var under = new float[n];
            if (_through != null)
            {
                var at = new float[_through.Count];
                for (int i = 0; i < at.Length; i++) at[i] = ground(_through[i]);
                List<Vector3> curve = RoadSystem.Smooth(_through, Loop, at);
                for (int i = 0; i < n; i++) under[i] = curve[i].y;
            }
            else if (Loop) for (int i = 0; i < n; i++) under[i] = ground(Mid[i]);
            else
            {
                float from = ground(Mid[0]), to = ground(Mid[n - 1]), whole = Mathf.Max(Flat(Mid[n - 1] - Mid[0]), 0.01f);
                for (int i = 0; i < n; i++) under[i] = Mathf.Lerp(from, to, Flat(Mid[i] - Mid[0]) / whole);
            }
            return under;
        }

        static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        /// <summary>How many pieces it is made of: from each cross-section to the next.</summary>
        public int Spans => Loop ? Mid.Length : Mid.Length - 1;

        /// <summary>The height of its running surface this far along it, counted in cross-sections.</summary>
        public float Top(float u)
        {
            int n = Mid.Length, i = Mathf.FloorToInt(u);
            float t = u - i;
            i = Loop ? (i % n + n) % n : Mathf.Clamp(i, 0, n - 1);
            int j = Loop ? (i + 1) % n : Mathf.Min(i + 1, n - 1);
            return Mathf.Lerp(Mid[i].y, Mid[j].y, t) + _rise;
        }

        /// <summary>The place this far along it and this far to the right of its middle, at its own height there.</summary>
        public Vector3 At(float u, float right)
        {
            int n = Mid.Length, i = Mathf.Clamp(Mathf.FloorToInt(u), 0, n - 1);
            int j = Loop ? (i + 1) % n : Mathf.Min(i + 1, n - 1);
            Vector3 p = Vector3.Lerp(Mid[i] + Side[i] * right, Mid[j] + Side[j] * right, u - i);
            p.y = Top(u) + (Mathf.Abs(right) > Half ? _kerb : 0f);
            return p;
        }

        /// <summary>
        /// The surface over or under (x, z): the highest that is no higher than `top`, and which way is
        /// up from it. False where the road does not pass.
        /// </summary>
        public bool Under(float x, float z, float top, out float height, out Vector3 up)
        {
            height = float.NegativeInfinity;
            up = Vector3.up;
            if (x < _west || x > _east || z < _south || z > _north) return false;
            for (int i = 0, spans = Spans; i < spans; i++)
            {
                int j = i + 1 < Mid.Length ? i + 1 : 0;
                if (!Crosses(i, j, x, z, out float t, out float across)) continue;
                float h = Height(i, j, t, across);
                if (h > top || h <= height) continue;
                height = h;
                float rise = Mid[j].y - Mid[i].y, dx = Mid[j].x - Mid[i].x, dz = Mid[j].z - Mid[i].z, run = Mathf.Max(dx * dx + dz * dz, 0.0001f);
                up = new Vector3(-rise * dx / run, 1f, -rise * dz / run).normalized;
            }
            return height > float.NegativeInfinity;
        }

        /// <summary>The underside of the lowest deck that is higher than `above` at (x, z); infinity when there is none.</summary>
        public float Ceiling(float x, float z, float above)
        {
            float lowest = float.PositiveInfinity;
            if (!Raised || x < _west || x > _east || z < _south || z > _north) return lowest;
            for (int i = 0, spans = Spans; i < spans; i++)
            {
                int j = i + 1 < Mid.Length ? i + 1 : 0;
                if (!Crosses(i, j, x, z, out float t, out float across) || Height(i, j, t, across) <= above) continue;
                lowest = Mathf.Min(lowest, Mathf.Lerp(Mid[i].y, Mid[j].y, t) - Thick);
            }
            return lowest;
        }

        float Height(int i, int j, float t, float across)
        {
            float k = Mathf.Clamp01((across + Half) / (2f * Half));     // (a road on the ground tilts with it)
            return Mathf.Lerp(Mathf.Lerp(Left[i].y, Right[i].y, k), Mathf.Lerp(Left[j].y, Right[j].y, k), t) + _rise + (Mathf.Abs(across) > Half ? _kerb : 0f);
        }

        /// <summary>
        /// Whether (x, z) is on the piece between two cross-sections: how far along it, and how far to
        /// the right of the middle. The pieces are those that are drawn, so in a bend they meet without
        /// a gap and at the end of a road there is no more of it.
        /// </summary>
        bool Crosses(int i, int j, float x, float z, out float t, out float across)
        {
            Vector3 c = Mid[i], s = Side[i];
            float dx = Mid[j].x - c.x, dz = Mid[j].z - c.z, ax = x - c.x, az = z - c.z;
            t = across = 0f;
            if (Mathf.Abs(ax - dx * 0.5f) > Mathf.Abs(dx) * 0.5f + Edge || Mathf.Abs(az - dz * 0.5f) > Mathf.Abs(dz) * 0.5f + Edge) return false;
            // the cross-section that passes through the point: where s + t e is parallel to a - t d
            float ex = Side[j].x - s.x, ez = Side[j].z - s.z;
            float qa = ez * dx - ex * dz, qb = ex * az - ez * ax - (s.x * dz - s.z * dx), qc = s.x * az - s.z * ax;
            float under = qb * qb - 4f * qa * qc;
            if (under < 0f) return false;
            float q = -0.5f * (qb + (qb < 0f ? -Mathf.Sqrt(under) : Mathf.Sqrt(under)));
            if (Mathf.Abs(q) < 1e-7f) return false;
            t = qc / q;
            if (t < -0.0005f || t > 1.0005f) return false;
            float sx = s.x + ex * t, sz = s.z + ez * t;
            across = ((ax - dx * t) * sx + (az - dz * t) * sz) / Mathf.Max(sx * sx + sz * sz, 0.0001f);
            return Mathf.Abs(across) <= Edge;
        }

        /// <summary>The lowest and the highest its surface is along one piece.</summary>
        public void Heights(int piece, out float low, out float high)
        {
            float a = Mid[piece].y, b = Mid[(piece + 1) % Mid.Length].y;
            low = Mathf.Min(a, b);
            high = Mathf.Max(a, b) + _rise + _kerb;
        }

        /// <summary>
        /// Does an upright block reach over one piece of the roadway, or of all there is of a raised one? It is `half` wide to each
        /// side of its `middle`, `right` being the way its width runs. (Every point of a piece is as near to the middle line as its
        /// edges are, however sharp the bend: so that is all there is to ask.)
        /// </summary>
        public bool Near(int piece, Vector3 middle, Vector3 right, Vector2 half, float reach)
        {
            Vector3 p = Mid[piece] - middle, q = Mid[(piece + 1) % Mid.Length] - middle;
            float keep = (Raised ? Edge : Half) + 0.1f;
            // from where the block stands, square to it
            var a = new Vector2(p.x * right.x + p.z * right.z, p.z * right.x - p.x * right.z);
            var b = new Vector2(q.x * right.x + q.z * right.z, q.z * right.x - q.x * right.z);
            if (Off(Vector2.zero, a, b) > keep + reach) return false;
            // nearest at an end of the line, or at a corner of the block; unless the one goes through the other
            if (Off(a, half) < keep || Off(b, half) < keep || Through(a, b, half)) return true;
            for (int k = 0; k < 4; k++) if (Off(new Vector2(k < 2 ? half.x : -half.x, k % 2 == 0 ? half.y : -half.y), a, b) < keep) return true;
            return false;
        }

        static float Off(Vector2 point, Vector2 half) => new Vector2(Mathf.Max(Mathf.Abs(point.x) - half.x, 0f), Mathf.Max(Mathf.Abs(point.y) - half.y, 0f)).magnitude;

        static float Off(Vector2 point, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            return (point - a - ab * Mathf.Clamp01(Vector2.Dot(point - a, ab) / Mathf.Max(ab.sqrMagnitude, 0.0001f))).magnitude;
        }

        static bool Through(Vector2 a, Vector2 b, Vector2 half)
        {
            float from = 0f, to = 1f;
            for (int k = 0; k < 2; k++)
            {
                float run = b[k] - a[k];
                if (Mathf.Abs(run) < 1e-6f) { if (Mathf.Abs(a[k]) > half[k]) return false; continue; }
                float t0 = (-half[k] - a[k]) / run, t1 = (half[k] - a[k]) / run;
                from = Mathf.Max(from, Mathf.Min(t0, t1));
                to = Mathf.Min(to, Mathf.Max(t0, t1));
            }
            return from <= to;
        }

        // ------------------------------------------------------------------ going along it

        /// <summary>
        /// The way along this road through points that are all on it, bend for bend, each place given
        /// also as how far along the road it is. False when any of the points is somewhere else: beside
        /// it, or well over or under it.
        /// </summary>
        public bool Follow(TerrainSystem terrain, List<Vector3> path, bool loop, List<Vector3> way, List<float> along)
        {
            way.Clear();
            along.Clear();
            float u = float.NaN, right = 0f, firstU = 0f, firstRight = 0f;
            for (int p = 0; p < path.Count; p++)
            {
                if (!Find(path[p], terrain.HeightAt(path[p].x, path[p].z), u, out float toU, out float toRight)) return false;
                if (p == 0) { firstU = toU; firstRight = toRight; }
                else Walk(u, right, toU, toRight, way, along);
                Put(toU, toRight, way, along);
                u = toU;
                right = toRight;
            }
            if (loop && path.Count > 2) Walk(u, right, firstU, firstRight, way, along);
            return true;
        }

        void Put(float u, float right, List<Vector3> way, List<float> along)
        {
            way.Add(At(u, right));
            along.Add(u);
        }

        /// <summary>The cross-sections between two places on it, the shorter way about when it goes round.</summary>
        void Walk(float from, float right, float to, float toRight, List<Vector3> way, List<float> along)
        {
            int n = Mid.Length;
            float d = to - from;
            if (Loop) { d = Mathf.Repeat(d, n); if (d > n * 0.5f) d -= n; }
            if (Mathf.Abs(d) < 0.001f) return;
            int step = d > 0f ? 1 : -1;
            for (int i = d > 0f ? Mathf.FloorToInt(from) + 1 : Mathf.CeilToInt(from) - 1; (from + d - i) * step > 0.001f; i += step)
                Put((i % n + n) % n, Mathf.Lerp(right, toRight, (i - from) / d), way, along);
        }

        /// <summary>The place on the road a point of a path stands for: the nearest, and where the road crosses itself the one next to the last (`near`).</summary>
        bool Find(Vector3 point, float ground, float near, out float u, out float right)
        {
            u = right = 0f;
            float best = float.MaxValue;
            int n = Mid.Length;
            for (int i = 0, spans = Spans; i < spans; i++)
            {
                int j = (i + 1) % n;
                float dx = Mid[j].x - Mid[i].x, dz = Mid[j].z - Mid[i].z, ax = point.x - Mid[i].x, az = point.z - Mid[i].z;
                float t = Mathf.Clamp01((ax * dx + az * dz) / Mathf.Max(dx * dx + dz * dz, 0.0001f));
                float ox = ax - dx * t, oz = az - dz * t, off = Mathf.Sqrt(ox * ox + oz * oz);
                if (off > Half + 0.75f) continue;
                // its heights may be the road's own as written, with or without the road's `height`, or be to where the road is
                float over = Mathf.Lerp(_over[i], _over[j], t);
                if (Mathf.Abs(point.y - over) > 1f && Mathf.Abs(point.y - over + _lift) > 1f && Mathf.Abs(ground + point.y - Top(i + t)) > 1f) continue;
                float score = off;
                if (!float.IsNaN(near)) { float gap = Mathf.Abs(i + t - near); score += 0.01f * (Loop ? Mathf.Min(gap, n - gap) : gap); }
                if (score >= best) continue;
                best = score;
                u = Loop && i + t >= n ? 0f : i + t;
                right = Mathf.Clamp(ox * Side[i].x + oz * Side[i].z, -Half, Half);
            }
            return best < float.MaxValue;
        }

        // ------------------------------------------------------------------ something to stand on

        /// <summary>
        /// The cross-sections a body needs: those that lie within `slack` of a straight line between
        /// others are left out, so a level bridge is one block however long it is.
        /// </summary>
        public List<int> Joints(float slack)
        {
            const int most = 40;
            var kept = new List<int> { 0 };
            int last = Spans, n = Mid.Length;
            for (int from = 0, to = 2; from < last; to++)
            {
                bool straight = to <= last && to - from <= most;
                for (int i = from + 1; i < to && straight; i++)
                    straight = Beside(Left[i], Left[from], Left[to % n], slack) && Beside(Right[i], Right[from], Right[to % n], slack);
                if (straight) continue;
                from = Mathf.Min(to - 1, last);
                kept.Add(from);
                to = from + 1;
            }
            return kept;
        }

        static bool Beside(Vector3 p, Vector3 a, Vector3 b, float slack)
        {
            Vector3 ab = b - a;
            return (p - a - ab * Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 0.0001f))).sqrMagnitude <= slack * slack;
        }

        /// <summary>Adds the deck as a closed block, its pavements standing up from it, through the cross-sections given.</summary>
        public void AddBody(List<int> joints, List<Vector3> corners, List<int> triangles)
        {
            // round the section from its top left, clockwise as one looks along the road
            int ring = _kerb > 0f ? 8 : 4, first = corners.Count, n = Mid.Length;
            foreach (int joint in joints)
            {
                Vector3 c = Mid[joint % n] + Vector3.up * _rise, side = Side[joint % n], kerb = Vector3.up * _kerb, down = Vector3.down * (Thick + _rise);
                corners.Add(c - side * Edge + kerb);
                if (ring == 8)
                {
                    corners.Add(c - side * Half + kerb); corners.Add(c - side * Half);
                    corners.Add(c + side * Half); corners.Add(c + side * Half + kerb);
                }
                corners.Add(c + side * Edge + kerb);
                corners.Add(c + side * Edge + down);
                corners.Add(c - side * Edge + down);
            }
            void Triangle(int a, int b, int c) { triangles.Add(a); triangles.Add(b); triangles.Add(c); }
            for (int s = 0; s + 1 < joints.Count; s++)
                for (int k = 0; k < ring; k++)
                {
                    int a = first + s * ring + k, b = first + s * ring + (k + 1) % ring;
                    Triangle(a, a + ring, b + ring);
                    Triangle(a, b + ring, b);
                }
            if (Loop) return;
            int end = first + (joints.Count - 1) * ring;
            for (int k = 0; k < ring - 2; k++)
            {
                Triangle(first + ring - 1, first + k, first + k + 1);
                Triangle(end + ring - 1, end + k + 1, end + k);
            }
        }
    }
}
