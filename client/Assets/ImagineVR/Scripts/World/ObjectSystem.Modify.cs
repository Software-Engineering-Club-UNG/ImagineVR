using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `modify`: a change to something already in the world, whatever it has become since: still
    /// scenery, loose or held props, creatures, things travelling a path. The change is also written
    /// into the statement that made the thing, so more of it, or a `reset`, keeps it.
    /// </summary>
    public sealed partial class ObjectSystem
    {
        /// <summary>What a thing may be given after it is made. `scale`, `tint`, `motion` and `count` are handled here as well.</summary>
        static readonly string[] Settings = { "health", "team", "mass", "bounce", "friction", "surface", "label", "sign", "light", "behavior", "damage", "sight", "speed", "persona", "name", "voice", "says" };
        static readonly string[] Looks = { "label", "sign", "light", "surface", "bounce", "friction" };

        /// <summary>Records for what no spawn or scatter is remembered for: a thing given, or spawned by a rule.</summary>
        readonly Dictionary<string, Statement> _kept = new Dictionary<string, Statement>();

        public void Forget(string id) { if (id != null) _kept.Remove(id); }

        public void Modify(Statement s)
        {
            List<string> meant = Targets(s.Str("id"));
            if (meant.Count == 0) _world.Outcomes.Skipped(s, "nothing by that name is here");
            if (s.Has("move") || s.Has("turn")) Shift(meant, s);
            s.Changed = new Dictionary<string, List<object>>();
            foreach (string id in meant)
            {
                s.Changed[id] = null;
                ModifyOne(id, s);
            }
        }

        /// <summary>
        /// The ids of everything a name means: that id and its "id.part" pieces; failing that, as
        /// rules read names (`pins` for pins_1..pins_4, or every one of an asset).
        /// </summary>
        internal List<string> Targets(string id)
        {
            var exact = new List<string>();
            var loose = new List<string>();
            if (string.IsNullOrEmpty(id)) return exact;
            string prefix = id + ".";
            var probe = new Rules.Subject();
            void Offer(string group, string asset)
            {
                if (group == null || group == "shot" || group.StartsWith(World.Cover, StringComparison.Ordinal)) return;
                List<string> into = group == id || group.StartsWith(prefix, StringComparison.Ordinal) ? exact : null;
                if (into == null)
                {
                    probe.Group = group;
                    probe.Asset = asset;
                    if (!Rules.Names(id, probe)) return;
                    into = loose;
                }
                if (!into.Contains(group)) into.Add(group);
            }
            foreach (Group g in _order) Offer(g.Id, g.Asset);
            foreach (Prop p in _world.Props.All) if (p != null) Offer(p.GroupId, p.Def.Id);
            foreach (Creature c in Creature.All) if (HostedState.Of(_world, c)) Offer(c.GroupId, c.Def.Id);
            return exact.Count > 0 ? exact : loose;
        }

        static void Fell(Statement s, string id, Statement source) => (s.Refilled ??= new Dictionary<string, object>())[id] = source.Fields.TryGetValue(TookKey, out object how) ? how : null;

        void ModifyOne(string id, Statement s)
        {
            Group g = Get(id);
            Statement source = g?.Source ?? _world.Play.Source(id);
            if (source == null && !_kept.TryGetValue(id, out source)) _kept[id] = source = Statement.Make("kept", "id", id);
            var props = new List<Prop>();
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) props.Add(p);
            var creatures = new List<Creature>();
            foreach (Creature c in Creature.All) if (HostedState.Of(_world, c) && c.GroupId == id) creatures.Add(c);

            bool resized = false;
            if (s.Has("scale"))
            {
                Vector3 by = Resized(source, s);
                if (source.TryVec3("scale", out Vector3 left)) s.Changed[id] = List(left);
                resized = (by - Vector3.one).sqrMagnitude > 0.0000001f;
                if (resized) Grow(g, props, creatures, by);
                if (resized) Reseat(g, s);
            }
            foreach (string key in Settings) if (s.Has(key)) source.Fields[key] = s.Fields[key];
            foreach (string key in ThingSettings.Decorations) if (s.Clears(key)) source.Fields.Remove(key);
            if (s.Flag("locked")) source.Fields["locked"] = true; else if (s.Fields.ContainsKey("locked")) source.Fields.Remove("locked");     // see Locks
            if (s.Has("tint")) source.Fields["tint"] = s.Fields["tint"];
            if (s.Has("motion")) source.Fields["motion"] = s.Fields["motion"];

            // more or fewer of a loose scatter: it is scattered again, as it has now become
            if (s.Has("count") && g == null && props.Count > 0 && source.Op == "scatter")
            {
                source.Fields["count"] = s.Fields["count"];
                _world.Props.Remove(id);
                if (s.Int("count") > 0) { _world.Apply(source); Fell(s, id, source); }
                return;
            }

            bool refilled = false;
            if (s.Has("count") && g != null && g.Kind == "scatter" && g.Source != null)
            {
                AssetDef def = Finishes.Dress(Library.FindAsset(g.Source.Str("asset", "cube")) ?? Library.Asset("cube"), g.Source);
                int room = MaxScatterTotal - ScatterTotal() + g.Items.Count;
                int count = Mathf.Clamp(s.Int("count"), 0, Mathf.Min(MaxScatterCount, room));
                if (count == 0) { Retire(g, s.T(0.8f)); return; }
                source.Fields["count"] = (double)count;
                Populate(g, source, def, count);
                Fell(s, id, source);
                Strip(g);
                refilled = true;
                creatures.Clear();
            }

            bool woken = g != null && Wake(g, s);

            if (g != null) foreach (GameObject extra in g.Extras) if (extra != null) ThingSettings.Undress(extra, s);
            foreach (Prop p in props) ThingSettings.Undress(p.gameObject, s);
            foreach (Creature c in creatures) ThingSettings.Undress(c.gameObject, s);

            if (s.TryColor("tint", out Color tint))
            {
                if (g != null)
                {
                    g.Tint = tint;
                    foreach (GameObject extra in g.Extras)
                    {
                        if (extra == null) continue;
                        if (extra.GetComponent<Mover>() != null || extra.name.StartsWith("Turning_", StringComparison.Ordinal)) Paint(extra.transform, tint);
                        Glow(extra, s, tint);
                    }
                }
                foreach (Prop p in props) { p.SetTint(tint); Glow(p.gameObject, s, tint); }
                foreach (Creature c in creatures) { c.SetTint(tint); Glow(c.gameObject, s, tint); }
            }
            if (g != null && s.Has("motion")) g.Motion = MotionFor(s.Str("motion"), null);

            // the rest is laid on as a spawn would have laid it
            var delta = Statement.Make("modify", "id", id);
            if (refilled || woken) foreach (KeyValuePair<string, object> field in source.Fields) { if (Array.IndexOf(Settings, field.Key) >= 0) delta.Fields[field.Key] = field.Value; }
            if (resized && g != null) foreach (string key in Looks) if (source.Has(key)) delta.Fields[key] = source.Fields[key];
            foreach (string key in Settings) if (s.Has(key)) delta.Fields[key] = s.Fields[key];
            if (delta.Fields.Count <= 2 && !resized && !refilled) return;
            if (source.Has("climb")) delta.Fields["climb"] = source.Fields["climb"];
            if (source.Has("solid")) delta.Fields["solid"] = source.Fields["solid"];
            if (delta.Has("health") && source.Has("breaks")) delta.Fields["breaks"] = source.Fields["breaks"];
            _world.Play.Redress(id, delta);
        }

        /// <summary>
        /// How many times bigger (on each axis) a `scale` makes a thing, and remembers its new size.
        /// A number is the size it is to be. For something stretched to [w,h,d] a number says how
        /// many times bigger than it is now, so that it keeps its shape.
        /// </summary>
        static Vector3 Resized(Statement source, Statement s)
        {
            bool stretched = source.TryVec3("scale", out Vector3 was);
            float uniform = 1f;
            // the spread a scatter is given when none is said is about 1 as a factor, not half way between its ends
            if (!stretched && source.TryRange("scale", out float a, out float b))
                uniform = Mathf.Max(Mathf.Abs(b * 0.8f - a * 1.25f) < 0.01f * b ? a / 0.8f : (a + b) * 0.5f, 0.001f);
            if (s.TryVec3("scale", out Vector3 wanted))
            {
                Vector3 now = stretched ? was : Vector3.one * uniform;
                source.Fields["scale"] = List(wanted);
                return new Vector3(wanted.x / Mathf.Max(now.x, 0.001f), wanted.y / Mathf.Max(now.y, 0.001f), wanted.z / Mathf.Max(now.z, 0.001f));
            }
            float to = Mathf.Clamp(s.Num("scale", 1f), 0.02f, 60f);
            if (stretched)
            {
                source.Fields["scale"] = List(was * to);
                return Vector3.one * to;
            }
            float k = to / uniform;
            // a scatter keeps its spread of sizes, about the new one
            if (source.Fields.TryGetValue("scale", out object old) && old is List<object> range && range.Count == 2 && source.TryRange("scale", out a, out b))
                source.Fields["scale"] = new List<object> { (double)(a * k), (double)(b * k) };
            else if (source.Op == "scatter" && !source.Has("scale") && !source.Has("room") && source.Str("arrange") != "rows")
                source.Fields["scale"] = new List<object> { (double)(to * 0.8f), (double)(to * 1.25f) };     // as Populate draws them
            else source.Fields["scale"] = (double)to;
            return Vector3.one * k;
        }

        static List<object> List(Vector3 v) => new List<object> { (double)v.x, (double)v.y, (double)v.z };

        void Grow(Group g, List<Prop> props, List<Creature> creatures, Vector3 by)
        {
            if (g != null)
            {
                for (int i = 0; i < g.Items.Count; i++)
                {
                    Placement p = g.Items[i];
                    p.Scale = Vector3.Scale(p.Scale, by);
                    g.Items[i] = p;
                }
                g.Dirty = true;
                // their bodies, and what travels, grow and shrink with what is drawn
                foreach (GameObject extra in g.Extras)
                    if (extra != null && (extra.name == "Solid" || extra.GetComponent<Mover>() != null)) extra.transform.localScale = Vector3.Scale(extra.transform.localScale, by);
                Strip(g);
            }
            foreach (Prop p in props) _world.Props.Resize(p, by);
            foreach (Creature c in creatures) c.Resize(by.y);
        }

        /// <summary>One placement of still scenery (the one at a point), or all of a group, so many times bigger: the rule action `scale`.</summary>
        public void Scale(Group g, float by, Vector3? at = null)
        {
            int only = -1;
            float best = float.MaxValue;
            for (int i = 0; at.HasValue && i < g.Items.Count; i++)
            {
                float d = Flat(g.Items[i].Position - at.Value).sqrMagnitude;
                if (d < best) { best = d; only = i; }
            }
            for (int i = 0; i < g.Items.Count; i++)
            {
                if (only >= 0 && i != only) continue;
                Placement p = g.Items[i];
                float biggest = Mathf.Max(p.Scale.x, p.Scale.y, p.Scale.z) * by;
                if (biggest < 0.02f || biggest > 60f) continue;
                p.Scale *= by;
                g.Items[i] = p;
                foreach (GameObject extra in g.Extras)
                    if (extra != null && extra.name == "Solid" && Flat(extra.transform.position - p.Position).sqrMagnitude < 0.01f) extra.transform.localScale *= by;
            }
            g.Dirty = true;
        }

        /// <summary>Takes away what was stood beside the scenery (labels' holders, turning pieces), to be made again.</summary>
        static void Strip(Group g)
        {
            for (int i = g.Extras.Count - 1; i >= 0; i--)
            {
                GameObject extra = g.Extras[i];
                if (extra == null || !extra.name.StartsWith("Look_", StringComparison.Ordinal) && !extra.name.StartsWith("Turning_", StringComparison.Ordinal)) continue;
                UnityEngine.Object.Destroy(extra);
                g.Extras.RemoveAt(i);
            }
        }

        /// <summary>Still scenery told to do something, or made into someone, comes alive where it stands.</summary>
        bool Wake(Group g, Statement s)
        {
            if (g.Items.Count == 0 || !Application.isPlaying) return false;
            AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
            if (def == null || def.Primitive) return false;
            bool someone = (s.Has("persona") || s.Has("name") || s.Has("says")) && (def.Category == "people" || def.Category == "animals");
            string behavior = s.Str("behavior");
            if (string.IsNullOrEmpty(behavior) || behavior == "still") behavior = someone ? "guard" : null;
            if (behavior == null) return false;
            int alive = 0;
            foreach (Creature c in Creature.All) if (c != null) alive++;
            bool woke = false;
            for (int i = g.Items.Count - 1; i >= 0 && alive < Creature.MaxLive; i--, alive++)
            {
                Placement p = Take(g, i);
                Enliven(g, def, p.Position, p.Scale.y * g.Scale, behavior);
                woke = true;
            }
            if (woke && g.Source != null && (!g.Source.Has("behavior") || g.Source.Str("behavior") == "still")) g.Source.Fields["behavior"] = behavior;
            return woke;
        }

        static readonly int PaintId = Shader.PropertyToID("_Tint");
        static MaterialPropertyBlock _paint;

        /// <summary>Tints every mesh of an object that is drawn on its own, keeping whatever else it was told (a walk, a turn).</summary>
        public static void Paint(Transform host, Color tint)
        {
            if (_paint == null) _paint = new MaterialPropertyBlock();
            foreach (MeshFilter mesh in host.GetComponentsInChildren<MeshFilter>())
            {
                var r = mesh.GetComponent<MeshRenderer>();
                if (r == null) continue;
                r.GetPropertyBlock(_paint);
                _paint.SetColor(PaintId, tint);
                r.SetPropertyBlock(_paint);
            }
        }

        /// <summary>A thing that gives light and is recoloured gives that colour, unless the light was given one of its own.</summary>
        static void Glow(GameObject host, Statement s, Color tint)
        {
            if (!s.Has("light") && host.TryGetComponent(out LightSource light)) light.Color = tint;
        }
    }
}
