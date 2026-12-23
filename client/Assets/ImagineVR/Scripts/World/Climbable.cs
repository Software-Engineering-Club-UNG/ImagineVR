using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>One piece of an asset that may be gripped and climbed: a box, lying the way the piece lies.</summary>
    public struct ClimbHold
    {
        public Matrix4x4 Into, Out;     // from the asset's space to the piece's own, and back
        public Bounds Box;
    }

    /// <summary>
    /// Something standing in the world that the user may take hold of and pull themselves up: `climb`
    /// on a spawn, a scatter or a `make`, an asset that always is (a ladder), or a made thing some of
    /// whose parts are. It sits on the thing's body, so it goes when the thing goes.
    /// </summary>
    public sealed class Climbable : MonoBehaviour
    {
        public static readonly List<Climbable> All = new List<Climbable>();
        AssetDef _def;
        bool _whole;

        void OnEnable() { All.Add(this); }
        void OnDisable() { All.Remove(this); }

        /// <summary>
        /// How far a hand is from it. The body of a thing is one box round all of it, which keeps a
        /// hand off a piece set back in it (the rungs up the side of a tower under its eaves), so a
        /// piece may be taken from a little further away.
        /// </summary>
        public float Distance(Vector3 hand)
        {
            Vector3 local = transform.InverseTransformPoint(hand);
            if (_whole) return Vector3.Distance(hand, transform.TransformPoint(_def.Bounds.ClosestPoint(local)));
            float best = float.MaxValue;
            foreach (ClimbHold hold in _def.Holds)
            {
                Vector3 near = hold.Out.MultiplyPoint3x4(hold.Box.ClosestPoint(hold.Into.MultiplyPoint3x4(local)));
                best = Mathf.Min(best, Vector3.Distance(hand, transform.TransformPoint(near)));
            }
            return Mathf.Max(0f, best - 0.35f);
        }

        /// <summary>Makes a group climbable, or not, as its statement and its asset say. What is climbed is also solid: it must be stood on.</summary>
        public static void Apply(World world, Statement s, Group g, AssetDef def)
        {
            if (def == null || g.Id.StartsWith(ImagineVR.World.Cover, System.StringComparison.Ordinal)) return;
            Mesh built = def.Mesh;      // its pieces are known once it is
            if (built == null) return;
            bool whole = s.Has("climb") ? s.Flag("climb") : def.Climb;
            bool want = whole || !s.Has("climb") && def.Holds.Count > 0;
            if (want) ThingSettings.Hittables(world, g);
            foreach (GameObject extra in g.Extras)
            {
                if (extra == null || extra.name != "Solid" && extra.GetComponent<Mover>() == null) continue;
                Climbable c = extra.GetComponent<Climbable>();
                if (!want) { if (c != null) Destroy(c); continue; }
                if (c == null) c = extra.AddComponent<Climbable>();
                c._def = def;
                c._whole = whole;
            }
        }

        /// <summary>`modify`: climbing turned on or off, or put back on the new copies when there are more of them.</summary>
        public static void Modify(World world, Statement s)
        {
            if (!s.Has("climb") && !s.Has("count")) return;
            foreach (string id in world.Objects.Targets(s.Str("id")))      // all that the rest of the change was for
            {
                Group g = world.Objects.Get(id);
                if (g == null || g.Source == null || g.Asset == null || g.Removing) continue;
                if (s.Has("climb")) g.Source.Fields["climb"] = s.Flag("climb");
                Apply(world, g.Source, g, Library.FindAsset(g.Asset));
            }
        }
    }
}
