using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    public sealed partial class Authority
    {
        const int MaxSnapshotBytes = 4 * 1024 * 1024, MaxSnapshotLines = 20000;
        static readonly HashSet<string> ValidStateKinds = new HashSet<string>
        {
            "thing", "game", "player", "ride", "joints", "doors", "ground", "scenery", "hurt", "now", "later", "user"
        };

        sealed class ParsedSnapshot
        {
            public long Tick;
            public string Id, Request;
            public readonly List<Statement> Statements = new List<Statement>();
            public readonly List<Statement> State = new List<Statement>();
            public bool HasHostedThings;
        }

        string _loadId, _loadRequest;
        long _loadedTick;
        Coroutine _loading;

        /// <summary>
        /// Validates the entire snapshot before touching the current world. Returns false with the world untouched if anything fails.
        /// Accepts both hosted snapshots (`now`/`scenery`) and converted solo saves (`thing`/`user`).
        /// </summary>
        public bool Load(byte[] data, string id, string request)
        {
            if (_replacing != null) return false;
            if (!TryParseSnapshot(data, out ParsedSnapshot snap)) return false;
            if (_request != null)
            {
                EndHistoryTurn();
                _request = null;
            }
            snap.Id = id;
            snap.Request = request;
            _replacing = "load";
            _loadId = id;
            _loadRequest = request;
            _loadedTick = snap.Tick;
            _world.RebuildingHosted = true;
            _world.Restoring = true;
            _loading = StartCoroutine(LoadPlace(snap));
            return true;
        }

        static bool TryParseSnapshot(byte[] data, out ParsedSnapshot snap)
        {
            snap = null;
            if (data == null || data.Length == 0 || data.Length > MaxSnapshotBytes) return false;
            string text;
            try { text = Encoding.UTF8.GetString(data); }
            catch (Exception) { return false; }

            string[] raw = text.Split('\n');
            var nonEmpty = new List<string>();
            foreach (string line in raw)
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0) nonEmpty.Add(trimmed);
            }
            if (nonEmpty.Count == 0 || nonEmpty.Count > MaxSnapshotLines + 1) return false;

            Dictionary<string, object> header = MiniJson.ParseObject(nonEmpty[0]);
            if (header == null || header.Text("op") != "snapshot") return false;
            double? version = header.Number("v");
            if (version != 1.0) return false;
            if (!(header.Number("lines") is double declared) || declared != nonEmpty.Count - 1) return false;
            if (!(header.Number("language") is double lang) || lang != Statement.Language) return false;
            TextAsset catalogAsset = Resources.Load<TextAsset>("CatalogVersion");
            string expectedCatalog = catalogAsset != null ? catalogAsset.text.Trim() : "";
            string gotCatalog = header.Text("catalog");
            if (gotCatalog == null || gotCatalog != expectedCatalog) return false;
            if (!(header.Number("tick") is double tick) || double.IsNaN(tick) || double.IsInfinity(tick) || tick < 0) return false;

            var parsed = new ParsedSnapshot { Tick = (long)tick };
            var seenNow = new HashSet<int>();
            for (int i = 1; i < nonEmpty.Count; i++)
            {
                Dictionary<string, object> obj = MiniJson.ParseObject(nonEmpty[i]);
                if (obj == null) return false;
                string op = obj.Text("op");
                if (string.IsNullOrEmpty(op)) return false;
                if (!AllFinite(obj)) return false;
                if (op == "state")
                {
                    string kind = obj.Text("k");
                    if (kind == null || !ValidStateKinds.Contains(kind)) return false;
                    if (kind == "now")
                    {
                        parsed.HasHostedThings = true;
                        if (!(obj.Get("list") is List<object> list)) return false;
                        foreach (object entry in list)
                        {
                            if (!(entry is Dictionary<string, object> row)) return false;
                            if (!(row.Number("i") is double num) || num <= 0 || num > int.MaxValue || num != Math.Floor(num)) return false;
                            if (!seenNow.Add((int)num)) return false;
                        }
                    }
                    else if (kind == "scenery")
                    {
                        parsed.HasHostedThings = true;
                        if (obj.Text("of") == null) return false;
                    }
                    parsed.State.Add(Statement.Wrap(obj));
                }
                else
                {
                    if (!Statement.TryParse(nonEmpty[i], out Statement s)) return false;
                    parsed.Statements.Add(s);
                }
            }
            snap = parsed;
            return true;
        }

        static bool AllFinite(object value)
        {
            switch (value)
            {
                case double d: return !double.IsNaN(d) && !double.IsInfinity(d);
                case float f: return !float.IsNaN(f) && !float.IsInfinity(f);
                case Dictionary<string, object> map:
                    foreach (object each in map.Values) if (!AllFinite(each)) return false;
                    return true;
                case List<object> list:
                    foreach (object each in list) if (!AllFinite(each)) return false;
                    return true;
                default: return true;
            }
        }

        IEnumerator LoadPlace(ParsedSnapshot snap)
        {
            var renamed = new Dictionary<string, string>();
            var propsByOld = new Dictionary<int, Prop>();
            var creaturesByOld = new Dictionary<int, Creature>();
            var itemsByOld = new Dictionary<int, (string Group, int Item)>();
            var placedByOld = new Dictionary<int, GameObject>();

            _world.Quiet = true;
            try
            {
                _world.ResetEverything(0.1f);
                _history.ForgetUndo();
                _ledger.Clear();
                foreach (Statement s in snap.Statements)
                {
                    while (_world.Terrain.Generating) yield return null;
                    if (s.Op == "sky" || s.Op == "terrain") s.Fields["t"] = 0.1;
                    if (s.Op == "modify" && renamed.TryGetValue(s.Str("id", ""), out string now)) s.Fields["id"] = now;
                    string was = s.Str("_id");
                    s.Fields.Remove("_id");
                    _world.ApplyAgain(s);
                    if (was != null && s.AutoId != null) renamed[was] = s.AutoId;
                    _ledger.Record(s);
                }
                _world.EndTurn();
                while (_world.Terrain.Generating) yield return null;

                Statement Of(string kind) => snap.State.Find(s => s.Str("k") == kind);

                // ground edits first so resting objects land on sculpted terrain
                Statement ground = Of("ground");
                if (ground != null && ground.Fields.TryGetValue("edits", out object gv) && gv is List<object> edits)
                    foreach (object item in edits)
                        if (item is List<object> e && e.Count >= 5)
                            _world.Terrain.Redo((GroundEdit)Mathf.Clamp((int)HostedState.Number(e, 0), 0, 4),
                                HostedState.Number(e, 1), HostedState.Number(e, 2), HostedState.Number(e, 3), HostedState.Number(e, 4));
                for (float wait = 0f; wait < 3f && (wait < 0.05f || _world.Terrain.Settling); wait += Time.unscaledDeltaTime)
                    yield return null;

                if (snap.HasHostedThings)
                    RestoreHostedThings(snap.State, propsByOld, creaturesByOld, itemsByOld, placedByOld);
                else
                    _history.ApplySoloState(snap.State, renamed);

                Statement joints = Of("joints");
                if (joints?.Obj("holds") is Dictionary<string, object> holds) _world.Joints.Keep(holds);
                Statement doors = Of("doors");
                if (doors != null) _world.Structures.KeepDoors(doors.StrList("open"), doors.StrList("locked"));

                Statement game = Of("game");
                if (game != null)
                {
                    _world.Rules.Resume(game);
                    _world.Play.Resume(game);
                    if (game.Fields.Number("hour") is double hour) _world.Sky.Hour = (float)hour;
                }

                Statement player = Of("player");
                if (player != null && player.Flag("put") && player.TryVec3("at", out Vector3 feet))
                    Wearer.Goes(feet, player.Has("yaw") ? player.Num("yaw") : float.NaN);

                if (snap.HasHostedThings)
                {
                    Statement later = Of("later");
                    if (later != null)
                        _world.Rules.Await(later, who => ResolveLoadedSubject(who, renamed, propsByOld, creaturesByOld, itemsByOld));
                }

                Physics.SyncTransforms();
                _world.Play.Zones.Seed();
                _world.Play.Forget();
            }
            finally
            {
                _world.Quiet = false;
                _world.Restoring = false;
            }
            _loading = null;
            _replaced = true;
        }

        void RestoreHostedThings(
            List<Statement> state,
            Dictionary<int, Prop> propsByOld,
            Dictionary<int, Creature> creaturesByOld,
            Dictionary<int, (string Group, int Item)> itemsByOld,
            Dictionary<int, GameObject> placedByOld)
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
                    itemsByOld[oldNum] = (pair.Key, placed.Number);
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
                    if (item is List<object> h && h.Count >= 3 && h[0] is double oldNum && itemsByOld.TryGetValue((int)oldNum, out var mapped))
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
                    Component shown = at >= 0 ? free[at] : MakeHostedThing(thing);
                    if (shown == null) continue;
                    if (at >= 0) free.RemoveAt(at);
                    ApplyLoadedThing(shown, thing);
                    if (shown is Prop prop) propsByOld[thing.I] = prop;
                    else if (shown is Creature creature) creaturesByOld[thing.I] = creature;
                    placedByOld[thing.I] = shown.gameObject;
                }
            }
            foreach (Component leftover in free)
            {
                if (leftover is Prop p) _world.Props.Destroy(p);
                else
                {
                    foreach (Group g in _world.Objects.Groups) if (g.Extras.Remove(leftover.gameObject)) break;
                    leftover.gameObject.SetActive(false);
                    Destroy(leftover.gameObject);
                }
            }
        }

        Component MakeHostedThing(in HostedState.Thing thing)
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

        static void ApplyLoadedThing(Component shown, in HostedState.Thing thing)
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

        Rules.Subject ResolveLoadedSubject(
            Dictionary<string, object> said,
            Dictionary<string, string> renamed,
            Dictionary<int, Prop> propsByOld,
            Dictionary<int, Creature> creaturesByOld,
            Dictionary<int, (string Group, int Item)> itemsByOld)
        {
            Statement s = Statement.Wrap(said);
            string id = s.Str("group");
            if (id != null && renamed.TryGetValue(id, out string now)) id = now;
            var who = new Rules.Subject { Group = id, Asset = s.Str("asset"), Position = s.Vec("at", Vector3.zero), Player = s.Flag("player"), Routine = s.Flag("routine") };
            if (s.Fields.Number("num") is double raw)
            {
                int old = (int)raw;
                if (propsByOld.TryGetValue(old, out Prop p)) who.Prop = p;
                else if (creaturesByOld.TryGetValue(old, out Creature c)) who.Creature = c;
                else if (itemsByOld.TryGetValue(old, out var item)) { who.Group = item.Group; who.Item = item.Item; }
                else who.Lost = true;
            }
            else if (s.Flag("gone")) who.Lost = true;
            return who;
        }
    }
}
