using System;
using System.Collections.Generic;
using System.Linq;

namespace ImagineVR
{
    /// <summary>One event of a game's trace, before it is known whether it will be written.</summary>
    public sealed class TraceLine
    {
        public string Event, Category, Severity, Utc, Request;
        /// <summary>`monotonic_ms`.</summary>
        public double At;
        public long Epoch, G;
        public long? Rev, Action;
        public Dictionary<string, object> Details;
        /// <summary>As it would be written, but for its number; null when that is still to be made.</summary>
        public string Json;
        public int Size => Json?.Length ?? 0;

        public string Text(string name) => Details.TryGetValue(name, out object value) ? value as string : null;
        public double? Number(string name) => Details.TryGetValue(name, out object value) ? Number(value) : null;
        public static double? Number(object value) => value switch { double d => d, long l => l, int i => i, _ => (double?)null };

        /// <summary>The same with one more detail.</summary>
        public TraceLine And(string name, object value)
        {
            var line = (TraceLine)MemberwiseClone();
            (line.Details, line.Json) = (new Dictionary<string, object>(Details) { [name] = value }, null);
            return line;
        }

        /// <summary>Another line of the same moment in the game, which is about how it goes and about no action and no request.</summary>
        public TraceLine Of(string what, Dictionary<string, object> details)
        {
            var line = (TraceLine)MemberwiseClone();
            (line.Event, line.Category, line.Severity, line.Action, line.Request, line.Details, line.Json) = (what, "health", "info", null, null, details, null);
            return line;
        }
    }

    /// <summary>
    /// What of a trace is worth writing (#323): docs/hosted-play.md, "What is written". A writer tells it every line of one game and writes what it gives back. The service has
    /// the same in keep.py, and shared/hosted-trace.json ("keeping") holds both to it.
    ///
    /// It has no clock and no file: what time it is, is what the lines say, or what whoever calls it says.
    /// </summary>
    public sealed class TraceKeeper
    {
        // what took long, in ms (review.py marks the same in a timeline)
        const double SlowAction = 250, SlowFirstToken = 5000, SlowShown = 10000, SlowUsable = 30000, SlowSave = 2000, SlowTurnSeconds = 30;
        const double SlowLate = 100, SlowWaited = 250, SlowFrames = 8;          // of the second that a sample tells of

        const double Before = 60000, After = 15000;         // what is kept from before trouble, and for how long after it all is written
        const double Same = 10000;                          // within it the same trouble again is only counted
        const double HealthEvery = 60000, Unanswered = 5000, Unended = 10000, ClockEvery = 60000, ClockStale = 10000, ClockMoved = 20;
        public const int MostHeld = 600, MostHeldBytes = 500000;
        /// <summary>Held lines that a game's trouble brings out in full; after that it is sparing.</summary>
        const int Budget = 600;
        const int OneBefore = 150, OneTrouble = 200;        // of them, what one trouble takes from before it, and in all
        const double SpareBefore = 5000, SpareEvery = 60000;
        const int SpareLines = 20, MostOpen = 256;

        static readonly HashSet<string> Holds = new HashSet<string> { "sample", "input", "acted", "confirmed", "committed", "applied", "dispatched", "first_token" };
        static readonly HashSet<string> Many = new HashSet<string> { "craft", "voice", "picture" };       // of which one turn asks for several, each another
        static readonly HashSet<string> Timed = new HashSet<string> { "asked", "first_placed", "first_shown", "usable" };
        static readonly string[] Sums = { "frames", "slow_frames", "poses", "motions", "commits", "acts" }, Spreads = { "waiting", "waited_ms", "late_ms" };

        sealed class Fold { public (string, string, string) Of; public double Since; public int Times; public TraceLine Last; }
        sealed class Open { public TraceLine Line; public bool Written, Missed; }
        sealed class Wish { public string Of; public double? Asked; public bool Token; public readonly Dictionary<double, double> Calls = new Dictionary<double, double>(); public readonly HashSet<string> Who = new HashSet<string>(); }

        List<TraceLine> _out = new List<TraceLine>();
        readonly LinkedList<TraceLine> _held = new LinkedList<TraceLine>();
        double? _until;                         // until then nothing is held
        int _left = Budget;
        int _one;                               // what the trouble that is being told may still take
        double? _spared;                        // sparing, and when something was last brought out
        readonly Queue<TraceLine> _stash = new Queue<TraceLine>();          // of trouble since, to be told at the end
        readonly Dictionary<(string, string, string), double> _ownAt = new Dictionary<(string, string, string), double>();      // sparing: when the line of such a trouble was last written
        List<TraceLine> _samples = new List<TraceLine>();
        Dictionary<string, int> _did = new Dictionary<string, int>();
        TraceLine _lastDid;
        List<double> _answered = new List<double>();
        readonly List<Fold> _folds = new List<Fold>();
        readonly List<Open> _inputs = new List<Open>(), _saves = new List<Open>();          // the oldest first
        readonly List<Wish> _wishes = new List<Wish>();
        TraceLine _clock, _clockHeld;           // the last one written, and one since
        bool _begun;                            // an input has been written

        /// <summary>What is held just now, in lines and in bytes.</summary>
        public int Held => _held.Count;
        public int HeldBytes { get; private set; }

        static bool Refused(TraceLine line) => line.Text("code") != null && (line.Event is "acted" or "confirmed" && line.Text("code") != "done" || line.Event == "effect");

        /// <summary>Whether the line by itself tells of trouble. What took long between two lines is for whoever holds both.</summary>
        static bool Bad(TraceLine line) => Refused(line) || line.Event switch
        {
            "dropped" => true,
            "turn_over" => line.Text("outcome") == "failed" || line.Number("seconds") > SlowTurnSeconds,
            "transcribed" => line.Text("outcome") == "not_heard",
            "saved" => line.Text("what") == "failed",
            "link" => line.Text("what") == "closed" && line.Text("code") == null,
            "room" => line.Text("state") == "suspended" && line.Text("why") != "not_ready",          // a lifted headset is play
            "sample" => line.Number("late_ms") >= SlowLate || line.Number("waited_ms") >= SlowWaited || line.Number("slow_frames") >= SlowFrames,
            _ => false
        };

        // ------------------------------------------------------------------ what comes

        public List<TraceLine> Takes(TraceLine line)
        {
            double ms = line.At;
            Due(ms);
            if (line.Event == "clock") Clocked(line);
            else if (line.Event == "sample")
            {
                _samples.Add(line);
                Hold(line, Bad(line), ms);
            }
            else if (Refused(line)) Refuses(line, ms);
            else switch (line.Event)
            {
                case "input": Input(line, ms); break;
                case "confirmed": Confirmed(line, ms); break;
                case "acted": Count(line); Hold(line, false, ms); break;
                case "saved": Saved(line, ms); break;
                case "dispatched": Dispatched(line, ms); break;
                case "first_token": FirstToken(line, ms); break;
                default: Other(line, ms); break;
            }
            return Given();
        }

        /// <summary>A mark, or trouble that another has seen.</summary>
        public List<TraceLine> Keep(double ms)
        {
            Due(ms);
            Trouble(ms);
            return Given();
        }

        public List<TraceLine> Tick(double ms)
        {
            Due(ms);
            return Given();
        }

        /// <summary>There is no more to come: what is counted and not told is told.</summary>
        public List<TraceLine> Close(double ms)
        {
            Due(ms);
            foreach (Fold fold in _folds.ToArray()) Unfold(fold);
            foreach (Open one in _inputs.Concat(_saves).ToArray())
            {
                if (one.Written) continue;
                Write(one.Line);
                one.Written = true;
            }
            while (_stash.Count > 0) Write(_stash.Dequeue());
            Health();
            return Given();
        }

        List<TraceLine> Given()
        {
            List<TraceLine> given = _out;
            _out = new List<TraceLine>();
            return given;
        }

        // ------------------------------------------------------------------ writing and holding

        void Write(TraceLine line)
        {
            _out.Add(line);
            if (line.Event == "input")
            {
                Open one = _inputs.Find(each => each.Line.Action == line.Action);
                if (one != null) one.Written = true;
            }
            else if (line.Event == "saved")
                foreach (Open one in _saves) if (one.Line == line) one.Written = true;
        }

        /// <summary>What is held from then on, which is held no longer. What is older goes too.</summary>
        List<TraceLine> TakesOut(double since)
        {
            List<TraceLine> found = _held.Where(line => line.At >= since).ToList();
            _held.Clear();
            HeldBytes = 0;
            return found;
        }

        void NowSparing(double ms, TraceLine like)
        {
            (_spared, _until) = (ms, null);
            TraceLine line = like.Of("sparing", new Dictionary<string, object> { ["lines"] = (long)Budget });
            line.At = ms;
            Write(line);
        }

        void Trouble(double ms)
        {
            if (_spared == null)
            {
                int most = _one;                        // it may be the same trouble going on
                if (_until == null || ms > _until) (_one, most) = (OneTrouble, OneBefore);
                List<TraceLine> found = Newest(TakesOut(ms - Before), Math.Min(most, _one));
                if (found.Count <= _left) _until = Math.Max(_until ?? 0.0, ms + After);
                else
                {
                    NowSparing(ms, found[found.Count - 1]);
                    found = Newest(found, _left);
                }
                _left -= found.Count;
                _one -= found.Count;
                foreach (TraceLine line in found) Write(line);
                return;
            }
            TraceLine[] before = _held.ToArray();
            List<TraceLine> last = Newest(TakesOut(ms - SpareBefore), SpareLines);
            foreach (TraceLine line in before) if (line.At < ms - SpareBefore) PutsBy(line);         // the rest stays where it was
            if (ms - _spared >= SpareEvery)
            {
                _spared = ms;
                _stash.Clear();
                foreach (TraceLine line in last) Write(line);
            }
            else foreach (TraceLine line in last) Stash(line);
        }

        static List<TraceLine> Newest(List<TraceLine> of, int most) => of.Count <= most ? of : of.GetRange(of.Count - most, most);

        void Stash(TraceLine line)
        {
            _stash.Enqueue(line);
            if (_stash.Count > SpareLines) _stash.Dequeue();
        }

        /// <summary>The line of a trouble, of a kind that is else held. Sparing, or when this trouble has had its share, one of a kind in ten seconds.</summary>
        void Own(TraceLine line, double ms)
        {
            if (_spared != null || _one == 0)
            {
                (string, string, string) kind = (line.Event, line.Text("do"), line.Text("code"));
                if (_ownAt.TryGetValue(kind, out double at) && ms - at < Same)
                {
                    Stash(line);
                    return;
                }
                _ownAt[kind] = ms;
            }
            Write(line);
        }

        void Hold(TraceLine line, bool trouble, double ms)
        {
            if (trouble)
            {
                Trouble(ms);
                Own(line, ms);
                return;
            }
            if (_until != null && ms <= _until)
            {
                if (_left == 0) NowSparing(ms, line);
                else if (_one > 0)
                {
                    _left--;
                    _one--;
                    Write(line);
                    return;
                }
            }
            PutsBy(line);
            while (_held.Count > 0 && (_held.First.Value.At < ms - Before || _held.Count > MostHeld || HeldBytes > MostHeldBytes))
            {
                HeldBytes -= _held.First.Value.Size;
                _held.RemoveFirst();
            }
        }

        void PutsBy(TraceLine line)
        {
            _held.AddLast(line);
            HeldBytes += line.Size;
        }

        /// <summary>One that is written whatever happens.</summary>
        void Now(TraceLine line, bool trouble, double ms)
        {
            if (trouble) Trouble(ms);
            Write(line);
        }

        // ------------------------------------------------------------------ by event

        void Other(TraceLine line, double ms)
        {
            if (Holds.Contains(line.Event))
            {
                Hold(line, Bad(line), ms);
                return;
            }
            bool slow = false;
            if (line.Request != null && line.Event is "asked" or "first_shown" or "usable")
            {
                Wish wish = WishOf(line.Request);
                if (line.Event == "asked") wish.Asked ??= ms;
                else slow = ms - wish.Asked > (line.Event == "first_shown" ? SlowShown : SlowUsable);
            }
            if (Timed.Contains(line.Event) && _clockHeld != null && ms - _clock.At > ClockStale) TellsClock(_clockHeld);
            Now(line, slow || Bad(line), ms);
        }

        void Clocked(TraceLine line)
        {
            bool Moved(string name) => _clock.Number(name) is double was && line.Number(name) is double now && Math.Abs(now - was) >= ClockMoved;
            if (_clock == null || line.At - _clock.At >= ClockEvery || Moved("low_ms") || Moved("high_ms")) TellsClock(line);
            else _clockHeld = line;
        }

        void TellsClock(TraceLine line)
        {
            (_clock, _clockHeld) = (line, null);
            Write(line);
        }

        void Count(TraceLine line)
        {
            if (!(line.Text("do") is string what)) return;
            _did.TryGetValue(what, out int times);
            _did[what] = times + 1;
            _lastDid = line;
        }

        void Input(TraceLine line, double ms)
        {
            Count(line);
            bool first = !_begun;
            _begun = true;
            if (line.Action.HasValue)
            {
                _inputs.RemoveAll(each => each.Line.Action == line.Action);
                _inputs.Add(new Open { Line = line });
                if (_inputs.Count > MostOpen) _inputs.RemoveAt(0);
            }
            if (first || line.Text("do") is "undo" or "redo" or "reset") Write(line);
            else Hold(line, false, ms);
        }

        /// <summary>The input that this answers, which waits no longer.</summary>
        Open Answers(TraceLine line, double ms)
        {
            int i = line.Action.HasValue ? _inputs.FindIndex(each => each.Line.Action == line.Action) : -1;
            if (i < 0) return null;
            Open one = _inputs[i];
            _inputs.RemoveAt(i);
            _answered.Add(Math.Round(ms - one.Line.At, 1));
            return one;
        }

        void Confirmed(TraceLine line, double ms)
        {
            Open one = Answers(line, ms);
            if (one != null && ms - one.Line.At > SlowAction)
            {
                Trouble(ms);
                Own(line, ms);
            }
            else if (one != null && one.Written) Write(line);          // what was written has its answer written too
            else Hold(line, false, ms);
        }

        void Refuses(TraceLine line, double ms)
        {
            if (line.Event == "confirmed") Answers(line, ms);
            else if (line.Event == "acted") Count(line);
            (string, string, string) kind = (line.Event, line.Text("do") ?? line.Text("what"), line.Text("code"));
            Fold fold = _folds.Find(each => each.Of == kind);
            if (fold != null)
            {
                Trouble(ms);
                fold.Times++;
                fold.Last = line;
                return;
            }
            _folds.Add(new Fold { Of = kind, Since = ms });
            Now(line, true, ms);
        }

        void Unfold(Fold fold)
        {
            _folds.Remove(fold);
            if (fold.Times > 0) Write(fold.Times > 1 ? fold.Last.And("times", (long)fold.Times) : fold.Last);
        }

        void Saved(TraceLine line, double ms)
        {
            if (line.Text("what") == "begun")
            {
                _saves.Add(new Open { Line = line });
                if (_saves.Count > MostOpen) _saves.RemoveAt(0);
                Hold(line, false, ms);
                return;
            }
            double? took = null;
            if (_saves.Count > 0)
            {
                took = Math.Round(ms - _saves[0].Line.At, 1);
                line = line.And("ms", took.Value);
            }
            Open began = _saves.Count > 0 ? _saves[0] : null;
            if (began != null) _saves.RemoveAt(0);
            Now(line, Bad(line) || took > SlowSave, ms);
        }

        Wish WishOf(string request)
        {
            Wish wish = _wishes.Find(each => each.Of == request);
            if (wish != null) return wish;
            _wishes.Add(wish = new Wish { Of = request });
            if (_wishes.Count > MostOpen) _wishes.RemoveAt(0);
            return wish;
        }

        void Dispatched(TraceLine line, double ms)
        {
            if (line.Request == null)
            {
                Write(line);
                return;
            }
            Wish wish = WishOf(line.Request);
            string who = line.Text("who") ?? "";
            if (line.Number("call") is double call && !wish.Calls.ContainsKey(call)) wish.Calls[call] = ms;
            if (!wish.Who.Add(who) && Many.Contains(who)) Hold(line, false, ms);
            else Write(line);
        }

        void FirstToken(TraceLine line, double ms)
        {
            Wish wish = line.Request != null ? WishOf(line.Request) : new Wish();
            bool slow = line.Number("call") is double call && wish.Calls.TryGetValue(call, out double began) && ms - began > SlowFirstToken;
            if (wish.Token) Hold(line, slow, ms);
            else
            {
                wish.Token = true;
                Now(line, slow, ms);
            }
        }

        // ------------------------------------------------------------------ what time does: folds, answers that don't come, saves that don't end, the minute, in that order

        void Due(double ms)
        {
            foreach (Fold fold in _folds.ToArray()) if (ms - fold.Since >= Same) Unfold(fold);
            foreach (Open one in _inputs.ToArray())
            {
                if (one.Missed || ms - one.Line.At < Unanswered) continue;
                one.Missed = true;
                Trouble(ms);
                if (one.Written) continue;
                Own(one.Line, ms);
                one.Written = true;
            }
            foreach (Open one in _saves.ToArray())
            {
                if (one.Written || ms - one.Line.At < Unended) continue;
                Trouble(ms);
                if (!one.Written) Write(one.Line);
            }
            if (_samples.Count > 0 && ms - _samples[0].At >= HealthEvery) Health();
        }

        /// <summary>One line of so many samples, of what was done and of how fast it was answered.</summary>
        void Health()
        {
            List<TraceLine> samples = _samples;
            Dictionary<string, int> did = _did;
            List<double> answered = _answered;
            (_samples, _did, _answered) = (new List<TraceLine>(), new Dictionary<string, int>(), new List<double>());
            TraceLine last = samples.Count > 0 ? samples[samples.Count - 1] : did.Count > 0 ? _lastDid : null;
            if (last == null) return;
            var said = new Dictionary<string, object> { ["seconds"] = (long)samples.Count };
            List<double> Found(string name) => samples.Select(each => each.Number(name)).Where(each => each.HasValue).Select(each => each.Value).ToList();
            foreach (string name in Sums) if (Found(name) is { Count: > 0 } found) said[name] = found.Sum();
            foreach (string name in Spreads) if (Found(name) is { Count: > 0 } found) Middle(found, name, said);
            if (did.Count > 0) said["did"] = did.ToDictionary(each => each.Key, each => (object)(long)each.Value);
            if (answered.Count > 0) Middle(answered, "answered_ms", said);
            Write(last.Of("health", said));
        }

        /// <summary>The middle one, the earlier of two, and the worst.</summary>
        static void Middle(List<double> found, string name, Dictionary<string, object> said)
        {
            found.Sort();
            said[name] = found[(found.Count - 1) / 2];
            said[name + "_worst"] = found[found.Count - 1];
        }
    }
}
