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
    /// Which of the lines are worth a place in the file says its keeper (TraceKeeper); what a crash would leave of the others is in HeldFiles.
    /// </summary>
    public sealed class HeadsetTrace : IDisposable
    {
        const int MostGames = 20, Waits = 1024, SamplesWait = 512;
        const long MostOfAll = 250000000, MostOfOne = 50000000;

        static readonly Regex Code = new Regex(@"\A[a-z0-9_]{1,24}\z", RegexOptions.CultureInvariant), Id = new Regex(@"\A[0-9a-f]{16}\z", RegexOptions.CultureInvariant);
        static readonly Regex File = new Regex(@"\A(?:trace|held)-([0-9a-f]{16})-(?:headset|host)-[0-9a-f]{16}(?:-[ab])?\.ndjson\z", RegexOptions.CultureInvariant);

        /// <summary>The headset's events, with their category and what each may say.</summary>
        public static readonly IReadOnlyDictionary<string, (string Category, string[] Details)> Events = new Dictionary<string, (string, string[])>
        {
            ["link"] = ("session", new[] { "what", "code" }), ["clock"] = ("session", new[] { "low_ms", "high_ms", "to" }),
            ["input"] = ("action", new[] { "do", "code" }), ["confirmed"] = ("action", new[] { "do", "code", "times" }), ["applied"] = ("action", new[] { "changes", "bytes" }),
            ["asked"] = ("turn", new string[0]), ["first_shown"] = ("turn", new string[0]), ["usable"] = ("turn", new string[0]), ["saved"] = ("save", new[] { "what", "ms" }),
            ["sample"] = ("health", new[] { "frames", "slow_frames", "poses", "motions", "commits", "acts", "waiting", "waited_ms", "late_ms" }), ["dropped"] = ("health", new[] { "count", "why" }),
            ["health"] = ("health", new[] { "seconds", "frames", "slow_frames", "poses", "motions", "commits", "acts", "waiting", "waiting_worst", "waited_ms", "waited_ms_worst", "late_ms", "late_ms_worst", "did", "answered_ms", "answered_ms_worst" }), ["sparing"] = ("health", new[] { "lines" })
        };

        /// <summary>The Mac world's (`host`) events, with their category and allowed detail fields (docs/hosted-play.md, "Traces").</summary>
        public static readonly IReadOnlyDictionary<string, (string Category, string[] Details)> HostEvents = new Dictionary<string, (string, string[])>
        {
            ["clock"] = ("session", new[] { "low_ms", "high_ms", "to" }),
            ["acted"] = ("action", new[] { "do", "code", "times" }),
            ["committed"] = ("action", new[] { "changes", "bytes" }),
            ["first_placed"] = ("turn", new string[0]),
            ["sample"] = ("health", new[] { "frames", "slow_frames", "poses", "motions", "commits", "acts", "waiting", "waited_ms", "late_ms" }),
            ["dropped"] = ("health", new[] { "count", "why" }),
            ["health"] = ("health", new[] { "seconds", "frames", "slow_frames", "poses", "motions", "commits", "acts", "waiting", "waiting_worst", "waited_ms", "waited_ms_worst", "late_ms", "late_ms_worst", "did", "answered_ms", "answered_ms_worst" }),
            ["sparing"] = ("health", new[] { "lines" })
        };
        static readonly string[] Codes = { "what", "code", "do", "why" };       // `to` is an id, and the others are numbers

        /// <summary>One line for the disk; or, with `Held` and nothing else, that those files are to be brought up to date, or `Over`, taken away.</summary>
        sealed class Line { public string Trace, Event, Text, Why; public long Count; public HeldFiles Held; public bool Over; }

        readonly string _folder, _build, _role;
        readonly IReadOnlyDictionary<string, (string Category, string[] Details)> _events;
        readonly Func<double> _clock;
        readonly object _gate = new object();
        readonly Queue<Line> _queue = new Queue<Line>();
        readonly Dictionary<string, long> _numbers = new Dictionary<string, long>();
        readonly Dictionary<string, long> _lost = new Dictionary<string, long>();
        Thread _thread;
        string _trace;
        TraceKeeper _keeper;        // of this game, and what a kill would leave of it
        HeldFiles _held;
        bool _over, _flushes;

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
        public void Game(string trace)
        {
            lock (_gate)
            {
                trace = trace != null && Id.IsMatch(trace) ? trace : null;
                if (trace == _trace || _over) return;
                Ends();
                if ((_trace = trace) != null) (_keeper, _held) = (new TraceKeeper(), new HeldFiles(_folder, _trace, _role, Process));
            }
        }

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
                if (requestId != null && !Id.IsMatch(requestId))
                {
                    requestId = null;
                    Loses("bad_value", 1);
                }
                var line = new TraceLine
                {
                    Event = what, Category = known.Category, At = Ms, Utc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                    Epoch = epoch, G = g, Rev = g > 0 ? rev : null, Action = action, Request = requestId, Details = said,
                    Severity = what == "dropped" || (said.Text("code") ?? "done") != "done" || said.Text("why") != null ? "warning" : "info"
                };
                line.Json = Json(line);
                Sends(_keeper.Takes(line));
                _held.Told(line.At, line.Json);
            }
        }

        double Ms => Math.Round(_clock() * 1000.0, 1);

        /// <summary>Trouble that is not a line of this process, as the service says with `keep`: what is held is written.</summary>
        public void Keep() { lock (_gate) if (_trace != null && !_over) Sends(_keeper.Keep(Ms)); }

        /// <summary>About once a second, also when nothing happens: what is due by now is written, and what a crash would leave is brought up to date.</summary>
        public void Tick()
        {
            lock (_gate)
            {
                if (_trace == null || _over) return;
                Sends(_keeper.Tick(Ms));
                Flushes();
            }
        }

        /// <summary>The app is put away and may never be woken: that is no crash.</summary>
        public void Away()
        {
            lock (_gate)
            {
                if (_trace == null || _over) return;
                _held.Away();
                Flushes();
            }
        }

        /// <summary>The game is closed: all it had is written, and then what a crash would have left is not wanted.</summary>
        void Ends()
        {
            if (_trace == null) return;
            Sends(_keeper.Close(Ms));
            if (_thread != null) Queues(new Line { Held = _held, Over = true });
            (_trace, _keeper, _held) = (null, null, null);
        }

        void Flushes()
        {
            if (_flushes) return;           // one that waits will do for this as well
            _flushes = true;
            Queues(new Line { Held = _held });
        }

        /// <summary>What the keeper gave back goes to the disk, each with its number.</summary>
        void Sends(List<TraceLine> lines)
        {
            foreach (TraceLine line in lines)
            {
                if (line.Event == "health") _held.Summed();
                _numbers.TryGetValue(_trace, out long n);
                _numbers[_trace] = ++n;
                string json = line.Json ?? Json(line);
                var made = new Line { Trace = _trace, Event = line.Event, Text = json.Substring(0, json.Length - 1) + ",\"sequence\":" + n + ",\"event_id\":\"" + _trace + "-" + Process + "-" + n + "\"}\n" };
                if (line.Event == "dropped") (made.Why, made.Count) = (line.Text("why"), (long)(line.Number("count") ?? 0.0));
                if (_queue.Count >= (line.Event == "sample" ? SamplesWait : Waits)) NotWritten(made, "busy");
                else Queues(made);
            }
        }

        void Queues(Line line)
        {
            _queue.Enqueue(line);
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "trace" };
                _thread.Start();
            }
            Monitor.PulseAll(_gate);
        }

        /// <summary>All of it but its number, which it gets when it is written.</summary>
        string Json(TraceLine of)
        {
            var line = new Dictionary<string, object>
            {
                ["schema_version"] = 2, ["build_id"] = _build, ["session_id"] = _trace, ["device_role"] = _role, ["process_id"] = Process, ["timestamp_utc"] = of.Utc, ["monotonic_ms"] = of.At
            };
            if (of.Epoch > 0) line["epoch"] = of.Epoch;
            if (of.G > 0) line["world_generation"] = of.G;
            if (of.Rev.HasValue) line["revision"] = of.Rev.Value;
            if (of.Action.HasValue) line["action"] = of.Action.Value;
            if (of.Request != null) line["request_id"] = of.Request;
            line["category"] = of.Category;
            line["event"] = of.Event;
            line["severity"] = of.Severity;
            line["details"] = of.Details;
            return MiniJson.Serialize(line);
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
                Ends();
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
                    if (line.Held != null && !line.Over) _flushes = false;
                }
                if (line.Held != null)
                {
                    if (line.Over) line.Held.Remove();
                    else line.Held.Flush();
                    continue;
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
            var games = new DirectoryInfo(_folder).GetFiles("*.ndjson").Where(each => File.IsMatch(each.Name)).GroupBy(each => File.Match(each.Name).Groups[1].Value)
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
