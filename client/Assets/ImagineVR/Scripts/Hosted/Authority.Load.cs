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
            "thing", "game", "player", "ride", "joints", "doors", "press", "ground", "scenery", "hurt", "now", "later", "user"
        };

        sealed class ParsedSnapshot
        {
            public long Tick;
            public string Id, Request;
            public readonly List<Statement> Statements = new List<Statement>();
            public readonly List<Statement> State = new List<Statement>();
            public bool HasHostedThings;
        }

        string _loadId, _replaceRequest;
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
            _replaceRequest = request;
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
            var hosted = new HostedReturn(_world);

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

                // each by itself: what cannot be put back is missing, and what comes after it is there all the same
                if (snap.HasHostedThings) Saves.Guard("now", () => hosted.Things(snap.State));
                else _history.ApplySoloState(snap.State, renamed);
                Saves.Guard("joints", () => { if (Of("joints")?.Obj("holds") is Dictionary<string, object> holds) _world.Joints.Keep(holds); });
                Saves.Guard("doors", () => { Statement doors = Of("doors"); if (doors != null) _world.Structures.KeepDoors(doors.StrList("open"), doors.StrList("locked")); });
                Saves.Guard("game", () =>
                {
                    Statement game = Of("game");
                    if (game == null) return;
                    _world.Rules.Resume(game);
                    _world.Play.Resume(game);
                    if (game.Fields.Number("hour") is double hour) _world.Sky.Hour = (float)hour;
                });
                Saves.Guard("player", () =>
                {
                    Statement player = Of("player");
                    if (player != null && player.Flag("put") && player.TryVec3("at", out Vector3 feet))
                        Wearer.Goes(feet, player.Has("yaw") ? player.Num("yaw") : float.NaN);
                });
                if (snap.HasHostedThings) Saves.Guard("later", () => { Statement later = Of("later"); if (later != null) _world.Rules.Await(later, who => hosted.Whom(who, renamed)); });

                Physics.SyncTransforms();
                _world.Play.Zones.Seed();
                _world.Play.Forget();
            }
            finally
            {
                // whatever went wrong on the way: a world that never stands again would keep them out for good
                _world.Quiet = false;
                _world.Restoring = false;
                _loading = null;
                _replaced = true;
            }
        }
    }
}
