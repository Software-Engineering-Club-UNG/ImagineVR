using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ImagineVR
{
    /// <summary>
    /// The headset's part of a game's trace, one event a line, beside the session log: docs/hosted-play.md, "Traces". Only what is named here is
    /// written: no words, no places, nothing that lets anybody in. What is not is counted. Writing never waits for the disk and never fails.
    /// </summary>
    public sealed class HeadsetTrace : IDisposable
    {
        const int MostGames = 20, Waits = 1024, SamplesWait = 512;
        const long MostOfAll = 250000000, MostOfOne = 50000000;

        static readonly Regex Code = new Regex(@"\A[a-z0-9_]{1,24}\z", RegexOptions.CultureInvariant), Id = new Regex(@"\A[0-9a-f]{16}\z", RegexOptions.CultureInvariant);
        static readonly Regex File = new Regex(@"\Atrace-([0-9a-f]{16})-(?:headset|host)-[0-9a-f]{16}\.ndjson\z", RegexOptions.CultureInvariant);

        /// <summary>The headset's events, with their category and what each may say.</summary>
        public static readonly IReadOnlyDictionary<string, (string Category, string[] Details)> Events = new Dictionary<string, (string, string[])>
        {
            ["link"] = ("session", new[] { "what", "code" }), ["clock"] = ("session", new[] { "low_ms", "high_ms", "to" }),
            ["input"] = ("action", new[] { "do", "code" }), ["confirmed"] = ("action", new[] { "do", "code" }), ["applied"] = ("action", new[] { "changes", "bytes" }),
            ["asked"] = ("turn", new string[0]), ["first_shown"] = ("turn", new string[0]), ["usable"] = ("turn", new string[0]), ["saved"] = ("save", new[] { "what" }),
            ["sample"] = ("health", new[] { "frames", "slow_frames", "poses", "motions", "commits", "acts", "waiting", "waited_ms", "late_ms" }), ["dropped"] = ("health", new[] { "count", "why" })
        };

        /// <summary>The Mac world's (`host`) events, with their category and allowed detail fields (docs/hosted-play.md, "Traces").</summary>
        public static readonly IReadOnlyDictionary<string, (string Category, string[] Details)> HostEvents = new Dictionary<string, (string, string[])>
        {
            ["clock"] = ("session", new[] { "low_ms", "high_ms", "to" }),
            ["acted"] = ("action", new[] { "do", "code" }),
            ["committed"] = ("action", new[] { "changes", "bytes" }),
            ["first_placed"] = ("turn", new string[0]),
            ["sample"] = ("health", new[] { "frames", "slow_frames", "poses", "motions", "commits", "acts", "waiting", "waited_ms", "late_ms" }),
            ["dropped"] = ("health", new[] { "count", "why" })
        };
        static readonly string[] Codes = { "what", "code", "do", "why" };       // `to` is an id, and the others are numbers

        sealed class Line { public string Trace, Event, Text, Why; public long Count; }

        readonly string _folder, _build, _role;
        readonly IReadOnlyDictionary<string, (string Category, string[] Details)> _events;
        readonly Func<double> _clock;
        readonly object _gate = new object();
        readonly Queue<Line> _queue = new Queue<Line>();
        readonly Dictionary<string, long> _numbers = new Dictionary<string, long>();
        readonly Dictionary<string, long> _lost = new Dictionary<string, long>();
        Thread _thread;
        string _trace;
        bool _over;

        /// <summary>16 hex, new with every start of the app.</summary>
        public readonly string Process = Crypto.Hex(Crypto.Random(8));

        /// <summary>`clock`: the one whose time is said to the Mac.</summary>
        public HeadsetTrace(string folder, string build, Func<double> clock, string role = "headset", IReadOnlyDictionary<string, (string Category, string[] Details)> events = null)
        {
            _folder = folder;
            _build = build;
            _clock = clock;
            _role = role == "host" ? "host" : "headset";
            _events = events ?? (_role == "host" ? HostEvents : Events);
        }

        /// <summary>From now on it is about this game. Before there is one there is nothing to be told.</summary>
        public void Game(string trace) { lock (_gate) _trace = trace != null && Id.IsMatch(trace) ? trace : null; }

        /// <summary>`details` are name, value, name, value.</summary>
        public void Write(string what, long epoch, long g, long? rev, long? action, params object[] details) =>
            WriteOf(null, what, epoch, g, rev, action, details);

        /// <summary>The same for what belongs to a request. It has a name of its own: as another `Write` it was taken for the one above, whose first detail is text as well.</summary>
        public void WriteOf(string requestId, string what, long epoch, long g, long? rev, long? action, params object[] details)
        {
            lock (_gate)
            {
                if (_trace == null || _over) return;
                if (!_events.TryGetValue(what, out var known)) { Loses("unknown_event", 1); return; }
                var said = new Dictionary<string, object>();
                for (int i = 0; i + 1 < details.Length; i += 2)
                {
                    string name = (string)details[i];
                    if (!known.Details.Contains(name)) Loses("unknown_field", 1);
                    else if (!Fits(name, details[i + 1])) Loses("bad_value", 1);
                    else said[name] = details[i + 1];
                }
                _numbers.TryGetValue(_trace, out long n);
                _numbers[_trace] = ++n;
                var line = new Dictionary<string, object>
                {
                    ["schema_version"] = 1, ["build_id"] = _build, ["session_id"] = _trace, ["device_role"] = _role, ["process_id"] = Process, ["sequence"] = n, ["event_id"] = _trace + "-" + Process + "-" + n,
                    ["timestamp_utc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture), ["monotonic_ms"] = Math.Round(_clock() * 1000.0, 1)
                };
                if (epoch > 0) line["epoch"] = epoch;
                if (g > 0) line["world_generation"] = g;
                if (g > 0 && rev.HasValue) line["revision"] = rev.Value;
                if (action.HasValue) line["action"] = action.Value;
                if (requestId != null)
                {
                    if (Id.IsMatch(requestId)) line["request_id"] = requestId;
                    else Loses("bad_value", 1);
                }
                line["category"] = known.Category;
                line["event"] = what;
                line["severity"] = what == "dropped" || said.Text("code") != null || said.Text("why") != null ? "warning" : "info";
                line["details"] = said;
                var made = new Line { Trace = _trace, Event = what, Text = MiniJson.Serialize(line) + "\n" };
                if (what == "dropped") (made.Why, made.Count) = (said.Text("why"), Convert.ToInt64(said.Get("count") ?? 0L));
                if (_queue.Count >= (what == "sample" ? SamplesWait : Waits)) { NotWritten(made, "busy"); return; }
                _queue.Enqueue(made);
                if (_thread == null)
                {
                    _thread = new Thread(Run) { IsBackground = true, Name = "trace" };
                    _thread.Start();
                }
                Monitor.PulseAll(_gate);
            }
        }

        static bool Fits(string name, object value)
        {
            if (value == null) return true;
            if (name == "to") return value is string id && Id.IsMatch(id);
            if (Codes.Contains(name)) return value is string code && Code.IsMatch(code);
            return value is int || value is long || value is double number && !double.IsNaN(number) && !double.IsInfinity(number);
        }

        void Loses(string why, long many)
        {
            _lost.TryGetValue(why, out long before);
            _lost[why] = before + many;
        }

        void NotWritten(Line line, string why)
        {
            Loses(why, 1);
            if (line.Why != null) Loses(line.Why, line.Count);          // what it would have told is still to be told
        }

        /// <summary>Tells what had to be left out since the last time. Asked once a second.</summary>
        public void TellLost(long epoch)
        {
            lock (_gate)
            {
                if (_trace == null || _lost.Count == 0) return;
                KeyValuePair<string, long>[] lost = _lost.ToArray();
                _lost.Clear();
                foreach (KeyValuePair<string, long> each in lost) Write("dropped", epoch, 0, null, null, "count", each.Value, "why", each.Key);
            }
        }

        /// <summary>All that waits is written, if that takes no more than a second.</summary>
        public void Dispose()
        {
            Thread thread;
            lock (_gate)
            {
                _over = true;
                thread = _thread;
                Monitor.PulseAll(_gate);
            }
            thread?.Join(1000);
        }

        // ------------------------------------------------------------------ the thread

        void Run()
        {
            FileStream open = null;
            string whose = null;
            while (true)
            {
                Line line;
                lock (_gate)
                {
                    while (_queue.Count == 0 && !_over) Monitor.Wait(_gate);
                    if (_queue.Count == 0) break;
                    line = _queue.Dequeue();
                }
                try
                {
                    if (open == null || whose != line.Trace)
                    {
                        open?.Dispose();
                        open = null;
                        Directory.CreateDirectory(_folder);
                        MakeRoom(line.Trace);
                        open = new FileStream(Path.Combine(_folder, "trace-" + line.Trace + "-" + _role + "-" + Process + ".ndjson"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        whose = line.Trace;
                    }
                    byte[] bytes = Encoding.UTF8.GetBytes(line.Text);
                    if (open.Length + bytes.Length > MostOfOne) { lock (_gate) NotWritten(line, "full"); continue; }
                    open.Write(bytes, 0, bytes.Length);
                    open.Flush();
                }
                catch (Exception)
                {
                    try { open?.Dispose(); }
                    catch (Exception) { /* the disk is full, and this wants to write what is left */ }
                    open = null;
                    lock (_gate) NotWritten(line, "storage");
                }
            }
            open?.Dispose();
        }

        /// <summary>The oldest games go first. Nothing else in the folder is touched.</summary>
        void MakeRoom(string but)
        {
            var games = new DirectoryInfo(_folder).GetFiles("trace-*.ndjson").Where(each => File.IsMatch(each.Name)).GroupBy(each => File.Match(each.Name).Groups[1].Value)
                .Where(game => game.Key != but).OrderBy(game => game.Max(each => each.LastWriteTimeUtc)).Select(game => game.ToArray()).ToList();
            long size = games.Sum(game => game.Sum(each => each.Length));
            while (games.Count > 0 && (games.Count >= MostGames || size > MostOfAll - MostOfOne))
            {
                foreach (FileInfo each in games[0])
                {
                    size -= each.Length;
                    each.Delete();
                }
                games.RemoveAt(0);
            }
        }
    }
}
