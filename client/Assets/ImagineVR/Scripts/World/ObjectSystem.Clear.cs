using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What gives way so that the user is not shut in: something with a body that would come up round them where they stand is
    /// put beside them, and is left out when there is nowhere beside them. They themselves are never moved for it.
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
                const float touch = 0.03f;
                if (High - 0.1f < o.Low || o.High - 0.1f < Low) return false;
                Vector2 d = o.At - At;
                return Along(Right, d, o) > touch && Along(new Vector2(-Right.y, Right.x), d, o) > touch && Along(o.Right, d, o) > touch && Along(new Vector2(-o.Right.y, o.Right.x), d, o) > touch;
            }

            float Along(Vector2 axis, Vector2 d, in Block o) => Reach(axis) + o.Reach(axis) - Mathf.Abs(Vector2.Dot(axis, d));
            float Reach(Vector2 axis) => Half.x * Mathf.Abs(Vector2.Dot(axis, Right)) + Half.y * Mathf.Abs(axis.y * Right.x - axis.x * Right.y);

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
            if (way.sqrMagnitude < 0.0025f) way = Flat(_world.Head.forward);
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
        /// What is arranged in a room, each where it can stand: one that would come up round the user goes to the nearest
        /// place on the floor that is free, or along its wall, and is left out when there is none.
        /// </summary>
        /// <param name="left">How many were left out.</param>
        List<Pose> Fitted(StructureSystem.Room room, Pose pose, Statement s, AssetDef def, List<Pose> spots, float size, out int left)
        {
            left = 0;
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
            bool firm = s.Flag("solid") || s.Flag("physics") && Largest(def, Vector3.one * size) >= Kicked;
            Vector3 scale = Vector3.one * size;
            bool Wrong(Pose spot, float spare) => firm && InUser(def, Foot(spot.position, def.OnWater), spot.rotation, scale, spare);
            if (!spots.Exists(spot => Wrong(spot, 0f))) return spots;

            // those that are well where they are stay there
            var fitted = new List<Pose>(spots);
            List<Block> there = Around(pose.position, new Vector2(room.Size.x, room.Size.z).magnitude * 0.5f, s.Str("id"));
            var gone = new bool[spots.Count];
            for (int i = 0; i < spots.Count; i++)
                if (Wrong(spots[i], 0f)) gone[i] = true;
                else there.Add(Block.Of(def.Bounds, Foot(spots[i].position, def.OnWater), spots[i].rotation, scale));
            bool walls = s.Str("arrange", "loose") == "walls", full = false;
            List<Vector2> near = null;
            for (int i = 0; i < spots.Count; i++)
            {
                if (!gone[i] || full) continue;
                near ??= Steps(Mathf.Max(room.Size.x, room.Size.z));
                full = true;
                foreach (Vector2 step in near)
                {
                    if (walls && step.y != 0f) continue;
                    var spot = new Pose(spots[i].position + (walls ? spots[i].rotation : pose.rotation) * new Vector3(step.x, 0f, step.y), spots[i].rotation);
                    Vector3 foot = Foot(spot.position, def.OnWater);
                    Block all = Block.Of(def.Bounds, foot, spot.rotation, scale);
                    if (!Within(room, pose, all) || Wrong(spot, 0.1f) || Meets(def, foot, spot.rotation, scale, all, there)) continue;
                    fitted[i] = spot;
                    there.Add(all);
                    gone[i] = full = false;
                    break;
                }
            }
            for (int i = spots.Count - 1; i >= 0; i--) if (gone[i]) { fitted.RemoveAt(i); left++; }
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

        /// <summary>Places to try round one that will not do, a quarter of a metre apart, nearest first.</summary>
        static List<Vector2> Steps(float reach)
        {
            const float apart = 0.25f;
            int n = Mathf.CeilToInt(reach / apart);
            var steps = new List<Vector2>();
            for (int i = -n; i <= n; i++) for (int k = -n; k <= n; k++) if (i != 0 || k != 0) steps.Add(new Vector2(i, k) * apart);
            steps.Sort((a, b) =>
            {
                int nearer = a.sqrMagnitude.CompareTo(b.sqrMagnitude);
                return nearer != 0 ? nearer : a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y);
            });
            return steps;
        }

        internal static float Largest(AssetDef def, Vector3 scale)
        {
            Vector3 size = Vector3.Scale(def.Bounds.size, scale);
            return Mathf.Max(size.x, size.y, size.z);
        }
    }
}
