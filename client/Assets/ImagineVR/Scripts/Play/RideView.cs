using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What the rider sees of the body of their own ride, and so where words can stand without
    /// being inside or behind it. Read from the ride's meshes once, as triangles around the eye in
    /// the ride's frame; asking afterwards allocates nothing.
    /// </summary>
    public sealed class RideView
    {
        /// <summary>Nothing to read is brought nearer than this.</summary>
        public const float Nearest = 0.6f;
        const float Margin = 0.04f, Reach = 2.6f;

        // for each triangle: a corner as seen from the eye, and its two edges
        readonly List<Vector3> _tris = new List<Vector3>();
        float _minX = float.MaxValue, _maxX = float.MinValue;
        bool _offCentre;

        Vector3 _eye;
        // the ways the body may stand under the rider: at rest, then pitched, bobbed and rolled. Each is
        // how to get from the rider's side of it into the body's
        const int Poses = 13;
        readonly Quaternion[] _turn = new Quaternion[Poses];
        readonly Vector3[] _eyes = new Vector3[Poses];

        /// <summary>
        /// Everything is kept in the body's own frame, so the body can be tried pitched, rolled and
        /// bobbed under the rider without reading it again. Pieces that move on it are taken at the ends of their travel too.
        /// </summary>
        /// <param name="eye">Where the rider's eyes are over the body at rest, in its frame.</param>
        /// <param name="pitch">How far its nose rises and dips, and `roll` how far it leans over in a turn, in degrees.</param>
        public static RideView Of(Transform body, Vector3 eye, IReadOnlyList<PartDef> parts = null, float pitch = 5f, float roll = 6f)
        {
            var view = new RideView { _eye = eye };
            view.Lean(pitch, roll);
            foreach (MeshFilter filter in body.GetComponentsInChildren<MeshFilter>())
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                Transform t = filter.transform;
                Matrix4x4 m = body.worldToLocalMatrix * t.localToWorldMatrix;
                view.Add(mesh, m);
                // "Part_steer2": which piece this is
                PartDef part = null;
                if (parts != null && t.name.StartsWith("Part_", System.StringComparison.Ordinal))
                {
                    int i = t.name.Length;
                    while (i > 0 && char.IsDigit(t.name[i - 1])) i--;
                    if (i < t.name.Length && int.TryParse(t.name.Substring(i), out int n) && n < parts.Count) part = parts[n];
                }
                if (part == null) continue;
                Matrix4x4 rest = body.worldToLocalMatrix * t.parent.localToWorldMatrix * Matrix4x4.TRS(t.localPosition, Quaternion.identity, Vector3.one);
                if (part.Role == "steer") foreach (float turn in Turns) view.Add(mesh, rest * Matrix4x4.Rotate(Quaternion.AngleAxis(turn, part.Axis)));
                else if (part.Role == "flap") { view.Add(mesh, rest * Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, 28f))); view.Add(mesh, rest * Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, -28f))); }
                else if (part.Role == "spinner") for (int turn = 15; turn < 360; turn += 15) view.Add(mesh, rest * Matrix4x4.Rotate(Quaternion.AngleAxis(turn, part.Axis)));
                else if (part.Swing != Vector3.zero) { view.Add(mesh, rest * Matrix4x4.Rotate(Quaternion.Euler(part.Swing))); view.Add(mesh, rest * Matrix4x4.Rotate(Quaternion.Euler(-part.Swing))); }
            }
            // a body that reaches well to one side of the rider is one they sit off-centre in
            view._offCentre = view._maxX > view._minX && Mathf.Abs(view._maxX + view._minX) > 0.3f;
            return view;
        }

        static readonly float[] Turns = { -120f, -90f, -60f, -30f, 30f, 60f, 90f, 120f };

        void Add(Mesh mesh, Matrix4x4 m)
        {
            Vector3[] verts = mesh.vertices;
            for (int i = 0; i < verts.Length; i++)
            {
                verts[i] = m.MultiplyPoint3x4(verts[i]);
                _minX = Mathf.Min(_minX, verts[i].x - _eye.x);
                _maxX = Mathf.Max(_maxX, verts[i].x - _eye.x);
            }
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                int[] tri = mesh.GetTriangles(sub);
                for (int i = 0; i + 2 < tri.Length; i += 3)
                {
                    Vector3 a = verts[tri[i]], b = verts[tri[i + 1]], c = verts[tri[i + 2]];
                    Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
                    if (high.z < _eye.z - Behind) continue;      // behind them: words are never put there
                    if ((Vector3.Max(low, Vector3.Min(high, _eye)) - _eye).sqrMagnitude > Reach * Reach) continue;   // further than any words stand
                    Keep(a, b, c);
                    if (sub != 0) Keep(a, c, b);       // what glows is drawn from both sides
                }
            }
        }

        const float Behind = 0.6f;

        // a ball round each triangle (centre, and its size in w), and those few that could be in the way of the panel being looked at
        readonly List<Vector4> _balls = new List<Vector4>();
        readonly List<int> _near = new List<int>();
        int _failed;

        void Keep(Vector3 a, Vector3 b, Vector3 c)
        {
            _tris.Add(a);
            _tris.Add(b - a);
            _tris.Add(c - a);
            Vector3 middle = (a + b + c) / 3f;
            float size = Mathf.Sqrt(Mathf.Max((a - middle).sqrMagnitude, Mathf.Max((b - middle).sqrMagnitude, (c - middle).sqrMagnitude)));
            _balls.Add(new Vector4(middle.x, middle.y, middle.z, size + 0.001f));
        }

        /// <summary>
        /// Picks out what could meet a ray from `eye` within a cone about `ahead` (of unit length), for
        /// <see cref="Hit"/> to look at. One quick pass here saves trying every triangle for every ray.
        /// </summary>
        void Gather(Vector3 eye, Vector3 ahead, float spread)
        {
            _near.Clear();
            for (int i = 0; i < _balls.Count; i++)
            {
                Vector4 ball = _balls[i];
                float x = ball.x - eye.x, y = ball.y - eye.y, z = ball.z - eye.z;
                float along = x * ahead.x + y * ahead.y + z * ahead.z;
                if (along + ball.w < 0f) continue;
                float wide = ball.w + (along + ball.w) * spread;
                if (x * x + y * y + z * z - along * along <= wide * wide) _near.Add(i * 3);
            }
        }

        /// <summary>The body pitches, bobs and rolls about its own origin while the rider, and what they read, stay level.</summary>
        void Lean(float pitch, float roll)
        {
            // pitch and bob first: in a cramped ride the leaning is given up before them
            Pose(0, Quaternion.identity, 0f);
            Pose(1, Quaternion.Euler(pitch, 0f, 0f), 0f);
            Pose(2, Quaternion.Euler(-pitch, 0f, 0f), 0f);
            Pose(3, Quaternion.identity, Bobbed);
            Pose(4, Quaternion.identity, -Bobbed);
            Pose(5, Quaternion.Euler(0f, 0f, roll), 0f);
            Pose(6, Quaternion.Euler(0f, 0f, -roll), 0f);
            Pose(7, Quaternion.Euler(0f, 0f, roll * 0.5f), 0f);
            Pose(8, Quaternion.Euler(0f, 0f, -roll * 0.5f), 0f);
            // nose down or up while leaning, as a turn at speed is
            for (int i = 0; i < 4; i++) Pose(9 + i, Quaternion.Euler(i < 2 ? pitch : -pitch, 0f, i % 2 == 0 ? roll * 0.6f : -roll * 0.6f), 0f);
        }

        void Pose(int i, Quaternion lean, float bob)
        {
            _turn[i] = Quaternion.Inverse(lean);
            _eyes[i] = _turn[i] * (_eye - Vector3.up * bob);
        }

        const float Bobbed = 0.08f;

        /// <summary>How far along a ray the body is, of what was gathered; the first found nearer than `within` will do.</summary>
        float Hit(Vector3 from, Vector3 ray, float within)
        {
            float nearest = float.PositiveInfinity;
            for (int n = 0; n < _near.Count; n++)
            {
                int i = _near[n];
                Vector3 e1 = _tris[i + 1], e2 = _tris[i + 2];
                Vector3 p = Vector3.Cross(ray, e2);
                float det = Vector3.Dot(e1, p);
                if (det < 1e-9f) continue;      // seen from behind it is not drawn (Lit culls back faces)
                Vector3 s = from - _tris[i];
                float u = Vector3.Dot(s, p) / det;
                if (u < 0f || u > 1f) continue;
                Vector3 q = Vector3.Cross(s, e1);
                float v = Vector3.Dot(ray, q) / det;
                if (v < 0f || u + v > 1f) continue;
                float t = Vector3.Dot(e2, q) / det;
                if (t > 0.02f && t < nearest) { nearest = t; if (t < within) return t; }
            }
            return nearest;
        }

        /// <summary>
        /// The furthest a flat panel of this size (as it would be at `reference` metres) can stand in
        /// this direction from the eyes with nothing of the body between them, however it leans. It is scaled with its distance, so it covers the same part of the view
        /// wherever it stands. Given `need`, it gives up as soon as there is less room than that.
        /// </summary>
        public float Room(Quaternion facing, Vector2 size, float reference, float need = 0f, int eyes = Poses)
        {
            float room = float.PositiveInfinity;
            float spread = size.magnitude * 0.5f / reference * 1.01f;
            Vector3 ahead = facing * Vector3.forward;
            for (int e = 0; e < eyes; e++)
            {
                Gather(_eyes[e], _turn[e] * ahead, spread);
                if (_near.Count == 0) continue;
                // the whole panel from the eyes at rest; its middle, corners and edges from where they may be
                for (int x = -2; x <= 2; x += e == 0 ? 1 : 2)
                    for (int y = -1; y <= 1; y++)
                    {
                        var at = new Vector3(x * 0.25f * size.x, y * 0.5f * size.y, reference);
                        float length = at.magnitude, along = length / reference;
                        float hit = Hit(_eyes[e], _turn[e] * (facing * (at / length)), need * along + Margin);
                        room = Mathf.Min(room, (hit - Margin) / along);
                        if (room < need) { _failed = e; return room; }
                    }
            }
            return room;
        }

        /// <summary>
        /// How much of the way from the eye to a panel is free: 1 when nothing of the body is in
        /// front of any of it. All in the body's frame; `across` and `up` are its half sides.
        /// </summary>
        public float Free(Vector3 eye, Vector3 middle, Vector3 across, Vector3 up)
        {
            Vector3 ahead = (middle - eye).normalized;
            float spread = 0f;
            for (int corner = 0; corner < 4; corner++)
            {
                Vector3 to = middle + across * (corner < 2 ? 1f : -1f) + up * (corner % 2 == 0 ? 1f : -1f) - eye;
                float along = Vector3.Dot(to, ahead);
                if (along < 0.01f) { spread = 1000f; break; }
                spread = Mathf.Max(spread, (to - ahead * along).magnitude / along);
            }
            Gather(eye, ahead, spread * 1.01f);
            // just inside the corners as well as at them: an antler's tip is thin
            return _near.Count == 0 ? 1f : Mathf.Min(Least(eye, middle, across, up), Least(eye, middle, across * (Inside / 1.08f), up * (Inside / 1.12f)));
        }

        const float Inside = 0.98f;     // of the panel itself; what is asked about is that much larger (Hud.KeepClear)

        float Least(Vector3 eye, Vector3 middle, Vector3 across, Vector3 up)
        {
            float free = 1f;
            for (int x = -2; x <= 2; x++)
                for (int y = -1; y <= 1; y++)
                {
                    Vector3 to = middle + across * (x * 0.5f) + up * y - eye;
                    float length = to.magnitude;
                    float hit = Hit(eye, to / length, 0f);
                    if (hit < length) free = Mathf.Min(free, (hit - Margin * 0.5f) / length);
                }
            return free;
        }

        /// <summary>Which way a panel faces whose top edge is this far below the horizon.</summary>
        public static Quaternion Facing(float yaw, float top, float height, float reference)
        {
            return Quaternion.Euler(top + Mathf.Atan2(height * 0.5f, reference) * Mathf.Rad2Deg, yaw, 0f);
        }

        // yaw, and how far below the horizon the top edge is (negative: above it), best first
        static readonly Vector2[] Spots = Order();
        const float Lowest = 30f;       // further down than this the foot of a panel is lost below the view
        const float Enough = 0.66f;

        static Vector2[] Order()
        {
            var spots = new List<Vector2>();
            foreach (float yaw in new[] { 0f, 12f, -12f, 22f, -22f, 30f, -30f, 40f, -40f })
                foreach (float top in new[] { 16f, 12f, 20f, 8f, 4f, 0f, -6f, -12f, -20f, -28f })
                    if (Mathf.Abs(yaw) >= 20f || top >= 8f) spots.Add(new Vector2(yaw, top));     // never across the way ahead
            spots.Sort((a, b) => Cost(a).CompareTo(Cost(b)));
            return spots.ToArray();
        }

        static float Cost(Vector2 spot)
        {
            float yaw = Mathf.Abs(spot.x), cost = yaw + Mathf.Abs(spot.y - 16f) * 1.3f;
            if (spot.y < 0f) cost += 15f;
            return cost + Mathf.Abs(spot.x) * 0.001f - spot.x * 0.0001f;    // a fixed order among equals
        }

        // how much smaller, and how many of the ways the body stands it must be clear in. Leaning is
        // given up before size: the strip comes nearer when the body swings, but small type stays small
        static readonly Vector2[] Passes = { new Vector2(1f, Poses), new Vector2(0.8f, Poses), new Vector2(1f, 5), new Vector2(0.8f, 5), new Vector2(1f, 1), new Vector2(0.8f, 1) };

        // for each size and spot: the first way of standing in which the body is in the way there (-1: not looked at)
        readonly int[] _fails = new int[2 * 90];
        int _lastSpot = -1, _lastPass;

        /// <summary>Where the panel goes: the most comfortable spot the body leaves clear.</summary>
        /// <param name="shrink">How much smaller than asked it has to be.</param>
        public void Find(Vector2 size, float reference, out Quaternion facing, out float distance, out float shrink)
        {
            // sitting off to one side (a car), that side of the dashboard is looked at first
            float side = _offCentre ? Mathf.Sign(_maxX + _minX) : 0f;
            // only the words changed: where it was will do if it still has room, and the panel does not jump about
            if (_lastSpot >= 0 && Fits(_lastSpot, _lastPass, side, size, reference, out facing, out distance, out shrink)) return;
            for (int i = 0; i < _fails.Length; i++) _fails[i] = -1;
            for (int n = 0; n < Passes.Length; n++)
            {
                int small = Passes[n].x < 1f ? 1 : 0, eyes = (int)Passes[n].y;
                for (int i = side != 0f ? 0 : 1; i <= Spots.Length; i++)
                {
                    // what was in the way when more was asked of a spot is still there
                    int known = _fails[small * 90 + i];
                    if (known >= 0 && known < eyes) continue;
                    if (Fits(i, n, side, size, reference, out facing, out distance, out shrink)) { _lastSpot = i; _lastPass = n; return; }
                    _fails[small * 90 + i] = _failed;
                }
            }
            // nowhere at all: low to one side, as near as words may come, and the strip's own check does the rest
            _lastSpot = -1;
            shrink = 0.8f;
            facing = Facing(side != 0f ? 30f * side : 30f, 12f, size.y * shrink, reference);
            distance = Nearest;
        }

        bool Fits(int spot, int pass, float side, Vector2 size, float reference, out Quaternion facing, out float distance, out float shrink)
        {
            shrink = Passes[pass].x;
            Vector2 small = size * shrink;
            float tall = 2f * Mathf.Atan2(small.y * 0.5f, reference) * Mathf.Rad2Deg;
            Vector2 at = spot == 0 ? new Vector2(22f * side, 16f) : Spots[spot - 1];
            facing = Facing(at.x, Mathf.Min(at.y, Lowest - tall), small.y, reference);
            float room = Room(facing, small, reference, Enough, (int)Passes[pass].y);
            distance = Mathf.Min(room, reference);
            return room >= Enough;
        }
    }
}
