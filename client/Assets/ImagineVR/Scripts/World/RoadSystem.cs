using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `road`: streets, highways, lanes, dirt tracks, race tracks, runways, rails, paths. A centreline
    /// (drawn as points, or a shape: straight, loop, oval, ring, figure8, cross, grid) becomes a
    /// ribbon over the ground with its markings, kerbs and sidewalks; and on request it is lit, lined
    /// with buildings that face it, driven by traffic that stops for what is ahead, walked by people,
    /// and timed as a circuit (the counters lap, lap_time and best_lap, and the event `lap`).
    /// </summary>
    public sealed class RoadSystem
    {
        sealed class Road
        {
            public string Id, Kind;
            public int Seed;                    // of what stands, drives and walks along it
            public float Width;
            public readonly List<List<Vector3>> Lines = new List<List<Vector3>>();
            public readonly List<bool> Loops = new List<bool>();
            public List<Vector3> Through;       // the points its line was drawn through, when it was drawn as points
            public readonly List<Ribbon> Ribbons = new List<Ribbon>();      // the surface of each line
            public Statement Said;
            public string Surface;              // what it is made of underfoot
            public GameObject Root;
            public readonly List<string> Groups = new List<string>();
            public readonly List<Lamp> Lamps = new List<Lamp>();
            // a circuit
            public List<Vector3> Gates;
            public float Reach;                 // how near a gate counts as through it
            public int Next = 1;
            public float LapStarted = -1f, Best = -1f;
            // a grid of streets, for building its blocks
            public bool IsGrid;
            public Vector3 GridOrigin;
            public Quaternion GridTurn = Quaternion.identity;
            public float GridX0, GridZ0, GridBX, GridBZ;
            public int GridNX, GridNZ;
        }

        /// <summary>A street lamp: the cross-section it stands at, how far from the middle, and its light, which is over its foot.</summary>
        sealed class Lamp
        {
            public Ribbon By;
            public int At;
            public float Aside, Tall;
            public Transform Light;
        }

        readonly World _world;
        readonly Dictionary<string, Road> _roads = new Dictionary<string, Road>();
        readonly List<Ribbon> _decks = new List<Ribbon>();      // of all the roads: those that are raised
        bool _hasStart;
        Vector3 _start;
        float _startYaw;

        public RoadSystem(World world) { _world = world; }

        static float WidthOf(string kind)
        {
            switch (kind)
            {
                case "highway": return 14f;
                case "lane": case "dirt": return 5f;
                case "track": return 12f;
                case "runway": return 22f;
                case "rail": return 2.2f;
                case "path": return 2.5f;
                default: return 8f;
            }
        }

        /// <summary>A ride written in the same turn as its road starts on the road; one written in a later turn does not.</summary>
        public void EndTurn() { _hasStart = false; }

        /// <summary>Where a ride begins after a road is laid: on it, facing along it. Taken once.</summary>
        public bool TakeStart(out Vector3 at, out float yaw)
        {
            at = _start;
            yaw = _startYaw;
            bool had = _hasStart;
            _hasStart = false;
            return had;
        }

        public void Build(Statement s)
        {
            string id = s.Str("id", "road");
            Remove(id);
            string kind = s.Str("kind", "street");
            var road = new Road { Id = id, Kind = kind, Seed = s.Seed(id.GetHashCode()), Width = Mathf.Clamp(s.Num("width", WidthOf(kind)), 1.5f, 40f) };
            Pose frame = s.Frame();
            Centrelines(s, frame, road);
            if (road.Lines.Count == 0) return;
            _roads[id] = road;
            road.Said = s;
            road.Surface = kind == "dirt" ? "dirt" : kind == "path" ? "gravel" : "asphalt";
            road.Root = new GameObject("Road_" + id);
            road.Root.transform.SetParent(_world.transform, false);
            Pave(road, s);
            Draw(road, s);
            Color tint = s.TryColor("tint", out Color t) ? t : Color.white;

            // where a ride starts: in the right-hand lane of the street nearest the user, facing along it. In a town of
            // several the first one laid is at its far side, and all else that was written is about where they stand.
            Vector3 user = _world.Player.Eyes;
            int street = 0, nearest = 0;
            float best = float.MaxValue;
            for (int l = 0; l < road.Lines.Count; l++)
                for (int i = 0; i < road.Lines[l].Count; i++)
                {
                    Vector3 off = road.Lines[l][i] - user;
                    off.y = 0f;
                    if (off.sqrMagnitude < best - 0.01f) { best = off.sqrMagnitude; street = l; nearest = i; }
                }
            if (kind == "track" || kind == "runway" || road.Loops[0]) street = nearest = 0;
            List<Vector3> first = road.Lines[street];
            Vector3 along = (first[Mathf.Min(1, first.Count - 1)] - first[0]);
            along.y = 0f;
            if (along.sqrMagnitude > 0.001f)
            {
                along.Normalize();
                Vector3 a = first[nearest], b = first[Mathf.Min(nearest + 1, first.Count - 1)];
                Vector3 dir = b - a;
                dir.y = 0f;
                if (dir.sqrMagnitude < 0.001f) dir = along;
                dir.Normalize();
                _start = a + Vector3.Cross(Vector3.up, dir) * (kind == "runway" || kind == "rail" ? 0f : road.Width * 0.25f);
                _start.y = road.Ribbons[street].Raised ? road.Ribbons[street].Top(nearest) : _world.SurfaceHeight(_start.x, _start.z) + s.Num("height", 0f);
                _startYaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                _hasStart = true;
            }

            if (s.Flag("lamps")) Lamps(road);
            Dictionary<string, object> buildings = s.Obj("buildings");
            if (buildings != null) Buildings(road, Statement.Wrap(buildings), s);
            Dictionary<string, object> traffic = s.Obj("traffic");
            if (traffic != null) Traffic(road, Statement.Wrap(traffic));
            Dictionary<string, object> walkers = s.Obj("walkers");
            if (walkers != null) Walkers(road, Statement.Wrap(walkers));
            int gates = s.Int("checkpoints", 0);
            if (gates > 0 && road.Loops[0]) Circuit(road, gates);
            SessionLog.Write("road", "id", id, "kind", kind, "lines", road.Lines.Count, "points", road.Lines[0].Count, "loop", road.Loops[0]);
        }

        // ------------------------------------------------------------------ the line it follows

        void Centrelines(Statement s, Pose frame, Road road)
        {
            if (s.TryPath("points", out List<Vector3> written))
            {
                bool loop = s.Flag("loop");
                road.Lines.Add(Smooth(written, loop));
                road.Loops.Add(loop);
                road.Through = written;
                return;
            }
            string shape = s.Str("shape", "straight");
            Vector3 centre = Statement.InWorld(frame, s.Vec("at", Vector3.zero));
            Quaternion turn = frame.rotation * Quaternion.Euler(0f, s.Num("rot_y", 0f), 0f);
            Vector3 size = s.TryVec3("size", out Vector3 sz) ? sz : Vector3.zero;
            float w = size.x > 0f ? size.x : s.Num("radius", 60f) * 2f, d = size.y > 0f ? size.y : w;
            if (s.Fields.TryGetValue("size", out object raw) && raw is List<object> two && two.Count == 2) { w = System.Convert.ToSingle(two[0]); d = System.Convert.ToSingle(two[1]); }
            var pts = new List<Vector3>();
            switch (shape)
            {
                case "loop":
                case "oval":
                {
                    // a stadium: two straights joined by half circles; it passes the point it is placed at, along +X
                    float r = Mathf.Min(w, d) * 0.5f, straight = Mathf.Max(w, d) - 2f * r;
                    int arc = 24;
                    for (int i = 0; i <= arc; i++) { float a = Mathf.PI * i / arc - Mathf.PI * 0.5f; pts.Add(new Vector3(straight * 0.5f + Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r)); }
                    for (int i = 0; i <= arc; i++) { float a = Mathf.PI * i / arc + Mathf.PI * 0.5f; pts.Add(new Vector3(-straight * 0.5f + Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r)); }
                    // the start line, where the ride begins, is the middle of the near straight
                    int half = pts.Count / 4;
                    var rotated = new List<Vector3>(pts.GetRange(half, pts.Count - half));
                    rotated.AddRange(pts.GetRange(0, half));
                    pts = rotated;
                    // (its straights in pieces: laid in one, they went through whatever rise there was between their ends)
                    pts.Add(pts[0]);
                    pts = Subdivide(pts, 10f);
                    pts.RemoveAt(pts.Count - 1);
                    AddLine(road, pts, centre + turn * new Vector3(0f, 0f, r), turn * Quaternion.Euler(0f, 180f, 0f), true, true);
                    return;
                }
                case "ring":
                {
                    float r = s.Num("radius", w * 0.5f);
                    for (int i = 0; i < 48; i++) { float a = Mathf.PI * 2f * i / 48f; pts.Add(new Vector3(Mathf.Sin(a) * r, 0f, -Mathf.Cos(a) * r + r)); }
                    AddLine(road, pts, centre, turn, true, true);
                    return;
                }
                case "figure8":
                {
                    float a = Mathf.Max(w, 40f) * 0.5f;
                    for (int i = 0; i < 64; i++) { float t = Mathf.PI * 2f * i / 64f; float k = 1f + Mathf.Sin(t) * Mathf.Sin(t); pts.Add(new Vector3(a * Mathf.Cos(t) / k, 0f, a * Mathf.Sin(t) * Mathf.Cos(t) / k)); }
                    AddLine(road, pts, centre, turn, true, true);
                    return;
                }
                case "cross":
                {
                    float l = s.Num("length", Mathf.Max(w, 120f));
                    AddLine(road, Straight(l), centre, turn, false, true);
                    AddLine(road, Straight(l), centre, turn * Quaternion.Euler(0f, 90f, 0f), false, true);
                    return;
                }
                case "grid":
                {
                    int nx = 3, nz = 3;
                    float bx = 60f, bz = 45f;
                    if (s.Fields.TryGetValue("blocks", out object bl) && bl is List<object> bb && bb.Count == 2) { nx = Mathf.Clamp(System.Convert.ToInt32(bb[0]), 1, 8); nz = Mathf.Clamp(System.Convert.ToInt32(bb[1]), 1, 8); }
                    if (s.Fields.TryGetValue("block", out object bk) && bk is List<object> bs && bs.Count == 2) { bx = Mathf.Clamp(System.Convert.ToSingle(bs[0]), 16f, 200f); bz = Mathf.Clamp(System.Convert.ToSingle(bs[1]), 16f, 200f); }
                    // a street runs past the user's feet whichever way: the grid starts one block behind them
                    float x0 = -Mathf.Floor(nx * 0.5f) * bx, z0 = -bz;
                    float spanX = nx * bx, spanZ = nz * bz;
                    for (int i = 0; i <= nx; i++) AddLine(road, new List<Vector3> { new Vector3(x0 + i * bx, 0f, z0), new Vector3(x0 + i * bx, 0f, z0 + spanZ) }, centre, turn, false, false, 4f);
                    for (int j = 0; j <= nz; j++) AddLine(road, new List<Vector3> { new Vector3(x0, 0f, z0 + j * bz), new Vector3(x0 + spanX, 0f, z0 + j * bz) }, centre, turn, false, false, 4f);
                    road.GridOrigin = centre; road.GridTurn = turn; road.GridX0 = x0; road.GridZ0 = z0; road.GridBX = bx; road.GridBZ = bz; road.GridNX = nx; road.GridNZ = nz; road.IsGrid = true;
                    return;
                }
                default:
                {
                    float l = s.Num("length", 120f);
                    AddLine(road, Straight(l), centre, turn, false, true);
                    return;
                }
            }
        }

        static List<Vector3> Straight(float length)
        {
            var pts = new List<Vector3>();
            for (float z = -length * 0.5f; z <= length * 0.5f + 0.01f; z += Mathf.Max(length / 40f, 4f)) pts.Add(new Vector3(0f, 0f, z));
            return pts;
        }

        void AddLine(Road road, List<Vector3> local, Vector3 origin, Quaternion turn, bool loop, bool subdivide, float step = 4f)
        {
            var world = new List<Vector3>(local.Count);
            foreach (Vector3 p in local) world.Add(origin + turn * p);
            road.Lines.Add(subdivide ? world : Subdivide(world, step));
            road.Loops.Add(loop);
        }

        static List<Vector3> Subdivide(List<Vector3> line, float step)
        {
            var result = new List<Vector3>();
            for (int i = 0; i + 1 < line.Count; i++)
            {
                float d = Vector3.Distance(line[i], line[i + 1]);
                int n = Mathf.Max(1, Mathf.CeilToInt(d / step));
                for (int k = 0; k < n; k++) result.Add(Vector3.Lerp(line[i], line[i + 1], k / (float)n));
            }
            result.Add(line[line.Count - 1]);
            return result;
        }

        /// <summary>A line through the points the model wrote, rounded at the corners (Catmull-Rom). With `heights`, the same line through those heights instead of the points' own.</summary>
        internal static List<Vector3> Smooth(List<Vector3> pts, bool loop, float[] heights = null)
        {
            var result = new List<Vector3>();
            int n = pts.Count;
            int segments = loop ? n : n - 1;
            for (int i = 0; i < segments; i++)
            {
                Vector3 p0 = pts[loop ? (i - 1 + n) % n : Mathf.Max(i - 1, 0)], p1 = pts[i], p2 = pts[(i + 1) % n], p3 = pts[loop ? (i + 2) % n : Mathf.Min(i + 2, n - 1)];
                int steps = Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(p1, p2) / 4f), 2, 30);
                if (heights != null)
                {
                    p0.y = heights[loop ? (i - 1 + n) % n : Mathf.Max(i - 1, 0)]; p1.y = heights[i]; p2.y = heights[(i + 1) % n];
                    p3.y = heights[loop ? (i + 2) % n : Mathf.Min(i + 2, n - 1)];
                }
                for (int k = 0; k < steps; k++)
                {
                    float t = k / (float)steps, t2 = t * t, t3 = t2 * t;
                    result.Add(0.5f * (2f * p1 + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3));
                }
            }
            if (!loop) result.Add(heights == null ? pts[n - 1] : new Vector3(pts[n - 1].x, heights[n - 1], pts[n - 1].z));
            return result;
        }

        // ------------------------------------------------------------------ its surface

        /// <summary>Works out where the surface of each line lies: all that follows is drawn, driven and stood on from that.</summary>
        void Pave(Road road, Statement s)
        {
            string kind = road.Kind;
            float half = road.Width * 0.5f, height = s.Num("height", 0f);
            bool walks = HasWalks(kind, s);
            float edge = half + (walks ? Pavement : kind == "track" ? 1f : 0f);
            for (int i = 0; i < road.Lines.Count; i++)
            {
                var ribbon = new Ribbon(road.Lines[i], road.Loops[i], road.Through, half, edge, walks ? Kerb : 0f, kind == "rail" ? RailTop : 0f, height, kind == "bridge");
                ribbon.Lay(_world.Terrain);
                road.Ribbons.Add(ribbon);
                if (ribbon.Raised) _decks.Add(ribbon);
            }
            _squares = null;
        }

        const float Pavement = 2.6f, Kerb = 0.15f, RailTop = 0.13f;

        static bool HasWalks(string kind, Statement s) => s.Has("sidewalks") ? s.Flag("sidewalks") : kind == "street";

        /// <summary>The ground is new: every road that lay on it is laid again on this one.</summary>
        public void Relay()
        {
            foreach (Road road in _roads.Values)
            {
                bool moved = false;
                foreach (Ribbon ribbon in road.Ribbons) moved |= ribbon.Lay(_world.Terrain);
                if (moved) Draw(road, road.Said);
                Restand(road);
            }
        }

        /// <summary>Its lamps go up or down with what they stand on. One on the ground is seen to with all else that stands there, but for its light.</summary>
        void Restand(Road road)
        {
            Group g = road.Lamps.Count > 0 ? _world.Objects.Get(road.Id + "_lamps") : null;
            foreach (Lamp lamp in road.Lamps)
            {
                Vector3 light = lamp.Light.position;
                float foot = lamp.By.Raised ? lamp.By.At(lamp.At, lamp.Aside).y : Ground(light);
                lamp.Light.position = new Vector3(light.x, foot + lamp.Tall, light.z);
                if (g == null || !lamp.By.Raised) continue;
                for (int i = 0; i < g.Items.Count; i++)
                {
                    Placement p = g.Items[i];
                    if (Flat(p.Position - light) > 0.01f) continue;
                    p.Position.y = foot;
                    g.Items[i] = p;
                    g.Dirty = true;
                }
            }
        }

        /// <summary>Is any road raised? With none, what stands on the ground need not ask.</summary>
        public bool HasDecks => _decks.Count > 0;

        /// <summary>The deck of a raised road here: the highest that is not above `top`.</summary>
        public bool Deck(float x, float z, float top, out float height, out Vector3 up)
        {
            height = float.NegativeInfinity;
            up = Vector3.up;
            foreach (Ribbon deck in _decks)
                if (deck.Under(x, z, top, out float h, out Vector3 way) && h > height) { height = h; up = way; }
            return height > float.NegativeInfinity;
        }

        /// <summary>How much room there is over something standing here before the underside of a deck; infinity where there is none overhead.</summary>
        public float Headroom(Vector3 feet)
        {
            float lowest = float.PositiveInfinity;
            foreach (Ribbon deck in _decks) lowest = Mathf.Min(lowest, deck.Ceiling(feet.x, feet.z, feet.y + World.Step));
            return lowest - feet.y;
        }

        /// <summary>Whether a deck lies between two things near one another, one on it and one beneath.</summary>
        public bool Between(Vector3 a, Vector3 b)
        {
            Vector3 low = a.y < b.y ? a : b;
            return low.y + Headroom(low) < Mathf.Max(a.y, b.y) + 0.5f;
        }

        /// <summary>What the road just under a point is made of, looking no further down than `reach`; null where there is no road.</summary>
        public string Surface(Vector3 point, float reach)
        {
            string found = null;
            float highest = float.NegativeInfinity;
            foreach (Road road in _roads.Values)
                foreach (Ribbon ribbon in road.Ribbons)
                    // (a road on the ground is drawn straight from one cross-section to the next: a little over or under what stands there)
                    if (ribbon.Under(point.x, point.z, point.y + 0.3f, out float h, out _) && h > highest && h > point.y - reach - (ribbon.Raised ? 0f : 0.4f)) { highest = h; found = road.Surface; }
            return found;
        }

        /// <summary>
        /// A route through these points. Where they are all on one road it goes along that road as it is
        /// laid, round its bends and at its heights; any other goes straight from point to point.
        /// </summary>
        public Route Along(List<Vector3> path, bool loop)
        {
            var way = new List<Vector3>();
            var along = new List<float>();
            foreach (Road road in _roads.Values)
                foreach (Ribbon ribbon in road.Ribbons)
                    // (two points are no loop, on a road or off it: a straight way back would leave the road)
                    if (ribbon.Follow(_world.Terrain, path, loop, way, along)) return new Route(way, loop, ribbon, along, path.Count > 2);
            return new Route(path, loop);
        }

        const int MostJoints = 1000;

        /// <summary>
        /// A raised road has a body, for what is loose and for the user on foot. It is made from the same
        /// cross-sections it is drawn from, without those a straight does not need, and of no more than so many.
        /// </summary>
        void Embody(Road road)
        {
            Mesh body = null;
            if (road.Ribbons.Exists(r => r.Raised))
            {
                var corners = new List<Vector3>();
                var triangles = new List<int>();
                var joints = new List<List<int>>();
                int all = int.MaxValue;
                for (float slack = 0.02f; all > MostJoints && slack < 20f; slack *= 2f)
                {
                    joints.Clear();
                    all = 0;
                    foreach (Ribbon r in road.Ribbons) if (r.Raised) { joints.Add(r.Joints(slack)); all += joints[joints.Count - 1].Count; }
                }
                int k = 0;
                foreach (Ribbon r in road.Ribbons) if (r.Raised) r.AddBody(joints[k++], corners, triangles);
                body = new Mesh { name = "RoadBody_" + road.Id };
                if (corners.Count > 65000) body.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                body.SetVertices(corners);
                body.SetTriangles(triangles, 0);
            }
            MeshCollider solid = road.Root.GetComponent<MeshCollider>();
            if (solid != null && solid.sharedMesh != null) Object.Destroy(solid.sharedMesh);
            if (body == null) return;
            if (solid == null) solid = road.Root.AddComponent<MeshCollider>();
            solid.sharedMesh = body;
        }

        // ------------------------------------------------------------------ drawing it

        void Draw(Road road, Statement s)
        {
            var mb = new MeshBuilder();
            string kind = road.Kind;
            Color surface = kind == "dirt" ? new Color(0.55f, 0.42f, 0.3f) : kind == "path" ? new Color(0.72f, 0.66f, 0.55f) : kind == "runway" ? new Color(0.3f, 0.31f, 0.33f)
                : kind == "rail" ? new Color(0.42f, 0.36f, 0.3f) : kind == "bridge" ? Pal.Concrete : Pal.Asphalt;
            if (s.TryColor("tint", out Color tint)) surface = tint;
            bool markings = s.Has("markings") ? s.Flag("markings", true) : kind != "dirt" && kind != "path" && kind != "rail";
            bool walks = HasWalks(kind, s);
            bool kerbs = kind == "track";
            bool barriers = s.Flag("barriers");
            float half = road.Width * 0.5f;
            for (int li = 0; li < road.Lines.Count; li++)
            {
                Ribbon ribbon = road.Ribbons[li];
                int lines = ribbon.Mid.Length, count = ribbon.Loop ? lines + 1 : lines;
                // beside a road on the ground; on a raised one there is no beside
                float barrier = ribbon.Raised ? ribbon.Edge - half - 0.1f : 1.4f;
                Vector3 prevL = default, prevR = default, prevC = default, prevSide = default;
                float dist = 0f;
                for (int k = 0; k < count; k++)
                {
                    Vector3 c = ribbon.Mid[k % lines], L = ribbon.Left[k % lines], R = ribbon.Right[k % lines], side = ribbon.Side[k % lines];
                    if (k > 0)
                    {
                        float seg = Vector3.Distance(prevC, c);
                        mb.Col(surface).Quad(prevL, prevR, R, L, Vector3.up);
                        if (ribbon.Raised)
                        {
                            // a deck is seen from beside and from below as well
                            float wide = ribbon.Edge - half;
                            Vector3 rim = Vector3.up * (walks ? Kerb : 0f), under = Vector3.down * Ribbon.Thick;
                            Vector3 a = prevL - prevSide * wide, b = L - side * wide, d = prevR + prevSide * wide, e = R + side * wide;
                            mb.Col(surface * 0.75f).Quad(a + rim, b + rim, b + under, a + under, -side);
                            mb.Quad(d + rim, e + rim, e + under, d + under, side);
                            mb.Col(surface * 0.6f).Quad(a + under, b + under, e + under, d + under, Vector3.down);
                        }
                        if (markings && kind != "runway")
                        {
                            // dashes down the middle: yellow on a highway, white elsewhere
                            float from = dist, to = dist + seg;
                            for (float m = Mathf.Ceil(from / 6f) * 6f; m < to; m += 6f)
                            {
                                float a = (m - from) / Mathf.Max(seg, 0.01f), b = Mathf.Min(1f, (m + 3f - from) / Mathf.Max(seg, 0.01f));
                                Mark(mb, Vector3.Lerp(prevC, c, a), Vector3.Lerp(prevC, c, b), side, 0.12f, kind == "highway" ? Pal.Yellow : Pal.White);
                            }
                            Mark(mb, prevL + side * 0.35f, L + side * 0.35f, side, 0.1f, Pal.White);
                            Mark(mb, prevR - side * 0.35f, R - side * 0.35f, side, 0.1f, Pal.White);
                        }
                        if (kind == "runway") { Mark(mb, prevC, c, side, 0.5f, Pal.White); Mark(mb, prevL + side * 0.5f, L + side * 0.5f, side, 0.4f, Pal.White); Mark(mb, prevR - side * 0.5f, R - side * 0.5f, side, 0.4f, Pal.White); }
                        if (kind == "rail")
                        {
                            Mark(mb, prevC - side * 0.72f + Vector3.up * 0.12f, c - side * 0.72f + Vector3.up * 0.12f, side, 0.08f, Pal.Steel);
                            Mark(mb, prevC + side * 0.72f + Vector3.up * 0.12f, c + side * 0.72f + Vector3.up * 0.12f, side, 0.08f, Pal.Steel);
                            mb.Col(Pal.WoodDark).Box(c + Vector3.up * 0.06f, new Vector3(2.4f, 0.1f, 0.25f));
                        }
                        if (walks)
                        {
                            // a kerb, then a raised pavement either side
                            Vector3 up = Vector3.up * 0.15f;
                            mb.Col(Pal.Concrete).Quad(prevL + up, L + up, L - side * 2.6f + up, prevL - side * 2.6f + up, Vector3.up);
                            mb.Col(Pal.Concrete).Quad(prevR + up, R + up, R + side * 2.6f + up, prevR + side * 2.6f + up, Vector3.up);
                            mb.Col(Pal.ConcreteDark).Quad(prevL, L, L + up, prevL + up, side);
                            mb.Col(Pal.ConcreteDark).Quad(prevR, R, R + up, prevR + up, -side);
                        }
                        if (kerbs)
                        {
                            bool red = Mathf.FloorToInt(dist / 3f) % 2 == 0;
                            Mark(mb, prevL - side * 0.5f + Vector3.up * 0.02f, L - side * 0.5f + Vector3.up * 0.02f, side, 1f, red ? Pal.Red : Pal.White);
                            Mark(mb, prevR + side * 0.5f + Vector3.up * 0.02f, R + side * 0.5f + Vector3.up * 0.02f, side, 1f, red ? Pal.White : Pal.Red);
                        }
                        if (barriers)
                        {
                            Barrier(mb, prevL - prevSide * barrier, L - side * barrier, prevSide, side);
                            Barrier(mb, prevR + prevSide * barrier, R + side * barrier, prevSide, side);
                        }
                        dist += seg;
                    }
                    prevL = L; prevR = R; prevC = c; prevSide = side;
                }
            }
            if (road.Loops[0] && (kind == "track" || s.Int("checkpoints", 0) > 0))
            {
                // a chequered start line where the ride begins
                List<Vector3> line = road.Lines[0];
                Vector3 c = line[0], dir = line[1] - line[0];
                dir.y = 0f;
                dir.Normalize();
                Vector3 side = Vector3.Cross(Vector3.up, dir);
                for (int i = 0; i < 12; i++)
                    for (int j = 0; j < 2; j++)
                    {
                        Vector3 at = c + side * (-half + road.Width * (i + 0.5f) / 12f) + dir * (j * 0.8f);
                        at.y = (road.Ribbons[0].Raised ? road.Ribbons[0].Mid[0].y : Ground(at)) + 0.06f;
                        mb.Col((i + j) % 2 == 0 ? Pal.White : Pal.Black).Box(at, new Vector3(road.Width / 12f, 0.02f, 0.8f));
                    }
            }
            Mesh mesh = mb.Build("Road_" + road.Id);
            Embody(road);
            MeshFilter shown = road.Root.GetComponent<MeshFilter>();
            if (shown != null)
            {
                Object.Destroy(shown.sharedMesh);
                shown.sharedMesh = mesh;
                return;
            }
            road.Root.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = road.Root.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _world.Objects.LitMaterial;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var props = new MaterialPropertyBlock();
            props.SetColor("_Tint", Color.white);
            props.SetFloat("_Appear", 1f);
            mr.SetPropertyBlock(props);
            road.Root.AddComponent<SurfaceTag>().Name = road.Surface;
        }

        float Ground(Vector3 p) => _world.Terrain.HeightAt(p.x, p.z);

        /// <summary>A piece of barrier from one cross-section to the next, to the bend and the slope of the road: its two faces and its top.</summary>
        static void Barrier(MeshBuilder mb, Vector3 from, Vector3 to, Vector3 fromSide, Vector3 toSide)
        {
            Vector3 low = Vector3.up * 0.2f, high = Vector3.up * 0.7f;
            Vector3 a = from - fromSide * 0.06f, b = to - toSide * 0.06f, c = to + toSide * 0.06f, d = from + fromSide * 0.06f;
            mb.Col(Pal.Steel).Quad(a + low, b + low, b + high, a + high, -toSide);
            mb.Quad(d + low, c + low, c + high, d + high, toSide);
            mb.Quad(a + high, b + high, c + high, d + high, Vector3.up);
        }

        static void Mark(MeshBuilder mb, Vector3 a, Vector3 b, Vector3 side, float width, Color color)
        {
            Vector3 up = Vector3.up * 0.012f, h = side * (width * 0.5f);
            mb.Col(color).Quad(a - h + up, a + h + up, b + h + up, b - h + up, Vector3.up);
        }

        // ------------------------------------------------------------------ what lines it

        void Lamps(Road road)
        {
            AssetDef lamp = Library.Asset("street_lamp");
            if (lamp == null) return;
            Group g = _world.Objects.Begin(road.Id + "_lamps", "spawn", Statement.Make("spawn", "id", road.Id + "_lamps", "asset", "street_lamp"), 0.8f);
            g.Asset = lamp.Id;
            road.Groups.Add(g.Id);
            float offset = road.Width * 0.5f + (road.Kind == "street" ? 2.2f : 1.2f);
            int placed = 0;
            foreach (Ribbon ribbon in road.Ribbons)
            {
                Vector3[] line = ribbon.Mid;
                float since = 0f, aside = ribbon.Raised ? Mathf.Min(offset, ribbon.Edge - 0.25f) : offset;
                for (int i = 1; i < line.Length && placed < 120; i++)
                {
                    since += Vector3.Distance(line[i - 1], line[i]);
                    if (since < 28f) continue;
                    since = 0f;
                    Vector3 dir = line[i] - line[i - 1];
                    dir.y = 0f;
                    Vector3 side = Vector3.Cross(Vector3.up, dir.normalized);
                    foreach (float sign in new[] { -1f, 1f })
                    {
                        if (placed % 2 == 1 && sign < 0f) continue;      // staggered: one side, then the other
                        Vector3 at = line[i] + side * aside * sign;
                        // (on a deck its height is the deck's, whatever the ground beneath does)
                        float foot = ribbon.Raised ? ribbon.At(i, aside).y : Ground(at), tall = lamp.Bounds.size.y * 0.9f;
                        g.Add(new Placement { Mesh = lamp.SceneryMesh, Position = new Vector3(at.x, ribbon.Raised ? foot : 0f, at.z), Rotation = Quaternion.LookRotation(-side * sign), Scale = Vector3.one, Tint = Color.white, Grounded = !ribbon.Raised });
                        var light = new GameObject("lamp_light");
                        light.transform.SetParent(road.Root.transform, false);
                        light.transform.position = new Vector3(at.x, foot + tall, at.z);
                        road.Lamps.Add(new Lamp { By = ribbon, At = i, Aside = aside, Tall = tall, Light = light.transform });
                        LightSource ls = light.AddComponent<LightSource>();
                        ls.Color = new Color(1f, 0.82f, 0.55f);
                        ls.Range = 11f;
                        ls.Offset = Vector3.zero;
                        placed++;
                    }
                }
            }
        }

        /// <summary>Buildings on lots along the road, facing it. In a grid, the blocks between the streets are built round.</summary>
        void Buildings(Road road, Statement b, Statement s)
        {
            var assets = new List<AssetDef>();
            foreach (string name in b.StrList("assets")) { AssetDef d = Library.FindAsset(name); if (d != null) assets.Add(d); }
            if (assets.Count == 0) foreach (string name in new[] { "shop", "apartment_block", "office_block", "house" }) { AssetDef d = Library.Asset(name); if (d != null) assets.Add(d); }
            if (assets.Count == 0) return;
            float density = Mathf.Clamp01(b.Num("density", 0.85f)), setback = b.Num("setback", 1f);
            Vector2 scale = b.TryRange("scale", out float lo, out float hi) ? new Vector2(lo, hi) : new Vector2(0.85f, 1.35f);
            bool solid = !b.Has("solid") || b.Flag("solid", true);
            var groups = new Dictionary<AssetDef, Group>();
            var rng = new System.Random(road.Seed);
            float sidewalk = road.Kind == "street" ? 2.6f : 0.5f;
            Vector3 user = _world.Player.Eyes;
            int total = 0;

            void Lot(Vector3 front, Vector3 facing, float roomAlong, float roomDeep)
            {
                if (total >= 180 || rng.NextDouble() > density) return;
                AssetDef def = assets[rng.Next(assets.Count)];
                Bounds bb = def.Bounds;
                float k = Mathf.Lerp(scale.x, scale.y, (float)rng.NextDouble());
                // never wider than the lot or deeper than the block allows
                k = Mathf.Min(k, roomAlong / Mathf.Max(bb.size.x, 0.5f), roomDeep / Mathf.Max(bb.size.z, 0.5f));
                if (k < 0.3f) return;
                Vector3 at = front + facing * -(bb.size.z * k * 0.5f + setback);
                if (new Vector2(at.x - user.x, at.z - user.z).magnitude < bb.extents.magnitude * k + 3f) return;
                if (OnAnyRoad(at, bb.extents.x * k)) return;
                if (!groups.TryGetValue(def, out Group g))
                {
                    string gid = road.Id + "_" + def.Id;
                    g = _world.Objects.Begin(gid, "spawn", Statement.Make("spawn", "id", gid, "asset", def.Id), 1.2f);
                    g.Asset = def.Id;
                    groups[def] = g;
                    road.Groups.Add(gid);
                }
                Quaternion rot = Quaternion.LookRotation(facing);
                var scaleV = Vector3.one * k;
                if (def.Stretch > 0f) scaleV.y *= 1f + ((float)rng.NextDouble() * 2f - 1f) * def.Stretch;
                g.Add(new Placement { Mesh = def.SceneryMesh, Position = new Vector3(at.x, 0f, at.z), Rotation = rot, Scale = scaleV, Tint = Color.white, Grounded = true });
                if (solid && Vector3.Distance(at, user) < 120f) _world.Objects.Solidify(g, def, new Vector3(at.x, 0f, at.z), rot, scaleV);
                total++;
            }

            if (road.IsGrid)
            {
                float edge = road.Width * 0.5f + sidewalk;
                for (int i = 0; i < road.GridNX; i++)
                    for (int j = 0; j < road.GridNZ; j++)
                    {
                        float x0 = road.GridX0 + i * road.GridBX + edge, x1 = road.GridX0 + (i + 1) * road.GridBX - edge;
                        float z0 = road.GridZ0 + j * road.GridBZ + edge, z1 = road.GridZ0 + (j + 1) * road.GridBZ - edge;
                        float deep = (z1 - z0) * 0.5f - 1f;
                        if (x1 - x0 < 6f || deep < 4f) continue;
                        int lots = Mathf.Max(1, Mathf.RoundToInt((x1 - x0) / 14f));
                        float lotW = (x1 - x0) / lots;
                        for (int l = 0; l < lots; l++)
                        {
                            float x = x0 + lotW * (l + 0.5f);
                            Lot(road.GridOrigin + road.GridTurn * new Vector3(x, 0f, z0), road.GridTurn * Vector3.back, lotW - 1f, deep);
                            Lot(road.GridOrigin + road.GridTurn * new Vector3(x, 0f, z1), road.GridTurn * Vector3.forward, lotW - 1f, deep);
                        }
                    }
            }
            else
            {
                float edge = road.Width * 0.5f + sidewalk;
                foreach (List<Vector3> line in road.Lines)
                {
                    float since = 0f;
                    for (int i = 1; i < line.Count; i++)
                    {
                        since += Vector3.Distance(line[i - 1], line[i]);
                        if (since < 16f) continue;
                        since = 0f;
                        Vector3 dir = line[i] - line[i - 1];
                        dir.y = 0f;
                        Vector3 side = Vector3.Cross(Vector3.up, dir.normalized);
                        Lot(line[i] - side * edge, side, 14f, 20f);
                        Lot(line[i] + side * edge, -side, 14f, 20f);
                    }
                }
            }
        }

        /// <summary>The stretches of road within reach of a point (ends as x, z, x, z) and half the width of each.</summary>
        public void Near(float x, float z, float reach, List<Vector4> segments, List<float> halfWidths)
        {
            foreach (Road r in _roads.Values)
                foreach (List<Vector3> line in r.Lines)
                    for (int i = 0; i + 1 < line.Count; i++)
                    {
                        Vector3 a = line[i], b = line[i + 1];
                        float wide = r.Width * 0.5f;
                        if (Mathf.Min(a.x, b.x) - wide > x + reach || Mathf.Max(a.x, b.x) + wide < x - reach
                            || Mathf.Min(a.z, b.z) - wide > z + reach || Mathf.Max(a.z, b.z) + wide < z - reach) continue;
                        segments.Add(new Vector4(a.x, a.z, b.x, b.z));
                        halfWidths.Add(wide);
                    }
        }

        public bool OnAnyRoad(Vector3 p, float radius)
        {
            foreach (Road r in _roads.Values)
                foreach (List<Vector3> line in r.Lines)
                    for (int i = 0; i + 1 < line.Count; i++)
                    {
                        Vector3 a = line[i], b = line[i + 1];
                        Vector3 ab = b - a, ap = p - a;
                        ab.y = ap.y = 0f;
                        float t = Mathf.Clamp01(Vector3.Dot(ap, ab) / Mathf.Max(ab.sqrMagnitude, 0.0001f));
                        if ((ap - ab * t).magnitude < r.Width * 0.5f + radius) return true;
                    }
            return false;
        }

        // ------------------------------------------------------------------ kept clear

        /// <summary>How much room what drives, walks or flies along a road has over it.</summary>
        const float Passes = 4.5f;
        const float Square = 16f;
        /// <summary>The pieces of road that pass through each square of ground, so that asking about one place costs the same in any town. Null when a road is new or gone since.</summary>
        Dictionary<long, List<(Ribbon Of, int Piece)>> _squares;

        static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        /// <summary>
        /// Would something put here stand in the way on a road? `at` is where its foot goes, with its height above the ground in y,
        /// and `body` its size before it is turned and scaled. The whole width of the roadway is kept clear, round bends and
        /// over crossings; of a raised road all of the deck, but what is low enough may stand under it. What lies flat is in nobody's way.
        /// </summary>
        public bool Bars(Vector3 at, Quaternion rotation, Vector3 scale, in Bounds body)
        {
            if (_roads.Count == 0 || body.max.y * scale.y < 0.1f) return false;
            if (_squares == null) Chart();
            Vector3 middle = at + rotation * Vector3.Scale(body.center, scale), right = rotation * Vector3.right;
            var half = new Vector2(body.extents.x * scale.x, body.extents.z * scale.z);
            right.y = 0f;
            right.Normalize();
            float reach = half.magnitude, foot = at.y + body.min.y * scale.y, top = at.y + body.max.y * scale.y, ground = float.NaN;
            for (int x = Mathf.FloorToInt((middle.x - reach) / Square), x1 = Mathf.FloorToInt((middle.x + reach) / Square); x <= x1; x++)
                for (int z = Mathf.FloorToInt((middle.z - reach) / Square), z1 = Mathf.FloorToInt((middle.z + reach) / Square); z <= z1; z++)
                {
                    if (!_squares.TryGetValue(Key(x, z), out List<(Ribbon, int)> pieces)) continue;
                    foreach ((Ribbon road, int i) in pieces)
                    {
                        if (!road.Near(i, middle, right, half, reach)) continue;
                        if (!road.Raised) { if (foot < Passes) return true; continue; }
                        if (float.IsNaN(ground)) ground = _world.SurfaceHeight(at.x, at.z);
                        road.Heights(i, out float low, out float high);
                        if (ground + top > low - Ribbon.Thick - 0.1f && ground + foot < high + Passes) return true;
                    }
                }
            return false;
        }

        void Chart()
        {
            _squares = new Dictionary<long, List<(Ribbon, int)>>();
            foreach (Road road in _roads.Values)
                foreach (Ribbon ribbon in road.Ribbons)
                    for (int i = 0; i < ribbon.Spans; i++)
                    {
                        Vector3 a = ribbon.Mid[i], b = ribbon.Mid[(i + 1) % ribbon.Mid.Length];
                        float wide = ribbon.Edge + 0.5f;
                        for (int x = Mathf.FloorToInt((Mathf.Min(a.x, b.x) - wide) / Square), x1 = Mathf.FloorToInt((Mathf.Max(a.x, b.x) + wide) / Square); x <= x1; x++)
                            for (int z = Mathf.FloorToInt((Mathf.Min(a.z, b.z) - wide) / Square), z1 = Mathf.FloorToInt((Mathf.Max(a.z, b.z) + wide) / Square); z <= z1; z++)
                            {
                                if (!_squares.TryGetValue(Key(x, z), out List<(Ribbon, int)> pieces)) _squares[Key(x, z)] = pieces = new List<(Ribbon, int)>();
                                pieces.Add((ribbon, i));
                            }
                    }
        }

        /// <summary>Traffic: each car goes round its own loop of lanes (along one side, back along the other), and stops for what is in front.</summary>
        void Traffic(Road road, Statement t)
        {
            var assets = new List<AssetDef>();
            foreach (string name in t.StrList("assets")) { AssetDef d = Library.FindAsset(name); if (d != null) assets.Add(d); }
            if (assets.Count == 0) { AssetDef car = Library.Asset("car"); if (car != null) assets.Add(car); }
            if (assets.Count == 0) return;
            int count = Mathf.Clamp(t.Int("count", 8), 0, 24);
            float speed = t.Num("speed", road.Kind == "highway" ? 22f : road.Kind == "track" ? 26f : 11f);
            var rng = new System.Random(unchecked(road.Seed + 7));
            var groups = new Dictionary<AssetDef, Group>();
            for (int i = 0; i < count; i++)
            {
                Ribbon ribbon = road.Ribbons[i % road.Ribbons.Count];
                if (ribbon.Mid.Length < 2) continue;
                float lane = road.Kind == "track" ? road.Width * (0.15f + 0.2f * (i % 3)) - road.Width * 0.3f : road.Width * 0.25f;
                var way = new List<Vector3>();
                var along = new List<float>();
                Lane(ribbon, lane, false, way, along);
                if (!ribbon.Loop) Lane(ribbon, -lane, true, way, along);
                Route route = ribbon.Raised ? new Route(way, true, ribbon, along) : new Route(way, true);
                AssetDef def = assets[rng.Next(assets.Count)];
                if (!groups.TryGetValue(def, out Group g))
                {
                    string gid = road.Id + "_traffic_" + def.Id;
                    g = _world.Objects.Begin(gid, "spawn", Statement.Make("spawn", "id", gid, "asset", def.Id), 0.8f);
                    g.Asset = def.Id;
                    groups[def] = g;
                    road.Groups.Add(gid);
                }
                Color tint = Color.HSVToRGB((float)rng.NextDouble(), 0.5f, 0.85f);
                if (def.Id == "taxi" || def.Id == "police_car" || def.Id == "bus") tint = Color.white;
                g.Extras.Add(Mover.Create(_world, def, route, speed * Mathf.Lerp(0.8f, 1.15f, (float)rng.NextDouble()), (float)rng.NextDouble(), Vector3.one, tint, g.Id));
            }
            foreach (Group g in groups.Values) ThingSettings.Apply(_world, Statement.Make("spawn", "id", g.Id, "asset", g.Asset), g.Id, false);
        }

        /// <summary>One lane from end to end, or from the end back: so far to the right of the middle, at no height over the ground.</summary>
        static void Lane(Ribbon ribbon, float right, bool back, List<Vector3> way, List<float> along)
        {
            int n = ribbon.Mid.Length;
            for (int k = 0; k < n; k++)
            {
                int i = back ? n - 1 - k : k;
                Vector3 p = ribbon.Mid[i] + ribbon.Side[i] * right;
                p.y = 0f;
                way.Add(p);
                along.Add(i);
            }
        }

        /// <summary>People on the pavements, wandering as people do.</summary>
        void Walkers(Road road, Statement w)
        {
            var names = w.StrList("assets");
            if (names.Count == 0) names = new List<string> { "person", "woman", "child" };
            int count = Mathf.Clamp(w.Int("count", 8), 0, 16);
            var rng = new System.Random(unchecked(road.Seed + 13));
            float edge = road.Width * 0.5f + 1.3f;
            for (int i = 0; i < count; i++)
            {
                int l = rng.Next(road.Lines.Count);
                List<Vector3> line = road.Lines[l];
                Ribbon ribbon = road.Ribbons[l];
                Vector3 p = line[rng.Next(line.Count)];
                int k = Mathf.Max(1, line.IndexOf(p));
                Vector3 dir = line[k] - line[k - 1];
                dir.y = 0f;
                Vector3 side = Vector3.Cross(Vector3.up, dir.sqrMagnitude > 0.001f ? dir.normalized : Vector3.forward);
                float aside = ribbon.Raised ? Mathf.Min(edge, ribbon.Edge - 0.5f) : edge;
                Vector3 at = p + side * aside * (rng.Next(2) == 0 ? -1f : 1f);
                double up = ribbon.Raised ? ribbon.At(line.IndexOf(p), aside).y - _world.SurfaceHeight(at.x, at.z) : 0.0;
                string gid = road.Id + "_walker." + i;
                _world.Objects.Spawn(Statement.Make("spawn", "id", gid, "asset", names[rng.Next(names.Count)], "behavior", "wander",
                    "at", new List<object> { (double)at.x, up, (double)at.z }));
                road.Groups.Add(gid);
            }
        }

        // ------------------------------------------------------------------ a circuit

        /// <summary>
        /// Checkpoints evenly round the line, the first of them the finish. A lap is all of them in turn,
        /// so there are never fewer than three (between two, there and back would do) and none
        /// reaches as far as the next: standing between them is not going round.
        /// </summary>
        void Circuit(Road road, int gates)
        {
            var round = new Route(road.Lines[0], true);
            road.Reach = road.Width * 0.8f + 4f;
            float apart = 0f;
            for (int n = Mathf.Max(gates, 3); n >= 3 && apart <= road.Reach * 2f; n--)
            {
                road.Gates = new List<Vector3>();
                for (int i = 0; i < n; i++) road.Gates.Add(round.At(round.Length * i / n, out _));
                apart = float.MaxValue;
                for (int i = 0; i < n; i++) apart = Mathf.Min(apart, Flat(road.Gates[i] - road.Gates[(i + 1) % n]));
            }
            road.Reach = Mathf.Min(road.Reach, apart * 0.49f);
            road.Next = 1;
            road.LapStarted = -1f;
            _world.Play.Set("lap", 0.0);
            _world.Play.Set("lap_time", 0.0);
            _world.Play.Set("best_lap", 0.0);
        }

        public void Tick(float dt)
        {
            if (_roads.Count == 0 || !_world.Player.Here) return;
            Vector3 p = _world.Vehicle != null && _world.Vehicle.Riding ? _world.Vehicle.transform.position : _world.Player.Eyes;
            foreach (Road road in _roads.Values)
            {
                if (road.Gates == null) continue;
                float reach = road.Reach;
                if (road.LapStarted < 0f)
                {
                    // the clock starts as they cross the line the first time
                    if (Flat(p - road.Gates[0]) < reach) { road.LapStarted = Time.time; road.Next = 1; }
                    continue;
                }
                _world.Play.Set("lap_time", System.Math.Round(Time.time - road.LapStarted, 1));
                Vector3 gate = road.Gates[road.Next % road.Gates.Count];
                if (Flat(p - gate) > reach)
                {
                    // back along the road to the checkpoint before the last: that last one is still to be passed
                    // (on the road itself there, not on another stretch of it that comes close by)
                    if (road.Next > 1 && Flat(p - road.Gates[road.Next - 2]) < Mathf.Min(reach, road.Width * 0.5f + 1f)) road.Next--;
                    continue;
                }
                if (road.Next % road.Gates.Count == 0)
                {
                    float lap = Time.time - road.LapStarted;
                    road.Best = road.Best < 0f ? lap : Mathf.Min(road.Best, lap);
                    _world.Play.Set("lap_time", System.Math.Round(lap, 1));
                    _world.Play.Set("best_lap", System.Math.Round(road.Best, 1));
                    _world.Play.Add("lap", 1);
                    road.LapStarted = Time.time;
                    road.Next = 1;
                    // one lap is one event: the user did it, on this road, and a rule may name either or neither
                    Rules.Subject lapped = _world.Rules.OfPlayer();
                    lapped.On = road.Id;
                    _world.Rules.Fire("lap", lapped);
                }
                else
                {
                    road.Next++;
                    Sfx.Play("beep", p, 0.3f, 1.4f);
                }
            }
        }

        static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        // ------------------------------------------------------------------ taking it away

        /// <summary>The roads that are there, by their ids, and what kind each is.</summary>
        public IEnumerable<KeyValuePair<string, string>> Kinds() { foreach (KeyValuePair<string, Road> road in _roads) yield return new KeyValuePair<string, string>(road.Key, road.Value.Kind); }

        public void Remove(string id)
        {
            if (!_roads.TryGetValue(id, out Road road)) return;
            foreach (string gid in road.Groups) _world.Objects.Remove(gid, 0.3f);
            foreach (Ribbon ribbon in road.Ribbons) _decks.Remove(ribbon);
            Raze(road);
            _roads.Remove(id);
            _squares = null;
        }

        /// <summary>With its shape, which nothing else shows.</summary>
        static void Raze(Road road)
        {
            if (road.Root == null) return;
            if (road.Root.TryGetComponent(out MeshFilter shown) && shown.sharedMesh != null) Object.Destroy(shown.sharedMesh);
            if (road.Root.TryGetComponent(out MeshCollider solid) && solid.sharedMesh != null) Object.Destroy(solid.sharedMesh);
            Object.Destroy(road.Root);
        }

        /// <summary>The world goes.</summary>
        public void Dispose() { foreach (Road road in _roads.Values) Raze(road); }

        public void Clear()
        {
            foreach (string id in new List<string>(_roads.Keys)) Remove(id);
            _hasStart = false;
        }
    }
}
