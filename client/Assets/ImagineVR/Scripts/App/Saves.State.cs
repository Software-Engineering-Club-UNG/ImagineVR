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

        /// <summary>A fault here costs what has happened, never the save; `hurt` when there was one.</summary>
        List<string> State(out bool hurt)
        {
            var words = new List<string>();
            foreach (Dictionary<string, object> line in Lines(out hurt)) words.Add(MiniJson.Serialize(line));
            return words;
        }

        /// <summary>The state lines, not yet in words. They hold nothing that the world goes on to change.</summary>
        List<Dictionary<string, object>> Lines(out bool hurt)
        {
            var lines = new List<Dictionary<string, object>>();
            hurt = !Guard("state", () =>
            {
                Dictionary<string, object> game = _world.Play.Progress();
                foreach (var pair in _world.Rules.History()) game[pair.Key] = pair.Value;
                Line(lines, "game", game);
                if (_world.Vehicle != null) Line(lines, "user", _world.Vehicle.Whereabouts());
                Things(lines);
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

        /// <summary>One line a thing, by its id: every loose piece and creature of it there is, and what is left of its scenery.</summary>
        void Things(List<Dictionary<string, object>> lines)
        {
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
                list.Add(one);
            }

            var living = new Dictionary<string, List<object>>();
            foreach (Creature c in Creature.All)
            {
                if (c == null || string.IsNullOrEmpty(c.GroupId) || !c.transform.IsChildOf(_world.transform)) continue;
                Add(c.GroupId);
                if (!living.TryGetValue(c.GroupId, out List<object> list)) living[c.GroupId] = list = new List<object>();
                if (c.Finished) continue;
                Vector3 at = c.Home;
                List<object> one = Numbers(at.x, at.y, at.z, c.transform.eulerAngles.y, c.Size);
                Health h = c.GetComponent<Health>();
                one.Add(h != null ? (object)(double)h.Hp : null);
                one.Add(h != null ? (object)(double)h.Max : null);
                one.Add(c.Role);
                one.Add(c.Def.Id);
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
                Vector3 at = h.transform.position;
                // (what has the least left is not written down as having none)
                List<object> one = Numbers(at.x, at.z, life.Hp > 0f ? Mathf.Max(life.Hp, 0.001f) : 0f);
                one.Add(h.Group);
                one.AddRange(Numbers(at.y - _world.SurfaceHeight(at.x, at.z)));
                if (h.TryGetComponent(out Mover m)) one.Add((double)m.Member);
                hurt.Add(one);
            }
            if (hurt.Count > 0) Line(lines, "hurt", new Dictionary<string, object> { ["list"] = hurt });
        }

        // ------------------------------------------------------------------ putting back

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
            for (float wait = 0f; wait < 3f && (wait < 0.2f || _world.Terrain.Settling); wait += Time.deltaTime) yield return null;

            // the user first: moving them brings along what waits in the air, and that is then put where it was
            Guard("user", () => { Statement user = Of("user"); if (user != null && _world.Vehicle != null) _world.Vehicle.Resume(user); });
            foreach (Statement s in state)
                if (s.Str("k") == "thing") Guard("thing", () => Thing(s, renamed));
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
            });
            Physics.SyncTransforms();
            for (float wait = Settle; wait > 0f; wait -= Time.deltaTime) yield return null;
            HandBack();
            _world.Play.Forget();
            _world.Restoring = false;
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
                if (op == "spawn" || op == "scatter") { again.Fields["id"] = id; _world.Apply(again.WithOp(op)); }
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
                c.Stand(at, N(r, 3));
                if (N(r, 6) <= 0f) continue;
                Health h = c.GetComponent<Health>();
                if (h == null) h = Health.Give(c.gameObject, N(r, 6));
                h.Max = N(r, 6);
                h.Hp = N(r, 5, h.Max);
            }
        }

        /// <summary>
        /// One record is one thing: the nearest that no other record has claimed. A save from before
        /// the height was written cannot say which of a stack it was, and then it is the lowest left.
        /// </summary>
        void Damage(Statement hurt, Dictionary<string, string> renamed)
        {
            if (hurt == null) return;
            var claimed = new HashSet<Hittable>();
            foreach (List<object> r in Rows(hurt, "list"))
            {
                string id = T(r, 3);
                if (id == null) continue;
                if (renamed.TryGetValue(id, out string now)) id = now;
                Hittable best = null;
                float bestD = float.MaxValue;
                foreach (Hittable h in Hittable.All)
                {
                    if (h == null || h.Group != id || claimed.Contains(h) || !h.TryGetComponent(out Health _)) continue;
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
                if (best == null) continue;
                claimed.Add(best);
                Health life = best.GetComponent<Health>();
                life.Hp = Mathf.Clamp(N(r, 2, life.Max), 0f, life.Max);
                life.Dead = life.Hp <= 0f;      // beaten once is enough
            }
        }
    }
}
