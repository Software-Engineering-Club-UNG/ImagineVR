using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What gives way so that the user can move about: something with a body that would come up round them where they stand is
    /// put beside them, and is left out when there is nowhere beside them. They themselves are never moved for it. And what is
    /// arranged in a room keeps out of what stands there, and out of the way from one door to the next.
    /// Where it went is written into its statement, and so it goes there again whenever that is played again.
    /// </summary>
    public sealed partial class ObjectSystem
    {
        /// <summary>What a spawn's statement says (in TookKey) when it was put somewhere else, its `at` being where; and when it was left out.</summary>
        const string Aside = "+", LeftOut = "-";
        /// <summary>What something may rise from the ground and be stepped onto, if it is no wider than a crate and if it is a floor.</summary>
        const float Tread = 0.15f, Floor = 0.35f;
        /// <summary>Something loose and smaller than this is kicked aside, and shuts nobody in.</summary>
        internal const float Kicked = 0.5f;

        /// <summary>An upright block of room that something takes up: as far as `Half` to each side of its middle, `Right` being the way its width runs, and from one height to another.</summary>
        struct Block
        {
            public Vector2 At, Right, Half;
            public float Low, High;

            public static Block Of(in Bounds b, Vector3 foot, Quaternion rotation, Vector3 scale)
            {
                Vector3 centre = foot + rotation * Vector3.Scale(b.center, scale), half = Vector3.Scale(b.extents, scale);
                Vector3 x = rotation * new Vector3(half.x, 0f, 0f), y = rotation * new Vector3(0f, half.y, 0f), z = rotation * new Vector3(0f, 0f, half.z), right = rotation * Vector3.right;
                var way = new Vector2(right.x, right.z);
                way = way.sqrMagnitude > 0.01f ? way.normalized : Vector2.right;      // (stood on its side, any way will do)
                var away = new Vector2(-way.y, way.x);
                float Reach(Vector2 a) => Mathf.Abs(x.x * a.x + x.z * a.y) + Mathf.Abs(y.x * a.x + y.z * a.y) + Mathf.Abs(z.x * a.x + z.z * a.y);
                float rise = Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y);
                return new Block { At = new Vector2(centre.x, centre.z), Right = way, Half = new Vector2(Reach(way), Reach(away)), Low = centre.y - rise, High = centre.y + rise };
            }

            /// <summary>Do the two take up the same room? Things that only touch, or that one stands on the other, do not.</summary>
            public bool Meets(in Block o)
            {
                return High - 0.1f >= o.Low && o.High - 0.1f >= Low && Overlaps(o, 0.03f);
            }

            /// <summary>Seen from above, does one reach further than this into the other?</summary>
            public bool Overlaps(in Block o, float touch)
            {
                Vector2 d = o.At - At;
                float far = Half.x + Half.y + o.Half.x + o.Half.y;
                if (d.sqrMagnitude > far * far) return false;
                return Along(Right, d, o) > touch && Along(new Vector2(-Right.y, Right.x), d, o) > touch && Along(o.Right, d, o) > touch && Along(new Vector2(-o.Right.y, o.Right.x), d, o) > touch;
            }

            float Along(Vector2 axis, Vector2 d, in Block o) => Reach(axis) + o.Reach(axis) - Mathf.Abs(Vector2.Dot(axis, d));
            /// <summary>How far it reaches along a way, from its middle.</summary>
            public float Reach(Vector2 axis) => Half.x * Mathf.Abs(Vector2.Dot(axis, Right)) + Half.y * Mathf.Abs(axis.y * Right.x - axis.x * Right.y);

            /// <summary>How far a point of the floor is from it; nothing under it.</summary>
            public float Off(Vector2 p)
            {
                Vector2 d = p - At;
                return new Vector2(Mathf.Max(Mathf.Abs(Vector2.Dot(d, Right)) - Half.x, 0f), Mathf.Max(Mathf.Abs(d.y * Right.x - d.x * Right.y) - Half.y, 0f)).magnitude;
            }

            public Vector2 Corner(int i) => At + Right * (i < 2 ? Half.x : -Half.x) + new Vector2(-Right.y, Right.x) * (i % 2 == 0 ? Half.y : -Half.y);
        }

        /// <summary>
        /// Would one of these, with a body, be where the user is standing now? Not what they would stand on, what is over
        /// their head, or an arch they stand in; and nothing is while they ride, or when this is only being put back.
        /// </summary>
        public bool InUser(AssetDef def, Vector3 foot, Quaternion rotation, Vector3 scale, float spare = 0f)
        {
            if (_world.Again || _world.Vehicle == null || !_world.Vehicle.Standing(out Vector3 feet, out float tall, out float wide)) return false;
            Bounds all = def.Bounds;
            float size = Mathf.Max(wide / 0.3f, 0.01f), reach = Vector3.Scale(all.center, scale).magnitude + Vector3.Scale(all.extents, scale).magnitude + wide + spare;
            if (Flat(foot - feet).sqrMagnitude > reach * reach) return false;
            Quaternion back = Quaternion.Inverse(rotation);
            List<Bounds> shapes = def.Shapes;
            for (int i = shapes != null ? shapes.Count - 1 : 0; i >= 0; i--)
            {
                Bounds b = shapes != null ? shapes[i] : all;
                Block block = Block.Of(b, foot, rotation, scale);
                if (block.High <= feet.y + Tread * size || block.High <= feet.y + Floor * size && Mathf.Min(block.Half.x, block.Half.y) >= wide * 2f) continue;
                Vector3 centre = Vector3.Scale(b.center, scale), half = Vector3.Scale(b.extents, scale);
                float low = Mathf.Min(wide, tall * 0.5f), high = Mathf.Max(tall - wide, low);
                int n = 1 + Mathf.CeilToInt((high - low) / (wide * 0.5f));
                for (int k = 0; k <= n; k++)
                {
                    Vector3 p = back * (feet + Vector3.up * Mathf.Lerp(low, high, k / (float)n) - foot) - centre;
                    var off = new Vector3(Mathf.Max(Mathf.Abs(p.x) - half.x, 0f), Mathf.Max(Mathf.Abs(p.y) - half.y, 0f), Mathf.Max(Mathf.Abs(p.z) - half.z, 0f));
                    if (off.magnitude < wide + spare - 0.01f) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Where a spawn goes that would come up round the user: the nearest place to the one it was given where none of its
        /// copies does, each still in the room it was in and clear of what stands there. False when there is none.
        /// </summary>
        bool Beside(string id, AssetDef def, Vector3 scale, Quaternion facing, Func<Vector3, List<Pose>> lay, ref Vector3 put)
        {
            _world.Vehicle.Standing(out Vector3 feet, out _, out float wide);
            List<Pose> was = lay(put);
            // each keeps to the room it was to be in, or out of doors
            var rooms = new List<(StructureSystem.Room Room, Pose At, bool Bound)>();
            Vector3 way = Vector3.zero, middle = Vector3.zero;
            foreach (Pose copy in was)
            {
                Vector3 foot = Foot(copy.position, def.OnWater);
                bool inside = _world.Structures.ZoneAt(foot, out StructureSystem.Room room, out Pose pose), hits = InUser(def, foot, copy.rotation, scale);
                rooms.Add((room, pose, inside && (hits || Within(room, pose, Block.Of(def.Bounds, foot, copy.rotation, scale)))));
                middle += foot / was.Count;
                if (hits && way == Vector3.zero) way = Flat(foot + copy.rotation * Vector3.Scale(def.Bounds.center, scale) - feet);
            }
            if (way.sqrMagnitude < 0.0025f) way = Flat(_world.Player.Look);
            float first = way.sqrMagnitude > 0.0001f ? Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg : 0f;
            Vector3 half = Vector3.Scale(def.Bounds.extents, scale);
            float across = new Vector2(half.x, half.z).magnitude, most = across * 2f + 4f, step = Mathf.Max(most / 40f, 0.1f), run = 0f;
            foreach (Pose copy in was) run = Mathf.Max(run, Flat(copy.position - middle).magnitude);
            List<Block> there = Around(middle, run + most + across + wide, id);
            for (int pass = 0; pass < 2; pass++)
            {
                for (float d = step; d <= most; d += step)
                    for (int k = 0; k < 16; k++)
                    {
                        float turn = (first + (k + 1) / 2 * (k % 2 == 0 ? 22.5f : -22.5f)) * Mathf.Deg2Rad;
                        Vector3 to = put + Quaternion.Inverse(facing) * (new Vector3(Mathf.Sin(turn), 0f, Mathf.Cos(turn)) * d);
                        if (!Fits(lay(to))) continue;
                        put = to;
                        return true;
                    }
                // what it was to stand in all the same (the next stretch of a wall) is no reason to go without it
                int before = there.Count;
                foreach (Pose copy in was) there.RemoveAll(b => b.Meets(Block.Of(def.Bounds, Foot(copy.position, def.OnWater), copy.rotation, scale)));
                if (there.Count == before) break;
            }
            return false;

            bool Fits(List<Pose> copies)
            {
                for (int i = 0; i < copies.Count; i++)
                {
                    Vector3 foot = Foot(copies[i].position, def.OnWater);
                    if (InUser(def, foot, copies[i].rotation, scale, 0.1f)) return false;
                    Block all = Block.Of(def.Bounds, foot, copies[i].rotation, scale);
                    if (rooms[i].Bound ? !Within(rooms[i].Room, rooms[i].At, all) : rooms[i].Room == null && Indoors(all)) return false;
                    if (Meets(def, foot, copies[i].rotation, scale, all, there)) return false;
                }
                return true;
            }
        }

        static bool Within(StructureSystem.Room room, Pose pose, in Block block)
        {
            Quaternion back = Quaternion.Inverse(pose.rotation);
            for (int i = 0; i < 4; i++)
            {
                Vector2 corner = block.Corner(i);
                Vector3 local = back * (new Vector3(corner.x, pose.position.y, corner.y) - pose.position);
                if (Mathf.Abs(local.x) > room.Size.x * 0.5f - 0.1f || Mathf.Abs(local.z) > room.Size.z * 0.5f - 0.1f) return false;     // (half the wall is the room's)
            }
            return true;
        }

        bool Indoors(in Block block)
        {
            if (!float.IsNaN(_world.Structures.FloorAt(new Vector3(block.At.x, 0f, block.At.y)))) return true;
            for (int i = 0; i < 4; i++) { Vector2 corner = block.Corner(i); if (!float.IsNaN(_world.Structures.FloorAt(new Vector3(corner.x, 0f, corner.y)))) return true; }
            return false;
        }

        /// <summary>Does one of these, put here, take up room that something in the list has? `all` is the block round all of it.</summary>
        static bool Meets(AssetDef def, Vector3 foot, Quaternion rotation, Vector3 scale, in Block all, List<Block> there)
        {
            List<Bounds> shapes = def.Shapes;
            foreach (Block other in there)
            {
                if (!all.Meets(other)) continue;
                if (shapes == null) return true;
                foreach (Bounds b in shapes) if (Block.Of(b, foot, rotation, scale).Meets(other)) return true;
            }
            return false;
        }

        /// <summary>What stood and lay about a place when it was looked at, to ask again and again whether there is room between it.</summary>
        public sealed class Obstacles
        {
            readonly List<Block> _there;
            internal Obstacles(World world, Vector3 middle, float reach) { _there = world.Objects.Around(middle, reach, null); }

            /// <summary>Does nothing come nearer than that to a place on the floor, between these two heights over it?</summary>
            public bool Clear(Vector3 floor, float wide, float low, float high)
            {
                var at = new Vector2(floor.x, floor.z);
                foreach (Block b in _there) if (b.High > floor.y + low && b.Low < floor.y + high && b.Off(at) < wide) return false;
                return true;
            }
        }

        /// <summary>What stands within reach of a place: all that is of a size to be walked round, but for the thing of this id. Not what flies, what lies flat, or who walks about.</summary>
        List<Block> Around(Vector3 middle, float reach, string except)
        {
            var there = new List<Block>();
            void Add(AssetDef def, Vector3 foot, Quaternion rotation, Vector3 scale)
            {
                Bounds all = def.Bounds;
                float far = reach + Vector3.Scale(all.center, scale).magnitude + Vector3.Scale(all.extents, scale).magnitude;
                if (Flat(foot - middle).sqrMagnitude > far * far) return;
                List<Bounds> shapes = def.Shapes;
                for (int i = shapes != null ? shapes.Count - 1 : 0; i >= 0; i--)
                {
                    Block b = Block.Of(shapes != null ? shapes[i] : all, foot, rotation, scale);
                    if (b.High - foot.y >= 0.3f && Mathf.Max(b.Half.x, b.Half.y) >= 0.1f) there.Add(b);
                }
            }
            foreach (Group g in _order)
            {
                if (g.Id == except || g.Id.StartsWith(World.Cover, StringComparison.Ordinal)) continue;
                AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
                if (def == null || def.Airborne) continue;
                foreach (Placement p in g.Items) if (p.Grounded) Add(def, Foot(p.Position, p.OnWater), p.Rotation, p.Scale * g.Scale);
            }
            foreach (Prop p in _world.Props.All)
                if (p != null && p.Def != null && p.Holder == null && p.GroupId != except) Add(p.Def, p.transform.position, p.transform.rotation, p.transform.localScale);
            return there;
        }

        // ------------------------------------------------------------------ in a room

        /// <summary>
        /// What is arranged in a room, each where it can stand: inside its walls, clear of the user, of what stands there and of
        /// one another, out of the doorways and of what swings in them, and leaving a way to walk from each door to the others.
        /// One that is not goes to the nearest place on the floor that is free, or along its wall, and is left out when there is
        /// none. Those that are well where they are stay there: with nothing in the way it is the arrangement it always was.
        /// </summary>
        /// <param name="size">How big they are, and how big the biggest may be.</param>
        List<Pose> Fitted(StructureSystem.Room room, Pose pose, Statement s, AssetDef def, List<Pose> spots, float size, float most)
        {
            if (_world.Again)
            {
                if (!(s.Fields.TryGetValue(TookKey, out object said) && said is List<object> kept)) return spots;
                var again = new List<Pose>();
                foreach (object one in kept)
                    if (one is List<object> v && v.Count == 4)
                    {
                        Vector3 at = pose.position + pose.rotation * new Vector3((float)Convert.ToDouble(v[0]), 0f, (float)Convert.ToDouble(v[2]));
                        again.Add(new Pose(new Vector3(at.x, (float)Convert.ToDouble(v[1]), at.z), pose.rotation * Quaternion.Euler(0f, (float)Convert.ToDouble(v[3]), 0f)));
                    }
                return again;
            }
            s.Fields.Remove(TookKey);
            Vector3 scale = Vector3.one * size, biggest = Vector3.one * most;
            bool firm = s.Flag("solid") || s.Flag("physics") && Largest(def, biggest) >= Kicked;
            // what is low (a rug, a cushion) is in nobody's way, and lies under other things
            bool stands = def.Bounds.max.y * size >= 0.3f;
            List<Block> there = stands ? Around(pose.position, new Vector2(room.Size.x, room.Size.z).magnitude * 0.5f, s.Str("id")) : new List<Block>();
            // (what hangs on a wall or over the floor hung there before without being minded)
            there.RemoveAll(b => b.Low > pose.position.y + 0.9f);
            int already = there.Count;
            if (stands) Doorways(room, pose, there);
            List<Vector2> route = null;

            Block Whole(Pose spot, Vector3 big) => Block.Of(def.Bounds, Foot(spot.position, def.OnWater), spot.rotation, big);
            bool Good(Pose spot, float spare)
            {
                Vector3 foot = Foot(spot.position, def.OnWater);
                if (!Within(room, pose, Block.Of(def.Bounds, foot, spot.rotation, biggest)) || firm && InUser(def, foot, spot.rotation, biggest, spare)) return false;
                Block all = Block.Of(def.Bounds, foot, spot.rotation, scale);
                if (stands && Meets(def, foot, spot.rotation, scale, all, there)) return false;
                if (stands && route != null && all.Low < pose.position.y + Headway) foreach (Vector2 step in route) if (all.Off(step) < Walks) return false;
                return true;
            }

            var gone = new bool[spots.Count];
            var mine = new List<(Block, int)>();
            int wrong = 0;
            for (int i = 0; i < spots.Count; i++)
            {
                if (!Good(spots[i], 0f)) { gone[i] = true; wrong++; continue; }
                Block all = Whole(spots[i], scale);
                there.Add(all);
                mine.Add((all, i));
            }
            if (stands && room.OpenSides.Count > 1)
            {
                route = Route(room, pose, there, already, mine);
                if (route != null)
                    foreach ((Block block, int i) in mine)
                        if (block.Low < pose.position.y + Headway && route.Exists(step => block.Off(step) < Walks)) { gone[i] = true; wrong++; there.Remove(block); }
            }
            if (wrong == 0) return spots;

            var fitted = new List<Pose>(spots);
            bool walls = s.Str("arrange", "loose") == "walls";
            Quaternion square = Quaternion.Euler(0f, -s.Num("rot_y"), 0f);
            float full = float.NaN;     // the way those face that there is no more room for
            for (int i = 0; i < spots.Count; i++)
            {
                if (!gone[i]) continue;
                float faces = spots[i].rotation.eulerAngles.y;
                if (Mathf.Abs(Mathf.DeltaAngle(faces, full)) < 1f) continue;
                // what stands against a wall is moved along it, unless it is through it
                bool along = walls && Within(room, pose, Whole(spots[i], biggest));
                foreach (Vector2 step in Steps(Mathf.Max(room.Size.x, room.Size.z)))
                {
                    if (along && step.y != 0f) continue;
                    var spot = new Pose(spots[i].position + (walls ? spots[i].rotation * square : pose.rotation) * new Vector3(step.x, 0f, step.y), spots[i].rotation);
                    if (!Good(spot, 0.1f)) continue;
                    fitted[i] = spot;
                    there.Add(Whole(spot, scale));
                    gone[i] = false;
                    break;
                }
                if (gone[i] && !along) full = faces;
            }
            for (int i = spots.Count - 1; i >= 0; i--) if (gone[i]) fitted.RemoveAt(i);
            var took = new List<object>();
            Quaternion back = Quaternion.Inverse(pose.rotation);
            foreach (Pose spot in fitted)
            {
                Vector3 at = back * (new Vector3(spot.position.x, 0f, spot.position.z) - new Vector3(pose.position.x, 0f, pose.position.z));
                took.Add(new List<object> { (double)at.x, (double)spot.position.y, (double)at.z, (double)(back * spot.rotation).eulerAngles.y });
            }
            s.Fields[TookKey] = took;
            return fitted;
        }

        /// <summary>How far from the middle of someone who walks through a room things have to stay, and how high over the floor what they walk under begins.</summary>
        const float Walks = 0.32f, Headway = 1.9f;

        /// <summary>The floor inside each doorway that has to be free to come in by, and for the door where it is one that swings in.</summary>
        void Doorways(StructureSystem.Room room, Pose pose, List<Block> there)
        {
            foreach (string side in room.OpenSides)
            {
                Vector3 inwards = pose.rotation * Quaternion.Euler(0f, Yaw(side), 0f) * Vector3.back, doorway = pose.position - inwards * (Across(room, side) * 0.5f);
                // (an open door stands along one side of this)
                bool door = _world.Structures.SwingsInto(doorway, inwards);
                float deep = door ? 1.3f : 0.8f;
                Vector3 middle = doorway + inwards * (deep * 0.5f);
                there.Add(new Block { At = new Vector2(middle.x, middle.z), Right = new Vector2(inwards.z, -inwards.x), Half = new Vector2(door ? 0.7f : 0.6f, deep * 0.5f), Low = pose.position.y, High = pose.position.y + Headway + 0.1f });
            }
        }

        static float Across(StructureSystem.Room room, string side) => side == "north" || side == "south" ? room.Size.z : room.Size.x;

        byte[] _floor = new byte[0];
        int[] _from = new int[0];

        /// <summary>
        /// The way someone walks from the first door of a room to each of the others: round what stands there, and through as little
        /// as can be of what is being put there (`mine`), which is to go elsewhere then. Null when they could not walk there as it is.
        /// </summary>
        List<Vector2> Route(StructureSystem.Room room, Pose pose, List<Block> there, int already, List<(Block, int)> mine)
        {
            float cell = Mathf.Max(0.1f, Mathf.Max(room.Size.x, room.Size.z) / 100f);
            // the floor in squares, from wall to wall as far as the middle of someone can go
            float wide = room.Size.x * 0.5f - 0.1f - Walks, deep = room.Size.z * 0.5f - 0.1f - Walks;
            if (wide < 0f || deep < 0f) return null;
            int nx = Mathf.FloorToInt(wide / cell), nz = Mathf.FloorToInt(deep / cell), w = nx * 2 + 1, h = nz * 2 + 1;
            if (_floor.Length < w * h) { _floor = new byte[w * h]; _from = new int[w * h]; }
            Array.Clear(_floor, 0, w * h);
            Quaternion back = Quaternion.Inverse(pose.rotation);
            Vector2 On(int k) { Vector3 at = pose.position + pose.rotation * new Vector3((k % w - nx) * cell, 0f, (k / w - nz) * cell); return new Vector2(at.x, at.z); }
            void Lay(in Block b, byte what)
            {
                if (b.Low > pose.position.y + Headway || b.High < pose.position.y + 0.15f) return;
                Vector3 at = back * (new Vector3(b.At.x, pose.position.y, b.At.y) - pose.position), right = back * new Vector3(b.Right.x, 0f, b.Right.y);
                Block here = b;
                here.At = new Vector2(at.x, at.z);
                here.Right = new Vector2(right.x, right.z);
                float reach = b.Half.magnitude + Walks;
                for (int x = Mathf.Max(Mathf.CeilToInt((at.x - reach) / cell), -nx), x1 = Mathf.Min(Mathf.FloorToInt((at.x + reach) / cell), nx); x <= x1; x++)
                    for (int z = Mathf.Max(Mathf.CeilToInt((at.z - reach) / cell), -nz), z1 = Mathf.Min(Mathf.FloorToInt((at.z + reach) / cell), nz); z <= z1; z++)
                    {
                        if (here.Off(new Vector2(x * cell, z * cell)) < Walks) _floor[(z + nz) * w + x + nx] = what;
                    }
            }
            foreach ((Block block, int _) in mine) Lay(block, 1);
            for (int i = 0; i < already; i++) Lay(there[i], 2);

            // each doorway, a step inside it
            var doors = new List<int>();
            foreach (string side in room.OpenSides)
            {
                Vector3 at = Quaternion.Euler(0f, Yaw(side), 0f) * Vector3.forward * (Across(room, side) * 0.5f);
                doors.Add((Mathf.Clamp(Mathf.RoundToInt(at.z / cell), -nz, nz) + nz) * w + Mathf.Clamp(Mathf.RoundToInt(at.x / cell), -nx, nx) + nx);
            }
            doors.Sort();       // (a set has no order of its own)
            var route = new List<Vector2>();
            var now = new Queue<int>();
            var later = new Queue<int>();
            for (int d = 1; d < doors.Count; d++)
            {
                // Outwards from the first door over all that is free, then a step further through what is in the way, and so on.
                Array.Fill(_from, -1, 0, w * h);
                now.Clear();
                later.Clear();
                if (_floor[doors[0]] == 2 || _floor[doors[d]] == 2) continue;
                _from[doors[0]] = doors[0];
                now.Enqueue(doors[0]);
                while (_from[doors[d]] < 0 && now.Count + later.Count > 0)
                {
                    if (now.Count == 0) (now, later) = (later, now);
                    int k = now.Dequeue(), x = k % w, z = k / w;
                    if (x > 0) Step(k, k - 1);
                    if (x < w - 1) Step(k, k + 1);
                    if (z > 0) Step(k, k - w);
                    if (z < h - 1) Step(k, k + w);
                }
                if (_from[doors[d]] < 0) continue;      // shut off already
                for (int k = doors[d]; ; k = _from[k]) { route.Add(On(k)); _floor[k] = 0; if (k == doors[0]) break; }
            }
            return route.Count > 0 ? route : null;

            void Step(int k, int to)
            {
                if (_from[to] >= 0 || _floor[to] == 2) return;
                _from[to] = k;
                (_floor[to] == 0 ? now : later).Enqueue(to);
            }
        }

        /// <summary>Steps to try from one place that will not do, a quarter of a metre apart, as far as `reach`: a ring further out each time.</summary>
        static IEnumerable<Vector2> Steps(float reach)
        {
            const float apart = 0.25f;
            for (int ring = 1, n = Mathf.CeilToInt(reach / apart); ring <= n; ring++)
                for (int aside = 0; aside <= ring; aside++)
                    for (int turn = 0; turn < (aside == 0 || aside == ring ? 4 : 8); turn++)
                    {
                        float x = turn < 4 ? aside : -aside, y = ring;
                        yield return (turn % 4 == 0 ? new Vector2(x, y) : turn % 4 == 1 ? new Vector2(y, -x) : turn % 4 == 2 ? new Vector2(-x, -y) : new Vector2(-y, x)) * apart;
                    }
        }

        internal static float Largest(AssetDef def, Vector3 scale)
        {
            Vector3 size = Vector3.Scale(def.Bounds.size, scale);
            return Mathf.Max(size.x, size.y, size.z);
        }
    }
}
