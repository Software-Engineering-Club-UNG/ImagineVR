using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Puts back what the snapshot of a hosted world says of its things: what a rule had made, the scenery that still stands, and everything that
    /// is loose, alive or on its way, each where it was. The same on the Mac that a world is brought to and on a headset that goes on alone with it.
    /// </summary>
    public sealed class HostedReturn
    {
        readonly World _world;
        // by the numbers that they had
        readonly Dictionary<int, Prop> _props = new Dictionary<int, Prop>();
        readonly Dictionary<int, Creature> _creatures = new Dictionary<int, Creature>();
        readonly Dictionary<int, (string Group, int Item)> _items = new Dictionary<int, (string Group, int Item)>();

        public HostedReturn(World world) { _world = world; }

        /// <summary>Whether that is the state of a hosted world. One that was saved while playing alone has lines of another kind.</summary>
        public static bool Holds(List<Statement> state) => state.Exists(s => s.Str("k") is "now" or "scenery");

        /// <summary>After the statements, and with the ground as it was.</summary>
        public void Things(List<Statement> state)
        {
            foreach (Statement s in state)
            {
                if (s.Str("k") != "thing") continue;
                string id = s.Str("id");
                Dictionary<string, object> src = s.Obj("src");
                if (id == null || src == null) continue;
                Statement again = Statement.Wrap(new Dictionary<string, object>(src));
                string op = again.Str("op");
                if (op == "spawn" || op == "scatter") { again.Fields["id"] = id; _world.ApplyAgain(again.WithOp(op)); }
            }

            // scenery: keep exact transforms and map old placement numbers to new ones
            var touched = new Dictionary<string, (string Asset, Color Tint, float Scale, Vector4 Motion, Dictionary<int, Placement> Items)>();
            foreach (Statement s in state)
            {
                if (s.Str("k") != "scenery") continue;
                string of = s.Str("of", "");
                if (!touched.TryGetValue(of, out var entry))
                    entry = (s.Str("asset"), Color.white, 1f, Vector4.zero, new Dictionary<int, Placement>());
                if (s.Has("asset")) entry.Asset = s.Str("asset");
                entry.Tint = s.TryColor("tint", out Color tint) ? tint : entry.Tint;
                if (s.Has("scale")) entry.Scale = s.Num("scale", 1f);
                if (s.Fields.Get("motion") is List<object> m)
                    entry.Motion = new Vector4(HostedState.Number(m, 0), HostedState.Number(m, 1), HostedState.Number(m, 2), HostedState.Number(m, 3));
                int first = s.Int("first");
                if (s.Fields.Get("list") is List<object> rows)
                    for (int k = 0; k < rows.Count; k++)
                        if (rows[k] is List<object> row)
                            entry.Items[first + k] = HostedState.Stands(row, first + k);
                touched[of] = entry;
            }
            foreach (var pair in touched)
            {
                Group g = _world.Objects.Get(pair.Key);
                if (g == null) { g = _world.Objects.Begin(pair.Key, "spawn", null, 0.3f); g.Asset = pair.Value.Asset; }
                var remaining = new List<Placement>(pair.Value.Items.Values);
                remaining.Sort((a, b) => a.Number.CompareTo(b.Number));
                while (g.Items.Count > remaining.Count) _world.Objects.Take(g, g.Items.Count - 1);
                for (int i = 0; i < remaining.Count; i++)
                {
                    int oldNum = remaining[i].Number;
                    Placement placed = remaining[i];
                    placed.Number = i < g.Items.Count ? g.Items[i].Number : Rules.NextNumber();
                    if (i < g.Items.Count) _world.Objects.Put(g, i, placed);
                    else _world.Objects.Put(g, placed);
                    _items[oldNum] = (pair.Key, placed.Number);
                }
                g.Tint = pair.Value.Tint;
                if (g.Scale != pair.Value.Scale) { g.Scale = pair.Value.Scale; g.Dirty = true; }
                g.Motion = pair.Value.Motion;
            }
            foreach (Group g in new List<Group>(_world.Objects.Groups))
            {
                if (HostedState.Covers(g) || touched.ContainsKey(g.Id)) continue;
                for (int i = g.Items.Count - 1; i >= 0; i--) _world.Objects.Take(g, i);
            }

            // hurt on scenery
            Statement hurt = state.Find(s => s.Str("k") == "hurt");
            if (hurt?.Fields.Get("list") is List<object> hurtList)
                foreach (object item in hurtList)
                    if (item is List<object> h && h.Count >= 3 && h[0] is double oldNum && _items.TryGetValue((int)oldNum, out var mapped))
                    {
                        Group g = _world.Objects.Get(mapped.Group);
                        int idx = g != null ? g.IndexOf(mapped.Item) : -1;
                        if (idx < 0) continue;
                        foreach (GameObject extra in g.Extras)
                            if (extra != null && extra.TryGetComponent(out Hittable _) && Footing.For(extra, g.Items[idx]))
                            {
                                Health life = extra.TryGetComponent(out Health there) ? there : Health.Give(extra, HostedState.Number(h, 2));
                                (life.Hp, life.Max, life.Dead) = (HostedState.Number(h, 1), HostedState.Number(h, 2), HostedState.Number(h, 1) <= 0f);
                                break;
                            }
                    }

            // loose props, creatures and movers: collect existing pool and reconcile to `now`
            var free = new List<Component>();
            foreach (Prop p in _world.Props.All) if (p != null) free.Add(p);
            foreach (Creature c in Creature.All) if (HostedState.Of(_world, c) && c.gameObject.activeSelf) free.Add(c);
            foreach (Group g in _world.Objects.Groups)
                foreach (GameObject extra in g.Extras)
                    if (extra != null && extra.TryGetComponent(out Mover m)) free.Add(m);

            foreach (Statement s in state)
            {
                if (s.Str("k") != "now") continue;
                foreach (Dictionary<string, object> row in s.Fields.Each("list"))
                {
                    HostedState.Thing thing = HostedState.Read(row);
                    int at = free.FindIndex(each => each switch
                    {
                        Prop p => thing.As == "prop" && p.GroupId == thing.Of && p.Def.Id == thing.Asset,
                        Creature c => thing.As == "creature" && c.GroupId == thing.Of && c.Def.Id == thing.Asset,
                        Mover m => thing.As == "mover" && m.Def.Id == thing.Asset && _world.Objects.Get(thing.Of) is Group grp && grp.Extras.Contains(m.gameObject),
                        _ => false
                    });
                    Component shown = at >= 0 ? free[at] : Make(thing);
                    if (shown == null) continue;
                    if (at >= 0) free.RemoveAt(at);
                    Put(shown, thing);
                    if (shown is Prop prop) _props[thing.I] = prop;
                    else if (shown is Creature creature) _creatures[thing.I] = creature;
                }
            }
            foreach (Component leftover in free)
            {
                if (leftover is Prop p) _world.Props.Destroy(p);
                else
                {
                    foreach (Group g in _world.Objects.Groups) if (g.Extras.Remove(leftover.gameObject)) break;
                    leftover.gameObject.SetActive(false);
                    Object.Destroy(leftover.gameObject);
                }
            }
        }

        Component Make(in HostedState.Thing thing)
        {
            AssetDef def = Library.FindAsset(thing.Asset ?? "");
            if (def == null) return null;
            if (thing.As == "prop") return _world.Props.SpawnLoose(thing.Of, def, thing.At, thing.Q, thing.Size, thing.Tint);
            Group g = _world.Objects.Get(thing.Of);
            if (g == null) { g = _world.Objects.Begin(thing.Of, "spawn", null, 0.3f); g.Asset = def.Id; }
            GameObject made = thing.As == "creature"
                ? Creature.Create(_world, def, thing.At, thing.Size.x, thing.Tint, thing.Role ?? "still", thing.Of)
                : Mover.Create(_world, def, new Route(new List<Vector3> { thing.At, thing.At + thing.Q * Vector3.forward }, false), 0f, 0f, thing.Size, thing.Tint, thing.Of);
            g.Extras.Add(made);
            return thing.As == "creature" ? made.GetComponent<Creature>() : (Component)made.GetComponent<Mover>();
        }

        static void Put(Component shown, in HostedState.Thing thing)
        {
            switch (shown)
            {
                case Prop p:
                    // Held things lie where they were on load (docs/hosted-play.md, "Bringing a world")
                    p.Drop();
                    p.Unpark();
                    p.Given = (thing.Flags & HostedState.Given) != 0;
                    p.transform.localScale = thing.Size;
                    if (p.Tint != thing.Tint) p.SetTint(thing.Tint);
                    if ((thing.Flags & HostedState.Floating) != 0)
                    {
                        p.FloatAt(thing.At);
                        p.transform.rotation = thing.Q;
                    }
                    else
                    {
                        p.transform.SetPositionAndRotation(thing.At, thing.Q);
                        p.Body.position = thing.At;
                        p.Body.rotation = thing.Q;
                        p.LetGoAt = 0f;
                        p.Thrown = false;
                        if (!p.Body.isKinematic)
                        {
                            bool asleep = (thing.Flags & HostedState.Asleep) != 0 || thing.Held != null ||
                                thing.V.sqrMagnitude < 1e-4f && thing.W.sqrMagnitude < 1e-4f;
                            if (asleep)
                            {
                                p.Body.linearVelocity = Vector3.zero;
                                p.Body.angularVelocity = Vector3.zero;
                                p.Body.Sleep();
                            }
                            else
                            {
                                p.Body.WakeUp();
                                p.Body.linearVelocity = thing.V;
                                p.Body.angularVelocity = thing.W;
                            }
                        }
                    }
                    break;
                case Creature c:
                    c.Stand(thing.At, thing.Q.eulerAngles.y);
                    if (Mathf.Abs(c.Size - thing.Size.x) > 0.001f) c.Resize(thing.Size.x / c.Size);
                    if (c.Tint != thing.Tint) c.SetTint(thing.Tint);
                    if (thing.Role != null && c.Role != thing.Role) c.SetBehavior(thing.Role);
                    if (thing.Does == 5) c.StayAway();
                    break;
                case Mover m:
                    m.transform.SetPositionAndRotation(thing.At, thing.Q);
                    m.transform.localScale = thing.Size;
                    m.SetTint(thing.Tint);
                    break;
            }
            if (thing.Max > 0f)
            {
                Health life = shown.TryGetComponent(out Health there) ? there : Health.Give(shown.gameObject, thing.Max);
                (life.Hp, life.Max, life.Dead) = (thing.Hp, thing.Max, thing.Hp <= 0f);
            }
        }

        /// <summary>The one that a rule was waiting to do something to. If it has not come back it is lost, and nothing else is taken for it.</summary>
        public Rules.Subject Whom(Dictionary<string, object> said, Dictionary<string, string> renamed)
        {
            Statement s = Statement.Wrap(said);
            string id = s.Str("group");
            if (id != null && renamed.TryGetValue(id, out string now)) id = now;
            var who = new Rules.Subject { Group = id, Asset = s.Str("asset"), Position = s.Vec("at", Vector3.zero), Player = s.Flag("player"), Routine = s.Flag("routine") };
            if (s.Fields.Number("num") is double raw)
            {
                int old = (int)raw;
                if (_props.TryGetValue(old, out Prop p)) who.Prop = p;
                else if (_creatures.TryGetValue(old, out Creature c)) who.Creature = c;
                else if (_items.TryGetValue(old, out var item)) { who.Group = item.Group; who.Item = item.Item; }
                else who.Lost = true;
            }
            else if (s.Flag("gone")) who.Lost = true;
            return who;
        }
    }
}
