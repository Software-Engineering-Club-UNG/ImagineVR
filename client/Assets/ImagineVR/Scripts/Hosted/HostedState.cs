using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What a world is just now, in the words of docs/hosted-play.md, "Commits": read out of the Mac's world to be sent, and out of the headset's to be compared
    /// with it. What grows on the ground by itself (`World.Cover`) is in none of it: both make it for themselves, and nobody can do anything with it.
    /// </summary>
    public static class HostedState
    {
        public const int Given = 1, Floating = 2, Asleep = 4;

        /// <summary>One of what is loose, alive or travels.</summary>
        public struct Thing
        {
            public int I;
            public string As, Of, Asset, Held, Role;
            public Vector3 At, Size, V, W;
            public Quaternion Q;
            public Color Tint;
            public int Flags, Does;
            /// <summary>What is left of its health, and the most it had. 0 for one that has none.</summary>
            public float Hp, Max;

            public Dictionary<string, object> Row()
            {
                var row = new Dictionary<string, object> { ["i"] = (double)I, ["as"] = As, ["of"] = Of, ["asset"] = Asset, ["at"] = Numbers(At.x, At.y, At.z), ["q"] = Turn(Q) };
                if (Size != Vector3.one) row["size"] = Numbers(Size.x, Size.y, Size.z);
                if (V != Vector3.zero) row["v"] = Numbers(V.x, V.y, V.z);
                if (W != Vector3.zero) row["w"] = Numbers(W.x, W.y, W.z);
                if (Tint != Color.white) row["tint"] = Hex(Tint);
                if (Flags != 0) row["flags"] = (double)Flags;
                if (Does != 0) row["does"] = (double)Does;
                if (Held != null) row["held"] = Held;
                if (Max > 0f) row["hp"] = Numbers(Hp, Max);
                if (!string.IsNullOrEmpty(Role)) row["role"] = Role;
                return row;
            }
        }

        /// <summary>The same thing, but for what `with` says of it, in the words of `Row`.</summary>
        public static Thing Read(Dictionary<string, object> with, Thing thing = default)
        {
            Statement s = Statement.Wrap(with);
            if (with.Number("i") is double i) thing.I = (int)i;        // (as a float it would be another one, from 17 million on)
            if (with.ContainsKey("as")) (thing.As, thing.Size, thing.Q, thing.Tint) = (s.Str("as"), Vector3.one, Quaternion.identity, Color.white);
            if (with.ContainsKey("of")) thing.Of = s.Str("of");
            if (with.ContainsKey("asset")) thing.Asset = s.Str("asset");
            if (s.Has("at")) thing.At = s.Vec("at", thing.At);
            if (with.TryGetValue("q", out object q) && q is List<object> turn && turn.Count == 4) thing.Q = Turn(turn, 0);
            if (with.ContainsKey("size")) thing.Size = s.Vec("size", Vector3.one);
            if (with.ContainsKey("v")) thing.V = s.Vec("v", Vector3.zero);
            if (with.ContainsKey("w")) thing.W = s.Vec("w", Vector3.zero);
            if (with.ContainsKey("tint")) thing.Tint = s.TryColor("tint", out Color tint) ? tint : Color.white;
            if (with.ContainsKey("flags")) thing.Flags = s.Int("flags");
            if (with.ContainsKey("does")) thing.Does = s.Int("does");
            if (with.ContainsKey("held")) thing.Held = s.Str("held");
            if (with.ContainsKey("role")) thing.Role = s.Str("role");
            if (with.TryGetValue("hp", out object hp)) (thing.Hp, thing.Max) = hp is List<object> of && of.Count == 2 ? (Number(of, 0), Number(of, 1)) : (0f, 0f);
            return thing;
        }

        public static float Number(List<object> list, int at) => at < list.Count && list[at] is double n && !double.IsNaN(n) ? Mathf.Clamp((float)n, -1e6f, 1e6f) : 0f;

        static Quaternion Turn(List<object> list, int at)
        {
            var q = new Quaternion(Number(list, at), Number(list, at + 1), Number(list, at + 2), Number(list, at + 3));
            return Quaternion.Dot(q, q) < 0.5f ? Quaternion.identity : q.normalized;
        }

        /// <summary>One that stands, as `Row` writes it.</summary>
        public static Placement Stands(List<object> row, int number)
        {
            var at = new Vector3(Number(row, 0), Number(row, 1), Number(row, 2));
            if (row.Count < 12) return new Placement(null, at, Number(row, 3), Number(row, 4), Color.white) { Number = number };
            return new Placement(null, at, 0f, 1f, Color.white) { Number = number, Rotation = Turn(row, 5), Scale = new Vector3(Number(row, 9), Number(row, 10), Number(row, 11)) };
        }

        public static List<object> Numbers(params float[] values)
        {
            var list = new List<object>(values.Length);
            foreach (float v in values) list.Add(Math.Round(v, 3));
            return list;
        }

        /// <summary>A turn, with a figure more than the rest has: a thousandth of it is more than a tenth of a degree.</summary>
        public static List<object> Turn(Quaternion q)
        {
            var list = new List<object>(4);
            for (int k = 0; k < 4; k++) list.Add(Math.Round(q[k], 5));
            return list;
        }

        public static string Hex(Color c) => "#" + ColorUtility.ToHtmlStringRGB(c);

        /// <summary>The colour of an effect, which says as well how far one sees through it.</summary>
        public static Color Seen(string hex) => hex != null && ColorUtility.TryParseHtmlString(hex, out Color c) ? c : Color.white;

        public static bool Covers(Group g) => g.Id.StartsWith(World.Cover, StringComparison.Ordinal);

        /// <summary>Whether it is of that world: there may be two of them while one is being built aside.</summary>
        public static bool Of(World world, Component c) => c != null && c.transform.IsChildOf(world.transform);

        static void Health(GameObject of, ref Thing thing)
        {
            if (of.TryGetComponent(out Health life)) (thing.Hp, thing.Max) = (life.Hp, life.Max);
        }

        /// <summary>All that are loose, alive or travel, in the order of their numbers.</summary>
        public static void Things(World world, List<Thing> into)
        {
            into.Clear();
            foreach (Prop p in world.Props.All)
            {
                if (p == null) continue;
                Rigidbody body = p.Body;
                var thing = new Thing
                {
                    I = p.Number, As = "prop", Of = p.GroupId, Asset = p.Def.Id, At = p.Held ? p.transform.position : body.position, Q = p.Held ? p.transform.rotation : body.rotation,
                    Size = p.transform.localScale, V = body.isKinematic ? Vector3.zero : body.linearVelocity, W = body.isKinematic ? Vector3.zero : body.angularVelocity, Tint = p.Tint,
                    Flags = (p.Given ? Given : 0) | (p.Floating ? Floating : 0) | (p.Parked ? Asleep : 0), Held = p.Held ? p.Holder.Right ? "r" : "l" : null
                };
                Health(p.gameObject, ref thing);
                into.Add(thing);
            }
            foreach (Creature c in Creature.All)
            {
                if (!Of(world, c)) continue;
                var thing = new Thing
                {
                    I = c.Number, As = "creature", Of = c.GroupId, Asset = c.Def.Id, At = c.transform.position, Q = c.transform.rotation, Size = Vector3.one * c.Size, Tint = c.Tint,
                    Does = c.Does, Role = c.Role
                };
                Health(c.gameObject, ref thing);
                into.Add(thing);
            }
            foreach (Group g in world.Objects.Groups)
                foreach (GameObject extra in g.Extras)
                {
                    if (extra == null || !extra.TryGetComponent(out Mover m)) continue;
                    var thing = new Thing
                    {
                        I = m.Number, As = "mover", Of = g.Id, Asset = m.Def.Id, At = extra.transform.position, Q = extra.transform.rotation, Size = extra.transform.localScale, Tint = m.Tint
                    };
                    Health(extra, ref thing);
                    into.Add(thing);
                }
            Vehicle ride = world.Vehicle;
            if (ride != null && ride.HostedNumber > 0)
            {
                Pose at = ride.RideFrame;
                into.Add(new Thing
                {
                    I = ride.HostedNumber, As = "mover", Of = "hosted.ride." + ride.HostedNumber, Asset = ride.Asset,
                    At = at.position, Q = at.rotation, Size = Vector3.one, Tint = ride.Tint, V = ride.RideSpeed
                });
            }
            into.Sort((a, b) => a.I.CompareTo(b.I));
        }

        /// <summary>
        /// One that stands, as `scenery` has it: `[x,y,z,yaw,size]`, and where that isn't all of it the whole turn and the three sizes after that,
        /// `[x,y,z,yaw,size,qx,qy,qz,qw,sx,sy,sz]`. Its height is that above the ground if it stands on it.
        /// </summary>
        public static List<object> Row(in Placement p)
        {
            float yaw = p.Rotation.eulerAngles.y;
            List<object> row = Numbers(p.Position.x, p.Position.y, p.Position.z, yaw, p.Scale.x);
            if (Quaternion.Angle(Quaternion.Euler(0f, yaw, 0f), p.Rotation) < 0.05f && p.Scale.x == p.Scale.y && p.Scale.x == p.Scale.z) return row;
            row.AddRange(Turn(p.Rotation));
            row.AddRange(Numbers(p.Scale.x, p.Scale.y, p.Scale.z));
            return row;
        }

        /// <summary>What is hurt of the scenery, by the number of the one that stands there: what is left, and the most it had.</summary>
        public static void Hurt(World world, Dictionary<int, (float Hp, float Max)> into)
        {
            into.Clear();
            foreach (Hittable h in Hittable.All)
            {
                if (!Of(world, h) || !h.TryGetComponent(out Health life) || life.Hp >= life.Max || h.GetComponent<Mover>() != null) continue;
                Group g = world.Objects.Get(h.Group);
                if (g == null) continue;
                foreach (Placement p in g.Items) if (Footing.For(h.gameObject, p)) { into[p.Number] = (life.Hp, life.Max); break; }
            }
        }

        /// <summary>Every door: whether it is to be open, and whether it is locked.</summary>
        public static Dictionary<string, (bool Open, bool Locked)> Doors(World world)
        {
            var open = new List<object>();
            var locked = new List<object>();
            world.Structures.LeftDoors(open, locked);
            var all = new Dictionary<string, (bool, bool)>();
            foreach (string id in open) all[id] = (true, locked.Contains(id));
            foreach (string id in locked) if (!all.ContainsKey(id)) all[id] = (false, true);
            return all;
        }
    }
}
