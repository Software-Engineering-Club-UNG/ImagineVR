using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Things put on other things (`"on":"table"`, `edits-v1`). What there is to stand on is found from what is drawn of the
    /// thing below, as it is turned and scaled: the highest flat part of it that is big enough. There it goes to the place asked
    /// for, or the free one nearest to that, and touches. Where there is none it is not put anywhere, and the user is told why.
    /// Where it came to is written in its statement (in TookKey), and goes on being right when that below is moved or made anew.
    /// </summary>
    public sealed partial class ObjectSystem
    {
        /// <summary>How even a top has to be, and how much of each quarter of what stands there has to have something under it.</summary>
        const float Even = 0.01f, Borne = 0.4f;

        /// <summary>A thing seen from above, along its own sides and in metres from where it stands: how high it is in each square of a grid.</summary>
        sealed class Relief
        {
            public float X, Z, Cell;
            public int W, H;
            public float[] High;
            int[] _borne, _over;

            /// <summary>`most`: what is drawn higher than this is no part of it (the glow about a lamp).</summary>
            public Relief(Mesh mesh, Vector3 scale, float most)
            {
                Vector3 low = Vector3.Scale(mesh.bounds.min, scale), size = Vector3.Scale(mesh.bounds.size, scale);
                X = low.x; Z = low.z;
                Cell = Mathf.Max(Mathf.Max(size.x, size.z) / 96f, 0.005f);
                W = Mathf.Max(Mathf.CeilToInt(size.x / Cell), 1);
                H = Mathf.Max(Mathf.CeilToInt(size.z / Cell), 1);
                High = new float[W * H];
                Array.Fill(High, float.NegativeInfinity);
                Vector3[] at = mesh.vertices;
                for (int i = 0; i < at.Length; i++) at[i] = Vector3.Scale(at[i], scale);
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    int[] t = mesh.GetTriangles(sub);
                    for (int i = 0; i + 2 < t.Length; i += 3) Draw(at[t[i]], at[t[i + 1]], at[t[i + 2]], most);
                }
            }

            void Draw(Vector3 a, Vector3 b, Vector3 c, float most)
            {
                float area = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
                if (Mathf.Abs(area) < 1e-9f) return;       // it stands upright
                Across(Mathf.Min(a.x, Mathf.Min(b.x, c.x)), Mathf.Max(a.x, Mathf.Max(b.x, c.x)), X, W, out int x0, out int x1);
                Across(Mathf.Min(a.z, Mathf.Min(b.z, c.z)), Mathf.Max(a.z, Mathf.Max(b.z, c.z)), Z, H, out int z0, out int z1);
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float px = X + (x + 0.5f) * Cell, pz = Z + (z + 0.5f) * Cell;
                        float u = ((b.x - px) * (c.z - pz) - (c.x - px) * (b.z - pz)) / area, v = ((c.x - px) * (a.z - pz) - (a.x - px) * (c.z - pz)) / area, w = 1f - u - v;
                        if (u < -0.0001f || v < -0.0001f || w < -0.0001f) continue;
                        float y = u * a.y + v * b.y + w * c.y;
                        if (y <= most && y > High[z * W + x]) High[z * W + x] = y;
                    }
            }

            /// <summary>The squares whose middles lie from one place to another; the one it is in for less than a square.</summary>
            void Across(float from, float to, float start, int count, out int first, out int last)
            {
                first = Mathf.CeilToInt((from - start) / Cell - 0.5f);
                last = Mathf.FloorToInt((to - start) / Cell - 0.5f);
                if (last < first) first = last = Mathf.FloorToInt(((from + to) * 0.5f - start) / Cell);
                first = Mathf.Clamp(first, 0, count - 1);
                last = Mathf.Clamp(last, 0, count - 1);
            }

            /// <summary>Looks at one height, from here on: what is that high, and what is higher.</summary>
            public Rect Level(float level)
            {
                _borne ??= new int[(W + 1) * (H + 1)];
                _over ??= new int[(W + 1) * (H + 1)];
                int x0 = W, x1 = -1, z0 = H, z1 = -1;
                for (int z = 0; z < H; z++)
                    for (int x = 0; x < W; x++)
                    {
                        float high = High[z * W + x];
                        bool over = high > level + 0.0005f, borne = !over && high >= level - Even;
                        int k = (z + 1) * (W + 1) + x + 1;
                        _borne[k] = _borne[k - 1] + _borne[k - W - 1] - _borne[k - W - 2] + (borne ? 1 : 0);
                        _over[k] = _over[k - 1] + _over[k - W - 1] - _over[k - W - 2] + (over ? 1 : 0);
                        if (!borne) continue;
                        x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); z0 = Mathf.Min(z0, z); z1 = Mathf.Max(z1, z);
                    }
                return Rect.MinMaxRect(X + x0 * Cell, Z + z0 * Cell, X + (x1 + 1) * Cell, Z + (z1 + 1) * Cell);
            }

            int Of(int[] sums, int x0, int x1, int z0, int z1) => sums[(z1 + 1) * (W + 1) + x1 + 1] - sums[z0 * (W + 1) + x1 + 1] - sums[(z1 + 1) * (W + 1) + x0] + sums[z0 * (W + 1) + x0];

            /// <summary>Can something this big stand here, at the height looked at? Then `on` is what it touches.</summary>
            public bool Bears(Vector2 at, Vector2 half, out float on)
            {
                on = float.NegativeInfinity;
                Across(at.x - half.x, at.x + half.x, X, W, out int x0, out int x1);
                Across(at.y - half.y, at.y + half.y, Z, H, out int z0, out int z1);
                if (Of(_over, x0, x1, z0, z1) > 0) return false;
                int x = (x0 + x1) / 2, z = (z0 + z1) / 2, right = Mathf.Min(x + 1, x1), far = Mathf.Min(z + 1, z1);
                bool Quarter(int a, int b, int c, int d) => Of(_borne, a, b, c, d) >= Borne * (b - a + 1) * (d - c + 1);
                if (!Quarter(x0, x, z0, z) || !Quarter(right, x1, z0, z) || !Quarter(x0, x, far, z1) || !Quarter(right, x1, far, z1)) return false;
                for (int k = z0; k <= z1; k++) for (int i = x0; i <= x1; i++) on = Mathf.Max(on, High[k * W + i]);
                return true;
            }
        }

        /// <summary>
        /// Where a spawn goes that is to stand on something: its height above the ground there, as for any placement. False, and
        /// why, when it can stand nowhere on that. What is loose is given a body to lie on.
        /// </summary>
        bool Rest(Statement s, AssetDef def, Vector3 scale, bool loose, bool firm, out Pose spot, out string why)
        {
            spot = default;
            string on = s.Str("on");
            Vector3? near = null;
            // played again, it goes where it went: on the top there is now, or where that was if there is none any more
            bool kept = _world.Again && Went(s, out spot);
            if (kept)
            {
                near = Foot(spot.position, def.OnWater);
                spot.rotation *= Turned(s);
            }
            Group g = Steady(on, out why);
            if (g == null) return kept;
            if (loose)
            {
                ThingSettings.Hittables(_world, g);
                if (!g.Source.Flag("solid")) { g.Source.Fields["solid"] = true; Written(g.Id, g.Source, s); }
            }
            if (!Seat(g, def, scale, Turned(s), near, s.TryVec3("offset", out Vector3 by) ? by : Vector3.zero, s.Str("id"), loose, firm, out Pose foot, out why)) return kept;
            spot = new Pose(Above(foot.position, def.OnWater), foot.rotation);
            Seated(s, foot.position, g.Items[0].Rotation);
            return true;
        }

        /// <summary>How a thing is turned on what it stands on.</summary>
        static Quaternion Turned(Statement s) { s.TryVec3("rot", out Vector3 euler); return Quaternion.Euler(euler.x, s.Num("rot_y") + euler.y, euler.z); }

        /// <summary>The other way about from Foot: how a placement has a point of the world.</summary>
        Vector3 Above(Vector3 foot, bool onWater) => new Vector3(foot.x, foot.y - Foot(new Vector3(foot.x, 0f, foot.z), onWater).y, foot.z);

        /// <summary>Where Seated wrote that it stands, and how that was turned.</summary>
        static bool Went(Statement s, out Pose at)
        {
            at = default;
            if (!s.Fields.TryGetValue(TookKey, out object said) || !(said is List<object> v) || v.Count != 4) return false;
            float Told(int i) => (float)Convert.ToDouble(v[i]);
            at = new Pose(new Vector3(Told(0), Told(1), Told(2)), Quaternion.Euler(0f, Told(3), 0f));
            return true;
        }

        /// <summary>Writes down where a thing stands on another, that being turned so.</summary>
        void Seated(Statement s, Vector3 foot, Quaternion below)
        {
            foot = Above(foot, (Library.FindAsset(s.Str("asset", "cube")) ?? Library.Asset("cube")).OnWater);
            s.Fields[TookKey] = new List<object> { (double)foot.x, (double)foot.y, (double)foot.z, (double)below.eulerAngles.y };
        }

        /// <summary>
        /// The place on top of a thing for another of this size: `near` a point of the world when it was there before, and otherwise
        /// `by` so much from the middle, clear of what else stands there and of the user.
        /// </summary>
        bool Seat(Group g, AssetDef def, Vector3 scale, Quaternion own, Vector3? near, Vector3 by, string id, bool loose, bool firm, out Pose foot, out string why)
        {
            Placement p = g.Items[0];
            Vector3 below = Foot(p.Position, p.OnWater), big = p.Scale * g.Scale;
            foot = new Pose(below, p.Rotation * own);
            why = "it is tilted, and nothing would stay on it";
            if ((p.Rotation * Vector3.up).y < 0.999f) return false;

            // how much room it takes up there, along the sides of what is below
            Vector3 centre = own * Vector3.Scale(def.Bounds.center, scale), ext = Vector3.Scale(def.Bounds.extents, scale);
            Vector3 x = own * new Vector3(ext.x, 0f, 0f), y = own * new Vector3(0f, ext.y, 0f), z = own * new Vector3(0f, 0f, ext.z);
            var half = new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x), Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y), Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
            var wide = new Vector2(half.x, half.z);
            float low = half.y;
            if (loose && def.Shape != ColliderShape.Box)       // (a round body may reach further down than what is drawn: see PropSystem.Create)
            {
                Vector3 e = def.Bounds.extents;
                low = Mathf.Max(low, def.Shape == ColliderShape.Sphere ? Mathf.Max(e.x, Mathf.Max(e.y, e.z)) * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z)) : Mathf.Max(e.x, e.z) * Mathf.Max(scale.x, scale.z));
            }

            var top = new Relief(p.Mesh, big, (Library.FindAsset(g.Asset) ?? Library.Asset("cube")).Bounds.max.y * big.y + Even);
            float[] heights = Array.FindAll(top.High, h => !float.IsNegativeInfinity(h));
            Array.Sort(heights, (a, b) => b.CompareTo(a));
            List<Block> there = null;
            float widest = 0f;      // the height the most of it is at, and how many squares that is
            int most = 0;
            bool fits = false, lies = false;
            Physics.SyncTransforms();
            float need = Borne * 4f * wide.x * wide.y / (top.Cell * top.Cell);
            for (int i = 0, j = 0; i < heights.Length && !lies;)
            {
                float level = heights[i];
                while (j < heights.Length && heights[j] >= level - Even) j++;
                if (j - i > most) { most = j - i; widest = level; }
                if (j - i >= need)
                {
                    Rect flat = top.Level(level);
                    if (flat.width >= wide.x * 2f - top.Cell && flat.height >= wide.y * 2f - top.Cell)
                        foreach (Vector2 at in Spots(flat, wide, near is Vector3 was ? Local(was) + new Vector2(centre.x, centre.z) : flat.center + new Vector2(by.x, by.z), top.Cell))
                        {
                            if (!top.Bears(at, wide, out float on)) continue;
                            fits = true;
                            if (loose && !Lies(at, ref on)) continue;
                            lies = true;
                            foot.position = below + p.Rotation * new Vector3(at.x - centre.x, on + low - centre.y, at.y - centre.z);
                            if (near != null || Clear(foot)) return true;
                        }
                }
                while (i < heights.Length && heights[i] > level - Even * 0.5f) i++;
            }
            string Metres(float a, float b) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##} by {1:0.##} m", a, b);
            Rect biggest = top.Level(widest);
            why = lies ? "there is no room left on it" : fits ? "its body is not flat there, and what is loose would not lie on it"
                : most * top.Cell * top.Cell < biggest.width * biggest.height * 0.5f ? "it has no flat top to stand on"
                : (biggest.width >= wide.x * 2f && biggest.height >= wide.y * 2f ? "nowhere on top of it is flat enough" : "its top is too small: " + Metres(biggest.width, biggest.height))
                + ", for something of " + Metres(wide.x * 2f, wide.y * 2f);
            return false;

            Vector2 Local(Vector3 at) { at = Quaternion.Inverse(p.Rotation) * (at - below); return new Vector2(at.x, at.z); }

            // what is loose lies on the body, and that is a box: it has to end where the top is
            bool Lies(Vector2 at, ref float on)
            {
                Vector3 from = below + p.Rotation * new Vector3(at.x, 0f, at.y) + Vector3.up * (on + 100f);
                float body = float.NegativeInfinity;
                foreach (GameObject extra in g.Extras)
                    if (extra != null && extra.name == "Solid")
                        foreach (Collider c in extra.GetComponents<Collider>()) if (c.Raycast(new Ray(from, Vector3.down), out RaycastHit hit, 200f)) body = Mathf.Max(body, hit.point.y - below.y);
                if (Mathf.Abs(body - on) > Even * 2f) return false;
                on = Mathf.Max(on, body);
                return true;
            }

            bool Clear(Pose at)
            {
                Block all = Block.Of(def.Bounds, at.position, at.rotation, scale);
                there ??= OnTop(below, new Vector2(top.W, top.H).magnitude * top.Cell + wide.magnitude, id, g.Id);
                foreach (Block other in there) if (other.High > all.Low + Even && other.Low < all.High - Even && all.Overlaps(other, 0.005f)) return false;
                return !firm || !InUser(def, at.position, at.rotation, scale);
            }
        }

        /// <summary>Places for something of that size all over a flat part, the nearest to where it is wanted first.</summary>
        static List<Vector2> Spots(Rect flat, Vector2 half, Vector2 wanted, float cell)
        {
            Vector2 low = Vector2.Min(flat.min + half, flat.center), high = Vector2.Max(flat.max - half, flat.center), room = high - low;
            wanted = Vector2.Max(low, Vector2.Min(high, wanted));
            var spots = new List<Vector2> { wanted };
            float step = Mathf.Max(cell, Mathf.Min(half.x, half.y) * 0.5f);
            int nx = Mathf.Clamp(Mathf.CeilToInt(room.x / step), 1, 24), nz = Mathf.Clamp(Mathf.CeilToInt(room.y / step), 1, 24);
            for (int k = 0; k <= nz; k++) for (int i = 0; i <= nx; i++) spots.Add(low + new Vector2(room.x * i / nx, room.y * k / nz));
            spots.Sort(1, spots.Count - 1, Comparer<Vector2>.Create((a, b) => (a - wanted).sqrMagnitude.CompareTo((b - wanted).sqrMagnitude)));
            return spots;
        }

        /// <summary>All that stands about there, of whatever size, but for these two things.</summary>
        List<Block> OnTop(Vector3 middle, float reach, string except, string below)
        {
            var there = new List<Block>();
            void Add(AssetDef def, Vector3 foot, Quaternion rotation, Vector3 scale)
            {
                float far = reach + Vector3.Scale(def.Bounds.center, scale).magnitude + Vector3.Scale(def.Bounds.extents, scale).magnitude;
                if (Flat(foot - middle).sqrMagnitude > far * far) return;
                List<Bounds> shapes = def.Shapes;
                for (int i = shapes != null ? shapes.Count - 1 : 0; i >= 0; i--) there.Add(Block.Of(shapes != null ? shapes[i] : def.Bounds, foot, rotation, scale));
            }
            foreach (Group g in _order)
            {
                if (g.Id == except || g.Id == below || g.Removing || g.Id.StartsWith(World.Cover, StringComparison.Ordinal)) continue;
                AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
                if (def != null) foreach (Placement p in g.Items) Add(def, Foot(p.Position, p.OnWater), p.Rotation, p.Scale * g.Scale);
            }
            foreach (Prop p in _world.Props.All)
                if (p != null && p.Def != null && p.Holder == null && p.GroupId != except) Add(p.Def, p.transform.position, p.transform.rotation, p.transform.localScale);
            return there;
        }

        // ------------------------------------------------------------------ and stays on it

        /// <summary>The scenery that stands on a thing of this id, by its own statement.</summary>
        List<Group> Standing(string id) => _order.FindAll(o => o.Source != null && !o.Removing && o.Items.Count == 1 && o.Source.Str("on") == id && o.Id != id);

        /// <summary>The loose things that were put on it, and those of them that lie there still.</summary>
        List<Prop> Loose(string id) => _world.Props.All.FindAll(q => q != null && _world.Play.Source(q.GroupId)?.Str("on") == id);
        List<Prop> Lying(Group g, out float top)
        {
            Placement p = g.Items[0];
            Block under = Block.Of((Library.FindAsset(g.Asset) ?? Library.Asset("cube")).Bounds, Foot(p.Position, p.OnWater), p.Rotation, p.Scale * g.Scale);
            top = under.High;
            return Loose(g.Id).FindAll(q => q.Holder == null && under.Off(new Vector2(q.transform.position.x, q.transform.position.z)) == 0f && q.transform.position.y > Mathf.Lerp(under.Low, under.High, 0.25f));
        }

        /// <summary>What stands on a thing goes along with it: from one place to another, and turned about that by so much.</summary>
        void Carry(string id, List<Prop> loose, Vector3 from, Vector3 to, Quaternion by, Statement s)
        {
            Vector3 There(Vector3 at) => to + by * (at - from);
            foreach (Group o in Standing(id))
            {
                Placement p = o.Items[0];
                Put(o, Above(There(Foot(p.Position, p.OnWater)), p.OnWater), by * p.Rotation, s, true);
            }
            foreach (Prop q in loose)
            {
                q.Body.position = q.transform.position = There(q.transform.position);
                q.Body.rotation = q.transform.rotation = by * q.transform.rotation;
            }
            // and where each began, for when it is put back there
            foreach (Prop q in Loose(id))
            {
                Statement o = _world.Play.Source(q.GroupId);
                if (s.Moved != null && s.Moved.ContainsKey(q.GroupId) || !Went(o, out Pose was)) continue;
                Seated(o, There(Foot(was.position, q.Def.OnWater)), by * was.rotation);
                Written(q.GroupId, o, s);
            }
        }

        /// <summary>A thing is another size or shape than it was, or stands on other ground: it touches what it is on again, and what is on it touches it.</summary>
        void Reseat(Group g, Statement s = null)
        {
            if (g == null || g.Items.Count != 1 || g.Source == null) return;
            Group below = g.Source.Str("on") is string on ? Steady(on, out _) : null;
            Placement p = g.Items[0];
            if (below != null && Seat(below, Library.FindAsset(g.Asset) ?? Library.Asset("cube"), p.Scale * g.Scale, Turned(g.Source), Foot(p.Position, p.OnWater), Vector3.zero, g.Id, false, false, out Pose foot, out _))
                Put(g, Above(foot.position, p.OnWater), foot.rotation, s, true);
            foreach (Group o in Standing(g.Id)) Reseat(o, s);
            Physics.SyncTransforms();
            foreach (Prop q in Lying(g, out float top))        // (what is over it falls)
            {
                float sunk = top - q.GetComponent<Collider>().bounds.min.y;
                if (sunk > 0f) q.Body.position = q.transform.position = q.transform.position + Vector3.up * sunk;
            }
        }

        /// <summary>The ground is another: so for all that stands on something.</summary>
        internal void Reseat() { foreach (Group g in _order) if (g.Source != null && g.Source.Str("on") != null) Reseat(g); }
    }
}
