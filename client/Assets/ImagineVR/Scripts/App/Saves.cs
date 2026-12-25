using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The statements that would build the place as it now stands, compacted: what was replaced or
    /// removed is gone, and what only happened once (speech, banners, bursts, sounds) was never in.
    /// It follows the server's `WorldState.apply`, so that both halves remember the same place.
    /// </summary>
    public sealed class Ledger
    {
        /// <summary>As many as one save holds. There may be more here: nothing is forgotten, so that a place cut back to this many is whole again.</summary>
        public const int MaxEntries = 600;

        struct Entry
        {
            public string Key, Op;
            public Dictionary<string, object> Fields;
            /// <summary>Of a `modify`, whatever it changed. Null for one that nobody played: then it is about the thing it names.</summary>
            public ICollection<string> Of;
        }

        readonly List<Entry> _entries = new List<Entry>();
        int _unnamed;
        bool _skyDoomed;

        public int Count => _entries.Count;

        /// <summary>Something to stand in or look at: definitions and settings alone are not a place.</summary>
        public bool HasPlace
        {
            get
            {
                foreach (Entry e in _entries)
                    if (e.Op != "make" && e.Op != "sfx" && e.Op != "player" && e.Op != "physics" && e.Op != "style") return true;
                return false;
            }
        }

        public void Clear() { _entries.Clear(); _skyDoomed = false; }

        /// <summary>
        /// The same statements, whatever becomes of these. It costs next to nothing, as the two share them:
        /// what is written down of one statement is replaced when that changes, and never altered.
        /// </summary>
        public Ledger Copy()
        {
            var copy = new Ledger { _unnamed = _unnamed, _skyDoomed = _skyDoomed };
            copy._entries.AddRange(_entries);
            return copy;
        }

        /// <summary>These pictures (by their keys, or all of them) will not be there: what they were on stays without.</summary>
        public void Unpicture(List<string> keys, string op = null)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                string url = Field(e, "image_url");
                if (url == null || op != null && e.Op != op || keys != null && !keys.Contains(Pictures.KeyOf(url))) continue;
                var fields = new Dictionary<string, object>(e.Fields);
                fields.Remove("image_url");
                e.Fields = fields;
                _entries[i] = e;
            }
        }

        public static bool Keeps(string op)
        {
            switch (op)
            {
                case "sky": case "light": case "fog": case "terrain": case "weather": case "ambience": case "physics": case "player":
                case "make": case "structure": case "door": case "spawn": case "scatter": case "give": case "ride": case "modify":
                case "remove": case "when": case "road": case "zone": case "var": case "hud": case "stage": case "fx": case "sfx":
                case "music": case "story": case "joint": case "style": return true;
                default: return false;
            }
        }

        public void Record(Statement s)
        {
            if (s.Op == "clear") { Cleared(s); return; }
            if (s.Moved != null) foreach (KeyValuePair<string, Dictionary<string, object>> each in s.Moved) Stands(each.Key, each.Value);
            if (!Keeps(s.Op)) return;
            var fields = new Dictionary<string, object>(s.Fields) { ["op"] = s.Op };
            fields.Remove("t"); fields.Remove("audio");     // `image_url` stays: a picture the server still has comes back
            string id = s.Str("id");
            fields.Remove("_id");
            // what the world had to name for itself is kept under that name, so a save can say which one it means
            if (id == null && s.AutoId != null) fields["_id"] = id = s.AutoId;
            switch (s.Op)
            {
                case "sky":
                {
                    _skyDoomed = false;
                    if (s.Has("preset")) { Drop("sky"); Drop("sky+"); Put("sky", s.Op, fields, false); return; }
                    // said after a `light`, it is replayed after it: a light stops the clock that a later `cycle` started
                    string key = Find("sky+") >= 0 || Find("light") > Find("sky") ? "sky+" : "sky";
                    // a sky that says how it looks has painted over the picture there was
                    if (!s.Has("image_url") && Repaints(s))
                        Unpicture(null, "sky");
                    Put(key, s.Op, fields, true);
                    return;
                }
                case "terrain":
                {
                    int old = Find("terrain");
                    // the kind it is already: as in the world, only what is said about it changes
                    if (s.Has("type") && !(old >= 0 && Field(_entries[old], "type") == s.Str("type")))
                    {
                        // a new kind of ground keeps the size it had
                        if (!fields.ContainsKey("size") && old >= 0 && _entries[old].Fields.TryGetValue("size", out object size)) fields["size"] = size;
                        Put("terrain", s.Op, fields, false);
                    }
                    else Put("terrain", s.Op, fields, true);
                    return;
                }
                case "light": Drop("light"); Put("light", s.Op, fields, false); return;    // to the end: the last word on the light
                case "fog": case "physics": case "ambience": case "style": Put(s.Op, s.Op, fields, false); return;
                case "weather": Weather(fields); return;
                case "player":
                    fields.Remove("at"); fields.Remove("face"); fields.Remove("frame");
                    Put("player", s.Op, fields, true);
                    return;
                case "ride":
                    Drop("modify:ride");
                    if (s.Str("asset") == "none") Drop("ride"); else Put("ride", s.Op, fields, false);
                    return;
                case "story": Put("story", s.Op, fields, true); return;
                case "music":
                    if (s.Flag("stop")) Drop("music"); else Put("music", s.Op, fields, false);
                    return;
                case "hud":
                    fields.Remove("banner"); fields.Remove("seconds");
                    if (s.Flag("hide")) { Drop("hud"); return; }
                    if (fields.Count > (fields.ContainsKey("frame") ? 2 : 1)) Put("hud", s.Op, fields, true);
                    return;
                case "var": Put("var:" + s.Str("name"), s.Op, fields, false); return;
                case "stage":
                    if (id != null) Put("stage:" + id, s.Op, fields, false);    // `go` is how far the game got, not the place
                    return;
                case "make": case "sfx": Put(s.Op + ":" + s.Str("name"), s.Op, fields, false); return;
                case "road": case "zone": case "fx": case "when": Put(s.Op + ":" + (id ?? Unnamed()), s.Op, fields, false); return;
                case "joint": Put("joint:" + (id ?? Unnamed()), s.Op, fields, false); return;
                case "structure":
                    _entries.RemoveAll(e => e.Op == "structure" || e.Op == "door" || e.Fields.ContainsKey("room"));
                    Put("structure", s.Op, fields, false);
                    return;
                case "door": Put("door:" + Unnamed(), s.Op, fields, false); return;   // in order: a toggle depends on what came before
                case "spawn": case "scatter": case "give":
                    Drop("modify:" + id);
                    if (id != null) Anew("thing:" + id, id);
                    Put("thing:" + (id ?? Unnamed()), s.Op, fields, false);
                    return;
                case "modify":
                {
                    int target = Find("thing:" + id);
                    if (target >= 0 && _entries[target].Op == "scatter" && s.Has("count") && s.Int("count") == 0)
                    {
                        Drop("thing:" + id); Drop("modify:" + id);
                        return;
                    }
                    // how far something was moved is not kept: where it came to is, by its own statement
                    fields.Remove("move"); fields.Remove("turn"); fields.Remove("frame");
                    if (fields.Count > 2) Change(id, fields, s.Changed);
                    if (s.Refilled != null) foreach (KeyValuePair<string, object> each in s.Refilled) Took(each.Key, each.Value);
                    return;
                }
                case "remove":
                {
                    int building = Find("structure");
                    // (a change to several things under one name is not one of them)
                    bool one = _entries.Exists(e => e.Op != "modify" && e.Op != "remove" && Named(e, id));
                    if (building >= 0 && Named(_entries[building], id)) _entries.RemoveAll(e => e.Op == "door" || e.Fields.ContainsKey("room"));
                    _entries.RemoveAll(e => Named(e, id) || e.Op == "joint" && id != null && (Field(e, "a") == id || Field(e, "to") == id));
                    // it named no one statement (a kind of thing, a part of the ground): said again on loading
                    if (!one && id != null) Put("remove:" + id, s.Op, fields, false);
                    return;
                }
            }
        }

        /// <summary>A scatter was filled anew by a `modify`: what its own statement says of how it fell is what became of it last.</summary>
        void Took(string id, object how)
        {
            int i = Find("thing:" + id);
            if (i < 0 || !_entries[i].Fields.ContainsKey(ObjectSystem.TookKey) && how == null) return;
            Entry e = _entries[i];
            e.Fields = new Dictionary<string, object>(e.Fields);
            if (how != null) e.Fields[ObjectSystem.TookKey] = how; else e.Fields.Remove(ObjectSystem.TookKey);
            _entries[i] = e;
        }

        /// <summary>A thing was put somewhere else: its own statement says so from now on.</summary>
        void Stands(string id, Dictionary<string, object> where)
        {
            int i = Find("thing:" + id);
            if (i < 0) return;      // made by a rule: it is saved with a statement of its own (see Saves.State.cs)
            Entry e = _entries[i];
            e.Fields = new Dictionary<string, object>(e.Fields);
            foreach (string key in ObjectSystem.Placing) e.Fields.Remove(key);
            foreach (KeyValuePair<string, object> pair in where) e.Fields[pair.Key] = pair.Value;
            _entries[i] = e;
        }

        /// <summary>
        /// A `modify`. Said again on loading, all of them have to come to what they came to here, so they are kept in the order
        /// they were said wherever two are about one thing: the whole row made bigger, then one of it, then the row again.
        /// What is said a second time is not kept twice.
        /// And a number is how many times bigger something stretched is to be, which said once is not what it was said twice:
        /// for those the size they came to is kept.
        /// </summary>
        void Change(string id, Dictionary<string, object> fields, Dictionary<string, List<object>> changed)
        {
            if (changed == null || changed.Count == 0) { Amend(id, fields, null); return; }
            bool number = fields.TryGetValue("scale", out object scale) && !(scale is List<object>);
            if (number && changed.Count == 1 && changed.TryGetValue(id, out List<object> size) && size != null) fields["scale"] = size;
            Amend(id, fields, changed.Keys);
            if (!number) return;
            foreach (KeyValuePair<string, List<object>> each in changed)
                if (each.Value != null && !(each.Key == id && changed.Count == 1) && Find("thing:" + each.Key) >= 0)      // (what no statement made is saved with its size)
                    Amend(each.Key, new Dictionary<string, object> { ["op"] = "modify", ["id"] = each.Key, ["scale"] = each.Value }, new[] { each.Key });
        }

        void Amend(string id, Dictionary<string, object> fields, ICollection<string> of)
        {
            string key = "modify:" + id;
            int last = _entries.FindLastIndex(e => e.Key == key);
            of ??= new[] { id };
            bool since = false;
            for (int i = last + 1; last >= 0 && i < _entries.Count && !since; i++)
            {
                Entry e = _entries[i];
                if (e.Op == "modify") foreach (string each in of) since |= e.Of.Contains(each);
                else if (e.Key.StartsWith("thing:", StringComparison.Ordinal)) since = of.Contains(e.Key.Substring(6));
            }
            // what is said now is taken out of what was said before, and what nothing is left of goes
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (e.Key != key || i == last && !since) continue;
                var rest = new Dictionary<string, object>(e.Fields);
                foreach (string field in fields.Keys) if (field != "op" && field != "id") rest.Remove(field);
                if (rest.Count <= 2) { _entries.RemoveAt(i); if (i < last) last--; }
                else { e.Fields = rest; _entries[i] = e; }
            }
            var said = fields;
            if (last >= 0 && !since)
            {
                said = new Dictionary<string, object>(_entries[last].Fields);
                foreach (KeyValuePair<string, object> pair in fields) said[pair.Key] = pair.Value;
                var all = new HashSet<string>(of);
                all.UnionWith(_entries[last].Of);
                of = all;
            }
            var entry = new Entry { Key = key, Op = "modify", Fields = said, Of = of };
            if (last >= 0 && !since) _entries[last] = entry; else _entries.Add(entry);
        }

        /// <summary>A thing made again under the id it had: what was done to the one before it, or took that away, is not done to this one.</summary>
        void Anew(string key, string id)
        {
            int i = Find(key);
            if (i >= 0 && _entries.FindIndex(i, e => e.Op == "remove" || e.Op == "modify" && e.Of.Contains(id)) >= 0) _entries.RemoveAt(i);
        }

        static bool Repaints(Statement s)
        {
            foreach (string look in new[] { "top", "horizon", "bottom", "sun_color", "sun_elevation", "stars", "clouds", "cloud_color", "moon", "aurora", "nebula" })
                if (s.Has(look)) return true;
            return false;
        }

        /// <summary>What the weather now is, as the server's `air.remember` has it. A strike happens once and is not kept.</summary>
        void Weather(Dictionary<string, object> fields)
        {
            fields.Remove("strike");
            int i = Find("weather");
            var old = i >= 0 ? _entries[i].Fields : new Dictionary<string, object>();
            string type = fields.TryGetValue("type", out object t) ? t as string : null;
            if (type == "none")
            {
                Drop("weather");
                if (!fields.ContainsKey("wind") && !fields.ContainsKey("lightning")) return;
            }
            else
            {
                // only the wind or the lightning changed: the rain goes on. A new kind of weather keeps the wind.
                var merged = new Dictionary<string, object>();
                foreach (KeyValuePair<string, object> pair in old)
                    if (type == null || pair.Key == "wind" || pair.Key == "wind_dir" || pair.Key == "gusts" || pair.Key == "lightning" && type == "rain")
                        merged[pair.Key] = pair.Value;
                foreach (KeyValuePair<string, object> pair in fields) merged[pair.Key] = pair.Value;
                fields = merged;
            }
            if (fields.Count > 1) Put("weather", "weather", fields, false);
        }

        /// <summary>Is there a statement here that makes a thing of this id?</summary>
        public bool Has(string id) => id != null && Find("thing:" + id) >= 0;

        /// <summary>Is there one here that a `remove` of this name would take away, or that joins it to something?</summary>
        public bool Names(string id) => id != null && _entries.Exists(e => e.Op != "remove" && (Named(e, id) || e.Op == "joint" && (Field(e, "a") == id || Field(e, "to") == id)));

        static string Field(Entry e, string name) => e.Fields.TryGetValue(name, out object v) ? v as string : null;

        /// <summary>The ids of the things these statements make.</summary>
        public List<string> Things()
        {
            var ids = new List<string>();
            foreach (Entry e in _entries)
                if (e.Op == "spawn" || e.Op == "scatter" || e.Op == "give")
                {
                    string id = Field(e, "id") ?? Field(e, "_id");
                    if (id != null) ids.Add(id);
                }
            return ids;
        }

        /// <summary>Would these statements make this thing as it now is? Not when a rule has since put something else under its id.</summary>
        public bool Makes(string id, Statement now, Dictionary<string, int> index)
        {
            if (!index.TryGetValue("thing:" + id, out int i)) return false;
            if (_entries[i].Op != now.Op) return false;
            // what a `modify` cannot have changed
            foreach (string key in new[] { "asset", "physics", "at", "repeat", "path" })
            {
                _entries[i].Fields.TryGetValue(key, out object said);
                now.Fields.TryGetValue(key, out object made);
                if (ReferenceEquals(said, made)) continue;      // as it nearly always is: the very one that was written down
                if (MiniJson.Serialize(said) != MiniJson.Serialize(made)) return false;
            }
            return true;
        }

        static bool Named(Entry e, string id)
        {
            int colon = e.Key.IndexOf(':');
            if (colon < 0) return e.Fields.TryGetValue("id", out object own) && own as string == id;
            if (e.Op == "make" || e.Op == "sfx" || e.Op == "var" || e.Op == "door") return false;
            return string.CompareOrdinal(e.Key.Substring(colon + 1), id) == 0;
        }

        void Cleared(Statement s)
        {
            if (s.Flag("everything")) { Clear(); return; }
            List<string> keep = s.StrList("keep");
            _entries.RemoveAll(e =>
            {
                switch (e.Op)
                {
                    case "make": case "sfx": case "player": case "give": return false;
                    case "sky": case "light": case "fog": return false;     // decided when the turn ends, as the world does
                    case "weather": return !keep.Contains("weather");
                    case "ambience": case "music": return !keep.Contains("ambience");
                    case "terrain": return !keep.Contains("terrain");
                    default: return true;
                }
            });
            _skyDoomed = !keep.Contains("sky");
        }

        /// <summary>A sky that was cleared away stays only if something was built under it before the turn ended.</summary>
        public void EndTurn()
        {
            if (!_skyDoomed) return;
            _skyDoomed = false;
            foreach (Entry e in _entries)
                if (e.Op == "spawn" || e.Op == "scatter" || e.Op == "structure" || e.Op == "terrain" || e.Op == "road") return;
            _entries.RemoveAll(e => e.Op == "sky" || e.Op == "light" || e.Op == "fog");
        }

        string Unnamed() => "~" + (++_unnamed).ToString(CultureInfo.InvariantCulture);

        int Find(string key)
        {
            for (int i = 0; i < _entries.Count; i++) if (_entries[i].Key == key) return i;
            return -1;
        }

        /// <summary>Where each statement is, by its key, until the next change: for whoever has hundreds of them to look up.</summary>
        public Dictionary<string, int> Index()
        {
            var index = new Dictionary<string, int>(_entries.Count);
            for (int i = 0; i < _entries.Count; i++) index.TryAdd(_entries[i].Key, i);
            return index;
        }

        void Drop(string key) => _entries.RemoveAll(e => e.Key == key);

        void Put(string key, string op, Dictionary<string, object> fields, bool merge)
        {
            int i = Find(key);
            if (i < 0) { _entries.Add(new Entry { Key = key, Op = op, Fields = fields }); return; }
            if (merge)
            {
                var merged = new Dictionary<string, object>(_entries[i].Fields);
                foreach (KeyValuePair<string, object> pair in fields) merged[pair.Key] = pair.Value;
                // a place said without a frame was said from home, and not from where the one before it was
                if (!fields.ContainsKey("frame") && (fields.ContainsKey("regions") || fields.ContainsKey("board"))) merged.Remove("frame");
                // another objective has a mark of its own, or none
                if (key == "hud" && fields.ContainsKey("objective") && !fields.ContainsKey("at")) merged.Remove("at");
                fields = merged;
            }
            _entries[i] = new Entry { Key = key, Op = op, Fields = fields };
        }

        /// <summary>One statement a line, in an order that can be replayed: what others stand on or use comes first.</summary>
        public List<string> Lines(bool forServer = false)
        {
            var lines = new List<string>(_entries.Count);
            for (int rank = 0; rank <= 5; rank++)
                foreach (Entry e in _entries)
                    if (Rank(e.Op) == rank) lines.Add(forServer ? ForServer(e.Fields) : MiniJson.Serialize(e.Fields));
            return lines;
        }

        /// <summary>A statement as the server is given it: without what the world wrote into it for itself (the name it had to find, how a scatter fell), which means nothing there.</summary>
        public static string ForServer(Dictionary<string, object> fields)
        {
            foreach (string own in Own)
                if (fields.ContainsKey(own)) { fields = new Dictionary<string, object>(fields); fields.Remove(own); }
            if (fields.TryGetValue("seed", out object seed) && !(seed is double n && n >= 0.0 && n <= Statement.MostSeed)) { fields = new Dictionary<string, object>(fields); fields.Remove("seed"); }
            return MiniJson.Serialize(fields);
        }

        static readonly string[] Own = { "_id", ObjectSystem.TookKey };

        static int Rank(string op)
        {
            switch (op)
            {
                case "make": case "sfx": return 0;
                case "sky": case "light": case "fog": return 1;
                case "terrain": return 2;
                case "structure": return 3;
                case "joint": return 5;     // after what it joins
                default: return 4;
            }
        }
    }

    /// <summary>
    /// Worlds kept on the headset. A save is a text file: a header line with its name and version,
    /// then one statement a line, so a damaged file loses lines and not the place. Loading replays
    /// them a frame at a time and hands the same lines to the server.
    ///
    /// The place as it stands is also written after every turn, while it is played in (see
    /// Saves.Progress.cs) and when the app is left. After a restart it is offered ("last"), never
    /// loaded by itself. If the app was left in the middle of a build, that is the place as it was before it, and
    /// what there was of the build is offered as "the unfinished world".
    ///
    /// After the statements come `state` lines: what has happened since (see Saves.State.cs). The
    /// file is written off the main thread, beside the old one and then put in its place.
    /// </summary>
    public sealed partial class Saves : MonoBehaviour
    {
        public const int Version = 1;
        public const int MaxSaves = 30;
        public const int MaxBytes = 512 * 1024;
        /// <summary>What is read at most. One that comes from a Mac holds up to eight times as much, and a line of its own before that.</summary>
        const int Longest = MaxBytes * 9, MostLines = 20000;
        const string Extension = ".ndjson", Prefix = "w-", AutoFile = "_auto", LastFile = "_last", Part = "_part", Begun = "_begun";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public Ledger Ledger { get; private set; } = new Ledger();
        public bool Loading { get; private set; }
        /// <summary>The saved names as a short sentence for the model; null when there are none.</summary>
        public string Summary { get; private set; }
        /// <summary>The name this place was saved or loaded under, for "save it" and "delete it".</summary>
        public string Current { get; private set; }

        World _world;
        TurnClient _client;
        string _folder;
        bool _dirty, _resetting;
        Coroutine _loading;
        string _replaying;      // what the server is to know of the place on its way back up, while it is
        string _refused;        // the load last turned down because this place could not be kept first: asked for again, it is meant

        bool _memoryOnly;
        float ReplayDelta => _memoryOnly ? Time.unscaledDeltaTime : Time.deltaTime;

        internal void InMemory(World world, Ledger ledger)
        {
            _memoryOnly = true;
            _world = world;
            Ledger = ledger;
            _world.Emptied += OnEmptied;
            enabled = false;
        }

        public void Init(World world, TurnClient client, string folder)
        {
            _world = world;
            _client = client;
            _folder = folder;
            if (_client != null)
            {
                _client.Place = ForServer;
                _client.Built = () => _replaying != null || Ledger.Count > 0;
            }
            _world.Emptied += OnEmptied;
            // what was autosaved before this start is set aside, so that building something new does not write over it
            Guard("start", () =>
            {
                if (There(PathOf(AutoFile)) && SetAside(PathOf(AutoFile), PathOf(LastFile))) Erase(PathOf(LastFile + Part));
                if (There(PathOf(AutoFile + Part))) SetAside(PathOf(AutoFile + Part), PathOf(LastFile + Part));
                string begun = PathOf(LastFile + Begun);
                if (There(PathOf(AutoFile + Begun))) SetAside(PathOf(AutoFile + Begun), begun);
                // of no use once something whole has been kept that is newer
                DateTime? since = There(begun) ? SavedIn(begun) : null;
                if (There(begun) && (SavedIn(PathOf(LastFile)) > since || SavedIn(PathOf(LastFile + Part)) > since)) Erase(begun);
            });
            Look();
            LookInBin();
            Refresh();
        }

        void OnDestroy()
        {
            _closing = true;
            Flush();
            if (_world != null) { _world.Emptied -= OnEmptied; _world.Restoring = false; }
        }

        void Update()
        {
            Conclude();
            KeepProgress();
            LetGo();
        }

        void OnApplicationPause(bool paused) { if (paused) Leave(); }

        // everything is still there: what is in the world is taken down only after everyone has been told of this
        void OnApplicationQuit() { Leave(); }

        /// <summary>
        /// The app is being left, perhaps for good: the place is on the disk when this returns, as it is now, or, if it is
        /// being changed, as it was before that. Said again with nothing done since, it writes nothing.
        /// </summary>
        void Leave()
        {
            Flush();
            Words here = !_changing && _folder != null && Ledger.HasPlace ? InWords(Current ?? "last") : null;
            if (here == null) KeepWhole(true);
            // (what was done by hand since the last turn is worth keeping too, and what the clocks of a game say)
            else if (_dirty || Differs(here, _kept) || here.Clocks != _kept.Clocks) KeepAuto(here);
            if (_changing && !Loading) KeepBegun();     // of a place that was being loaded there is the save
            Flush();
        }

        /// <summary>Said once at the start: what can be brought back.</summary>
        public void Offer()
        {
            bool part = There(PathOf(LastFile + Part)), any = part || There(PathOf(LastFile));
            if (part) _world.Note("part of where you were last time is kept, as it was too big to keep whole: say \"bring back my last world\"");
            else if (any) _world.Note("where you were last time is kept: say \"bring back my last world\"");
            if (AnyBegun) _world.Note("what was being built when you left is kept as far as it had come: say \"bring back " + (any ? "the unfinished world" : "my last world") + "\"");
            List<string> names = Names();
            if (names.Count > 0) _world.Note("saved: " + string.Join(", ", names));
        }

        /// <summary>
        /// The statements that build this place as it now stands, one a line, for the server to remember it
        /// by: all of it from the moment a load begins. Never more than one save holds, which is what the
        /// server takes; of a bigger place it goes without what matters least.
        /// </summary>
        public string ForServer()
        {
            return _replaying ?? ForServer(Ledger.Lines(true));
        }

        internal static string ForServer(List<string> lines)
        {
            Fit(lines, new List<string>(), MaxBytes);
            return lines.Count > 0 ? string.Join("\n", lines) + "\n" : "";
        }

        /// <summary>A statement the world has just been given.</summary>
        public void Record(Statement s)
        {
            Ledger.Record(s);
            // the place is taken away to make room for another, whatever is kept of its sky or ground: saved as "it", that must not go over the save of this one
            if (s.Op == "clear") Left(null);
            _dirty = true;
        }

        public void TurnEnded()
        {
            _turning = _changing = false;
            Confirm();
            Ledger.EndTurn();
            Autosave();
        }

        /// <summary>A `saves` statement.</summary>
        public void Handle(Statement s)
        {
            string name = Named(s, "name"), to = Named(s, "to"), key = Key(name);
            string act = s.Str("act", "list"), which = s.Str("which");
            // for a save no name says the same, and knows of one still being written
            if (key == "it" || key == "this" || key == "this world" || key == "this place") { name = act == "save" ? "" : Current ?? ""; which = ByName; }
            switch (act)
            {
                case "save": Save(name); break;
                case "load": Load(name, which); break;
                case "delete": Delete(name); break;
                case "rename": Rename(name, to); break;
                case "deleted": ListDeleted(); break;
                case "undelete": Undelete(name, to); break;
                case "purge": Purge(name); break;
                default:
                    List<string> names = Names();
                    _world.Note(names.Count == 0 ? "nothing saved yet" : "saved (" + names.Count + "): " + string.Join(", ", names));
                    break;
            }
        }

        static string Named(Statement s, string field)
        {
            string name = (s.Str(field) ?? "").Trim();
            return name.Length > 40 ? name.Substring(0, 40).Trim() : name;
        }

        // ------------------------------------------------------------------ saving and loading (the rest is in Saves.Shelf.cs)

        /// <summary>Has this place written down under a name. True says that it is being written, and no more: what becomes of it is told, and `Current` set, once it is there (see Saves.Write.cs).</summary>
        public bool Save(string name)
        {
            if (!Ledger.HasPlace) { _world.Note("there is nothing here to save yet"); return false; }
            if (Key(name).Length == 0) name = _wanted ?? Current ?? Unused("world");
            string path = Find(name, false, out string found);
            if (path == null)
            {
                if (All(true).Count >= MaxSaves) { _world.Note("that is " + MaxSaves + " saved worlds, the most there is room for: delete one first"); return false; }
                path = FreePath(Key(name));
            }
            _wanted = found ?? name;
            Words words = InWords(_wanted);
            if (words.TooBig != null)
            {
                _toldTooBig = true;
                _world.Note("\"" + _wanted + "\" was not saved: " + words.TooBig + ". Take something away and save it again" + (There(path) ? "; what was saved as \"" + _wanted + "\" before is still there" : ""));
                return false;
            }
            Write(path, words, true);
            return true;
        }

        /// <summary>
        /// Puts up a saved place. `which` says what is meant: `Last`, `LastWhole`, or `ByName` for a save whatever it is
        /// called. A server that does not say so only has the name for it, and "last" may then be a save as well as where
        /// they were: if there are both, it is asked and not guessed.
        /// </summary>
        public bool Load(string name, string which = null)
        {
            if (Loading) return false;
            Flush();
            string key = Key(name);
            bool said = which == Last || which == LastWhole || which == ByName;
            bool whole = said ? which == LastWhole : WholeWords.Contains(key);
            bool last = said ? which != ByName : whole || LastWords.Contains(key);
            string path = null, found = null;
            var like = new List<string>();
            // (what it is called by, unless something is saved under that very name)
            bool begun = !last && AnyBegun && UnfinishedWords.Contains(key) && !All().Exists(save => Key(save.Value) == key);
            if (begun) path = PathOf(LastFile + Begun);
            else if (!last) path = Find(name, true, out found, out like);        // a save called "world" is not what "last world" means
            else if (!said)
            {
                KeyValuePair<string, string> save = All().Find(each => (whole ? WholeWords : LastWords).Contains(Key(each.Value)));
                if (save.Key != null && AnyLast(whole))
                {
                    AskWhich("\"" + name + "\" can mean two things: say \"go back to where I was\", or \"load the save called " + save.Value + "\"",
                        "load, where they were last time or the save called", new List<string> { save.Value });
                    return false;
                }
                if (save.Key != null) { path = save.Key; found = save.Value; last = false; }
            }
            if (like.Count > 1)
            {
                AskWhich("more than one save is called something like \"" + name + "\": " + Quoted(like) + ". Say which one to load", "load", like);
                return false;
            }
            Reading read = path != null ? Read(path) : last ? ReadLast(whole) : null;
            path = read?.Path;
            if (read == null || read.Place == 0)
            {
                _world.Note(read != null && There(path) ? "that save is too damaged to read"
                    : last ? "nothing is kept of where you were last time" + (whole && AnyLast(false) ? " but a part of it" : "")
                    : "nothing is saved as \"" + name + "\"" + (InBin(name, true, out _) != null && key.Length > 0 ? ". One of that name was deleted: say \"bring back the deleted " + name + "\"" : ""));
                return false;
            }
            begun = path == PathOf(LastFile + Begun);
            string label = begun ? "what was being built" : last ? "where you were" : "\"" + found + "\"";
            bool sure = _refused == path;
            _refused = null;
            Words here = Ledger.HasPlace ? InWords(Current ?? "last") : null;
            if (here != null && here.TooBig != null && !sure)
            {
                _refused = path;
                _world.Note(label + " was not loaded: the place you are in is too big to keep whole (" + here.TooBig + "), and part of it would have been lost. Take something away first, or ask again to load it anyway");
                return false;
            }
            string amiss = Amiss(read, label);
            if (amiss != null) _world.Note(amiss);
            if (read.Omitted > 0)
                _world.Note("that place was too big to keep whole, and " + read.Omitted + " of its parts are missing" +
                    (last && AnyWhole ? ". The one before it that is whole is \"my last whole world\"" : ""));
            if (begun) _world.Note("it was not finished when you left: this is as far as it had come");
            else if (last && AnyBegun) _world.Note("this is the place as it was before what was being built when you left. That is \"the unfinished world\"");
            Loading = true;
            _loading = StartCoroutine(Replay(read.Statements, label, last ? null : found, here, sure ? null : path));
            return true;
        }

        /// <summary>Puts a place up in place of the one that is `here`. `unsure` is the file it came from, while its user has not been told what may be lost by it.</summary>
        IEnumerator Replay(List<Statement> statements, string label, string name, Words here, string unsure)
        {
            if (here != null)
            {
                // what is here now can be had back as "last", and is not taken down before it can be
                SaveWrite kept = Keep(LastFile, here);
                while (!kept.Settled) yield return null;
                if (!kept.Kept && unsure != null)
                {
                    _refused = unsure;
                    Loading = false;
                    _loading = null;
                    _world.Note(label + " was not loaded: the place you are in could not be kept first, because the headset would not write the file, and it would have been lost. Ask again to load it anyway");
                    yield break;
                }
            }
            Mark();
            _loaded = true;
            IEnumerator up = PutUp(statements, name);
            while (up.MoveNext()) yield return up.Current;
            _world.Note(label + " is back");
        }

        /// <summary>Takes down what is here and puts up what the statements build, as the state lines among them say it was left.</summary>
        IEnumerator PutUp(List<Statement> statements, string name)
        {
            if (!_changing) Hold(InWordsSoon());
            Left(name);
            var left = statements.FindAll(s => s.Op == StateOp);
            statements.RemoveAll(s => s.Op == StateOp);
            var renamed = new Dictionary<string, string>();
            _resetting = true;
            _world.ResetEverything(0.5f);
            _resetting = false;
            _world.Restoring = left.Count > 0;      // a save from before state was kept plays as it always did
            Ledger.Clear();
            // the server is told at once: nothing is asked of it until it has it, however long that takes (see TurnClient.Restored)
            var all = new List<string>(statements.Count);
            foreach (Statement s in statements) all.Add(Ledger.ForServer(s.Fields));
            _replaying = ForServer(all);
            if (_client != null) _client.Restore();
            for (float wait = 0.6f; wait > 0f; wait -= ReplayDelta) yield return null;
            foreach (Statement s in statements)
            {
                while (_world.Terrain.Generating) yield return null;
                if (s.Op == "sky" || s.Op == "terrain") s.Fields["t"] = 1.5;
                if (s.Op == "modify" && renamed.TryGetValue(s.Str("id", ""), out string now)) s.Fields["id"] = now;
                string was = s.Str("_id");
                s.Fields.Remove("_id");
                _world.ApplyAgain(s);
                if (was != null && s.AutoId != null) renamed[was] = s.AutoId;
                Ledger.Record(s);
                yield return null;   // one a frame, so that nothing hitches
            }
            _world.EndTurn();
            if (left.Count > 0)
            {
                IEnumerator back = Restore(left, renamed);
                while (back.MoveNext()) yield return back.Current;
            }
            Loading = false;
            _loading = null;
            _replaying = null;
            _turning = _changing = false;       // a turn stopped while this went on has not said that it ended
            _dirty = true;
            Autosave();
        }

        /// <summary>Everything was cleared away (start over): what was on its way back is dropped, and nothing is written over.</summary>
        void OnEmptied()
        {
            if (_resetting) return;
            if (_loading != null) StopCoroutine(_loading);
            _loading = null;
            _replaying = null;
            _inHand = null;
            Loading = _changing = false;
            _world.Restoring = false;
            Left(null);
            Ledger.Clear();
            _dirty = false;
        }

        void Autosave()
        {
            if (!_dirty || Unsettled || _folder == null || !Ledger.HasPlace) return;
            KeepAuto(InWords(Current ?? "last"));
        }

        /// <summary>These words are the headset's own copy from now on. They are of the place as it is, or of how it was `before` what is being done to it.</summary>
        void KeepAuto(Words words, bool before = false)
        {
            _keeping = Keep(AutoFile, words);
            _kept = new Words { Mark = words.Mark, At = words.At, Clocks = words.Clocks };      // and not all that is in it
            _since = 0f;
            if (!before)
            {
                _dirty = false;
                _looking = _before = null;      // older than this, both of them
            }
            if (words.TooBig != null && !_toldTooBig)
                _world.Note("this place is too big to keep whole: " + words.TooBig + ". After a restart only part of it would come back. Take something away to keep all of it");
            _toldTooBig = words.TooBig != null;     // once, until it fits again
        }

        // ------------------------------------------------------------------ names and files

        /// <summary>What makes two names the same save: the letters and digits, without case or a leading "my".</summary>
        public static string Key(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var sb = new StringBuilder();
            foreach (char c in name.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
                else if (c != '\'' && c != '\u2019' && sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
            }
            string key = sb.ToString().Trim();
            foreach (string article in new[] { "my ", "the ", "our ", "a " })
                if (key.StartsWith(article, StringComparison.Ordinal)) return key.Substring(article.Length);
            return key;
        }

        /// <summary>A file name that is safe anywhere. When the key had to be changed to make one, a hash of it keeps it apart.</summary>
        public static string FileName(string key)
        {
            var sb = new StringBuilder();
            foreach (char c in key)
            {
                if (c >= 'a' && c <= 'z' || c >= '0' && c <= '9') sb.Append(c);
                else if (c == ' ') sb.Append('-');
                if (sb.Length == 40) break;
            }
            string slug = sb.ToString();
            if (slug.Length > 0 && slug.Replace('-', ' ') == key) return Prefix + slug;
            uint hash = 2166136261;
            foreach (char c in key) hash = unchecked((hash ^ c) * 16777619);
            return Prefix + slug + "-" + hash.ToString("x8", CultureInfo.InvariantCulture);
        }

        string PathOf(string file) => Path.Combine(_folder, file + Extension);

        /// <summary>Is there something to read in this file, or in the one before it?</summary>
        static bool There(string path) => File.Exists(path) || File.Exists(path + Before);

        static void Erase(string path) { File.Delete(path + Before); File.Delete(path); File.Delete(path + ".tmp"); }

        /// <summary>A file for a new name that no other save is in, or is about to be.</summary>
        string FreePath(string key)
        {
            string file = FileName(key), path = PathOf(file);
            List<KeyValuePair<string, string>> all = All(true);
            for (int n = 2; There(path) || all.Exists(save => save.Key == path); n++) path = PathOf(file + "_" + n);
            return path;
        }

        internal static List<(string Path, string Name)> ListSaved(string folder)
        {
            var result = new List<(string Path, string Name)>();
            Guard("list", () =>
            {
                if (!Directory.Exists(folder)) return;
                var paths = new SortedSet<string>(StringComparer.Ordinal);
                foreach (string file in Directory.GetFiles(folder, Prefix + "*"))
                {
                    if (file.EndsWith(Extension, StringComparison.Ordinal)) paths.Add(file);
                    else if (file.EndsWith(Extension + Before, StringComparison.Ordinal)) paths.Add(file.Substring(0, file.Length - 4));
                }
                foreach (string path in paths) result.Add((path, NameIn(path)));
            });
            return result;
        }

        /// <summary>The file of the save of this name, or a free one for it. A renamed save keeps its file, so the name in a file counts and not the file's own.</summary>
        internal static string PathForHostedName(string folder, string name)
        {
            string key = Key(name), path = Path.Combine(folder, FileName(key) + Extension);
            if (There(path) && Key(NameIn(path)) == key) return path;
            foreach ((string at, string called) in ListSaved(folder))
                if (Key(called) == key) return at;
            return There(path) ? FreePathForHosted(folder, name) : path;
        }

        internal static string FreePathForHosted(string folder, string name)
        {
            string key = Key(name);
            if (key.Length == 0) key = "world";
            string file = FileName(key), path = Path.Combine(folder, file + Extension);
            for (int n = 2; There(path); n++) path = Path.Combine(folder, file + "_" + n + Extension);
            return path;
        }

        public bool LoadFromPath(string path, string label)
        {
            if (Loading) return false;
            Flush();
            Reading read = Read(path);
            if (read == null || read.Place == 0)
            {
                _world.Note("that save is too damaged to read");
                return false;
            }
            string amiss = Amiss(read, label);
            if (amiss != null) _world.Note(amiss);
            Loading = true;
            _loading = StartCoroutine(Replay(read.Statements, label, null, null, null));
            return true;
        }

        /// <summary>
        /// Every save's path and the name it was given; those still being written for the first time only
        /// if `coming`. Nothing waits for the disk here: while something is being written the folder is
        /// not looked into, and what is in it is known already.
        /// </summary>
        List<KeyValuePair<string, string>> All(bool coming = false)
        {
            if (_writes.Count == 0) Look();
            var all = new List<KeyValuePair<string, string>>(_saved);
            if (coming)
                foreach (SaveWrite write in _writes)
                    if (write.Named && !all.Exists(save => save.Key == write.Path)) all.Add(new KeyValuePair<string, string>(write.Path, write.Name));
            return all;
        }

        /// <summary>Reads what saves there are.</summary>
        void Look()
        {
            _saved.Clear();
            Guard("list", () =>
            {
                if (!Directory.Exists(_folder)) return;
                var paths = new SortedSet<string>(StringComparer.Ordinal);
                foreach (string file in Directory.GetFiles(_folder, Prefix + "*"))
                {
                    if (file.EndsWith(Extension, StringComparison.Ordinal)) paths.Add(file);
                    else if (file.EndsWith(Extension + Before, StringComparison.Ordinal)) paths.Add(file.Substring(0, file.Length - 4));
                }
                foreach (string path in paths) _saved.Add(new KeyValuePair<string, string>(path, NameIn(path)));
            });
        }

        /// <summary>What a file says of itself in its first line, or null.</summary>
        static Dictionary<string, object> HeaderIn(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                var buffer = new char[512];
                int length;
                using (var reader = new StreamReader(file, Utf8)) length = reader.ReadBlock(buffer, 0, buffer.Length);
                string head = new string(buffer, 0, length);
                int end = head.IndexOf('\n');
                return end > 0 ? MiniJson.ParseObject(head.Substring(0, end)) : null;
            }
            catch (Exception e) { SessionLog.Write("saves", "what", "header", "error", e.Message); }
            return null;
        }

        /// <summary>When the newest of a save's files was written, by its own word.</summary>
        static DateTime? SavedIn(string path)
        {
            Dictionary<string, object> header = HeaderIn(path);
            return header != null && DateTime.TryParse(Statement.Wrap(header).Str("saved"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime saved) ? saved : (DateTime?)null;
        }

        static string NameIn(string path, string slug = null)
        {
            foreach (string file in new[] { path, path + Before })
            {
                Dictionary<string, object> header = HeaderIn(file);
                if (header != null && header.TryGetValue("name", out object name) && name is string s && Key(s).Length > 0) return s;
            }
            slug = slug ?? Path.GetFileNameWithoutExtension(path);
            return slug.Substring(Math.Min(Prefix.Length, slug.Length)).Replace('-', ' ');
        }

        public List<string> Names()
        {
            var names = new List<string>();
            foreach (KeyValuePair<string, string> save in All()) names.Add(save.Value);
            return names;
        }

        /// <summary>The save of this name. When `near`, a name that holds it or is held by it will do if only one does.</summary>
        string Find(string name, bool near, out string found) => Find(name, near, out found, out _);

        internal static bool Near(string key, string other) => (" " + other + " ").Contains(" " + key + " ") || (" " + key + " ").Contains(" " + other + " ");

        /// <summary>`like` are the names near to it, when it is none of them.</summary>
        string Find(string name, bool near, out string found, out List<string> like)
        {
            found = null;
            like = new List<string>();
            string key = Key(name);
            if (key.Length == 0) return null;
            string path = null;
            foreach (KeyValuePair<string, string> save in All(true))
            {
                string other = Key(save.Value);
                if (other == key) { found = save.Value; like.Clear(); return save.Key; }
                if (!Near(key, other)) continue;
                path = save.Key;
                like.Add(save.Value);
            }
            if (!near || like.Count != 1) return null;
            found = like[0];
            return path;
        }

        string Unused(string stem)
        {
            string name = stem;
            for (int n = 2; Find(name, false, out _) != null; n++) name = stem + " " + n;
            return name;
        }

        /// <summary>How much of the place goes with a line, from least to most: what is left out first when it cannot all be kept.</summary>
        static int Worth(string line)
        {
            var fields = MiniJson.ParseObject(line);
            switch (fields != null && fields.TryGetValue("op", out object op) ? op as string : null)
            {
                case "sfx": case "music": case "fx": case "ambience": case "story": case "hud": return 0;
                case "weather": case "fog": case "light": case "modify": return 1;
                case "make": case "sky": case "terrain": case "structure": return 3;
                default: return 2;
            }
        }

        void Refresh()
        {
            var plain = new List<string>();
            foreach (KeyValuePair<string, string> save in _saved)
            {
                if (Plain(save.Value) && plain.Count < 12) plain.Add(save.Value);
            }
            if (AnyBegun) plain.Add("unfinished world");
            var deleted = new List<string>();
            foreach (Binned one in _bin) if (Plain(one.Name) && deleted.Count < MostListed) deleted.Add(one.Name);
            Summary = plain.Count > 0 ? "saved worlds: " + string.Join(", ", plain) : null;
            if (deleted.Count > 0) Summary = (Summary != null ? Summary + "; " : "") + "deleted worlds that can be brought back: " + string.Join(", ", deleted);
        }

        internal static bool Guard(string what, Action action)
        {
            try { action(); return true; }
            catch (Exception e)
            {
                SessionLog.Write("saves", "what", what, "error", e.GetType().Name, "message", e.Message);
                return false;
            }
        }
    }
}
