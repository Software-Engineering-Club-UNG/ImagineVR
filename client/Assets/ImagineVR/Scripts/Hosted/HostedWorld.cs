using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ImagineVR
{
    /// <summary>The world that the Mac's app runs, as far as its connection to the service has to know it. All of it is asked on Unity's thread.</summary>
    public interface IAuthority
    {
        long Generation { get; }
        long Revision { get; }
        long Tick { get; }
        /// <summary>False while something that was said is still being built. Until then nothing more is played, and nobody is told how the world stands.</summary>
        bool Stands { get; }
        /// <summary>One line of the answer to `request`, which is its `line`th. What it changes has been committed when this comes back.</summary>
        WorldWishQueue.Applied Play(Statement s, string request, int line);
        /// <summary>Of the wish in hand nothing more comes.</summary>
        void Ends();
        void Retrace(Statement history, string request);
        /// <summary>Whether that character is still there to be spoken to.</summary>
        bool Listens(string id);
        /// <summary>The place as statements, for a builder that has forgotten it.</summary>
        string Statements();
        BuilderContext Context(BuilderPosition place = default);
        BuilderPosition Position();
        /// <summary>How whoever wears the headset is now, and when that was by its clock, in ms.</summary>
        void Posed(in Wearer wearer, long t);
        void Unposed();
        Dictionary<string, object> Acted(Dictionary<string, object> said);
        /// <summary>What the wearer has in which hand, or null. Whatever else is in a hand is put down.</summary>
        void Holding(long? left, long? right);
        /// <summary>All of it as it is now, for a headset that has nothing.</summary>
        byte[] Snapshot();
        /// <summary>Validates a full snapshot before replacing the current world. Returns false with the current world untouched if invalid.</summary>
        bool Load(byte[] data, string id, string request);
        /// <summary>Something happened in it that its builder is to go on from, in so many words.</summary>
        event Action<string> Directed;
    }

    /// <summary>Who says whether the world may go on, and takes what it has to say.</summary>
    public interface IUplink
    {
        bool HasLease { get; }
        /// <summary>Once in each frame, before anything in the world goes on.</summary>
        void Tick();
        void Commit(long rev, string commit);
        void Moves(HostedMotion moves);
        void NewWorld(long generation, string why, string id = null, string request = null);
    }

    /// <summary>
    /// Leave to step the world, docs/hosted-play.md, "The lease": in ms of the world's own clock, from when it was asked for. Openrouter-api/tests/macworld.py
    /// has the same, and shared/hosted-room.json what both have to do.
    /// </summary>
    public sealed class WorldLease
    {
        const double Slept = 1000;

        readonly Dictionary<long, double> _sent = new Dictionary<long, double>();
        double _until = double.NegativeInfinity, _apart = double.NaN;

        /// <summary>The last renewal that was asked for, and the last that was answered or that no answer counts for any more.</summary>
        public long Asked { get; private set; }
        public long Last { get; private set; }

        /// <summary>The number of the renewal that is to be sent now.</summary>
        public long Renew(double now) { _sent[++Asked] = now; return Asked; }

        public void Came(long n, double milliseconds)
        {
            if (n <= Last || !_sent.TryGetValue(n, out double sent)) return;
            _until = sent + milliseconds;
            Forget(n);
        }

        /// <summary>The room is not active, or not the same any more, or the Mac slept. What was asked before counts for nothing.</summary>
        public void Over()
        {
            _until = double.NegativeInfinity;
            Forget(Asked);
        }

        void Forget(long upTo)
        {
            for (long n = Last + 1; n <= upTo; n++) _sent.Remove(n);
            Last = upTo;
        }

        /// <summary>To be told both clocks, often: a time of day that has moved on by more than the other one means that the Mac slept.</summary>
        public void Look(double now, double day)
        {
            if (day - now - _apart > Slept) Over();
            _apart = day - now;
        }

        public bool Holds(double now) => now < _until;
    }

    public readonly struct WatchGrant
    {
        public readonly bool Watch, Help, Mischief, Rover;
        public readonly long Version, Generation;

        public WatchGrant(bool watch, bool help, bool mischief, long version, long generation, bool rover = false)
        {
            Watch = watch;
            Help = watch && help;
            Mischief = watch && mischief;
            Rover = watch && rover;
            Version = version;
            Generation = generation;
        }
    }

    /// <summary>
    /// The Mac's world and its service, docs/hosted-play.md: the lease, the commits, what `prepare` asks for, and the turns. Threads of its own only
    /// carry bytes; all that is decided is decided in `Tick`, on Unity's. Has no rig, microphone, terminal or keys.
    /// </summary>
    public sealed partial class HostedWorld : IUplink, IDisposable
    {
        public const double RenewMs = 250, SilentMs = 15000;
        const int AgainMs = 250, MostLines = 256, MostNote = 300;       // (the builder reads no more of a note)

        /// <summary>One connection. What is said on it goes out in the order in which it was said, by one hand.</summary>
        sealed class Link
        {
            public readonly ClientWebSocket Socket = new ClientWebSocket();
            readonly ConcurrentQueue<string> _said = new ConcurrentQueue<string>();
            readonly SemaphoreSlim _there = new SemaphoreSlim(0);
            byte[] _newest;
            public long N;

            public void Say(string text) { _said.Enqueue(text); _there.Release(); }

            /// <summary>Of these only the newest is worth sending, and after all that was said.</summary>
            public void Newest(byte[] data) { Volatile.Write(ref _newest, data); _there.Release(); }

            public async Task Write(CancellationToken over)
            {
                try
                {
                    while (true)
                    {
                        await _there.WaitAsync(over).ConfigureAwait(false);
                        if (_said.TryDequeue(out string text)) await Socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, over).ConfigureAwait(false);
                        else if (Interlocked.Exchange(ref _newest, null) is byte[] data) await Socket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, over).ConfigureAwait(false);
                    }
                }
                catch (Exception) { Socket.Abort(); }       // and whoever reads there hears of it
            }
        }

        /// <summary>A turn that has been asked for, as its answer comes in.</summary>
        sealed class Answer
        {
            public WorldWishQueue.Wish Wish;
            public int Turn;
            public readonly CancellationTokenSource Cut = new CancellationTokenSource();
            public readonly ConcurrentQueue<Statement> Lines = new ConcurrentQueue<Statement>();
            public volatile int Status;
            public volatile string Code;
            public volatile bool Fresh, Over;
            public bool Told;
            public double Heard;
        }

        readonly string _service, _token, _capabilities;
        readonly Uri _door;
        readonly Func<double> _clock, _day;
        readonly IAuthority _world;
        readonly WorldWishQueue _queue;
        readonly WorldLease _lease = new WorldLease();
        readonly Dictionary<string, BuilderPosition> _spoken = new Dictionary<string, BuilderPosition>();
        readonly Queue<string> _spokenOrder = new Queue<string>();
        readonly HttpClient _http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
        readonly ConcurrentQueue<Action> _came = new ConcurrentQueue<Action>();
        readonly CancellationTokenSource _over = new CancellationTokenSource();
        Dictionary<string, object> _replacement;
        readonly List<(long Rev, string Text)> _kept = new List<(long, string)>();
        readonly List<Dictionary<string, object>> _held = new List<Dictionary<string, object>>();       // what waits behind them
        readonly string _authority = Crypto.Hex(Crypto.Random(8));

        Link _link;                     // null: there is none
        Dictionary<string, object> _prepare;
        Answer _answer;
        int _turn;
        long _e, _moves, _refused, _posed;
        long _has, _sent;               // the last commit that the service is known to have, and the last that was said on this connection
        double _renewed = double.NegativeInfinity;
        double _waitForHistoryPose = double.NegativeInfinity;
        bool _disposed;

        /// <summary>What the room is, as the service said last. Empty: nobody has said anything.</summary>
        public string RoomState { get; private set; } = "";
        public WatchGrant Watch { get; private set; }
        public event Action<WatchGrant> WatchChanged;
        /// <summary>What the friend at this Mac has sent the wearer to see (#288).</summary>
        public Offers Offers { get; }
        public RoverAsks Rover { get; }
        public string Participant { get; private set; }
        /// <summary>The service has answered the hello of this connection.</summary>
        public bool Connected { get; private set; }
        /// <summary>The builder's memory of this wearer's wishes.</summary>
        public string Session { get; private set; } = Guid.NewGuid().ToString("N");
        /// <summary>Whether the world may be stepped at this moment.</summary>
        public bool HasLease => !_disposed && RoomState == "active" && _lease.Holds(_clock());

        /// <summary>The Mac's world makes 60 frames a second, and a third of them take a little more than 16.7 ms. One that was missed makes it 33.</summary>
        const double Missed = 25.0, HistoryPoseMs = 500;
        readonly HeadsetTrace _trace;
        readonly ClockBounds _clocks = new ClockBounds();
        readonly Dictionary<long, long> _renewSent = new Dictionary<long, long>();
        readonly HashSet<string> _placedRequests = new HashSet<string>();
        string _instance;
        double _sampledAt, _lastTick = double.NaN, _lateMs;
        int _sampleFrames, _sampleSlow, _samplePoses, _sampleMotions, _sampleCommits, _sampleActs;
        long _renewSeq;

        /// <param name="clock">Milliseconds, by a clock that goes on while the Mac sleeps if it has one.</param>
        /// <param name="day">Milliseconds, by the time of day.</param>
        public HostedWorld(int servicePort, int worldPort, string token, IAuthority world, Func<double> clock = null, Func<double> day = null, string capabilities = null, HeadsetTrace trace = null)
        {
            if (string.IsNullOrEmpty(token)) throw new ArgumentException("missing service token", nameof(token));
            _service = "http://127.0.0.1:" + servicePort;
            _door = new Uri("ws://127.0.0.1:" + worldPort + "/control/world");
            _token = token;
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _clock = clock ?? (() => HostedClock.Now * 1000);
            _day = day ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _capabilities = capabilities ?? TurnClient.Capabilities;
            _trace = trace;
            bool Asks(Dictionary<string, object> said) { if (_link == null || !Connected) return false; Say(said); return true; }
            Offers = new Offers(_clock, Asks);
            Rover = new RoverAsks(_clock, Asks);
            _queue = new WorldWishQueue(Ask, _ => Cuts(), Restore, Played, PlayLine, _world.Listens);
            _world.Directed += Happened;
        }

        public void Start() { Task.Run(Connects); }

        // ------------------------------------------------------------------ the connection, by threads of its own

        /// <summary>For as long as this lives. The service gives up a world that has been away for 5 s, so nobody waits long here.</summary>
        async Task Connects()
        {
            while (!_over.IsCancellationRequested)
            {
                var link = new Link();
                link.Socket.Options.SetRequestHeader("X-App-Token", _token);
                try
                {
                    await link.Socket.ConnectAsync(_door, _over.Token).ConfigureAwait(false);
                    _came.Enqueue(() => Opens(link));
                    _ = link.Write(_over.Token);
                    await Reads(link).ConfigureAwait(false);
                }
                catch (Exception) { /* it is over, which is said below */ }
                link.Socket.Abort();
                _came.Enqueue(() => Closed(link));
                try { await Task.Delay(AgainMs, _over.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        async Task Reads(Link link)
        {
            var buffer = new byte[Wire.Longest];
            while (true)
            {
                int length = 0;
                WebSocketReceiveResult got;
                do
                {
                    if (length == buffer.Length) throw new WireFault("too_long");
                    got = await link.Socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), _over.Token).ConfigureAwait(false);
                    if (got.MessageType == WebSocketMessageType.Close) return;
                    length += got.Count;
                }
                while (!got.EndOfMessage);
                if (got.MessageType == WebSocketMessageType.Text)
                {
                    Dictionary<string, object> said = MiniJson.ParseObject(Encoding.UTF8.GetString(buffer, 0, length));
                    if (said != null) _came.Enqueue(() => { if (link == _link) Hears(said); });
                }
                else
                {
                    var data = new byte[length];
                    Buffer.BlockCopy(buffer, 0, data, 0, length);
                    _came.Enqueue(() => { if (link == _link) Poses(data); });
                }
            }
        }

        void Opens(Link link)
        {
            _link = link;
            link.Say(MiniJson.Serialize(new Dictionary<string, object> { ["k"] = "hello", ["authority"] = _authority, ["saves"] = true, ["g"] = _world.Generation, ["rev"] = _has = _world.Revision }));
        }

        void Closed(Link link)
        {
            if (link != _link) return;
            SessionLog.Write("hosted_world", "what", "closed", "room", RoomState);
            _link = null;
            Connected = false;
            RoomState = "";
            Offers.Plays(false);
            Rover.Plays(false);
            SetWatch(default);
            _world.Unposed();
            _prepare = null;
            _held.Clear();          // the queue says it all again
            _lease.Over();
        }

        // ------------------------------------------------------------------ every frame

        /// <summary>To be called once in each frame, whether the world may be stepped or not.</summary>
        public void Tick()
        {
            if (_disposed) return;
            double now = _clock();
            _lease.Look(now, _day());
            while (_came.TryDequeue(out Action came)) came();
            if (_disposed) return;
            if (RoomState == "active" && now - _renewed >= RenewMs)
            {
                _renewed = now;
                long n = _lease.Renew(now);
                long sent = (long)now;
                _renewSent[n] = sent;
                if (_renewSent.Count > 32) _renewSent.Remove(n - 32);
                _renewSeq = n;
                _link.Say(MiniJson.Serialize(new Dictionary<string, object> { ["k"] = "renew", ["e"] = _e, ["n"] = n, ["t"] = sent }));
            }
            if (_trace != null)
            {
                _sampleFrames++;
                if (!double.IsNaN(_lastTick))
                {
                    double gap = now - _lastTick;
                    if (gap > Missed) _sampleSlow++;
                    if (gap > 20.0) _lateMs = Math.Max(_lateMs, gap - 20.0);
                }
                _lastTick = now;
                if (_sampledAt <= 0) _sampledAt = now;
                if (now - _sampledAt >= 1000)
                {
                    _trace.Write("sample", _e, _world.Generation, _world.Revision, null,
                        "frames", _sampleFrames, "slow_frames", _sampleSlow, "poses", _samplePoses, "motions", _sampleMotions,
                        "commits", _sampleCommits, "acts", _sampleActs, "waiting", _kept.Count, "waited_ms", 0.0, "late_ms", Math.Round(_lateMs, 1));
                    _trace.TellLost(_e);
                    _trace.Tick();
                    _sampleFrames = _sampleSlow = _samplePoses = _sampleMotions = _sampleCommits = _sampleActs = 0;
                    _lateMs = 0;
                    _sampledAt = now;
                }
            }
            if (_prepare != null && _world.Stands) Prepares();
            // one that was told `not_now` asks again when it has leave that is newer than that
            bool mayAsk = HasLease && _world.Stands && _lease.Last > _refused;
            // The new lease and the wearer's first pose of this generation can come in either order.
            if (mayAsk && double.IsPositiveInfinity(_waitForHistoryPose)) _waitForHistoryPose = now + HistoryPoseMs;
            _queue.Lease(mayAsk && now >= _waitForHistoryPose);
            _queue.Time(now / 1000);
            Listens(now);
            Offers.Tick();
            Rover.Tick();
            SaveTick(now);
            if (_world.Stands) _queue.Play();
        }

        void Hears(Dictionary<string, object> said)
        {
            switch (said.Text("k"))
            {
                case "hello":
                    Connected = true;
                    _instance = said.Text("instance") ?? _instance;
                    // (nought: it has nothing of this world, and takes it from where it was said to be)
                    if (said.Number("g") == _world.Generation) _has = (long)(said.Number("rev") ?? 0);
                    _sent = _has;
                    if (said.Number("g") == _world.Generation) _replacement = null;
                    else if (_replacement != null) Say(_replacement);
                    _queue.Again();
                    break;
                case "room": Room(said); break;
                case "watch_state":
                    if (said.Number("e") != _e) break;
                    SetWatch(new WatchGrant(said.Yes("watch"), said.Yes("help"), said.Yes("mischief"),
                        (long)(said.Number("version") ?? 0), (long)(said.Number("g") ?? 0), said.Yes("rover")));
                    break;
                case "effect": case "effect_no": case "effect_over":
                    if (said.Number("e") == _e) Offers.Hears(said);
                    break;
                case "rover": case "rover_no": case "rover_over":
                    if (said.Number("e") == _e) Rover.Hears(said);
                    break;
                case "lease":
                    if (said.Number("e") != _e) break;
                    long leaseN = (long)(said.Number("n") ?? 0);
                    _lease.Came(leaseN, said.Number("for_ms") ?? 0);
                    if (_trace != null && _instance != null && said.Number("at") is double atMs && _renewSent.TryGetValue(leaseN, out long sentMs))
                    {
                        double nowMs = _clock();
                        if (_clocks.Beat(sentMs, (long)atMs, (long)nowMs, nowMs / 1000.0) is (double low, double high))
                            _trace.Write("clock", _e, _world.Generation, null, null, "low_ms", low, "high_ms", high, "to", _instance);
                    }
                    Has(said);
                    break;
                case "prepare": _prepare = said; break;
                case "keep": _trace?.Keep(); break;
                case "save": AskForCheckpoint(said); break;
                case "safe": Safe(said); break;
                case "load": LoadCheckpoint(said); break;
                case "act":
                    if (RoomState == "active" && said.Number("e") == _e)
                    {
                        Dictionary<string, object> outcome = _world.Acted(said);
                        _sampleActs++;
                        _trace?.Write("acted", _e, _world.Generation, outcome.Number("rev") is double rev ? (long)rev : (long?)null,
                            said.Number("a") is double actN ? (long)actN : (long?)null, "do", said.Text("do"), "code", outcome.Text("code"));
                        Say(outcome);
                    }
                    break;
                case "wish":
                    _wishWorkshop = said.Yes("workshop");
                    WishArrived(said);
                    break;
                case "stop": _queue.Stop(said.Text("request")); break;
                case "no":
                    SessionLog.Write("hosted_world", "what", "no", "code", said.Text("code"));
                    // a commit that doesn't follow the last one: the two have lost each other, and find out where they are by a new hello
                    if (said.Text("code") == "out_of_order") _link.Socket.Abort();
                    break;
            }
        }

        void SetWatch(WatchGrant grant)
        {
            if (Watch.Watch == grant.Watch && Watch.Help == grant.Help && Watch.Mischief == grant.Mischief && Watch.Rover == grant.Rover && Watch.Version == grant.Version && Watch.Generation == grant.Generation) return;
            Watch = grant;
            Offers.Allowed(grant);
            Rover.Allowed(grant);
            WatchChanged?.Invoke(grant);
        }

        void Room(Dictionary<string, object> said)
        {
            long e = (long)(said.Number("e") ?? 0);
            string state = said.Text("state") ?? "", participant = said.Text("participant");
            if (state != "active" || e != _e)
            {
                _lease.Over();
                _world.Unposed();
                _renewed = double.NegativeInfinity;
                if (state != "active" && state != "recovering" && state != "connected") SetWatch(default);
            }
            if (e != _e)
            {
                _prepare = null;
                Offers.Plays(false);
                Rover.Plays(false);
                _posed = 0;        // a restarted headset may resume the same seat with new pose numbers
            }
            _e = e;
            RoomState = state;
            _workshop = said.Yes("workshop");
            if (said.Number("g") == _world.Generation) _replacement = null;
            Has(said);
            if (Participant != null && participant != Participant)
            {
                SetWatch(default);
                Offers.Forget();
                Rover.Forget();
                _queue.Gone();
                _waitForHistoryPose = double.NegativeInfinity;
                _spoken.Clear();
                _spokenOrder.Clear();
                _posed = 0;
                _placedRequests.Clear();
                Session = Guid.NewGuid().ToString("N");
                CheckpointParticipant();
            }
            Participant = participant;
            Offers.Plays(state == "active");
            Rover.Plays(state == "active");
            if (said.Text("trace") is string traceId) _trace?.Game(traceId);
            // what changed since it stood ready was told to nobody: the service takes it from now on
            if (state == "active" && _link != null) Send();
        }

        /// <summary>Only the newest counts, of this connection of the headset's and of this world.</summary>
        void Poses(byte[] data)
        {
            if (RoomState != "active") return;
            (long e, long g, long n, long t) said;
            Wearer wearer;
            try { said = Wire.Pose(data, data.Length, out wearer); }
            catch (WireFault) { return; }
            if (said.e != _e || said.g != _world.Generation || said.n <= _posed) return;
            _posed = said.n;
            _samplePoses++;
            _world.Posed(wearer, said.t);
            _waitForHistoryPose = double.NegativeInfinity;
        }

        void Has(Dictionary<string, object> said)
        {
            if (said.Number("g") is double g && g != _world.Generation || !(said.Number("rev") is double rev)) return;
            _has = (long)rev;
            _kept.RemoveAll(commit => commit.Rev <= _has);
        }

        // ------------------------------------------------------------------ what the world has to say

        /// <summary>
        /// What has changed for good, but for `e` and `n`. It is kept until the service has it, and goes out when the service takes it: now, or when the world is
        /// next asked to stand ready.
        /// </summary>
        public void Commit(long rev, string commit)
        {
            _kept.Add((rev, commit));
            CheckpointChange(rev, commit);
            if (_trace != null)
            {
                _sampleCommits++;
                Dictionary<string, object> parsed = MiniJson.ParseObject(commit);
                int changeCount = 0;
                long? action = parsed?.Get("acts") is List<object> acts && acts.Count > 0 && acts[0] is double a ? (long)a : (long?)null;
                foreach (Dictionary<string, object> change in parsed.Each("changes"))
                {
                    changeCount++;
                    if (change.Text("c") == "put" && change.Get("by") is List<object> by && by.Count > 0 && by[0] is string req && _placedRequests.Add(req))
                        _trace.WriteOf(req, "first_placed", _e, _world.Generation, rev, null);
                }
                _trace.Write("committed", _e, _world.Generation, rev, action, "changes", changeCount, "bytes", Encoding.UTF8.GetByteCount(commit));
            }
            if (RoomState == "active") Send();
        }

        /// <summary>Where that which moves is now. An older one that nobody has sent yet is not worth it any more.</summary>
        public void Moves(HostedMotion moves)
        {
            if (RoomState != "active") return;
            moves.E = _e;
            moves.N = ++_moves;
            _sampleMotions++;
            _link.Newest(Wire.Motion(moves));
        }

        public void NewWorld(long generation, string why, string id = null, string request = null)
        {
            Offers.Plays(false, "new_world");
            Rover.Plays(false, "new_world");
            SetWatch(default);
            bool spokenHistory = why == "history" && request != null;
            _waitForHistoryPose = spokenHistory ? double.PositiveInfinity : double.NegativeInfinity;
            if (spokenHistory) _queue.ReplacedForHistory();
            else _queue.Gone();
            _lease.Over();
            _prepare = null;
            _kept.Clear();
            _held.Clear();
            _has = _sent = 0;
            NewCheckpointGeneration(why);
            Session = Guid.NewGuid().ToString("N");
            RoomState = "recovering";
            _replacement = new Dictionary<string, object> { ["k"] = "world", ["g"] = generation, ["why"] = why };
            if (why == "load") _replacement["id"] = id;
            if (request != null) _replacement["request"] = request;
            if (_link != null) Say(_replacement);
        }

        void Say(Dictionary<string, object> said)
        {
            said["e"] = _e;
            said["n"] = ++_link.N;
            _link.Say(MiniJson.Serialize(said));
        }

        /// <summary>The commits that have not been said, and what waited behind them.</summary>
        void Send()
        {
            foreach ((long rev, string text) in _kept)
                if (rev > _sent) { _link.Say("{\"e\":" + _e + ",\"n\":" + ++_link.N + "," + text.Substring(1)); _sent = rev; }
            foreach (Dictionary<string, object> played in _held) Say(played);
            _held.Clear();
        }

        void Prepares()
        {
            Dictionary<string, object> said = _prepare, holding = said.Get("holding") as Dictionary<string, object>;
            _prepare = null;
            _sent = _has;           // what was said when the service didn't take it is said again
            _world.Holding((long?)holding.Number("l"), (long?)holding.Number("r"));
            Send();
            var ready = new Dictionary<string, object> { ["k"] = "ready", ["g"] = _world.Generation, ["rev"] = _world.Revision, ["tick"] = _world.Tick, ["snapshot"] = null };
            if (!said.Yes("snapshot")) { Say(ready); return; }
            string name = Crypto.Hex(Crypto.Random(8));
            byte[] data = _world.Snapshot();
            Link link = _link;
            long e = _e;
            ready["snapshot"] = name;
            Task.Run(async () =>
            {
                int status = await Puts(name, data).ConfigureAwait(false);
                _came.Enqueue(() =>
                {
                    SessionLog.Write("hosted_world", "what", "snapshot", "status", status, "bytes", data.Length);
                    if (status == 204 && link == _link && e == _e) Say(ready);      // (one that is too big the service has told the headset of)
                });
            });
        }

        async Task<int> Puts(string name, byte[] data)
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + _door.Port + "/control/world/snapshot/" + name) { Content = new ByteArrayContent(data) })
                {
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
                    request.Headers.Add("X-App-Token", _token);
                    using (var until = CancellationTokenSource.CreateLinkedTokenSource(_over.Token))
                    {
                        until.CancelAfter(TimeSpan.FromSeconds(8));
                        using (HttpResponseMessage answer = await _http.SendAsync(request, until.Token).ConfigureAwait(false)) return (int)answer.StatusCode;
                    }
                }
            }
            catch (Exception) { return 0; }
        }

        // ------------------------------------------------------------------ the turns

        void Played(Dictionary<string, object> played)
        {
            WorldWishQueue.Wish wish = _queue.Current;
            bool endedHere = wish != null && played.Text("request") == wish.Request && played["over"] != null;
            if (endedHere) _world.Ends();
            if (Connected)
            {
                if (_kept.Exists(commit => commit.Rev > _sent)) _held.Add(played);
                else Say(played);
            }
            if (endedHere && played.Text("over") == "done" && wish.History != null)
            {
                // Finish the wish in the old generation before replaying the history. New wishes wait for that world.
                _queue.Lease(false);
                _world.Retrace(wish.History, wish.Request);
            }
        }

        void WishArrived(Dictionary<string, object> said)
        {
            string request = said.Text("request");
            if (request == null) return;
            if (!_spoken.TryGetValue(request, out BuilderPosition pose))
            {
                string checkedRequest = said.Text("checked");
                if (checkedRequest == null || !_spoken.TryGetValue(checkedRequest, out pose)) pose = _world.Position();
                _spoken.Add(request, pose);
                _spokenOrder.Enqueue(request);
                if (_spokenOrder.Count > 16) _spoken.Remove(_spokenOrder.Dequeue());
            }
            _queue.Arrives(request, said.Text("to"), pose);
        }

        /// <summary>The story in the world goes on by itself, as in Conductor.SubmitEvent, and after all that the wearer asks for.</summary>
        void Happened(string note)
        {
            if (string.IsNullOrEmpty(note) || !HasLease) return;
            _queue.Happens(Crypto.Hex(Crypto.Random(8)), note.Length > MostNote ? note.Substring(0, MostNote) : note, _world.Position());
        }

        void Ask(WorldWishQueue.Wish wish)
        {
            var answer = _answer = new Answer { Wish = wish, Heard = _clock(), Turn = ++_turn };
            string body = wish.Story == null ? "{\"wish\":true}" : MiniJson.Serialize(new Dictionary<string, object> { ["event"] = wish.Story });
            HttpRequestMessage request = Asks("/v1/turn", wish, Session, new StringContent(body, Encoding.UTF8, "application/json"));
            request.Headers.Add("X-Request-Attempt", wish.Attempt.ToString());
            BuilderPosition place = _world.Position().For(wish.Position);
            _world.Context(place).Write(request.Headers.Add, place.Header, answer.Turn, Session);
            Task.Run(() => Reads(answer, request));
        }

        HttpRequestMessage Asks(string path, WorldWishQueue.Wish wish, string session, HttpContent content)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, _service + path) { Content = content };
            request.Headers.Add("X-App-Token", _token);
            request.Headers.Add("X-Session-Id", session);
            request.Headers.Add("X-Request-Id", wish.Request);
            request.Headers.Add("X-Client-Capabilities", _capabilities);
            return request;         // whom it was said to and what the wearer prefers the service knows from the headset
        }

        async Task Reads(Answer answer, HttpRequestMessage request)
        {
            CancellationToken cut = answer.Cut.Token;
            try
            {
                using (request)
                using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cut).ConfigureAwait(false))
                {
                    if ((int)response.StatusCode != 200)
                    {
                        answer.Code = MiniJson.ParseObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false)).Text("code");
                        answer.Status = (int)response.StatusCode;
                        return;
                    }
                    answer.Status = 200;
                    using (cut.Register(response.Dispose))          // a read that waits hears of nothing else
                    using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync().ConfigureAwait(false), Encoding.UTF8))
                    {
                        int number = 0;
                        while (await reader.ReadLineAsync().ConfigureAwait(false) is string line)
                        {
                            answer.Fresh = true;        // an empty one says only that the service is still there
                            if (Statement.TryParse(line, out Statement s))
                            {
                                (s.Turn, s.Line) = (answer.Turn, ++number);
                                answer.Lines.Enqueue(s);
                            }
                            while (answer.Lines.Count >= MostLines) await Task.Delay(10, cut).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception) { if (answer.Status == 0) answer.Status = -1; }
            finally { answer.Over = true; }
        }

        /// <summary>What has come of the answer goes to the queue. One of which nothing came for 15 s is over, and there is no other limit: the service lets a turn stand as long as the world.</summary>
        void Listens(double now)
        {
            Answer answer = _answer;
            if (answer == null) return;
            if (answer.Fresh || answer.Lines.Count >= MostLines) { answer.Fresh = false; answer.Heard = now; }
            else if (now - answer.Heard > SilentMs && !answer.Over)
            {
                SessionLog.Write("hosted_world", "what", "silent", "request", answer.Wish.Request);
                answer.Cut.Cancel();
            }
            if (!answer.Told && answer.Status != 0)
            {
                answer.Told = true;
                if (answer.Status != 200) _answer = null;
                if (answer.Status == 403 && answer.Code == "not_now") _refused = _lease.Asked;
                _queue.Answer(answer.Wish, answer.Status, answer.Code);
            }
            if (!answer.Told || _answer != answer) return;
            while (answer.Lines.TryPeek(out Statement s) && _queue.Line(answer.Wish, s)) answer.Lines.TryDequeue(out _);
            if (answer.Over && answer.Lines.IsEmpty) { _answer = null; _queue.End(answer.Wish); }
        }

        void Cuts()
        {
            _answer?.Cut.Cancel();
            _answer = null;
            _world.Ends();
        }

        void Restore(WorldWishQueue.Wish wish)
        {
            string session = Guid.NewGuid().ToString("N");
            HttpRequestMessage request = Asks("/v1/session/restore", wish, session, new StringContent(_world.Statements(), Encoding.UTF8, "application/x-ndjson"));
            if (wish.Continues)
            {
                request.Headers.Add("X-Continues-Session", Session);
                string outcomes = _world.Context().Outcomes(_turn + 1, Session);
                if (!string.IsNullOrEmpty(outcomes)) request.Headers.Add("X-Outcomes", outcomes);
            }
            Task.Run(async () =>
            {
                bool done = false;
                try
                {
                    using (request)
                    using (var late = CancellationTokenSource.CreateLinkedTokenSource(_over.Token))
                    {
                        late.CancelAfter((int)SilentMs);
                        using (HttpResponseMessage response = await _http.SendAsync(request, late.Token).ConfigureAwait(false)) done = response.IsSuccessStatusCode;
                    }
                }
                catch (Exception) { /* the builder doesn't know the place */ }
                _came.Enqueue(() =>
                {
                    if (_queue.Current == wish && (done || wish.Continues))
                        Session = session;   // after a failed continuation the old builder still remembers too much
                    _queue.Restored(wish, done);
                });
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _world.Directed -= Happened;
            _queue.Gone();
            _disposed = true;
            _over.Cancel();
            _link?.Socket.Abort();
            _http.Dispose();
            _trace?.Dispose();
        }
    }
}
