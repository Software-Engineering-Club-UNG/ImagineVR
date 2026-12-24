using UnityEngine;

namespace ImagineVR
{
    public sealed partial class ObjectSystem
    {
        /// <summary>
        /// The item is exactly there, and has that number, as in the world that this one shows. What stands beside it goes with it: its body, its label, the pieces of
        /// it that turn.
        /// </summary>
        public void Put(Group g, int index, Placement to)
        {
            Placement was = g.Items[index];
            (to.Mesh, to.Tint, to.AbsoluteTint, to.Grounded, to.OnWater) = (was.Mesh, was.Tint, was.AbsoluteTint, was.Grounded, was.OnWater);
            g.Items[index] = to;
            if (was.Position == to.Position && was.Rotation == to.Rotation && was.Scale == to.Scale) return;
            foreach (GameObject extra in g.Extras)
            {
                if (!Footing.For(extra, was)) continue;
                Footing f = extra.GetComponent<Footing>();
                f.Above += to.Position.y - was.Position.y;
                Vector3 beside = extra.transform.position - was.Position;
                extra.transform.SetPositionAndRotation(Foot(new Vector3(to.Position.x + beside.x, f.Above, to.Position.z + beside.z), f.OnWater), to.Rotation * Quaternion.Inverse(was.Rotation) * extra.transform.rotation);
                if (was.Scale.x > 0f && was.Scale.y > 0f && was.Scale.z > 0f)
                    extra.transform.localScale = Vector3.Scale(extra.transform.localScale, new Vector3(to.Scale.x / was.Scale.x, to.Scale.y / was.Scale.y, to.Scale.z / was.Scale.z));
            }
            g.Dirty = true;
        }

        /// <summary>One more, for which nothing here had made any.</summary>
        public void Put(Group g, Placement more)
        {
            AssetDef def = Library.FindAsset(g.Asset ?? "");
            if (def == null) return;
            int number = more.Number;
            (more.Mesh, more.Tint, more.Grounded, more.OnWater) = (def.Mesh, Color.white, true, def.OnWater);
            g.Add(more);
            more.Number = number;
            g.Items[g.Items.Count - 1] = more;
            if (g.Source != null && g.Source.Flag("solid")) Solidify(g, def, more.Position, more.Rotation, more.Scale * g.Scale);
        }
    }
}
