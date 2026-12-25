using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>The newest confirmed hosted save on this headset, independent of solo `_auto`/`_last`.</summary>
    public sealed class ReturnPoint
    {
        public string Instance, Participant, File, DisplayName, Sha256;
        public long G, Rev;
        public DateTime SavedUtc;
    }

    /// <summary>Storage backing for <see cref="HostedShelf"/>. Real devices use <see cref="HostedSaveDisk"/>; tests inject a deterministic map.</summary>
    public interface IHostedSaveDisk
    {
        /// <summary>Returns the current content digest for that logical save name, null if absent, or "" if it cannot be read.</summary>
        string Hash(string name);
        /// <summary>Atomically writes a verified snapshot under `name`. Returns null on success, or `no_space` / `cannot_write` / `not_whole`.</summary>
        string WriteSnapshot(string name, byte[] data, string sha256, bool isBack, bool begun);
        /// <summary>Reads and packs a local save as a hosted snapshot. Returns null if unreadable or empty.</summary>
        byte[] PackSnapshot(string name, long g, out string sha256);
        /// <summary>Persists the return-point record atomically. Returns false on failure.</summary>
        bool KeepPoint(ReturnPoint point);
        /// <summary>Reads the persisted return-point record, or null if none exists.</summary>
        ReturnPoint ReadPoint();
        /// <summary>Resolves a logical save name to its path for opening solo.</summary>
        string PathOf(string name);
        /// <summary>Lists local solo/hosted named saves without ever disclosing them to the Mac.</summary>
        IReadOnlyList<(string Path, string Name)> ListNamed();
    }

    /// <summary>
    /// Headset side of docs/hosted-play.md, "Saves" (#283 #284 #300). Mirrors `Shelf` in openrouter-api/tests/headset.py
    /// and passes all cases in shared/hosted-saves.json. Never touches solo `_auto`/`_last`.
    /// </summary>
    public sealed class HostedShelf
    {
        public const string Back = "back";
        public const int Fetches = 3;

        public sealed class Announced
        {
            /// <summary>`Snapshot` is what it is fetched by. `Id` is the save's: the same world may be fetched for another reason too.</summary>
            public string Id, Snapshot, Sha256;
            public long G, Rev, Tick;
            public int Bytes;
            public bool Begun;
            internal int Tried;
        }

        public sealed class Upload
        {
            public string Id, Participant, Pass, Request, Sha256, Path;
            public byte[] Body;
        }

        sealed class Place
        {
            public string Name, Agreed;
            public bool Over;
        }

        sealed class Bringing
        {
            public string Id, Name;
            public byte[] Body;
            public string Sha256;
            public bool RetriedBad;
        }

        /// <summary>One file on its way to its place: what is settled before it is written, and what came of it.</summary>
        public sealed class Writing
        {
            internal Announced Info;
            internal byte[] Data;
            internal string Target, Agreed, Participant, Instance, Code;
            internal bool Named, Moves;        // whether the wearer gave it that name; and whether one goes back to it from now on
        }

        readonly IHostedSaveDisk _disk;
        readonly Func<DateTime> _utc;
        /// <summary>Held by whoever writes a file, so that one is written after the other. Whoever has it asks for no other lock.</summary>
        readonly object _files = new object();
        readonly Dictionary<string, Place> _places = new Dictionary<string, Place>();
        readonly HashSet<string> _asked = new HashSet<string>();
        readonly Dictionary<string, (Announced Info, int Times)> _coming = new Dictionary<string, (Announced, int)>();
        readonly Dictionary<string, Dictionary<string, object>> _written = new Dictionary<string, Dictionary<string, object>>();
        readonly HashSet<string> _writing = new HashSet<string>(), _unanswered = new HashSet<string>();
        readonly List<Bringing> _brings = new List<Bringing>();
        readonly HashSet<string> _posted = new HashSet<string>();

        string _participant, _instance;
        long _g;
        bool _workshop;
        volatile ReturnPoint _point;

        public readonly Queue<Dictionary<string, object>> Orders = new Queue<Dictionary<string, object>>();
        public readonly Queue<Announced> FetchQueue = new Queue<Announced>();
        public readonly Queue<(string Name, string Code)> Notices = new Queue<(string, string)>();
        public readonly Queue<Upload> PostQueue = new Queue<Upload>();
        public event Action<string> Traced;

        /// <summary>The newest there is on this headset, whichever game it is of.</summary>
        public ReturnPoint Point => _point;
        /// <summary>That of the game with this Mac, also after it is over; null if nothing of it is safe. Only this may be called saved.</summary>
        public ReturnPoint Here => _point is ReturnPoint point && _participant != null && point.Participant == _participant && point.Instance == _instance ? point : null;
        public string LastError { get; private set; }
        public DateTime? LastSavedUtc => Here?.SavedUtc;
        public bool HasPending => _asked.Count > 0 || _coming.Count > 0 || _writing.Count > 0 || _unanswered.Count > 0 || _brings.Count > 0;
        public bool Workshop => _workshop;

        public HostedShelf(IHostedSaveDisk disk, Func<DateTime> utc = null)
        {
            _disk = disk;
            _utc = utc ?? (() => DateTime.UtcNow);
            _point = disk?.ReadPoint();
        }

        public void Seat(string participant, string instance, long g = 1)
        {
            if (participant == _participant && instance == _instance) return;
            if (_participant != null) Stranger(participant, instance);
            else
            {
                _participant = participant;
                _instance = instance;
                _g = g;
                _workshop = false;
                ClearTransient();
            }
        }

        public void Stranger(string participant, string instance = null)
        {
            foreach (var pair in _places)
                if (!_written.ContainsKey(pair.Key))
                    Notices.Enqueue((pair.Value.Name, "not_saved"));
            foreach (Bringing bring in _brings)
                Notices.Enqueue((bring.Name, "not_loaded"));
            _participant = participant;
            _instance = instance;
            _workshop = false;
            ClearTransient();
        }

        void ClearTransient()
        {
            _places.Clear();
            _asked.Clear();
            _coming.Clear();
            _writing.Clear();
            _written.Clear();
            _unanswered.Clear();
            _brings.Clear();
            _posted.Clear();
            Orders.Clear();
            FetchQueue.Clear();
            PostQueue.Clear();
        }

        public void World(long g) { _g = g; }
        public void SetWorkshop(bool workshop) { _workshop = workshop; }
        public void Lost()
        {
            _coming.Clear();
            FetchQueue.Clear();
            _posted.Clear();
            PostQueue.Clear();
        }

        public void Room(bool active)
        {
            if (!active) return;
            foreach (string id in _asked.OrderBy(each => each, StringComparer.Ordinal))
                Orders.Enqueue(new Dictionary<string, object> { ["k"] = "save", ["id"] = id, ["g"] = _g });
            foreach (string id in _unanswered.OrderBy(each => each, StringComparer.Ordinal))
                if (_written.TryGetValue(id, out Dictionary<string, object> saved))
                    Orders.Enqueue(new Dictionary<string, object>(saved));
            QueueNextBring();
        }

        // ------------------------------------------------------------------ initiated by wearer

        public string Save(string name, string id = null, bool over = false)
        {
            if (_participant == null || string.IsNullOrEmpty(name)) return null;
            id ??= Crypto.Hex(Crypto.Random(8));
            _places[id] = new Place { Name = name, Agreed = over ? _disk.Hash(name) : null, Over = over };
            _asked.Add(id);
            LastError = null;
            Orders.Enqueue(new Dictionary<string, object> { ["k"] = "save", ["id"] = id, ["g"] = _g });
            Traced?.Invoke("begun");
            return id;
        }

        public string Bring(string name, string id = null)
        {
            if (_participant == null || string.IsNullOrEmpty(name)) return null;
            id ??= Crypto.Hex(Crypto.Random(8));
            _brings.Add(new Bringing { Id = id, Name = name });
            if (_brings.Count == 1) QueueNextBring();
            return id;
        }

        void QueueNextBring()
        {
            if (_brings.Count == 0) return;
            Bringing head = _brings[0];
            if (!_posted.Add(head.Id)) return;
            if (head.Body == null)
            {
                byte[] packed = _disk.PackSnapshot(head.Name, Math.Max(1, _g), out string sha);
                if (packed == null)
                {
                    _posted.Remove(head.Id);
                    FinishBring(head.Id, "not_whole", null);
                    return;
                }
                head.Body = packed;
                head.Sha256 = sha;
            }
            PostQueue.Enqueue(new Upload
            {
                Id = head.Id, Participant = _participant, Body = head.Body, Sha256 = head.Sha256,
                Path = "/v1/hosted/save/" + _participant + "/" + head.Id
            });
        }

        // ------------------------------------------------------------------ from service

        public void Saving(Dictionary<string, object> said)
        {
            string id = said.Text("id");
            if (id == null) return;
            _asked.Remove(id);
            if (_writing.Contains(id)) return;       // the line broke meanwhile: it is said when it is in its place
            if (_written.TryGetValue(id, out Dictionary<string, object> already))
            {
                _unanswered.Add(id);
                Orders.Enqueue(new Dictionary<string, object>(already));
                return;
            }
            var info = new Announced
            {
                Id = id,
                Snapshot = said.Text("snapshot"),
                Sha256 = said.Text("sha256"),
                G = (long)(said.Number("g") ?? 0),
                Rev = (long)(said.Number("rev") ?? 0),
                Tick = (long)(said.Number("tick") ?? 0),
                Bytes = (int)(said.Number("bytes") ?? 0),
                Begun = said.Yes("begun")
            };
            _coming[id] = (info, 1);
            FetchQueue.Enqueue(info);
        }

        /// <summary>All of it at once, for whoever has nobody waiting meanwhile.</summary>
        public void Fetched(string id, byte[] data, string sha256, string forcedDiskError = null)
        {
            if (!(Arrived(id, data, sha256, forcedDiskError) is Writing file)) return;
            Write(file);
            Written(file);
        }

        /// <summary>What came of fetching it. What it returns has to go through Write, which takes its time and needs nothing else of this, and then to Written.</summary>
        public Writing Arrived(string id, byte[] data, string sha256, string forcedDiskError = null)
        {
            if (!_coming.TryGetValue(id, out var entry)) return null;
            _coming.Remove(id);
            Announced info = entry.Info;
            int times = entry.Times;
            bool whole = forcedDiskError == "broken" ? false
                : forcedDiskError is "whole" or "no_space" or "cannot_write" ? true
                : data != null && data.Length == info.Bytes && sha256 == info.Sha256;
            if (!whole && times < Fetches)
            {
                info.Tried = times;
                _coming[id] = (info, times + 1);
                FetchQueue.Enqueue(info);
                return null;
            }
            bool named = _places.TryGetValue(id, out Place place);
            string code = !whole ? "not_whole"
                : !named && (info.G != _g || _workshop) ? "old_world"
                : forcedDiskError is "no_space" or "cannot_write" or "not_whole" ? forcedDiskError
                : null;
            _writing.Add(id);
            return new Writing { Info = info, Data = data, Named = named, Target = named ? place.Name : Back, Agreed = place?.Agreed, Participant = _participant, Instance = _instance, Moves = !info.Begun && !_workshop && info.G == _g, Code = code };
        }

        /// <summary>
        /// Puts it in its place, and moves the point to return to. It is parsed, written out, read again and digested here, which takes long enough on
        /// a headset to be seen: so nobody calls this with a lock that the picture waits for.
        /// </summary>
        public void Write(Writing file)
        {
            if (file.Code != null) return;
            lock (_files)
            {
                Announced info = file.Info;
                if (info.Begun) file.Target += " (unfinished)";
                else if (file.Named && _disk.Hash(file.Target) != file.Agreed)
                {
                    string first = file.Target;
                    for (int n = 2; _disk.Hash(file.Target = first + " " + n) != null; n++) { }
                }
                try { file.Code = _disk.WriteSnapshot(file.Target, file.Data, info.Sha256, !file.Named, info.Begun); }
                catch (Exception e)
                {
                    SessionLog.Write("hosted_save", "what", "write_failed", "error", e.GetType().Name);
                    file.Code = "cannot_write";
                }
                if (file.Code == null && file.Moves) AdvancePoint(file.Participant, file.Instance, file.Target, info.G, info.Rev, info.Sha256);
            }
        }

        /// <summary>It is over, and is said. What was written for a game that somebody else has the seat of by now is said to nobody.</summary>
        public void Written(Writing file)
        {
            (Announced info, string code, string id) = (file.Info, file.Code, file.Info.Id);
            if (file.Named) Notices.Enqueue((file.Target, code ?? "saved"));
            if (file.Participant != _participant || file.Instance != _instance) return;
            _writing.Remove(id);
            if (code == null)
            {
                LastError = null;
                Traced?.Invoke("durable");
            }
            else if (code != "old_world")
            {
                LastError = code;
                Traced?.Invoke("failed");
            }
            var reply = new Dictionary<string, object>
            {
                ["k"] = "saved", ["id"] = id, ["g"] = info.G, ["rev"] = info.Rev, ["sha256"] = info.Sha256, ["code"] = code
            };
            _written[id] = reply;
            _unanswered.Add(id);
            Orders.Enqueue(new Dictionary<string, object>(reply));
        }

        /// <summary>With the lock on the files.</summary>
        void AdvancePoint(string participant, string instance, string name, long g, long rev, string sha256)
        {
            if (_point != null && _point.Participant == participant && _point.Instance == instance &&
                (g < _point.G || g == _point.G && rev <= _point.Rev)) return;
            var next = new ReturnPoint
            {
                Instance = instance, Participant = participant, G = g, Rev = rev,
                File = name, DisplayName = name, Sha256 = sha256, SavedUtc = _utc()
            };
            if (_disk.KeepPoint(next)) _point = next;
        }

        public void Safe(Dictionary<string, object> said)
        {
            string id = said.Text("id"), code = said.Text("code");
            if (id == null) return;
            _unanswered.Remove(id);
            if (_asked.Contains(id) && code != "not_now")
            {
                _asked.Remove(id);
                if (code != null)
                {
                    LastError = code;
                    Notices.Enqueue((_places[id].Name, code));
                    Traced?.Invoke("failed");
                }
            }
            if (_brings.Exists(b => b.Id == id))
            {
                long? g = said.Number("g") is double num ? (long)num : (long?)null;
                FinishBring(id, code, g);
            }
        }

        public void BringAnswered(string id, int status, Dictionary<string, object> answer)
        {
            Bringing head = _brings.Find(b => b.Id == id);
            if (head == null) return;
            _posted.Remove(id);
            bool over = answer.Yes("over");
            string code = answer.Text("code");
            if (status == 200 && over)
            {
                long? g = answer.Number("g") is double num ? (long)num : (long?)null;
                FinishBring(id, code, g);
                return;
            }
            if (status == 400 && !head.RetriedBad)
            {
                head.RetriedBad = true;
                head.Body = null;
                QueueNextBring();
                return;
            }
            if (status != 0 && status != 200 && status != 401 && status != 408 && code != "not_now")
            {
                FinishBring(id, code ?? "cannot_load", null);
            }
        }

        void FinishBring(string id, string code, long? g)
        {
            int index = _brings.FindIndex(b => b.Id == id);
            if (index < 0) return;
            Bringing done = _brings[index];
            _brings.RemoveAt(index);
            _posted.Remove(id);
            Notices.Enqueue((done.Name, code ?? "loaded"));
            if (code == null && g.HasValue)
            {
                _g = Math.Max(_g, g.Value);
                lock (_files) AdvancePoint(_participant, _instance, done.Name, g.Value, 0, done.Sha256);
                LastError = null;
            }
            else if (code != null) LastError = code;
            QueueNextBring();
        }
    }

    /// <summary>Real disk storage for <see cref="HostedShelf"/>. Shares Saves' atomic write/read helpers and never writes `_auto` or `_last`.</summary>
    public sealed class HostedSaveDisk : IHostedSaveDisk
    {
        const string BackFile = "_hosted_back.ndjson", ReturnFile = "hosted-return.json";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>What a save may be at most: all that one of the Mac's may hold, and the line that is written before it.</summary>
        const int Most = Saves.MaxBytes * 8;

        readonly string _folder, _catalog;
        public Action<string, string> Step;

        /// <summary>On the main thread, since Unity is asked for the catalog. All else here is done on any.</summary>
        public HostedSaveDisk(string folder)
        {
            _folder = folder;
            TextAsset catalog = Resources.Load<TextAsset>("CatalogVersion");
            _catalog = catalog != null ? catalog.text.Trim() : "";
        }

        public string PathOf(string name)
        {
            if (name == HostedShelf.Back) return Path.Combine(_folder, BackFile);
            if (name == HostedShelf.Back + " (unfinished)") return Path.Combine(_folder, "_hosted_back_unfinished.ndjson");
            return Saves.PathForHostedName(_folder, name);
        }

        public string Hash(string name)
        {
            string path = PathOf(name);
            try { return File.Exists(path) ? Crypto.Hex(Crypto.Sha256(File.ReadAllBytes(path))) : null; }
            catch (Exception) { return ""; }       // something is there, and it is not known what: nothing goes over it
        }

        public string WriteSnapshot(string name, byte[] data, string sha256, bool isBack, bool begun)
        {
            if (data == null || data.Length == 0 || data.Length > Most) return "not_whole";
            if (sha256 != null && Crypto.Hex(Crypto.Sha256(data)) != sha256) return "not_whole";
            string text;
            try { text = Utf8.GetString(data); }
            catch (Exception) { return "not_whole"; }

            var body = new List<string>();
            foreach (string raw in text.Split('\n'))
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0) continue;
                Dictionary<string, object> obj = MiniJson.ParseObject(trimmed);
                if (obj == null) return "not_whole";
                if (body.Count == 0 && obj.Text("op") == "snapshot") continue;
                body.Add(trimmed);
            }
            if (body.Count == 0) return "not_whole";

            string path = isBack ? PathOf(name) : Saves.FreePathForHosted(_folder, name);
            if (!isBack && File.Exists(PathOf(name)) && !name.EndsWith(" (unfinished)", StringComparison.Ordinal)) path = PathOf(name);
            var sb = new StringBuilder();
            sb.Append(Saves.SaveHeader(name, DateTime.UtcNow, body.Count)).Append('\n');
            foreach (string line in body) sb.Append(line).Append('\n');
            byte[] encoded = Utf8.GetBytes(sb.ToString());
            try
            {
                if (isBack) Saves.WriteBytesAtomic(_folder, path, encoded, Step, keepBefore: true);
                else Saves.WriteOver(_folder, path, encoded, Step);      // a save by name, whose versions are kept
                byte[] check = File.ReadAllBytes(path);
                if (check.Length != encoded.Length || !Crypto.Same(Crypto.Sha256(check), Crypto.Sha256(encoded)))
                    return "not_whole";
                return null;
            }
            catch (Exception e)
            {
                SessionLog.Write("hosted_save", "what", "write_failed", "error", e.GetType().Name);
                return Saves.IsDiskFull(e) ? "no_space" : "cannot_write";
            }
        }

        public byte[] PackSnapshot(string name, long g, out string sha256)
        {
            sha256 = null;
            string path = PathOf(name);
            if (!File.Exists(path) && !File.Exists(path + ".bak")) return null;
            if (!Saves.TryReadSave(path, out List<Statement> statements, out _, out _, out _)) return null;

            var placeLines = new List<string>();
            var stateLines = new List<string>();
            long tick = 0;
            foreach (Statement s in statements)
            {
                var obj = new Dictionary<string, object>(s.Fields) { ["op"] = s.Op };
                if (s.AutoId != null && !obj.ContainsKey("_id")) obj["_id"] = s.AutoId;
                string line = MiniJson.Serialize(obj);
                if (s.Op == "state")
                {
                    if (s.Str("k") == "game" && s.Fields.Number("tick") is double t) tick = (long)t;
                    stateLines.Add(line);
                }
                else placeLines.Add(line);
            }
            string HeaderLine(int count) => MiniJson.Serialize(new Dictionary<string, object>
            {
                ["op"] = "snapshot", ["v"] = 1.0, ["g"] = (double)g, ["rev"] = 0.0, ["tick"] = (double)tick,
                ["catalog"] = _catalog, ["language"] = (double)Statement.Language, ["lines"] = (double)count
            });
            int limit = Most - Utf8.GetByteCount(HeaderLine(placeLines.Count + stateLines.Count)) - 2;
            Saves.FitLines(placeLines, stateLines, limit);
            var sb = new StringBuilder();
            sb.Append(HeaderLine(placeLines.Count + stateLines.Count)).Append('\n');
            foreach (string line in placeLines) sb.Append(line).Append('\n');
            foreach (string line in stateLines) sb.Append(line).Append('\n');
            byte[] bytes = Utf8.GetBytes(sb.ToString());
            sha256 = Crypto.Hex(Crypto.Sha256(bytes));
            return bytes;
        }

        public bool KeepPoint(ReturnPoint point)
        {
            if (point == null) return false;
            try
            {
                string path = Path.Combine(_folder, ReturnFile);
                byte[] bytes = Utf8.GetBytes(MiniJson.Serialize(new Dictionary<string, object>
                {
                    ["instance"] = point.Instance, ["participant"] = point.Participant,
                    ["g"] = (double)point.G, ["rev"] = (double)point.Rev,
                    ["file"] = point.File, ["name"] = point.DisplayName, ["sha256"] = point.Sha256,
                    ["saved"] = point.SavedUtc.ToString("o", CultureInfo.InvariantCulture)
                }));
                Saves.WriteBytesAtomic(_folder, path, bytes, Step, keepBefore: true);
                return true;
            }
            catch (Exception e)
            {
                SessionLog.Write("hosted_save", "what", "point_failed", "error", e.GetType().Name);
                return false;
            }
        }

        public ReturnPoint ReadPoint()
        {
            try
            {
                string path = Path.Combine(_folder, ReturnFile);
                if (!File.Exists(path)) return null;
                Dictionary<string, object> obj = MiniJson.ParseObject(File.ReadAllText(path, Utf8));
                if (obj == null) return null;
                string file = obj.Text("file");
                if (string.IsNullOrEmpty(file)) return null;
                DateTime.TryParse(obj.Text("saved"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime saved);
                return new ReturnPoint
                {
                    Instance = obj.Text("instance"), Participant = obj.Text("participant"),
                    G = (long)(obj.Number("g") ?? 0), Rev = (long)(obj.Number("rev") ?? 0),
                    File = file, DisplayName = obj.Text("name") ?? file, Sha256 = obj.Text("sha256"), SavedUtc = saved
                };
            }
            catch (Exception) { return null; }
        }

        public IReadOnlyList<(string Path, string Name)> ListNamed() => Saves.ListSaved(_folder);
    }
}
