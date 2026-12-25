using System;
using System.Collections.Generic;
using System.Linq;

namespace ImagineVR
{
    /// <summary>
    /// The headset's side of a room, from being let in until the room is over, over as many connections as it takes: docs/hosted-play.md, "Messages",
    /// "Commits" and "Actions". It has no network, no thread and no clock of its own. Whoever has them says what has come (`Hears`) and what time it is
    /// (`Look`), sends what `Next` gives, and hands on what is in `Told`.
    /// </summary>
    public sealed class Seat
    {
        /// <summary>In seconds: between two beats and two poses; how long no beat may stay unanswered; how long the Mac keeps the seat; and how long a commit that is missing is waited for.</summary>
        public const double Beats = 1.0, Poses = 1.0 / 30.0, Silence = 5.0, Kept = 60.0, Missing = 2.0;
        /// <summary>Whoever was late himself reads first what has come meanwhile.</summary>
        const double Late = 0.25, Reading = 0.5;
        /// <summary>The Mac answers a beat within that, or has stopped its world by then: its lease is a second, and the answer has to get here.</summary>
        const double Going = 2.5;
        const int MostUnanswered = 32, MostAhead = 64, MostSnapshot = 4194304, Fetches = 3;
        /// <summary>The Mac ends the connection for more than 100 ordered messages in a second of its own, and those of two of ours may reach it in one.</summary>
        const int Pace = 50;
        /// <summary>No action ever has this number, so asking with it tells which is the next.</summary>
        const long Probe = int.MaxValue;

        /// <summary>One thing that was announced, and is to be fetched with `Pass`.</summary>
        public sealed class Announced
        {
            public string Id, Sha256;
            public long G, Rev, Tick;
            public int Bytes;
            internal int Tried;
        }

        readonly HeadsetTrace _trace;
        readonly Heard _heard = new Heard();
        public readonly HostedWishes Wishes = new HostedWishes();
        public readonly HostedShelf Saves;
        double _now;

        public Seat(HeadsetTrace trace = null, IHostedSaveDisk disk = null)
        {
            _trace = trace;
            Saves = new HostedShelf(disk);
            Saves.Traced += what => Note("saved", null, "what", what);
        }

        // ------------------------------------------------------------------ who and where

        /// <summary>There is a connection, and it has the seat.</summary>
        public bool Connected { get; private set; }
        /// <summary>Of the room, in the Mac's words: `connected` is the lobby, `active` the world that goes.</summary>
        public string State { get; private set; }
        public string Why { get; private set; }
        /// <summary>The wearer has been in the world, so that a way back leads into it.</summary>
        public bool Entered { get; private set; }
        /// <summary>The wearer wants in, and the world is on its way.</summary>
        public bool Entering => Connected && State == "connected" && _wants;
        public string Participant { get; private set; }
        public string Pass { get; private set; }
        public string Device { get; private set; }
        public string Secret { get; private set; }
        /// <summary>What the Mac said when it ended the connection, once.</summary>
        public Dictionary<string, object> Bye { get; private set; }
        /// <summary>No beat has been answered for too long: this connection is as good as none.</summary>
        public bool Silent { get; private set; }
        /// <summary>Why the way into the world is not open just now, until it is: one of the codes that go on.</summary>
        public string No { get; private set; }
        /// <summary>What has to be fetched, which is then for whoever takes it from here.</summary>
        public Announced ToFetch;
        /// <summary>Whether the current hosted world is the free local workshop (#311).</summary>
        public bool Workshop { get; private set; }
        /// <summary>Summary from the last `bye` if the Mac sent save state (`safe`, `last`, `unsaved`).</summary>
        public (long? SafeG, long? SafeRev, long? LastG, long? LastRev, bool Unsaved)? LastEnd { get; private set; }
        /// <summary>Research consent state confirmed by the Mac service (#306).</summary>
        public bool ResearchEnabled { get; private set; }
        public long ResearchVersion { get; private set; }
        public bool? ResearchDeleted { get; private set; }
        /// <summary>Watch and Play-along consent confirmed by the Mac service (#286).</summary>
        public bool WatchEnabled { get; private set; }
        public bool HelpEnabled { get; private set; }
        public bool MischiefEnabled { get; private set; }
        public bool RoverEnabled { get; private set; }
        public long WatchVersion { get; private set; }
        public long WatchGeneration { get; private set; }
        public string LastRequestId { get; private set; }
        readonly HashSet<string> _shownRequests = new HashSet<string>();
        readonly HashSet<string> _usableRequests = new HashSet<string>();

        /// <summary>What was announced for a save snapshot download.</summary>
        public HostedShelf.Announced ToFetchSave;
        /// <summary>Pending bring-world upload.</summary>
        public HostedShelf.Upload ToPostSave;
        /// <summary>What the friend at the Mac sends to be seen (#288), for the main thread: an Effect, the id of one that is over, or null when all of them are.</summary>
        public readonly Queue<(Effect Is, string Over)> Sent = new Queue<(Effect, string)>();
        /// <summary>The rover that the friend at the Mac has set down (#289); or with neither, that there is none any more.</summary>
        public readonly Queue<Rover.Call> Rovers = new Queue<Rover.Call>();
        /// <summary>For the main thread, in this order: HostedSnapshot, HostedCommit, HostedAct, and Gone.</summary>
        public readonly Queue<object> Told = new Queue<object>();
        public static readonly object Gone = new object();
        /// <summary>Whether the wearer's wish to be remembered came true: null as long as it is not known.</summary>
        public bool? Remembered { get; private set; }

        /// <summary>This Mac can do something that an older one can't, by its name in `can` of docs/hosted-play.md.</summary>
        public bool Can(string what) => Connected && _can.Contains(what);
        readonly HashSet<string> _can = new HashSet<string>();

        string _instance;
        double _answered, _heardAt, _looked, _readingUntil;
        double? _until;

        /// <summary>Until when the Mac keeps the seat, or null while nothing is counted. It has the last word; without it, it counts from the last beat that was answered.</summary>
        public double? Until => _until;

        /// <summary>The world on the Mac goes on, as far as can be told from here.</summary>
        public bool Goes => Connected && State == "active" && _now - _heardAt < Going;

        // ------------------------------------------------------------------ being let in, and lost

        /// <summary>A connection has been let in. A WireFault if what it was told makes no sense.</summary>
        public void Admitted(Dictionary<string, object> said, double now)
        {
            long e = Wire.Whole(said, "e", 1);
            string participant = Wire.Word(said, "participant"), instance = Wire.Word(said, "instance"), state = Wire.Word(said, "state"), pass = Wire.Word(said, "pass"), trace = Wire.Word(said, "trace");
            bool same = participant == Participant && instance == _instance;
            if (!same)
            {
                if (Participant != null) Told.Enqueue(Gone);
                _building = null;
                Wishes.Seat(participant, instance);
                Workshop = false;
                LastEnd = null;
                ResearchEnabled = false;
                ResearchVersion = 0;
                ResearchDeleted = null;
                WatchEnabled = HelpEnabled = MischiefEnabled = RoverEnabled = false;
                WatchVersion = WatchGeneration = 0;
                LastRequestId = null;
                _shownRequests.Clear();
                _usableRequests.Clear();
                _g = _rev = _shown = 0;
                _acts.Clear();
                _next = 1;
                _back = long.MaxValue;
                _probing = null;
                Entered = _wants = false;
                _until = null;
                // it knows this headset, and has seen it in the world: what was done there was counted by an app that has been closed since
                _counts = state != "recovering";
            }
            Participant = participant;
            _instance = instance;
            Saves.Seat(participant, instance, _g);
            Device = said.Text("device") ?? Device;
            Secret = said.Text("secret") ?? Secret;
            _can.Clear();
            if (said.Get("can") is List<object> can) foreach (object each in can) if (each is string known) _can.Add(known);
            Entered |= state == "recovering";
            Connected = true;
            Bye = null;
            Silent = false;
            Why = null;
            State = state;
            if (state == "connected") _until = null;
            _now = _answered = _heardAt = _looked = now;
            _readingUntil = 0.0;
            _forgets = _leaves = false;
            Begins(e, pass);
            _trace?.Game(trace);
            Note("link", null, "what", "open", "code", null);
        }

        /// <summary>For one that this Mac knew already, and so is not told again.</summary>
        public void Knows(string device, string secret) { Device = device; Secret = secret; }

        void Begins(long e, string pass)
        {
            _heard.Anew(e);
            Pass = pass;
            Wishes.Pass(pass);
            _waiting.Clear();
            _n = 0;             // and not those of beats and poses: the Mac looks for a greater one than the last, whatever the epoch
            _beatAt = _poseAt = 0.0;
            _tracked = _ready = double.NegativeInfinity;
            Anew();
            // what was still to be said, or may not have been heard
            if (_remembers) Say("{\"k\":\"remember\"}");
            if (_forgets) Say("{\"k\":\"forget\"}");
            if (_leaves) Say("{\"k\":\"leave\"}");
        }

        /// <summary>The connection is gone. `code`: of the `bye`, or null when it just broke.</summary>
        public void Lost(string code, double now)
        {
            if (!Connected) return;
            _now = now;
            Note("link", null, "what", "closed", "code", code);
            Connected = false;
            ResearchEnabled = false;
            Sent.Enqueue((null, null));
            Rovers.Enqueue(null);
            Wishes.Lost();
            Saves.Lost();
            ToFetchSave = null;
            ToPostSave = null;
            if (_until == null) _until = _answered + Kept;
            Anew();
        }

        /// <summary>It is over, and the seat is nobody's.</summary>
        public void Ends()
        {
            if (Participant != null) Told.Enqueue(Gone);
            _building = null;
            _until = null;
            Participant = null;
            Wishes.Seat(null);
            Workshop = false;
            Saves.SetWorkshop(false);
            State = null;
            Connected = false;
        }

        /// <summary>For the trace, with where the game is just now.</summary>
        public void Note(string what, long? action, params object[] details) => _trace?.Write(what, _heard.E, _g, _g > 0 ? _shown : (long?)null, action, details);
        public void NoteRequest(string what, string requestId, params object[] details)
        {
            if (what == "asked") LastRequestId = requestId;
            _trace?.WriteOf(requestId, what, _heard.E, _g, _g > 0 ? _shown : (long?)null, null, details);
        }

        public void NoteFirstShown(string requestId, long g, long rev)
        {
            if (requestId == null || !_shownRequests.Add(requestId)) return;
            _trace?.WriteOf(requestId, "first_shown", _heard.E, g, rev, null);
        }

        public void SetResearch(bool enabled)
        {
            if (!Connected) return;
            Say(enabled ? "{\"k\":\"research\",\"enabled\":true}" : "{\"k\":\"research\",\"enabled\":false}");
        }

        public void DeleteResearch()
        {
            if (!Connected) return;
            ResearchDeleted = null;
            Say("{\"k\":\"research_delete\"}");
        }

        public void SetWatch(bool watch, bool help = false, bool mischief = false, bool rover = false)
        {
            if (!Connected) return;
            bool h = watch && help, m = watch && mischief, r = watch && rover;
            if (!r) Rovers.Enqueue(null);       // out of the hand as well, and at once: they needn't wait for the Mac to say so
            Say(MiniJson.Serialize(new Dictionary<string, object>
            {
                ["k"] = "watch", ["watch"] = watch, ["help"] = h, ["mischief"] = m, ["rover"] = r
            }));
        }

        public void ReturnToHostOnly() => SetWatch(false, false, false);

        /// <summary>Away with everything that the friend at the Mac has sent. Here it is gone at once, whether or not the Mac hears of it.</summary>
        public void Dismiss()
        {
            Sent.Clear();
            Sent.Enqueue((null, null));
            if (Connected) Say("{\"k\":\"dismiss\"}");
        }

        /// <summary>How many seconds ago it began, as far as the Mac's clock is known here.</summary>
        public float Behind(Effect effect, double now)
        {
            double late = (Ms(now) + _clocks.Apart - effect.Start) / 1000.0;
            return late > 0.0 ? (float)late : 0f;       // (nor by a clock that is not known)
        }

        // ------------------------------------------------------------------ what the wearer does

        Wearer _wearer;
        double _seen = double.NegativeInfinity;
        bool _wants, _remembers, _forgets, _leaves;

        /// <summary>How the wearer is now. Without this for as long as a silence may last there is no picture that goes on, and so nobody who is ready.</summary>
        public void Is(in Wearer wearer, double now)
        {
            _wearer = wearer;
            _seen = now;
        }

        bool Ready => _wearer.Ready && _now - _seen < Silence;

        /// <summary>Into the world. It goes as soon as the headset is worn and knows where it is.</summary>
        public void Enter()
        {
            if (State != "connected") return;
            _wants = true;
            No = null;
            _again = 0.0;
        }

        public void Leave()
        {
            if (_leaves || !Connected) return;
            _leaves = true;
            Say("{\"k\":\"leave\"}");
        }

        public void Remember()
        {
            if (_remembers || !Connected) return;
            _remembers = true;
            Remembered = null;
            Say("{\"k\":\"remember\"}");
        }

        public void Forget()
        {
            if (_forgets || !Connected) return;
            _forgets = true;
            Say("{\"k\":\"forget\"}");
        }

        // ------------------------------------------------------------------ what goes

        readonly Queue<(string Body, double Since)> _waiting = new Queue<(string, double)>();
        readonly Queue<double> _gone = new Queue<double>();
        readonly byte[] _posed = new byte[Wire.PoseSize];
        long _n, _beat, _pose;
        double _beatAt, _poseAt, _ready, _tracked;
        bool _saidReady, _saidFocus;
        double _waited;
        long _posesSent;

        /// <summary>`body` is all of it but the epoch and the number, which it gets when it goes: so nothing is ever missing where something was thrown away.</summary>
        void Say(string body) => _waiting.Enqueue((body, _now));

        /// <summary>What is to be sent now, a text or bytes, or null. A beat goes first, then what is ordered, then the newest pose, which is good until this is asked again.</summary>
        public object Next(double now)
        {
            if (!Connected) return null;
            _now = Math.Max(_now, now);
            if (_now >= _beatAt || Ready != _saidReady || _wearer.Focus != _saidFocus)
            {
                _beatAt = _now + Beats;
                _saidReady = Ready;
                _saidFocus = _wearer.Focus;
                _ready = _saidReady ? _now : double.NegativeInfinity;
                return "{\"k\":\"beat\",\"e\":" + _heard.E + ",\"n\":" + ++_beat + ",\"ready\":" + (_saidReady ? "true" : "false") + ",\"focus\":" + (_saidFocus ? "true" : "false") + ",\"t\":" + Ms(_now) + ",\"rev\":" + _shown + "}";
            }
            while (Wishes.Orders.Count > 0) Say(MiniJson.Serialize(Wishes.Orders.Dequeue()));
            while (Saves.Orders.Count > 0) Say(MiniJson.Serialize(Saves.Orders.Dequeue()));
            while (_gone.Count > 0 && _now - _gone.Peek() >= 1.0) _gone.Dequeue();
            if (_waiting.Count > 0 && _gone.Count < Pace)
            {
                (string body, double since) = _waiting.Dequeue();
                _gone.Enqueue(_now);
                _waited = Math.Max(_waited, _now - since);
                return "{\"e\":" + _heard.E + ",\"n\":" + ++_n + "," + body.Substring(1);
            }
            if (_now < _poseAt || _now - _seen > Poses * 3.0) return null;         // an old pose is none
            _poseAt = Math.Max(_poseAt + Poses, _now + Poses / 2.0);
            if (!Wire.Pose(_posed, _wearer, _heard.E, _g, _pose + 1, Ms(_now))) return null;
            _pose++;
            _posesSent++;
            if ((_posed[2] & 1) != 0) _tracked = _now;
            return _posed;
        }

        static long Ms(double seconds) => (long)Math.Round(seconds * 1000.0);

        // ------------------------------------------------------------------ what comes

        /// <summary>`said` was read by `Wire.Read`, and is so many bytes long.</summary>
        public void Hears(Dictionary<string, object> said, int bytes, double now)
        {
            _now = Math.Max(_now, now);
            if (!Connected) return;
            string kind = said.Text("k");
            if (kind == "bye")
            {
                Bye = said;
                if (said.ContainsKey("unsaved"))
                {
                    Dictionary<string, object> safe = said.Under("safe"), last = said.Under("last");
                    LastEnd = (
                        safe?.Number("g") is double sg ? (long)sg : (long?)null,
                        safe?.Number("rev") is double sr ? (long)sr : (long?)null,
                        last?.Number("g") is double lg ? (long)lg : (long?)null,
                        last?.Number("rev") is double lr ? (long)lr : (long?)null,
                        said.Yes("unsaved")
                    );
                }
                return;
            }
            if (kind == "room" && said.Text("pass") is string pass && said.Number("e") > _heard.E)
            {
                double? entering = _entering;       // this is what the Mac says to it
                Begins(Wire.Whole(said, "e", 1), pass);
                _entering = entering;
            }
            if (!_heard.Reads(said)) return;
            _heardAt = _now;
            switch (kind)
            {
                case "beat": Answered(said); break;
                case "room": Room(said); break;
                case "no": Refused(said); break;
                case "commit": Commits(said, bytes); break;
                case "outcome": Came(said); break;
                case "turn":
                    string reqId = Wire.Word(said, "request");
                    if (said.Yes("workshop")) { Workshop = true; Saves.SetWorkshop(true); }
                    else if ((said.Number("landed") ?? 0) > 0) { Workshop = false; Saves.SetWorkshop(false); }
                    Wishes.Turn(reqId, said);
                    break;
                case "research_state":
                    ResearchEnabled = said.Yes("enabled");
                    ResearchVersion = (long)(said.Number("version") ?? 0);
                    break;
                case "research_deleted":
                    ResearchDeleted = said.Yes("ok");
                    if (ResearchDeleted == true) ResearchEnabled = false;
                    break;
                case "watch_state":
                    WatchEnabled = said.Yes("watch");
                    HelpEnabled = WatchEnabled && said.Yes("help");
                    MischiefEnabled = WatchEnabled && said.Yes("mischief");
                    RoverEnabled = WatchEnabled && said.Yes("rover");
                    WatchVersion = (long)(said.Number("version") ?? 0);
                    WatchGeneration = (long)(said.Number("g") ?? 0);
                    break;
                case "keep": _trace?.Keep(); break;
                case "effect":
                    Effect effect = Effect.Read(said);
                    // nothing that the wearer has not allowed, and nothing for another world than the one that they see
                    if (effect != null && State == "active" && effect.G == _g && (Effect.Helps(effect.Kind) ? HelpEnabled : MischiefEnabled)) Sent.Enqueue((effect, null));
                    break;
                case "effect_over": if (said.Text("id") is string over) Sent.Enqueue((null, over)); break;
                case "rover":
                    Rover.Call rover = Rover.Call.Read(said);
                    if (rover != null && State == "active" && rover.G == _g && RoverEnabled) Rovers.Enqueue(rover);
                    break;
                case "rover_over": Rovers.Enqueue(null); break;     // (there is never more than one)
                case "told":
                    string toldReq = Wire.Word(said, "request");
                    Dictionary<string, object> toldStmt = said.Under("s");
                    if (toldStmt?.Text("op") == "ready" && _usableRequests.Add(toldReq))
                        _trace?.WriteOf(toldReq, "usable", _heard.E, _g, _g > 0 ? _shown : (long?)null, null);
                    Wishes.Told(toldReq, Wire.Whole(said, "i", 1), toldStmt);
                    break;
                case "snapshot": Announces(said); break;
                case "saving": Saves.Saving(said); PumpSaves(); break;
                case "safe": Saves.Safe(said); PumpSaves(); break;
                case "ready": _goal = (Wire.Whole(said, "g"), Wire.Whole(said, "rev"), _now); break;
                case "resync": Anew(); break;
                case "world":
                    Workshop = false;
                    Saves.SetWorkshop(false);
                    Sent.Enqueue((null, null));
                    Rovers.Enqueue(null);
                    WatchEnabled = HelpEnabled = MischiefEnabled = RoverEnabled = false;
                    Anew();
                    break;
                case "remembered":
                    _remembers = false;
                    Remembered = true;
                    break;
            }
        }

        readonly ClockBounds _clocks = new ClockBounds();

        void Answered(Dictionary<string, object> said)
        {
            _answered = _now;
            if (_clocks.Beat(Wire.Whole(said, "t"), Wire.Whole(said, "at"), Ms(_now), _now) is (double low, double high))
                _trace?.Write("clock", _heard.E, 0, null, null, "low_ms", low, "high_ms", high, "to", _instance);
        }

        void Room(Dictionary<string, object> said)
        {
            State = Wire.Word(said, "state");
            Why = said.Text("why");
            if (State is "connected" or "active")
            {
                Workshop = said.Yes("workshop");
                Saves.SetWorkshop(Workshop);
            }
            if (State != "active") { Sent.Enqueue((null, null)); Rovers.Enqueue(null); }
            _until = said.Number("left_ms") is double left ? _now + left / 1000.0 : State == "active" || State == "connected" ? null : _until;
            if (State == "active")
            {
                Entered = _wants = true;
                _entering = null;
                No = null;
                AsksAfter();
            }
            else if (said.Text("pass") == null) Anew();         // with one it is the answer to an `enter`
            Wishes.Room(State == "active");
            Saves.Room(State == "active");
            if (State is "connected" or "active") PumpSaves();
        }

        void Refused(Dictionary<string, object> said)
        {
            string code = Wire.Word(said, "code");
            if (code == "not_saved")
            {
                _remembers = false;
                Remembered = false;
                return;
            }
            if (State == "active") return;          // it is in already
            No = code;
            _entering = null;
            _goal = null;
            // what only the wearer or a moment can change is tried again by itself, and on the way back all of it, as long as the seat is kept
            if (Entered || code == "not_ready" || code == "not_tracked") _again = _now + (code == "too_big" ? 5.0 : 1.0);
            else _wants = false;
        }

        // ------------------------------------------------------------------ coming into step

        double? _entering;      // since then nothing has come of it
        (long G, long Rev, double Since)? _goal;
        double _again;
        bool _blank;
        HostedSnapshot _building;           // the main thread has it, or will, and hasn't said yet that it stands
        Announced _announced;

        /// <summary>What was under way is void: another world, or the thread was lost.</summary>
        void Anew()
        {
            _entering = null;
            _goal = null;
            _wanted = null;
            _ahead.Clear();
            ToFetch = _announced = null;
            _moves = false;
        }

        /// <summary>Says that the wearer comes in, when all is there that the Mac looks for.</summary>
        void Enters()
        {
            if (_building != null || _entering is double since && _now - since < (Entered ? 10.0 : 35.0)) return;
            if (!(_wants || Entered) || _leaves || _now < _again || State != "connected" && State != "suspended" && State != "recovering") return;
            if (!Ready || !_wearer.Tracked)
            {
                No = Ready ? "not_tracked" : "not_ready";
                return;
            }
            if (_now - _tracked > 0.8 || double.IsNegativeInfinity(_ready)) return;       // both have to be there before this is
            if (No == "not_ready" || No == "not_tracked") No = null;
            _entering = _now;
            Say(MiniJson.Serialize(new Dictionary<string, object>
            {
                ["k"] = "enter", ["g"] = _blank ? 0L : _g, ["rev"] = _blank ? 0L : _rev,
                ["holding"] = new Dictionary<string, object> { ["l"] = Held(_wearer.Left), ["r"] = Held(_wearer.Right) }
            }));
        }

        static object Held(in Wearer.Hand hand) => hand.Holds > 0 ? (object)hand.Holds : null;

        void Announces(Dictionary<string, object> said)
        {
            string id = Wire.Word(said, "id"), sha = Wire.Word(said, "sha256");
            long bytes = Wire.Whole(said, "bytes");
            if (Crypto.OfHex(id, 8) == null || Crypto.OfHex(sha, 32) == null || bytes > MostSnapshot) throw new WireFault("not_understood");
            ToFetch = new Announced { Id = id, Sha256 = sha, G = Wire.Whole(said, "g", 1), Rev = Wire.Whole(said, "rev"), Tick = Wire.Whole(said, "tick"), Bytes = (int)bytes };
            _announced = ToFetch;
            Proceeds();
        }

        void Proceeds() { if (_entering != null) _entering = _now; }

        /// <summary>What came of fetching it, with its digest: null if nothing did. What is not whole is fetched again, three times at most.</summary>
        public void Fetched(Announced what, byte[] data, string sha256, double now)
        {
            _now = Math.Max(_now, now);
            if (what != _announced || _entering == null) return;        // it is for a way in that is over
            Proceeds();
            what.Tried++;
            if (data != null && data.Length == what.Bytes && sha256 == what.Sha256)
                Told.Enqueue(_building = new HostedSnapshot { Id = what.Id, G = what.G, Rev = what.Rev, Tick = what.Tick, Lines = data });
            else if (what.Tried < Fetches) ToFetch = what;
            else Broken();
        }

        void Broken()
        {
            No = "world_broken";
            _entering = null;
            _announced = null;
            _again = _now + 1.0;
            _blank = true;
            if (!Entered) _wants = false;
        }

        /// <summary>The main thread has put it in the place of what was shown, or could not.</summary>
        public void Stands(HostedSnapshot what, bool good, double now)
        {
            _now = Math.Max(_now, now);
            if (what != _building) return;          // the room that it was for is over
            _building = null;
            Proceeds();
            if (!good) { Broken(); return; }
            if (_g != 0 && what.G != _g)
            {
                _acts.Clear();
                _probing = null;
                _back = long.MaxValue;
                _counts = false;
            }
            _g = what.G;
            _rev = _shown = what.Rev;
            _blank = false;
            Saves.World(_g);
            Wishes.World(_g);
            Note("applied", null, "changes", what.Lines.Count(each => each == (byte)'\n'), "bytes", what.Lines.Length);
            if (_announced == null || what.Id != _announced.Id) return;         // a world that has been replaced since. It is what is shown, all the same
            Applied(what.G, what.Rev);
        }

        void Applied(long g, long rev) => Say("{\"k\":\"applied\",\"g\":" + g + ",\"rev\":" + rev + "}");

        // ------------------------------------------------------------------ commits

        long _g, _rev, _shown;          // the last that is had, and the last that is shown
        readonly Dictionary<long, HostedCommit> _ahead = new Dictionary<long, HostedCommit>();
        double? _wanted;
        long _commits;

        /// <summary>The world that is had, and how far.</summary>
        public (long G, long Rev) Has => (_g, _rev);
        /// <summary>Nothing is missing. Until it is again, no action is done but to let go.</summary>
        public bool InStep => _wanted == null;

        void Commits(Dictionary<string, object> said, int bytes)
        {
            long g = Wire.Whole(said, "g"), rev = Wire.Whole(said, "rev", 1);
            if (g != _g || rev <= _rev) return;
            if (_ahead.Count < MostAhead || rev == _rev + 1)
                _ahead[rev] = new HostedCommit { G = g, Rev = rev, Tick = Wire.Whole(said, "tick"), Changes = Wire.List(said, "changes"), Events = Wire.List(said, "events"), Acts = Wire.List(said, "acts"), Bytes = bytes };
            while (_ahead.TryGetValue(_rev + 1, out HostedCommit next))
            {
                _ahead.Remove(++_rev);
                _commits++;
                Proceeds();
                Told.Enqueue(next);
            }
            if (_ahead.Count == 0) _wanted = null;
            else if (_wanted == null) Wants(_rev + 1);
        }

        void Wants(long from)
        {
            _wanted = _now;
            Say("{\"k\":\"want\",\"g\":" + _g + ",\"from\":" + from + "}");
        }

        /// <summary>The main thread shows it.</summary>
        public void Shows(HostedCommit commit, double now)
        {
            _now = Math.Max(_now, now);
            if (commit.G != _g || commit.Rev <= _shown) return;
            _shown = commit.Rev;
            Note("applied", null, "changes", commit.Changes.Count, "bytes", commit.Bytes);
        }

        // ------------------------------------------------------------------ what moves

        HostedMotion _reading = new HostedMotion(), _newest = new HostedMotion();
        bool _moves;
        long _motions;

        public void Hears(byte[] data, int length, double now)
        {
            _now = Math.Max(_now, now);
            if (!Connected) return;
            Wire.Motion(data, length, _reading);
            _heardAt = _now;
            if (_reading.E != _heard.E || !_heard.Newer("motion", _reading.N) || _reading.G != _g) return;
            (_newest, _reading) = (_reading, _newest);
            _moves = true;
            _motions++;
        }

        /// <summary>The newest, if it hasn't been taken yet, in exchange for one that is not needed any more.</summary>
        public bool Moves(ref HostedMotion mine)
        {
            if (!_moves) return false;
            _moves = false;
            if (!Connected || _newest.G != _g) return false;
            (_newest, mine) = (mine, _newest);
            return true;
        }

        // ------------------------------------------------------------------ actions

        readonly List<HostedAct> _acts = new List<HostedAct>();       // no outcome has come to these yet, in order
        long _next = 1, _back = long.MaxValue;
        HostedAct _probing;
        bool _counts = true;
        long _done;

        public int Unanswered => _acts.Count;

        /// <summary>
        /// Does something in the Mac's world, or null: that can't be done just now, and nothing has been said. What a hand holds is let go of also while a commit is
        /// missing. `fields` are those of docs/hosted-play.md, "Actions", but for the ones that are the same for all.
        /// </summary>
        public HostedAct Act(string what, Dictionary<string, object> fields, double now)
        {
            _now = Math.Max(_now, now);
            if (!Connected || State != "active" || _acts.Count >= MostUnanswered || _wanted != null && what != "release" || _probing != null || _back != long.MaxValue) return null;
            var act = new HostedAct { Do = what, G = _g };
            if (_counts) act.Number = _next++;
            else
            {
                act.Number = Probe;
                _probing = act;
            }
            var body = new Dictionary<string, object> { ["k"] = "act", ["g"] = _g, ["a"] = act.Number, ["do"] = what, ["rev"] = _shown, ["t"] = Ms(_now) };
            if (fields != null) foreach (KeyValuePair<string, object> each in fields) body[each.Key] = each.Value;
            act.Body = MiniJson.Serialize(body);
            _acts.Add(act);
            Say(act.Body);
            if (_counts) Note("input", act.Number, "do", what, "code", null);
            return act;
        }

        /// <summary>The wearer is back: what became of those that never got an outcome? Each is asked after once more, as it was.</summary>
        void AsksAfter()
        {
            if (_probing != null)       // this only asked for the next number, and by now nobody wants it done
            {
                HostedAct never = _probing;
                _probing = null;
                _acts.Remove(never);
                never.Code = "given_up";
                Told.Enqueue(never);
            }
            foreach (HostedAct act in _acts) Say(act.Body.Substring(0, act.Body.Length - 1) + ",\"again\":true}");
        }

        void Came(Dictionary<string, object> said)
        {
            long a = Wire.Whole(said, "a", 1);
            string code = Wire.Word(said, "code");
            HostedAct act = _acts.Find(each => each.Number == a);
            if (act == null) return;
            if (code == "missing" && act == _probing)
            {
                // that was only asked: now it is done, by its number
                _probing = null;
                _counts = true;
                act.Number = Wire.Whole(said, "from", 1);
                _next = act.Number + 1;
                act.Body = act.Body.Replace("\"a\":" + Probe + ",", "\"a\":" + act.Number + ",");
                Say(act.Body);
                Note("input", act.Number, "do", act.Do, "code", null);      // from here on it can be followed on the other side
                return;
            }
            _acts.Remove(act);
            if (act == _probing) _probing = null;
            if (code == "missing") _back = Math.Min(_back, Wire.Whole(said, "from", 1));
            else if (code == "not_now") _back = Math.Min(_back, a);          // its number has not been used
            if (_back != long.MaxValue && !_acts.Exists(each => each.Number >= _back))
            {
                _next = _back;
                _back = long.MaxValue;
            }
            act.Code = code;
            act.Rev = said.Number("rev") is double rev ? (long)rev : (long?)null;
            _done++;
            Told.Enqueue(act);
            Note("confirmed", a, "do", act.Do, "code", code);
        }

        // ------------------------------------------------------------------ time

        public void PumpSaves()
        {
            if (ToFetchSave == null && Saves.FetchQueue.Count > 0) ToFetchSave = Saves.FetchQueue.Dequeue();
            if (ToPostSave == null && Saves.PostQueue.Count > 0 && State is "connected" or "active")
            {
                HostedShelf.Upload up = Saves.PostQueue.Dequeue();
                up.Pass = Pass;
                ToPostSave = up;
            }
        }

        /// <summary>Ten times a second or more.</summary>
        public void Look(double now)
        {
            double passed = now - _looked;
            _now = Math.Max(_now, now);
            _looked = now;
            Wishes.Look(now);
            if (!Connected) return;
            if (passed > Late) _readingUntil = now + Reading;
            if (now - _answered >= Silence && now >= _readingUntil) { Silent = true; return; }
            if (_wanted is double since && now - since >= Missing) Wants(0);
            if (_goal is (long g, long rev, double said))
            {
                if (g == _g && rev == _shown)
                {
                    _goal = null;
                    Applied(g, rev);
                }
                else if (now - said > Missing * 2.0 && Told.Count == 0)        // it was told to have what it hasn't: then all of it anew
                {
                    _goal = null;
                    _entering = null;
                    _blank = true;
                }
            }
            Enters();
        }

        /// <summary>Once a second what cannot be told one by one. What is not known here is the caller's to say.</summary>
        public void Sample(int frames, int slow, double lateMs)
        {
            if (!Connected) return;
            double waited = _waiting.Count > 0 ? Math.Max(_waited, _now - _waiting.Peek().Since) : _waited;
            Note("sample", null, "frames", frames, "slow_frames", slow, "poses", _posesSent, "motions", _motions, "commits", _commits, "acts", _done, "waiting", _waiting.Count,
                "waited_ms", Math.Round(waited * 1000.0, 1), "late_ms", Math.Round(lateMs, 1));
            _posesSent = _motions = _commits = _done = 0;
            _waited = 0.0;
        }
    }

    /// <summary>
    /// By how much the Mac's clock is ahead of this one, as a range: docs/hosted-play.md, "Joining them". Each beat that is answered is a bound, whichever way was the
    /// slower one, and the narrowest that all of the last minute allow is written down now and then.
    /// </summary>
    public sealed class ClockBounds
    {
        const double Keeps = 60.0, Often = 10.0, Moved = 5.0;

        readonly Queue<(double Low, double High, double At)> _all = new Queue<(double, double, double)>();
        (double Low, double High) _told;
        double _toldAt = double.NegativeInfinity;

        /// <summary>How far the other clock is ahead of this one, in ms: the middle of what it can be. Not a number while nothing has been heard of it.</summary>
        public double Apart { get; private set; } = double.NaN;

        /// <summary>Sent at `t`, read by the Mac at `at`, and its answer had at `r`. Gives the range when it is to be written.</summary>
        public (double Low, double High)? Beat(long t, long at, long r, double now)
        {
            _all.Enqueue((at - r, at - t, now));
            while (now - _all.Peek().At > Keeps) _all.Dequeue();
            double low = double.NegativeInfinity, high = double.PositiveInfinity;
            foreach (var each in _all)
            {
                double wider = 1.0 + 0.1 * (now - each.At);
                low = Math.Max(low, each.Low - wider);
                high = Math.Min(high, each.High + wider);
            }
            Apart = (low + high) / 2.0;
            if (now - _toldAt < Often && Math.Abs(low - _told.Low) <= Moved && Math.Abs(high - _told.High) <= Moved) return null;
            _told = (Math.Round(low, 1), Math.Round(high, 1));
            _toldAt = now;
            return _told;
        }
    }
}
