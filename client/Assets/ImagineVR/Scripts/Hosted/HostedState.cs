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
            public Vector3 At, Size, V;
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
                if (Tint != Color.white) row["tint"] = Hex(Tint);
                if (Flags != 0) row["flags"] = (double)Flags;
                if (Does != 0) row["does"] = (double)Does;
                if (Held != null) row["held"] = Held;
                if (Max > 0f) row["hp"] = Numbers(Hp, Max);
                if (!string.IsNullOrEmpty(Role)) row["role"] = Role;
                return row;
            }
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

        public static string Hex(Color c) => "#" + ColorUtility.ToHtmlStringRGBA(c);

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
                    Size = p.transform.localScale, V = body.isKinematic ? Vector3.zero : body.linearVelocity, Tint = p.Tint,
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
