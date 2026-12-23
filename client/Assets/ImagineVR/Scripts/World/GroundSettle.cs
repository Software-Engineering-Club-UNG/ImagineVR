using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>What stands on ground that is being changed: what must not be undermined, and what settles onto the new heights.</summary>
    static class GroundSettle
    {
        static readonly List<Transform> Standing = new List<Transform>();
        static readonly List<float> Before = new List<float>();

        /// <summary>The footprints of solid scenery within reach: its bodies do not move, so the ground under them must not.</summary>
        public static void Footprints(World world, float x, float z, float reach, List<Rect> into)
        {
            var near = new Rect(x - reach, z - reach, reach * 2f, reach * 2f);
            foreach (Group g in world.Objects.Groups)
                foreach (GameObject extra in g.Extras)
                {
                    if (extra == null || extra.name != "Solid") continue;
                    foreach (BoxCollider box in extra.GetComponents<BoxCollider>())
                    {
                        Bounds b = box.bounds;
                        var foot = Rect.MinMaxRect(b.min.x, b.min.z, b.max.x, b.max.z);
                        if (foot.Overlaps(near)) into.Add(foot);
                    }
                }
        }

        /// <summary>Before the ground moves: how high it is under everything that will have to move with it.</summary>
        public static void Note(World world, Rect area)
        {
            Standing.Clear();
            Before.Clear();
            foreach (Group g in world.Objects.Groups)
                foreach (GameObject extra in g.Extras)
                {
                    if (extra == null || extra.TryGetComponent(out Creature _)) continue;   // the living find their own feet
                    Vector3 p = extra.transform.position;
                    if (!area.Contains(new Vector2(p.x, p.z))) continue;
                    Standing.Add(extra.transform);
                    Before.Add(world.SurfaceHeight(p.x, p.z));
                }
        }

        public static void Settle(World world, Rect area)
        {
            for (int i = 0; i < Standing.Count; i++)
            {
                if (Standing[i] == null) continue;
                Vector3 p = Standing[i].position;
                p.y += world.SurfaceHeight(p.x, p.z) - Before[i];
                Standing[i].position = p;
            }
            Standing.Clear();
            Before.Clear();
            // only the groups with something there are drawn again (ObjectSystem.Render spreads that over frames)
            foreach (Group g in world.Objects.Groups)
                foreach (Placement p in g.Items)
                    if (p.Grounded && area.Contains(new Vector2(p.Position.x, p.Position.z))) { g.Dirty = true; break; }
            world.Objects.Reseat();
        }
    }
}
