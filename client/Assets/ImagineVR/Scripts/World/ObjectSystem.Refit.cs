using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A made thing made again under its name. The server sends a rough version at once and a detailed
    /// one some seconds later, when the first already stands in front of the user, or is in their hand,
    /// or is being driven by them. Each of those becomes the new one where it is: what follows from the
    /// shape changes (what is drawn, the body, how tall it is), and what has happened to it does not
    /// (where it is, its health, who holds it). PropSystem, Creature, Mover and Vehicle each have a
    /// Refit of their own; scenery's is here.
    /// </summary>
    public sealed partial class ObjectSystem
    {
        public void Refit(AssetDef was, AssetDef now)
        {
            int still = 0, moving = 0;
            var anew = new List<Group>();
            foreach (Group g in _order)
            {
                if (g.Removing) continue;      // it goes as what it was
                bool mine = false;
                for (int i = 0; i < g.Items.Count; i++)
                {
                    Placement p = g.Items[i];
                    if (p.Mesh != was.Mesh && p.Mesh != was.SceneryMesh) continue;
                    p.Mesh = now.SceneryMesh;
                    g.Items[i] = p;
                    mine = true;
                    still++;
                }
                if (mine) g.Dirty = true;
                foreach (GameObject extra in g.Extras)
                {
                    if (extra == null || !extra.TryGetComponent(out Mover mover) || !mover.Refit(was, now)) continue;
                    // told to shoot before there was anything on it to shoot with
                    if (g.Source != null && !extra.TryGetComponent(out Gunner _)) Gunner.Tell(_world, extra, now, g.Source);
                    ThingSettings.Relook(_world, g.Source, extra, now.Bounds.size.y, now.Bounds, Vector3.one);
                    mine = true;
                    moving++;
                }
                if (mine) Refit(g, was, now);
                if (mine) anew.Add(g);
            }
            foreach (Group g in anew) Reseat(g);
            int alive = 0;
            foreach (Creature c in Creature.All)
            {
                if (c == null || c.Def != was || !HostedState.Of(_world, c)) continue;
                c.Refit(now);
                ThingSettings.Relook(_world, SourceOf(c.GroupId), c.gameObject, c.Height);
                alive++;
            }
            int loose = _world.Props.Refit(was, now);
            bool ridden = _world.Vehicle != null && _world.Vehicle.Refit(was, now);
            if (still + moving + alive + loose > 0 || ridden)
                SessionLog.Write("refit", "asset", now.Id, "still", still, "moving", moving, "alive", alive, "loose", loose, "ridden", ridden);
        }

        /// <summary>What stands beside a group's scenery: the bodies, the pieces that turn, what is written on it.</summary>
        void Refit(Group g, AssetDef was, AssetDef now)
        {
            for (int i = g.Extras.Count - 1; i >= 0; i--)
            {
                GameObject extra = g.Extras[i];
                if (extra == null) continue;
                if (extra.name == "Solid")
                {
                    if (!extra.TryGetComponent(out MadeOf made) || made.Def != was) continue;
                    made.Def = now;
                    Bodies(out _, out int boxes);
                    Embody(extra, now, MaxBoxes - boxes + (extra.TryGetComponent(out Footing f) ? f.Boxes : 0), null);
                }
                else if (extra.name.StartsWith("Turning_", StringComparison.Ordinal))
                {
                    if (now.Animated) { Articulated.Attach(extra, now, g.Tint, false); continue; }
                    UnityEngine.Object.Destroy(extra);
                    g.Extras.RemoveAt(i);
                }
                else if (extra.name.StartsWith("Look_", StringComparison.Ordinal))
                    foreach (Placement p in g.Items)
                        if (Footing.For(extra, p)) { ThingSettings.Relook(_world, g.Source, extra, now.Bounds.size.y * p.Scale.y, now.Bounds, p.Scale); break; }
            }
            ThingSettings.Turning(_world, g, now);
            if (g.Source != null) Climbable.Apply(_world, g.Source, g, now);
            _world.Joints.Refit(g);
        }

        /// <summary>The statement a thing goes by, with what has been changed about it since; null when none is remembered.</summary>
        internal Statement SourceOf(string id) => Get(id)?.Source ?? _world.Play.Source(id) ?? (id != null && _kept.TryGetValue(id, out Statement s) ? s : null);
    }
}
