using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// One still thing put somewhere exactly (`edits-v1`): moved and turned by so much, or stood in a row with others. Its drawing, its body, its label and
    /// what turns on it go as one, and it stays the very thing it was to the rules about it.
    /// Where it comes to is written into the statement that made it, in that statement's own measure, and that is what a
    /// save keeps, a `reset` goes back to and the server is told: never that it was moved, which said again would move it
    /// again. (The server's half is imagine/exact.py.)
    /// </summary>
    public sealed partial class ObjectSystem
    {
        /// <summary>The fields of a spawn that say where it is.</summary>
        internal static readonly string[] Placing = { "at", "place", "distance", "height", "rot_y", "on", "offset", "solid", TookKey };

        /// <summary>The one thing of this id, if it stands still and can be put somewhere exactly; or null, and why not.</summary>
        Group Steady(string id, out string why)
        {
            why = null;
            Group g = Get(id);
            bool alive = Creature.All.Exists(c => c != null && c.GroupId == id && HostedState.Of(_world, c));
            if (alive || g != null && (g.Motion.x != 0f || g.Extras.Exists(e => e != null && e.GetComponent<Mover>() != null))) why = "it moves by itself";
            else if (_world.Props.All.Exists(p => p != null && p.GroupId == id)) why = "it is loose, and lies wherever it was last pushed";
            else if (g == null || g.Items.Count == 0) why = "there is nothing of that name here";
            else if (g.Kind != "spawn" || g.Source == null || g.Items.Count > 1 || g.Source.Int("repeat", 1) > 1) why = "it is one of several things put there together";
            return why == null ? g : null;
        }

        /// <summary>A `modify` that says how far to `move` something (right, up and ahead, as the user faced) and how far to `turn` it: all of that, or none of it and why.</summary>
        void Shift(List<string> meant, Statement s)
        {
            Group g = null;
            string why = "there is nothing of that name here";
            if (meant.Count > 1) why = meant.Count + " things go by that name";
            else if (meant.Count == 1 && _world.Joints.Ties(meant[0])) why = "something is joined to it";
            else if (meant.Count == 1) g = Steady(meant[0], out why);
            if (g != null)
            {
                Placement p = g.Items[0];
                Vector3 at = Beyond(g, s.Frame().rotation * s.Vec("move", Vector3.zero));
                Quaternion turned = Quaternion.Euler(0f, s.Num("turn"), 0f) * p.Rotation;
                why = Barred(g, at, turned);
                if (why == null) { Put(g, at, turned, s); return; }
                Tell(g);        // (the server has it moved)
            }
            _world.Note("the " + s.Str("id", "").Replace('_', ' ') + " was not moved: " + why);
            bool only = true;       // that was all it said
            foreach (string key in s.Fields.Keys) only &= key == "op" || key == "id" || key == "move" || key == "turn" || key == "frame";
            _world.Outcomes.Failed("it was not moved: " + why, only);
        }

        /// <summary>
        /// An `arrange`: single still things in the order they are named, the first and the last where they stand and the others on the
        /// line between those, with the same room between each and the next. Each keeps its height and the way it faces. All of them, or none and why.
        /// </summary>
        public void Arrange(Statement s)
        {
            List<string> ids = s.StrList("ids") ?? new List<string>();
            string why = ids.Count < 3 ? "it takes a first, a last and something between them" : null;
            var row = new List<Group>();
            var blocks = new List<Block>();
            foreach (string id in ids)
            {
                if (why != null) break;
                Group g = Steady(id, out why);
                if (g != null && _world.Joints.Ties(id)) why = "something is joined to it";
                if (row.Contains(g)) why = "it was named twice";
                if (why != null) { why = "the " + id.Replace('_', ' ') + ": " + why; break; }
                Placement p = g.Items[0];
                row.Add(g);
                blocks.Add(Block.Of((Library.FindAsset(g.Asset) ?? Library.Asset("cube")).Bounds, Foot(p.Position, p.OnWater), p.Rotation, p.Scale * g.Scale));
            }
            var to = new List<Vector3>();
            if (why == null)
            {
                Vector2 line = blocks[row.Count - 1].At - blocks[0].At, way = line.normalized;
                // what is left of the way between the two at the ends, when all that is to stand there does
                float room = line.magnitude - blocks[0].Reach(way) - blocks[row.Count - 1].Reach(way), along = blocks[0].Reach(way);
                for (int i = 1; i < row.Count - 1; i++) room -= blocks[i].Reach(way) * 2f;
                if (room < 0f) why = string.Format(System.Globalization.CultureInfo.InvariantCulture, "they need {0:0.##} m more between the first and the last", -room);
                for (int i = 1; i < row.Count - 1 && why == null; i++)
                {
                    along += room / (row.Count - 1) + blocks[i].Reach(way);
                    Vector2 off = blocks[0].At + way * along - blocks[i].At;
                    along += blocks[i].Reach(way);
                    to.Add(Beyond(row[i], new Vector3(off.x, 0f, off.y)));
                    why = Barred(row[i], to[i - 1], row[i].Items[0].Rotation);
                    if (why != null) why = "the " + row[i].Id.Replace('_', ' ') + ": " + why;
                }
            }
            if (why == null) for (int i = 1; i < row.Count - 1; i++) Put(row[i], to[i - 1], row[i].Items[0].Rotation, s);
            else
            {
                _world.Note("nothing was lined up: " + why);
                _world.Outcomes.Failed(why, true);
            }
        }

        /// <summary>Where something would be, so far from where it is: as high over the ground there, or if it stands on something as high as it is.</summary>
        Vector3 Beyond(Group g, Vector3 by)
        {
            Placement p = g.Items[0];
            return g.Source.Str("on") != null ? Above(Foot(p.Position, p.OnWater) + by, p.OnWater) : p.Position + by;
        }

        /// <summary>What keeps a thing from standing there: the edge of the place, the wall of the room it is in, the user. Null for nothing.</summary>
        string Barred(Group g, Vector3 at, Quaternion rotation)
        {
            Placement p = g.Items[0];
            AssetDef def = Library.FindAsset(g.Asset) ?? Library.Asset("cube");
            Vector3 scale = p.Scale * g.Scale, was = Foot(p.Position, p.OnWater), foot = Foot(at, p.OnWater);
            if (Flat(foot).magnitude > Mathf.Max(World.Radius, Flat(was).magnitude)) return "that is past the edge of this place";
            if (_world.Structures.ZoneAt(was, out StructureSystem.Room room, out Pose pose) && Within(room, pose, Block.Of(def.Bounds, was, p.Rotation, scale))
                && !(_world.Structures.ZoneAt(foot, out room, out pose) && Within(room, pose, Block.Of(def.Bounds, foot, rotation, scale)))) return "there is a wall in the way";
            // (an exact place is that place or none: nothing gives way beside it, and where they stand in it already it may be moved off them)
            bool solid = g.Extras.Exists(e => e != null && e.name == "Solid");
            return solid && InUser(def, foot, rotation, scale) && !InUser(def, was, p.Rotation, scale) ? "you are standing there" : null;
        }

        /// <summary>
        /// Puts a single still thing here, turned so, with what stands on it, and writes that down: in its own statement, for the save
        /// (in `s`, if one says so), and for the server. `stays`: it goes with what it stands on, or has to touch that again.
        /// </summary>
        void Put(Group g, Vector3 at, Quaternion rotation, Statement s, bool stays = false)
        {
            List<Prop> loose = s != null ? Lying(g, out _) : null;
            Placement p = g.Items[0];
            Vector3 from = Foot(p.Position, p.OnWater), to = Foot(at, p.OnWater);
            Quaternion by = rotation * Quaternion.Inverse(p.Rotation);
            foreach (GameObject extra in g.Extras)
            {
                if (extra == null) continue;
                extra.transform.SetPositionAndRotation(to + by * (extra.transform.position - from), by * extra.transform.rotation);
                if (extra.TryGetComponent(out Footing f)) f.Above += at.y - p.Position.y;
            }
            Emitters.Carry(g.Id, to - from);
            p.Position = at;
            p.Rotation = rotation;
            g.Items[0] = p;
            g.Dirty = true;
            Physics.SyncTransforms();       // nothing is met any more where it stood

            if (s != null) Carry(g.Id, loose, from, to, by, s);
            if (stays)
            {
                Seated(g.Source, to, rotation * Quaternion.Inverse(Turned(g.Source)));
                if (s != null) Written(g.Id, g.Source, s);
                Tell(g);
                return;
            }
            Pose frame = Measure(g.Source, out bool indoors);
            Quaternion back = Quaternion.Inverse(frame.rotation);
            Vector3 put = back * (new Vector3(at.x, indoors ? to.y : at.y, at.z) - frame.position);
            g.Source.TryVec3("rot", out Vector3 euler);
            float yaw = (back * rotation * Quaternion.Inverse(Quaternion.Euler(euler.x, 0f, euler.z))).eulerAngles.y - euler.y;
            // (as Spawn has it: but for a plain shape, and in a room, a turn is counted from facing the user)
            if (!indoors && !(Library.FindAsset(g.Source.Str("asset", "cube")) ?? Library.Asset("cube")).Primitive) yaw -= Mathf.Atan2(-put.x, -put.z) * Mathf.Rad2Deg;
            foreach (string key in Placing) if (key != "solid") g.Source.Fields.Remove(key);
            g.Source.Fields["at"] = List(put);
            g.Source.Fields["rot_y"] = (double)Mathf.DeltaAngle(0f, yaw);
            if (s != null) Written(g.Id, g.Source, s);
            Tell(g);
        }

        /// <summary>For the save: this is where a thing is by its own statement, since `s`.</summary>
        static void Written(string id, Statement source, Statement s)
        {
            var placed = new Dictionary<string, object>();
            foreach (string key in Placing) if (source.Has(key)) placed[key] = source.Fields[key];
            (s.Moved ??= new Dictionary<string, Dictionary<string, object>>())[id] = placed;
        }

        /// <summary>What a spawn's `at` is measured from: the middle of its room's floor, or where the user stood.</summary>
        Pose Measure(Statement source, out bool indoors)
        {
            Pose room = default;
            indoors = source.Has("room") && _world.Structures.TryRoomPose(source.Str("room"), out room);
            return indoors ? room : source.Frame();
        }

        /// <summary>The server is told where a single thing stands now, as its statement measures it.</summary>
        void Tell(Group g) => _world.Outcomes.Moved(g.Id, Told(g.Source, g.Items[0].Position, g.Items[0].OnWater), g.Source.Num("rot_y"));

        /// <summary>A place as the server is told it: in a room from the middle of its floor and along its walls.</summary>
        Vector3 Told(Statement source, Vector3 at, bool onWater)
        {
            Pose frame = Measure(source, out bool indoors);
            return indoors ? Quaternion.Inverse(frame.rotation) * (Foot(at, onWater) - frame.position) : at;
        }
    }
}
