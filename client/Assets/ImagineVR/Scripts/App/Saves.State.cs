using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What has happened in a place since it was built: what was moved, stacked, broken, taken,
    /// killed, dug, scored. The statements say how to build it; these lines, `{"op":"state","k":..}`,
    /// say how it was left. They are written most important first. A headset that does not know
    /// them passes over them, and a save without them loads as it always did.
    /// </summary>
    public sealed partial class Saves
    {
        const string StateOp = "state", Parked = "parked_";
        const int Given = 1, Floating = 2, Held = 4, InLeft = 8;
        const float Settle = 0.6f;

        // ------------------------------------------------------------------ writing

        /// <summary>The state lines, not yet in words. They hold nothing that the world goes on to change. A fault here costs what has happened, never the save; `hurt` when there was one.</summary>
        List<Dictionary<string, object>> Lines(out bool hurt)
        {
            var lines = new List<Dictionary<string, object>>();
            hurt = !Guard("state", () =>
            {
                Dictionary<string, object> game = _world.Play.Progress();
                foreach (var pair in _world.Rules.History()) game[pair.Key] = pair.Value;
                Line(lines, "game", game);
                if (_world.Vehicle != null) Line(lines, "user", _world.Vehicle.Whereabouts());
                var things = new List<Dictionary<string, object>>();
                Dictionary<Component, int> rows = Things(things);
                List<object> later = _world.Rules.Waiting(about => Whose(about, rows));
                if (later.Count > 0) Line(lines, "later", new Dictionary<string, object> { ["list"] = later });
                lines.AddRange(things);
                Line(lines, "joints", new Dictionary<string, object> { ["holds"] = _world.Joints.Holds() });
                var open = new List<object>();
                var locked = new List<object>();
                _world.Structures.LeftDoors(open, locked);
                Line(lines, "doors", new Dictionary<string, object> { ["open"] = open, ["locked"] = locked });
                Hurt(lines);
                List<float[]> changes = _world.Terrain.Changes;
                if (changes != null && changes.Count > 0)
                {
                    var edits = new List<object>();
                    foreach (float[] e in changes) edits.Add(Numbers(e[0], e[1], e[2], e[3], e[4]));
                    Line(lines, "ground", new Dictionary<string, object> { ["edits"] = edits });
                }
            });
            return lines;
        }

        static void Line(List<Dictionary<string, object>> lines, string kind, Dictionary<string, object> fields)
        {
            fields["op"] = StateOp;
            fields["k"] = kind;
            lines.Add(fields);
        }

        static List<object> Numbers(params float[] values)
        {
            var list = new List<object>(values.Length);
            foreach (float v in values) list.Add(Math.Round((double)v, 3));
            return list;
        }

        /// <summary>
        /// One line a thing, by its id: every loose piece and creature of it there is, and what is left of its scenery.
        /// Returns which row of its thing's line each piece and creature is.
        /// </summary>
        Dictionary<Component, int> Things(List<Dictionary<string, object>> lines)
        {
            var rows = new Dictionary<Component, int>();
            var ids = new List<string>();
            var built = new HashSet<string>(Ledger.Things());
            Dictionary<string, int> index = Ledger.Index();
            var seen = new HashSet<string>();
            void Add(string id) { if (!string.IsNullOrEmpty(id) && id != "shot" && !id.StartsWith(World.Cover, StringComparison.Ordinal) && seen.Add(id)) ids.Add(id); }
            foreach (string id in built) Add(id);

            var props = new Dictionary<string, List<object>>();
            foreach (Prop p in _world.Props.All)
            {
                if (p == null || p.GroupId == null || p.GroupId == "shot") continue;
                Add(p.GroupId);
                if (!props.TryGetValue(p.GroupId, out List<object> list)) props[p.GroupId] = list = new List<object>();
                Transform t = p.transform;
                Vector3 at = t.position, size = t.localScale;
                Quaternion q = t.rotation;
                List<object> one = Numbers(at.x, at.y, at.z, q.x, q.y, q.z, q.w, size.x, size.y, size.z,
                    (p.Given ? Given : 0) | (p.Floating ? Floating : 0) | (p.Held ? p.Holder.Right ? Held : Held | InLeft : 0));
                Health h = p.GetComponent<Health>();
                one.Add(h != null ? (object)(double)h.Hp : null);
                one.Add(h != null ? (object)(double)h.Max : null);
                one.Add(p.Tint == Color.white ? null : "#" + ColorUtility.ToHtmlStringRGBA(p.Tint));
                one.Add(p.Def.Id);
                rows[p] = list.Count;
                list.Add(one);
            }

            var living = new Dictionary<string, List<object>>();
            foreach (Creature c in Creature.All)
            {
                if (c == null || string.IsNullOrEmpty(c.GroupId) || !c.transform.IsChildOf(_world.transform)) continue;
                Add(c.GroupId);
                if (!living.TryGetValue(c.GroupId, out List<object> list)) living[c.GroupId] = list = new List<object>();
                if (c.Finished && !c.Awaited) continue;
                Vector3 at = c.Home;
                List<object> one = Numbers(at.x, at.y, at.z, c.transform.eulerAngles.y, c.Size);
                Health h = c.GetComponent<Health>();
                one.Add(h != null ? (object)(double)h.Hp : null);
                one.Add(h != null ? (object)(double)h.Max : null);
                one.Add(c.Role);
                one.Add(c.Def.Id);
                if (c.Finished) one.Add(true);      // dead, and a `respawn` is on its way
                rows[c] = list.Count;
                list.Add(one);
            }
            foreach (Group g in _world.Objects.Groups) Add(g.Id);

            foreach (string id in ids)
            {
                Group g = _world.Objects.Get(id);
                var fields = new Dictionary<string, object> { ["id"] = id };
                if (id.StartsWith(Parked, StringComparison.Ordinal))
                {
                    if (g == null || g.Items.Count == 0) continue;
                    Placement p = g.Items[0];
                    fields["asset"] = g.Asset;
                    fields["park"] = Numbers(p.Position.x, p.Position.y, p.Position.z, p.Rotation.eulerAngles.y);
                    fields["tint"] = "#" + ColorUtility.ToHtmlStringRGB(g.Tint);
                }
                else if (g == null && !props.ContainsKey(id) && !living.ContainsKey(id)) fields["gone"] = true;
                else
                {
                    fields["p"] = props.TryGetValue(id, out List<object> loose) ? loose : new List<object>();
                    fields["c"] = living.TryGetValue(id, out List<object> alive) ? alive : new List<object>();
                    if (g != null && g.Taken)
                    {
                        var left = new List<object>();
                        foreach (Placement p in g.Items) left.Add(Numbers(p.Position.x, p.Position.y, p.Position.z));
                        fields["s"] = left;
                        if (g.Items.Count == 0)     // or it is a row of travellers: which of them still go round
                        {
                            var going = new List<object>();
                            foreach (GameObject extra in g.Extras) if (extra != null && extra.TryGetComponent(out Mover m)) going.Add((double)m.Member);
                            fields["m"] = going;
                        }
                    }
                    // made by a rule or a stage, which will not run again: it brings its own statement
                    if (g != null && g.Source != null && !built.Contains(id)) fields["src"] = new Dictionary<string, object>(g.Source.Fields);
                    // so does what a rule put in place of what a statement had made
                    Statement now = g != null ? g.Source : _world.Play.Source(id);
                    if (now != null && built.Contains(id) && !Ledger.Makes(id, now, index)) fields["src"] = new Dictionary<string, object>(now.Fields);
                }
                Line(lines, "thing", fields);
            }
            return rows;
        }

        /// <summary>
        /// Whom something put off is about, in words that mean the same one when everything has been made anew: what is
        /// loose or alive by its row in its thing's line, scenery by where it stands. One that is no longer there, or that no
        /// save keeps, is `gone`.
        /// </summary>
        Dictionary<string, object> Whose(Rules.Subject s, Dictionary<Component, int> rows)
        {
            var who = new Dictionary<string, object> { ["group"] = s.Group, ["asset"] = s.Asset, ["at"] = Numbers(s.Position.x, s.Position.y, s.Position.z) };
            if (s.Routine) who["routine"] = true;
            Group g = s.Item > 0 ? _world.Objects.Get(s.Group) : null;
            int item = g != null ? g.IndexOf(s.Item) : -1;
            if (s.Player) who["player"] = true;
            else if (s.Prop != null && rows.TryGetValue(s.Prop, out int p)) who["p"] = (double)p;
            else if (s.Creature != null && rows.TryGetValue(s.Creature, out int c)) who["c"] = (double)c;
            else if (s.Hit != null) who["h"] = Spot(s.Hit, 0f);
            else if (item >= 0) who["i"] = Numbers(g.Items[item].Position.x, g.Items[item].Position.y, g.Items[item].Position.z);
            else if (s.Object != null || _world.Rules.Gone(s)) who["gone"] = true;
            return who;
        }

        /// <summary>
        /// Scenery and travellers that have taken damage: x, z, what is left, whose; then what tells it
        /// from its neighbours, its height above the ground and, of a row that travels, which one it is.
        /// </summary>
        void Hurt(List<Dictionary<string, object>> lines)
        {
            var hurt = new List<object>();
            foreach (Hittable h in Hittable.All)
            {
                if (h == null || !h.transform.IsChildOf(_world.transform) || !h.TryGetComponent(out Health life) || life.Hp >= life.Max) continue;
                // (what has the least left is not written down as having none)
                hurt.Add(Spot(h, life.Hp > 0f ? Mathf.Max(life.Hp, 0.001f) : 0f));
            }
            if (hurt.Count > 0) Line(lines, "hurt", new Dictionary<string, object> { ["list"] = hurt });
        }

        List<object> Spot(Hittable h, float hp)
        {
            Vector3 at = h.transform.position;
            List<object> one = Numbers(at.x, at.z, hp);
            one.Add(h.Group);
            one.AddRange(Numbers(at.y - _world.SurfaceHeight(at.x, at.z)));
            if (h.TryGetComponent(out Mover m)) one.Add((double)m.Member);
            return one;
        }

        // ------------------------------------------------------------------ putting back

        /// <summary>What each row of a thing's line has become, of the loose (`p`) and the living (`c`).</summary>
        readonly Dictionary<(string kind, string id, int row), Component> _put = new Dictionary<(string, string, int), Component>();
        readonly Dictionary<int, Component> _putByNum = new Dictionary<int, Component>();

        internal void ApplySoloState(List<Statement> state, Dictionary<string, string> renamed)
        {
            _put.Clear();
            Guard("user", () => { Statement user = state.Find(s => s.Str("k") == "user"); if (user != null && _world.Vehicle != null) _world.Vehicle.Resume(user); });
            foreach (Statement s in state)
                if (s.Str("k") == "thing") Guard("thing", () => Thing(s, renamed));
            Guard("hurt", () => Damage(state.Find(s => s.Str("k") == "hurt"), renamed));
            Guard("later", () => _world.Rules.Await(state.Find(s => s.Str("k") == "later"), who => Whom(who, renamed)));
            _put.Clear();
        }

        /// <summary>
        /// After the statements: the ground first, then everything where it was, all in one frame and
        /// asleep, so that a tower stands and nothing is knocked by its neighbour. Rules stay silent
        /// until what they watch has settled.
        /// </summary>
        IEnumerator Restore(List<Statement> state, Dictionary<string, string> renamed)
        {
            while (_world.Terrain.Generating) yield return null;
            Statement Of(string kind) => state.Find(s => s.Str("k") == kind);
            Guard("ground", () => Dig(Of("ground")));
            // the ground, and what stands on it, must be solid before anything is put on it
            for (float wait = 0f; wait < 3f && (wait < 0.2f || _world.Terrain.Settling); wait += ReplayDelta) yield return null;

            // the user first: moving them brings along what waits in the air, and that is then put where it was
            _put.Clear();
            _putByNum.Clear();
            Guard("user", () => { Statement user = Of("user"); if (user != null && _world.Vehicle != null) _world.Vehicle.Resume(user); });
            bool hasThing = state.Exists(s => s.Str("k") == "thing");
            bool hasNow = state.Exists(s => s.Str("k") == "now");
            foreach (Statement s in state)
                if (s.Str("k") == "thing") Guard("thing", () => Thing(s, renamed));
            if (hasNow && !hasThing) Guard("now", () => RestoreHostedNow(state));
            yield return null;      // what was destroyed is gone, and what was made can be joined

            Guard("joints", () => { Dictionary<string, object> holds = Of("joints")?.Obj("holds"); if (holds != null) _world.Joints.Keep(holds); });
            Guard("doors", () => { Statement d = Of("doors"); if (d != null) _world.Structures.KeepDoors(d.StrList("open"), d.StrList("locked")); });
            Guard("hurt", () => Damage(Of("hurt"), renamed));
            Guard("game", () =>
            {
                Statement game = Of("game");
                if (game == null) return;
                _world.Rules.Resume(game);
                _world.Play.Resume(game);
                if (game.Fields.Number("hour") is double hour) _world.Sky.Hour = (float)hour;
            });
            Guard("later", () => _world.Rules.Await(Of("later"), who => Whom(who, renamed)));
            _put.Clear();
            _putByNum.Clear();
            Physics.SyncTransforms();
            for (float wait = Settle; wait > 0f; wait -= ReplayDelta) yield return null;
            HandBack();
            _world.Play.Forget();
            _world.Restoring = false;
        }

        void RestoreHostedNow(List<Statement> state)
        {
            var free = new List<Component>();
            foreach (Prop p in _world.Props.All) if (p != null) free.Add(p);
            foreach (Creature c in Creature.All) if (HostedState.Of(_world, c) && c.gameObject.activeSelf) free.Add(c);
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
                        _ => false
                    });
                    if (thing.As == "prop")
                    {
                        Prop p = at >= 0 ? (Prop)free[at] : null;
                        if (p == null)
                        {
                            AssetDef def = Library.FindAsset(thing.Asset ?? "");
                            if (def == null) continue;
                            p = _world.Props.SpawnLoose(thing.Of, def, thing.At, thing.Q, thing.Size, thing.Tint);
                        }
                        else free.RemoveAt(at);
                        p.Given = (thing.Flags & HostedState.Given) != 0;
                        p.transform.localScale = thing.Size;
                        if (p.Tint != thing.Tint) p.SetTint(thing.Tint);
                        p.Drop();
                        p.Unpark();
                        p.transform.SetPositionAndRotation(thing.At, thing.Q);
                        p.Body.position = thing.At;
                        p.Body.rotation = thing.Q;
                        if (thing.Held != null) _world.Props.Offer(p);
                        else if (!p.Body.isKinematic)
                        {
                            p.Body.linearVelocity = thing.V;
                            p.Body.angularVelocity = thing.W;
                            if (thing.V.sqrMagnitude < 1e-4f && thing.W.sqrMagnitude < 1e-4f) p.Body.Sleep();
                        }
                        if (thing.Max > 0f)
                        {
                            Health h = p.GetComponent<Health>() ?? Health.Give(p.gameObject, thing.Max);
                            (h.Hp, h.Max, h.Dead) = (thing.Hp, thing.Max, thing.Hp <= 0f);
                        }
                        _putByNum[thing.I] = p;
                    }
                    else if (thing.As == "creature")
                    {
                        Creature c = at >= 0 ? (Creature)free[at] : null;
                        if (c == null)
                        {
                            AssetDef def = Library.FindAsset(thing.Asset ?? "");
                            if (def == null) continue;
                            Group g = _world.Objects.Get(thing.Of) ?? _world.Objects.Begin(thing.Of, "spawn", null, 0.2f);
                            g.Asset = def.Id;
                            GameObject made = Creature.Create(_world, def, thing.At, thing.Size.x, thing.Tint, thing.Role ?? "wander", thing.Of);
                            g.Extras.Add(made);
                            c = made.GetComponent<Creature>();
                        }
                        else free.RemoveAt(at);
                        c.Stand(thing.At, thing.Q.eulerAngles.y);
                        if (thing.Does == 5) c.StayAway();
                        _putByNum[thing.I] = c;
                    }
                }
            }
            foreach (Component leftover in free)
            {
                if (leftover is Prop p) _world.Props.Destroy(p);
                else Destroy(leftover.gameObject);
            }
        }

        /// <summary>The one that `Whose` put into words. If it has not come back it is lost, and nothing else is taken for it.</summary>
        Rules.Subject Whom(Dictionary<string, object> said, Dictionary<string, string> renamed)
        {
            Statement s = Statement.Wrap(said);
            string id = s.Str("group");
            if (id != null && renamed.TryGetValue(id, out string now)) id = now;
            var who = new Rules.Subject { Group = id, Asset = s.Str("asset"), Position = s.Vec("at", Vector3.zero), Player = s.Flag("player"), Routine = s.Flag("routine") };
            Component Row(string kind) => _put.TryGetValue((kind, id, s.Int(kind, -1)), out Component there) ? there : null;
            if (s.Has("p")) who.Prop = Row("p") as Prop;
            else if (s.Has("c")) who.Creature = Row("c") as Creature;
            else if (s.Fields.Number("num") is double rawNum && _putByNum.TryGetValue((int)rawNum, out Component byNum))
            {
                who.Prop = byNum as Prop;
                who.Creature = byNum as Creature;
            }
            else if (s.Has("h")) who.Hit = s.Fields["h"] is List<object> spot ? Nearest(spot, renamed) : null;
            else if (s.TryVec3("i", out Vector3 at))
            {
                float bestD = 0.01f;
                Group g = _world.Objects.Get(id);
                if (g != null)
                    foreach (Placement p in g.Items)
                        if ((p.Position - at).sqrMagnitude < bestD) { bestD = (p.Position - at).sqrMagnitude; who.Item = p.Number; }
            }
            who.Lost = who.Object == null && who.Item == 0 && (s.Has("p") || s.Has("c") || s.Has("num") || s.Has("h") || s.Has("i") || s.Flag("gone"));
            return who;
        }

        void Dig(Statement ground)
        {
            if (ground == null || !(ground.Fields.TryGetValue("edits", out object v) && v is List<object> edits)) return;
            foreach (object item in edits)
                if (item is List<object> e && e.Count >= 5)
                    _world.Terrain.Redo((GroundEdit)Mathf.Clamp((int)N(e, 0), 0, 4), N(e, 1), N(e, 2), N(e, 3), N(e, 4));
        }

        // a damaged or hand-made save may hold anything: only finite numbers, and none too big to do sums with
        static float N(List<object> list, int i, float fallback = 0f) =>
            i < list.Count && list[i] is double d && !double.IsNaN(d) ? Mathf.Clamp((float)d, -1e6f, 1e6f) : fallback;
        /// <summary>A position: held within ten kilometres, as a statement's is.</summary>
        static Vector3 Place(List<object> r) => new Vector3(Mathf.Clamp(N(r, 0), -1e4f, 1e4f), Mathf.Clamp(N(r, 1), -1e4f, 1e4f), Mathf.Clamp(N(r, 2), -1e4f, 1e4f));
        static float Size(List<object> r, int i) => Mathf.Clamp(N(r, i, 1f), 0.01f, 100f);
        static string T(List<object> list, int i) => i < list.Count ? list[i] as string : null;

        static List<List<object>> Rows(Statement s, string key)
        {
            var rows = new List<List<object>>();
            if (s.Fields.TryGetValue(key, out object v) && v is List<object> list)
                foreach (object item in list) if (item is List<object> row) rows.Add(row);
            return rows;
        }

        void Thing(Statement s, Dictionary<string, string> renamed)
        {
            string id = s.Str("id");
            if (string.IsNullOrEmpty(id)) return;
            if (renamed.TryGetValue(id, out string now)) id = now;

            if (s.Has("park"))
            {
                AssetDef def = Library.FindAsset(s.Str("asset", ""));
                if (def == null || !s.Fields.TryGetValue("park", out object v) || !(v is List<object> at) || at.Count < 4) return;
                _world.Objects.Park(def, Place(at), N(at, 3), s.TryColor("tint", out Color paint) ? paint : Color.white, Place(at).y);
                return;
            }

            if (s.Flag("gone"))
            {
                _world.Objects.Remove(id, 0.2f);
                foreach (Prop p in new List<Prop>(_world.Props.All)) if (p != null && p.GroupId == id) _world.Props.Destroy(p);
                return;
            }

            Dictionary<string, object> source = s.Obj("src");
            if (source != null && (_world.Objects.Get(id) == null && !Any(id) || Ledger.Things().Contains(id)))
            {
                Statement again = Statement.Wrap(new Dictionary<string, object>(source));
                string op = again.Str("op");
                if (op == "spawn" || op == "scatter") { again.Fields["id"] = id; _world.ApplyAgain(again.WithOp(op)); }
            }
            Group g = _world.Objects.Get(id);
            // A save from when an id could be two things at once may list the one that was replaced
            // beside the other: the statements have made the one that is meant. (Scenery that a joint
            // made loose is both, and says what is left of it in `s`.)
            bool still = g != null && g.Items.Count + g.Extras.Count > 0 && !s.Has("s");
            if (!still || Any(id)) Loose(id, Rows(s, "p"));
            if (g != null || !Any(id)) Living(id, Rows(s, "c"));
            g = _world.Objects.Get(id);
            if (g != null && s.Has("s"))
            {
                List<List<object>> left = Rows(s, "s");
                // each that is left is the nearest one no other has claimed: thin things lie closer than any reach
                var kept = new HashSet<int>();
                foreach (List<object> r in left)
                {
                    int best = -1;
                    float bestD = 0.01f;
                    for (int i = 0; i < g.Items.Count; i++)
                    {
                        float d = (g.Items[i].Position - new Vector3(N(r, 0), N(r, 1), N(r, 2))).sqrMagnitude;
                        if (d < bestD && !kept.Contains(i)) { bestD = d; best = i; }
                    }
                    if (best >= 0) kept.Add(best);
                }
                for (int i = g.Items.Count - 1; i >= 0; i--) if (!kept.Contains(i)) _world.Objects.Take(g, i);
            }
            if (g != null && s.Fields.TryGetValue("m", out object v2) && v2 is List<object> going)
                foreach (GameObject extra in new List<GameObject>(g.Extras))
                {
                    if (extra == null || !extra.TryGetComponent(out Mover m) || going.Contains((double)m.Member)) continue;
                    g.Extras.Remove(extra);
                    g.Taken = true;
                    Destroy(extra);
                }
        }

        bool Any(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return true;
            return false;
        }

        void Loose(string id, List<List<object>> rows)
        {
            var there = new List<Prop>();
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) there.Add(p);
            for (int i = rows.Count; i < there.Count; i++) _world.Props.Destroy(there[i]);

            for (int i = 0; i < rows.Count; i++)
            {
                List<object> r = rows[i];
                var at = Place(r);
                var turn = new Quaternion(N(r, 3), N(r, 4), N(r, 5), N(r, 6, 1f)).normalized;
                var size = new Vector3(Size(r, 7), Size(r, 8), Size(r, 9));
                int flags = (int)N(r, 10);
                Prop p = i < there.Count ? there[i] : null;
                if (p == null)
                {
                    AssetDef def = Library.FindAsset(T(r, 14) ?? "");
                    if (def == null) continue;
                    p = _world.Props.SpawnLoose(id, def, at, turn, size, Color.white);
                    p.Given = (flags & Given) != 0;
                }
                _put[("p", id, i)] = p;
                if (ColorUtility.TryParseHtmlString(T(r, 13) ?? "#FFFFFF", out Color tint) && tint != p.Tint) p.SetTint(tint);
                if (N(r, 12) > 0f)
                {
                    Health h = p.GetComponent<Health>();
                    if (h == null) h = Health.Give(p.gameObject, N(r, 12));
                    h.Max = N(r, 12);
                    h.Hp = N(r, 11, h.Max);
                    h.Dead = h.Hp <= 0f;        // beaten once is enough
                }
                p.transform.localScale = size;
                if ((flags & Held) != 0)
                {
                    _world.Props.Offer(p);      // what was in a hand waits within reach
                    _inHand?.Add(new KeyValuePair<Prop, bool>(p, (flags & InLeft) == 0));
                    continue;
                }
                if ((flags & Floating) != 0) { p.FloatAt(at); p.transform.rotation = turn; continue; }
                p.Drop();
                p.Unpark();
                p.transform.SetPositionAndRotation(at, turn);
                p.Body.position = at;
                p.Body.rotation = turn;
                p.LetGoAt = 0f;
                p.Thrown = false;
                if (p.Body.isKinematic) continue;
                p.Body.linearVelocity = p.Body.angularVelocity = Vector3.zero;
                p.Body.Sleep();
            }
        }

        void Living(string id, List<List<object>> rows)
        {
            var there = new List<Creature>();
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id && c.transform.IsChildOf(_world.transform)) there.Add(c);
            for (int i = rows.Count; i < there.Count; i++) Destroy(there[i].gameObject);

            for (int i = 0; i < rows.Count; i++)
            {
                List<object> r = rows[i];
                var at = Place(r);
                Creature c = i < there.Count ? there[i] : null;
                if (c == null)
                {
                    AssetDef def = Library.FindAsset(T(r, 8) ?? "");
                    if (def == null) continue;
                    Group g = _world.Objects.Get(id);
                    if (g == null) { g = _world.Objects.Begin(id, "spawn", null, 0.2f); g.Asset = def.Id; }
                    GameObject made = Creature.Create(_world, def, at, N(r, 4, 1f), g.Tint, T(r, 7) ?? "wander", id);
                    g.Extras.Add(made);
                    c = made.GetComponent<Creature>();
                }
                _put[("c", id, i)] = c;
                c.Stand(at, N(r, 3));
                if (r.Count > 9 && r[9] is bool away && away) c.StayAway();
                if (N(r, 6) <= 0f) continue;
                Health h = c.GetComponent<Health>();
                if (h == null) h = Health.Give(c.gameObject, N(r, 6));
                h.Max = N(r, 6);
                h.Hp = N(r, 5, h.Max);
                h.Dead = h.Hp <= 0f;
            }
        }

        /// <summary>One record is one thing: the nearest that no other record has claimed.</summary>
        void Damage(Statement hurt, Dictionary<string, string> renamed)
        {
            if (hurt == null) return;
            var claimed = new HashSet<Hittable>();
            foreach (List<object> r in Rows(hurt, "list"))
            {
                Hittable best = Nearest(r, renamed, h => !claimed.Contains(h) && h.TryGetComponent(out Health _));
                if (best == null) continue;
                claimed.Add(best);
                Health life = best.GetComponent<Health>();
                life.Hp = Mathf.Clamp(N(r, 2, life.Max), 0f, life.Max);
                life.Dead = life.Hp <= 0f;      // beaten once is enough
            }
        }

        /// <summary>
        /// The piece of scenery, or the traveller, that a record of `Spot` is about, of those that it `may` be. A save from
        /// before the height was written cannot say which of a stack it was, and then it is the lowest.
        /// </summary>
        Hittable Nearest(List<object> r, Dictionary<string, string> renamed, Predicate<Hittable> may = null)
        {
            string id = T(r, 3);
            if (id == null) return null;
            if (renamed.TryGetValue(id, out string now)) id = now;
            Hittable best = null;
            float bestD = float.MaxValue;
            foreach (Hittable h in Hittable.All)
            {
                if (h == null || h.Group != id || may != null && !may(h)) continue;
                Vector3 at = h.transform.position;
                float d = new Vector2(at.x - N(r, 0), at.z - N(r, 1)).sqrMagnitude;
                // a traveller has gone on since: which of the row it is, is what counts
                if (h.TryGetComponent(out Mover m)) { if (r.Count > 5 && m.Member != (int)N(r, 5)) continue; }
                else if (d >= 0.05f) continue;
                else
                {
                    float up = at.y - _world.SurfaceHeight(at.x, at.z);
                    d += r.Count > 4 ? (up - N(r, 4)) * (up - N(r, 4)) : up * 0.0001f;
                }
                if (d < bestD) { bestD = d; best = h; }
            }
            return best;
        }
    }
}
