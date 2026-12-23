using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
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
        public const int MaxEntries = 600;

        struct Entry { public string Key, Op; public Dictionary<string, object> Fields; }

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
                    if (e.Op != "make" && e.Op != "sfx" && e.Op != "player" && e.Op != "physics") return true;
                return false;
            }
        }

        public void Clear() { _entries.Clear(); _skyDoomed = false; }

        public static bool Keeps(string op)
        {
            switch (op)
            {
                case "sky": case "light": case "fog": case "terrain": case "weather": case "ambience": case "physics": case "player":
                case "make": case "structure": case "door": case "spawn": case "scatter": case "give": case "ride": case "modify":
                case "remove": case "when": case "road": case "zone": case "var": case "hud": case "stage": case "fx": case "sfx":
                case "music": case "story": case "joint": return true;
                default: return false;
            }
        }

        public void Record(Statement s)
        {
            if (s.Op == "clear") { Cleared(s); return; }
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
                        for (int i = 0; i < _entries.Count; i++) if (_entries[i].Op == "sky") _entries[i].Fields.Remove("image_url");
                    Put(key, s.Op, fields, true);
                    return;
                }
                case "terrain":
                    if (s.Has("type"))
                    {
                        // a new kind of ground keeps the size it had
                        int old = Find("terrain");
                        if (!fields.ContainsKey("size") && old >= 0 && _entries[old].Fields.TryGetValue("size", out object size)) fields["size"] = size;
                        Put("terrain", s.Op, fields, false);
                    }
                    else Put("terrain", s.Op, fields, true);
                    return;
                case "light": Drop("light"); Put("light", s.Op, fields, false); return;    // to the end: the last word on the light
                case "fog": case "physics": case "ambience": Put(s.Op, s.Op, fields, false); return;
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
                    Put("modify:" + id, s.Op, fields, true);
                    return;
                }
                case "remove":
                {
                    int before = _entries.Count, building = Find("structure");
                    if (building >= 0 && Named(_entries[building], id)) _entries.RemoveAll(e => e.Op == "door" || e.Fields.ContainsKey("room"));
                    _entries.RemoveAll(e => Named(e, id) || e.Op == "joint" && id != null && (Field(e, "a") == id || Field(e, "to") == id));
                    // it named no one statement (a kind of thing, a part of the ground): said again on loading
                    if (_entries.Count == before && id != null) Put("remove:" + id, s.Op, fields, false);
                    return;
                }
            }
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
        public bool Makes(string id, Statement now)
        {
            int i = Find("thing:" + id);
            if (i < 0) return false;
            if (_entries[i].Op != now.Op) return false;
            // what a `modify` cannot have changed
            foreach (string key in new[] { "asset", "physics", "at", "repeat", "path" })
            {
                _entries[i].Fields.TryGetValue(key, out object said);
                now.Fields.TryGetValue(key, out object made);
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

        void Drop(string key) { int i = Find(key); if (i >= 0) _entries.RemoveAt(i); }

        void Put(string key, string op, Dictionary<string, object> fields, bool merge)
        {
            int i = Find(key);
            if (i < 0)
            {
                if (_entries.Count < MaxEntries) _entries.Add(new Entry { Key = key, Op = op, Fields = fields });
                return;
            }
            if (merge)
            {
                var merged = new Dictionary<string, object>(_entries[i].Fields);
                foreach (KeyValuePair<string, object> pair in fields) merged[pair.Key] = pair.Value;
                fields = merged;
            }
            _entries[i] = new Entry { Key = key, Op = op, Fields = fields };
        }

        /// <summary>One statement a line, in an order that can be replayed: what others stand on or use comes first.</summary>
        public List<string> Lines()
        {
            var lines = new List<string>(_entries.Count);
            for (int rank = 0; rank <= 5; rank++)
                foreach (Entry e in _entries)
                    if (Rank(e.Op) == rank) lines.Add(MiniJson.Serialize(e.Fields));
            return lines;
        }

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
    /// The place as it stands is also written after every turn. After a restart it is offered
    /// ("last"), never loaded by itself.
    ///
    /// After the statements come `state` lines: what has happened since (see Saves.State.cs). The
    /// file is written off the main thread, beside the old one and then put in its place.
    /// </summary>
    public sealed partial class Saves : MonoBehaviour
    {
        public const int Version = 1;
        public const int MaxSaves = 30;
        public const int MaxBytes = 512 * 1024;
        const string Extension = ".ndjson", Prefix = "w-", AutoFile = "_auto", LastFile = "_last";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public readonly Ledger Ledger = new Ledger();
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
        Task _writing = Task.CompletedTask;
        volatile Exception _failed;
        volatile bool _told;

        public void Init(World world, TurnClient client, string folder)
        {
            _world = world;
            _client = client;
            _folder = folder;
            _world.Emptied += OnEmptied;
            // what was autosaved before this start is set aside, so that building something new does not write over it
            Guard("start", () => { if (File.Exists(PathOf(AutoFile))) Move(PathOf(AutoFile), PathOf(LastFile)); });
            Refresh();
        }

        void OnDestroy()
        {
            Flush();
            if (_world != null) { _world.Emptied -= OnEmptied; _world.Restoring = false; }
        }

        void Update() { if (_failed != null && _writing.IsCompleted) Flush(); }

        void OnApplicationPause(bool paused)
        {
            if (!paused) return;
            _dirty = true;      // what was done by hand since the last turn is worth keeping too
            Autosave();
            Flush();
        }

        /// <summary>Said once at the start: what can be brought back.</summary>
        public void Offer()
        {
            if (File.Exists(PathOf(LastFile))) _world.Note("where you were last time is kept: say \"bring back my last world\"");
            List<string> names = Names();
            if (names.Count > 0) _world.Note("saved: " + string.Join(", ", names));
        }

        /// <summary>A statement the world has just been given.</summary>
        public void Record(Statement s)
        {
            Ledger.Record(s);
            _dirty = true;
        }

        public void TurnEnded()
        {
            Ledger.EndTurn();
            Autosave();
        }

        /// <summary>A `saves` statement.</summary>
        public void Handle(Statement s)
        {
            string name = (s.Str("name") ?? "").Trim();
            if (name.Length > 40) name = name.Substring(0, 40).Trim();
            string key = Key(name);
            if (key == "it" || key == "this" || key == "this world" || key == "this place") { name = Current ?? ""; key = Key(name); }
            switch (s.Str("act", "list"))
            {
                case "save": Save(name); break;
                case "load": Load(name); break;
                case "delete": Delete(name); break;
                default:
                    List<string> names = Names();
                    _world.Note(names.Count == 0 ? "nothing saved yet" : "saved (" + names.Count + "): " + string.Join(", ", names));
                    break;
            }
        }

        // ------------------------------------------------------------------ the four things

        public bool Save(string name)
        {
            if (!Ledger.HasPlace) { _world.Note("there is nothing here to save yet"); return false; }
            if (Key(name).Length == 0) name = Current ?? Unused("world");
            string path = Find(name, false, out string found);
            if (path == null)
            {
                if (Names().Count >= MaxSaves) { _world.Note("that is " + MaxSaves + " saved worlds, the most there is room for: delete one first"); return false; }
                path = FreePath(Key(name));
            }
            if (!Write(path, found ?? name)) return false;
            Current = found ?? name;
            Refresh();
            _world.Note("saved as \"" + Current + "\"");
            return true;
        }

        public bool Delete(string name)
        {
            // only the exact name: a near miss must not cost a world
            string path = Find(name, false, out string found);
            if (path == null) { _world.Note(Key(name).Length == 0 ? "say which one to delete" : "nothing is saved as \"" + name + "\""); return false; }
            Flush();
            bool gone = Guard("delete", () => { File.Delete(path); File.Delete(path + ".bak"); File.Delete(path + ".tmp"); });
            if (gone && Key(Current) == Key(found)) Current = null;
            Refresh();
            _world.Note(gone ? "deleted \"" + found + "\"" : "could not delete \"" + found + "\"");
            return gone;
        }

        public bool Load(string name)
        {
            if (Loading) return false;
            Flush();
            string path = Find(name, true, out string found);
            string key = Key(name);
            bool last = false;
            if (path == null && (key == "last" || key == "last world" || key == "last place" || key == "autosave"))
            {
                // where they were before a restart or a load; failing that, the place as last written down
                path = File.Exists(PathOf(LastFile)) ? PathOf(LastFile) : PathOf(AutoFile);
                last = true;
            }
            bool damaged = false;
            List<Statement> statements = path != null ? Read(path, out damaged) : null;
            if (statements == null || statements.Count == 0)
            {
                _world.Note(path == null || !File.Exists(path) && !File.Exists(path + ".bak")
                    ? "nothing is saved as \"" + name + "\"" : "that save is too damaged to read");
                return false;
            }
            if (damaged) _world.Note("part of that save was damaged: bringing back the rest");
            // what is here now can be had back as "last"
            if (Ledger.HasPlace) Write(PathOf(LastFile), Current ?? "last");
            Current = last ? null : found;
            Loading = true;
            _loading = StartCoroutine(Replay(statements, last ? "where you were" : "\"" + found + "\""));
            return true;
        }

        IEnumerator Replay(List<Statement> statements, string label)
        {
            var left = statements.FindAll(s => s.Op == StateOp);
            statements.RemoveAll(s => s.Op == StateOp);
            var renamed = new Dictionary<string, string>();
            _resetting = true;
            _world.ResetEverything(0.5f);
            _resetting = false;
            _world.Restoring = left.Count > 0;      // a save from before state was kept plays as it always did
            Ledger.Clear();
            // the server is told at once: nothing else is sent until it has it
            if (_client != null)
            {
                var all = new StringBuilder();
                foreach (Statement s in statements)
                {
                    var fields = new Dictionary<string, object>(s.Fields);
                    fields.Remove("_id");
                    all.Append(MiniJson.Serialize(fields)).Append('\n');
                }
                _client.StartCoroutine(_client.RestoreSession(all.ToString()));
            }
            for (float wait = 0.6f; wait > 0f; wait -= Time.deltaTime) yield return null;
            foreach (Statement s in statements)
            {
                while (_world.Terrain.Generating) yield return null;
                if (s.Op == "sky" || s.Op == "terrain") s.Fields["t"] = 1.5;
                string was = s.Str("_id");
                s.Fields.Remove("_id");
                _world.Apply(s);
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
            _dirty = true;
            Autosave();
            _world.Note(label + " is back");
        }

        /// <summary>Everything was cleared away (start over): what was on its way back is dropped, and nothing is written over.</summary>
        void OnEmptied()
        {
            if (_resetting) return;
            if (_loading != null) StopCoroutine(_loading);
            _loading = null;
            Loading = false;
            _world.Restoring = false;
            Current = null;
            Ledger.Clear();
            _dirty = false;
        }

        void Autosave()
        {
            if (!_dirty || Loading || _folder == null || !Ledger.HasPlace) return;
            if (Write(PathOf(AutoFile), Current ?? "last", quiet: true)) _dirty = false;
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

        /// <summary>A file for a new name that no other save is in.</summary>
        string FreePath(string key)
        {
            string file = FileName(key), path = PathOf(file);
            for (int n = 2; File.Exists(path) || File.Exists(path + ".bak"); n++) path = PathOf(file + "_" + n);
            return path;
        }

        /// <summary>Every save's path and the name it was given.</summary>
        List<KeyValuePair<string, string>> All()
        {
            var all = new List<KeyValuePair<string, string>>();
            Flush();
            Guard("list", () =>
            {
                if (!Directory.Exists(_folder)) return;
                var paths = new SortedSet<string>(StringComparer.Ordinal);
                foreach (string file in Directory.GetFiles(_folder, Prefix + "*"))
                {
                    if (file.EndsWith(Extension, StringComparison.Ordinal)) paths.Add(file);
                    else if (file.EndsWith(Extension + ".bak", StringComparison.Ordinal)) paths.Add(file.Substring(0, file.Length - 4));
                }
                foreach (string path in paths) all.Add(new KeyValuePair<string, string>(path, NameIn(path)));
            });
            return all;
        }

        static string NameIn(string path)
        {
            foreach (string file in new[] { path, path + ".bak" })
            {
                try
                {
                    if (!File.Exists(file)) continue;
                    var buffer = new char[512];
                    int length;
                    using (var reader = new StreamReader(file, Utf8)) length = reader.ReadBlock(buffer, 0, buffer.Length);
                    string head = new string(buffer, 0, length);
                    int end = head.IndexOf('\n');
                    var header = end > 0 ? MiniJson.ParseObject(head.Substring(0, end)) : null;
                    if (header != null && header.TryGetValue("name", out object name) && name is string s && Key(s).Length > 0) return s;
                }
                catch (Exception e) { SessionLog.Write("saves", "what", "header", "error", e.Message); }
            }
            string slug = Path.GetFileNameWithoutExtension(path);
            return slug.Substring(Math.Min(Prefix.Length, slug.Length)).Replace('-', ' ');
        }

        public List<string> Names()
        {
            var names = new List<string>();
            foreach (KeyValuePair<string, string> save in All()) names.Add(save.Value);
            return names;
        }

        /// <summary>The save of this name. When `near`, a name that holds it or is held by it will do if only one does.</summary>
        string Find(string name, bool near, out string found)
        {
            found = null;
            string key = Key(name);
            if (key.Length == 0) return null;
            string path = null;
            int close = 0;
            foreach (KeyValuePair<string, string> save in All())
            {
                string other = Key(save.Value);
                if (other == key) { found = save.Value; return save.Key; }
                if (near && key != "last" && ((" " + other + " ").Contains(" " + key + " ") || (" " + key + " ").Contains(" " + other + " ")))
                {
                    close++;
                    path = save.Key;
                    found = save.Value;
                }
            }
            if (close == 1) return path;
            found = null;
            return null;
        }

        string Unused(string stem)
        {
            string name = stem;
            for (int n = 2; Find(name, false, out _) != null; n++) name = stem + " " + n;
            return name;
        }

        /// <summary>
        /// The words are put together now, from the world as it is; the file is written on another
        /// thread, one write after the other, beside the old file and then put in its place, so there
        /// is always a whole one.
        /// </summary>
        bool Write(string path, string name, bool quiet = false)
        {
            List<string> lines = Ledger.Lines();
            List<string> state = State();
            var header = new Dictionary<string, object>
            {
                ["imagine_save"] = Version, ["name"] = name, ["saved"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            Fit(lines, state, MaxBytes - 256);
            header["count"] = lines.Count + state.Count;
            var text = new StringBuilder();
            text.Append(MiniJson.Serialize(header)).Append('\n');
            foreach (string line in lines) text.Append(line).Append('\n');
            foreach (string line in state) text.Append(line).Append('\n');
            byte[] bytes = Utf8.GetBytes(text.ToString());
            string folder = _folder;
            _writing = _writing.ContinueWith(_ =>
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    string temporary = path + ".tmp";
                    using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                    {
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush(true);
                    }
                    Move(temporary, path);
                }
                catch (Exception e) { _failed = e; _told |= !quiet; }
            }, TaskScheduler.Default);
            return true;
        }

        /// <summary>Waits for what is being written, and says so if it would not go.</summary>
        public void Flush()
        {
            _writing.Wait();
            Exception e = _failed;
            if (e == null) return;
            _failed = null;
            SessionLog.Write("saves", "what", "write", "error", e.GetType().Name, "message", e.Message);
            if (_told && _world != null) _world.Note("could not save: the headset would not write the file");
            _told = false;
            _dirty = true;
        }

        /// <summary>
        /// Keeps a save inside its limit by leaving out what matters least: what happened since it was
        /// built from the end of its list, then the noises and the weather, then the latest changes.
        /// </summary>
        static void Fit(List<string> lines, List<string> state, int room)
        {
            int size = 0;
            foreach (string line in lines) size += Utf8.GetByteCount(line) + 1;
            var kept = new List<string>(state.Count);
            int used = size;
            foreach (string line in state)
            {
                int n = Utf8.GetByteCount(line) + 1;
                if (used + n > room) continue;
                used += n;
                kept.Add(line);
            }
            state.Clear();
            state.AddRange(kept);
            for (int rank = 0; rank <= 3 && size > room; rank++)
                for (int i = lines.Count - 1; i >= 0 && size > room; i--)
                {
                    if (Worth(lines[i]) != rank) continue;
                    size -= Utf8.GetByteCount(lines[i]) + 1;
                    lines.RemoveAt(i);
                }
        }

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

        /// <summary>One file over another, the old one kept as `.bak`.</summary>
        static void Move(string from, string to)
        {
            if (!File.Exists(to)) { File.Move(from, to); return; }
            try { File.Replace(from, to, to + ".bak"); }
            catch (Exception e) when (e is IOException || e is PlatformNotSupportedException)
            {
                File.Copy(to, to + ".bak", true);
                File.Delete(to);
                File.Move(from, to);
            }
        }

        /// <summary>
        /// The statements in a save, from the file or, if nothing can be read in it, the one before.
        /// Lines that do not parse, or that are not part of a place, are passed over.
        /// </summary>
        List<Statement> Read(string path, out bool damaged)
        {
            damaged = false;
            foreach (string file in new[] { path, path + ".bak" })
            {
                var statements = new List<Statement>();
                bool hurt = file != path;
                Guard("read", () =>
                {
                    var info = new FileInfo(file);
                    if (!info.Exists || info.Length > MaxBytes * 2) return;
                    string[] lines = File.ReadAllText(file, Utf8).Split('\n');
                    int expected = -1, read = 0;
                    for (int i = 0; i < lines.Length && statements.Count < Ledger.MaxEntries * 2; i++)
                    {
                        if (lines[i].Trim().Length == 0) continue;
                        var fields = MiniJson.ParseObject(lines[i].Trim());
                        if (fields != null && fields.ContainsKey("imagine_save"))
                        {
                            expected = Statement.Wrap(fields).Int("count", -1);
                            continue;
                        }
                        if (!Statement.TryParse(lines[i], out Statement s)) { hurt = true; continue; }
                        read++;
                        if (Ledger.Keeps(s.Op) || s.Op == StateOp) statements.Add(s);   // a newer version's statements are skipped
                    }
                    if (expected < 0 || read < expected) hurt = true;
                });
                if (statements.Exists(s => s.Op != StateOp)) { damaged = hurt; return statements; }
            }
            return new List<Statement>();
        }

        void Refresh()
        {
            var plain = new List<string>();
            foreach (string name in Names())
            {
                bool ascii = true;
                foreach (char c in name) if (c < 32 || c >= 127) ascii = false;   // it travels in an HTTP header
                if (ascii && plain.Count < 12) plain.Add(name);
            }
            Summary = plain.Count > 0 ? "saved worlds: " + string.Join(", ", plain) : null;
        }

        static bool Guard(string what, Action action)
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
