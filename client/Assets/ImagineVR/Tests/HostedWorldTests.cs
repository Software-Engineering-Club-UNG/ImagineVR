using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    /// <summary>The Mac's world and its service, with a service that says what a test lets it say: docs/hosted-play.md, "The lease" and "The turn" (#280).</summary>
    public sealed class HostedWorldTests
    {
        /// <summary>The service: whatever is asked of it is written down, and answered as the test wants.</summary>
        public sealed class Service : IDisposable
        {
            public sealed class Call { public string Path, Session, Request, Attempt, Body, Expected, Pose, User, Play, Outcomes, Continues; public bool More; public volatile bool Cut; }

            readonly TcpListener _tcp = new TcpListener(IPAddress.Loopback, 0);
            readonly CancellationTokenSource _over = new CancellationTokenSource();
            readonly List<(int Link, Dictionary<string, object> Said)> _said = new List<(int, Dictionary<string, object>)>();
            readonly List<Call> _calls = new List<Call>();
            volatile WebSocket _socket;
            int _links;

            public int Port => ((IPEndPoint)_tcp.LocalEndpoint).Port;
            /// <summary>What becomes of a turn: its status and what is written of its answer at once. One that `Holds` is not ended there.</summary>
            public Func<Call, (int Status, string Body)> Turn = _ => (200, Built);
            public readonly Dictionary<string, byte[]> Snapshots = new Dictionary<string, byte[]>();
            public volatile bool Holds;
            public volatile string Later = "";

            public const string Built = "{\"op\":\"sky\",\"time\":\"dawn\"}\n{\"op\":\"done\",\"outcome\":\"built\"}\n";

            public Service()
            {
                _tcp.Start();
                Task.Run(async () =>
                {
                    while (true)
                    {
                        TcpClient client;
                        try { client = await _tcp.AcceptTcpClientAsync(); }
                        catch (Exception) { return; }
                        _ = Task.Run(async () => { try { using (client) await Serves(client.GetStream()); } catch (Exception) { /* it has gone */ } });
                    }
                });
            }

            public int Links => Volatile.Read(ref _links);
            public List<Dictionary<string, object>> Said(string kind, int link = 0) { lock (_said) return _said.Where(each => (kind == null || each.Said.Text("k") == kind) && (link == 0 || each.Link == link)).Select(each => each.Said).ToList(); }
            public List<Call> Calls(string path) { lock (_calls) return _calls.Where(call => call.Path.StartsWith(path)).ToList(); }

            public void Says(params object[] pairs)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(MiniJson.Serialize(Hosted.Said(pairs)));
                Assert.IsTrue(_socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _over.Token).Wait(2000));
            }

            public void Poses(byte[] pose) => Assert.IsTrue(_socket.SendAsync(new ArraySegment<byte>(pose), WebSocketMessageType.Binary, true, _over.Token).Wait(2000));

            public void Cuts() { _socket.Abort(); }

            async Task Serves(Stream stream)
            {
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n")) { if (await stream.ReadAsync(one, 0, 1) == 0) return; head.Append((char)one[0]); }
                string[] lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries), asked = lines[0].Split(' ');
                string Header(string name) => lines.FirstOrDefault(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?.Substring(name.Length + 1).Trim();
                Assert.AreEqual("token", Header("X-App-Token"));
                if (asked[1] == "/control/world") { await Talks(stream, Header("Sec-WebSocket-Key")); return; }
                var body = new byte[int.TryParse(Header("Content-Length"), out int length) ? length : 0];
                for (int at = 0, read; at < body.Length; at += read) if ((read = await stream.ReadAsync(body, at, body.Length - at)) == 0) return;
                var call = new Call
                {
                    Path = asked[1], Session = Header("X-Session-Id"), Request = Header("X-Request-Id"), Attempt = Header("X-Request-Attempt"), Body = Encoding.UTF8.GetString(body),
                    Outcomes = Header("X-Outcomes"), Continues = Header("X-Continues-Session"),
                    Expected = Header("X-Session-Expected"), Pose = Header("X-User-Pose"), User = Header("X-User-State"), Play = Header("X-Play-State"),
                    More = Header("X-Preferences") != null || Header("X-Talk-To") != null
                };
                lock (_calls) _calls.Add(call);
                (int status, string answer) = asked[0] == "PUT" ? (204, "")
                    : asked[0] == "GET" && call.Path.StartsWith("/control/world/snapshot/", StringComparison.Ordinal) ? SnapshotAnswer(call.Path.Substring("/control/world/snapshot/".Length))
                    : call.Path == "/v1/turn" ? Turn(call) : (200, "{}");
                if (asked[0] == "GET" && call.Path.StartsWith("/control/world/snapshot/", StringComparison.Ordinal))
                {
                    byte[] raw = Encoding.UTF8.GetBytes(answer);
                    await Write(stream, "HTTP/1.1 " + status + " Said\r\nContent-Type: application/x-ndjson\r\nContent-Length: " + raw.Length + "\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(raw, 0, raw.Length);
                    return;
                }
                await Write(stream, "HTTP/1.1 " + status + " Said\r\nContent-Type: application/x-ndjson\r\n" + (status == 204 ? "" : "Transfer-Encoding: chunked\r\n") + "Connection: close\r\n\r\n");
                if (status == 204) return;
                await Chunk(stream, answer);
                Task<int> gone = stream.ReadAsync(one, 0, 1);
                while (Holds && status == 200 && call.Path == "/v1/turn")
                {
                    if (await Task.WhenAny(gone, Task.Delay(10, _over.Token)) == gone) { call.Cut = true; return; }
                    string later = Later;
                    Later = "";
                    if (later.Length > 0) await Chunk(stream, later);
                }
                await Write(stream, "0\r\n\r\n");
            }

            (int, string) SnapshotAnswer(string id)
            {
                lock (Snapshots) return Snapshots.TryGetValue(id, out byte[] data) ? (200, Encoding.UTF8.GetString(data)) : (404, "");
            }

            static Task Write(Stream stream, string text) { byte[] bytes = Encoding.UTF8.GetBytes(text); return stream.WriteAsync(bytes, 0, bytes.Length); }
            static Task Chunk(Stream stream, string text) => text.Length == 0 ? Task.CompletedTask : Write(stream, Encoding.UTF8.GetByteCount(text).ToString("x") + "\r\n" + text + "\r\n");

            async Task Talks(Stream stream, string key)
            {
                string accept;
                using (var sha = System.Security.Cryptography.SHA1.Create()) accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                await Write(stream, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
                WebSocket socket = WebSocket.CreateFromStream(stream, true, null, Timeout.InfiniteTimeSpan);
                int link = Volatile.Read(ref _links) + 1;
                _socket = socket;
                Interlocked.Increment(ref _links);
                var buffer = new byte[65536];
                while (true)
                {
                    int length = 0;
                    WebSocketReceiveResult got;
                    do { got = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), _over.Token); length += got.Count; } while (!got.EndOfMessage);
                    if (got.MessageType == WebSocketMessageType.Close) return;
                    lock (_said) _said.Add((link, MiniJson.ParseObject(Encoding.UTF8.GetString(buffer, 0, length))));
                }
            }

            public void Dispose() { _over.Cancel(); _tcp.Stop(); }
        }

        /// <summary>A world in which each line but the bare ones changes something, and is a commit.</summary>
        sealed class Stand : IAuthority
        {
            public HostedWorld At;
            public readonly List<string> Played = new List<string>();
            public readonly List<(int Turn, int Line)> Numbers = new List<(int, int)>();
            public int Ended, Commits;
            public (long? Left, long? Right) Held;

            public long Generation { get; set; } = 1;
            public long Revision { get; set; }
            public long Tick => 10 * Revision;
            public bool Stands { get; set; } = true;

            public WorldWishQueue.Applied Play(Statement s, string request, int line)
            {
                Played.Add(request + " " + line + " " + s.Op);
                Numbers.Add((s.Turn, s.Line));
                bool lands = s.Op != "done" && s.Op != "say" && s.Op != "history";
                if (lands) Changes();
                return new WorldWishQueue.Applied(lands, false, Generation, Revision);
            }

            public void Changes()
            {
                Revision++;
                At.Commit(Revision, "{\"k\":\"commit\",\"g\":" + Generation + ",\"prev\":" + (Revision - 1) + ",\"rev\":" + Revision + ",\"changes\":[]}");
            }

            public readonly List<long> Poses = new List<long>();
            public void Posed(in Wearer wearer, long t) { Poses.Add(t); }
            public void Unposed() { }
            public Dictionary<string, object> Acted(Dictionary<string, object> said) => throw new NotSupportedException();

            public void Ends() { Ended++; }
            public Action<Statement, string> ReplayHistory;
            public void Retrace(Statement history, string request) => ReplayHistory?.Invoke(history, request);
            public string Gone;      // whom nobody can speak to any more
            public bool Listens(string id) => id != Gone;
            public BuilderContext Current = new BuilderContext(null, null, null, true);
            public BuilderPosition Place;
            public BuilderContext Context(BuilderPosition place = default) => Current;
            public BuilderPosition Position() => Place;
            public string Statements() => "{\"op\":\"sky\",\"time\":\"day\"}\n";
            public void Holding(long? left, long? right) { Held = (left, right); for (int i = 0; i < Commits; i++) Changes(); }
            public byte[] Snapshot() => Encoding.UTF8.GetBytes("{\"op\":\"snapshot\",\"rev\":" + Revision + "}\n");
            public bool Load(byte[] data, string id, string request) => true;
            public event Action<string> Directed;
            public void Directs(string note) => Directed?.Invoke(note);
        }

        const string First = "1111222233334444", Second = "5555666677778888";

        Service _service;
        Stand _stand;
        HostedWorld _world;
        double _clock, _day;
        long _leased;
        bool _leases;

        [SetUp]
        public void SetUp()
        {
            (_clock, _day, _leased, _leases) = (10000, 100000, 0, true);
            _service = new Service();
            _stand = new Stand();
            _world = _stand.At = new HostedWorld(_service.Port, _service.Port, "token", _stand, () => _clock, () => _day, "none");
        }

        [TearDown]
        public void TearDown()
        {
            _world.Dispose();
            _service.Dispose();
        }

        /// <summary>One frame of the world. The service answers each renewal, unless the test says that it doesn't.</summary>
        void Frame()
        {
            _world.Tick();
            Dictionary<string, object> renew = _service.Said("renew", _service.Links).LastOrDefault();
            if (!_leases || renew == null || (long)renew.Number("n") <= _leased) return;
            _leased = (long)renew.Number("n");
            _service.Says("k", "lease", "e", renew.Number("e"), "n", _leased, "for_ms", 1000.0, "g", (double)_stand.Generation, "rev", 0.0);
        }

        void Until(Func<bool> so, string what)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!so())
            {
                if (watch.ElapsedMilliseconds > 5000) Assert.Fail("never: " + what);
                Frame();
                Thread.Sleep(2);
            }
        }

        /// <summary>For so long in the world's clock, in which nothing is to happen.</summary>
        void Goes(double ms)
        {
            for (double end = _clock + ms; _clock < end; _clock += 50, _day += 50) { Frame(); Thread.Sleep(1); }
            Thread.Sleep(30);
            Frame();
        }

        /// <summary>The service is there, and a wearer.</summary>
        void Enters(double e = 2, string state = "active", string participant = "aaaa1111bbbb2222", double has = 0)
        {
            int link = _service.Links;
            if (link == 0) _world.Start();
            Until(() => _service.Said("hello", _service.Links).Count == 1, "a hello");
            _service.Says("k", "hello", "instance", "abcd", "g", (double)_stand.Generation, "rev", has);
            Room(e, state, participant, has);
            if (state == "active") Until(() => _world.HasLease || !_leases, "a lease");
        }

        /// <summary>The world's own trace: once a second somebody looks after it, and what it held is written when the service says that there is trouble (#323).</summary>
        [Test]
        public void ItsTraceIsLookedAfterAndDoesAsTheServiceSays()
        {
            const string game = "5c0f9a1be2d34876";
            string folder = Path.Combine(ImagineApp.Data, "world-trace-tests");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            string[] Told() => Directory.GetFiles(folder, "trace-" + game + "-host-*").SelectMany(Hosted.Peeks).Select(each => MiniJson.ParseObject(each).Text("event")).ToArray();
            double Slow() => Directory.GetFiles(folder, "trace-*").SelectMany(Hosted.Peeks).Select(MiniJson.ParseObject).Where(each => each.Text("event") == "sample").Last().Under("details").Number("slow_frames").Value;
            _world.Dispose();
            _world = _stand.At = new HostedWorld(_service.Port, _service.Port, "token", _stand, () => _clock, () => _day, "none", trace: new HeadsetTrace(folder, "1.0.0-test", () => _clock / 1000.0, "host"));
            try
            {
                _world.Start();
                Until(() => _service.Said("hello").Count > 0, "it does not say who it is");
                _service.Says("k", "hello", "instance", "abcd", "g", 1.0, "rev", 0.0);
                _service.Says("k", "room", "e", 1.0, "state", "active", "participant", First, "trace", game, "g", 1.0, "rev", 0.0);
                Until(() => _world.RoomState == "active", "nobody plays");
                _stand.Changes();
                // as 60 frames a second come on a Mac: none is missed, though a third of them take a little more than 16.7 ms
                for (int i = 0; i < 66; i++, _clock += 16.8, _day += 16.8) Frame();
                Until(() => Directory.Exists(folder) && Directory.GetFiles(folder, "held-" + game + "-host-*").Length == 1, "nobody looks after it");
                CollectionAssert.DoesNotContain(Told(), "committed", "it went well, and is not worth telling yet");
                _service.Says("k", "keep");
                Until(() => Told().Contains("committed"), "it does not do as the service says");
                Assert.AreEqual(0.0, Slow());
                for (int i = 0; i < 70; i++, _clock += i <= 8 ? 33.4 : 16.8, _day += i <= 8 ? 33.4 : 16.8) Frame();
                Until(() => Slow() > 0.0, "nobody is told of frames that were missed");
                Assert.AreEqual(8.0, Slow());
                _world.Dispose();
                CollectionAssert.IsSubsetOf(new[] { "committed", "sample", "health" }, Told());
                Assert.IsEmpty(Directory.GetFiles(folder, "held-*"), "it was closed");
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        }

        void Room(double e, string state, string participant = "aaaa1111bbbb2222", double has = 0)
        {
            _service.Says("k", "room", "e", e, "state", state, "participant", participant, "g", (double)_stand.Generation, "rev", has);
            // (it asks for a lease at once: so it knows of this one, and not only of the one before)
            Until(() => _world.RoomState == state && _world.Participant == participant && (state != "active" || _service.Said("renew").Any(said => said.Number("e") == e)), "the room is " + state);
        }

        [TestCase("walk", "12,7,90")]
        [TestCase("ride", "20,8,0")]
        [TestCase("moved by the world", "20,8,0")]
        [TestCase("tracking lost", null)]
        [TestCase("unbuilt room", "home")]
        public void AQueuedWishKeepsItsPlaceAndUsesCurrentState(string moved, string expected)
        {
            _stand.Place = new BuilderPosition("12,7,90", 1, 0, 0);
            _leases = false;
            Enters();
            _service.Says("k", "wish", "request", First, "to", null);
            Goes(200);
            Assert.IsEmpty(_service.Calls("/v1/turn"));
            string current = moved == "tracking lost" ? null : moved == "unbuilt room" ? "home" : "20,8,0";
            _stand.Place = new BuilderPosition(current, 1, moved == "ride" ? 3 : 0, moved == "moved by the world" ? 1u : 0u);
            _stand.Current = new BuilderContext("holding torch in the right hand", "score 3", null, true);
            _leases = true;
            Until(() => _service.Said("played").Any(said => said.Text("over") == "done"), "the wish was not played");
            Service.Call call = _service.Calls("/v1/turn").Single();
            Assert.AreEqual((expected, "holding torch in the right hand", "score 3"), (call.Pose, call.User, call.Play));
        }

        [Test]
        public void ReplacingTheWorldStartsANewBuilderSession()
        {
            Enters();
            string before = _world.Session;
            _world.NewWorld(++_stand.Generation, "load", "loaded", First);
            Assert.AreNotEqual(before, _world.Session);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AWaitingWishSurvivesTheWorldMadeBySpokenHistory(bool poseArrives)
        {
            _service.Turn = call => call.Request == First ? (200, "{\"op\":\"history\",\"act\":\"undo\"}\n{\"op\":\"done\"}\n") : (200, Service.Built);
            string retraced = null;
            _stand.ReplayHistory = (line, request) =>
            {
                Assert.AreEqual("undo", line.Str("act"));
                retraced = request;
                _stand.Stands = false;
            };
            _leases = false;
            Enters();
            _service.Says("k", "wish", "request", First, "to", null);
            _service.Says("k", "wish", "request", Second, "to", null);
            Goes(200);
            _leases = true;
            Until(() => retraced != null, "the history action");
            Assert.AreEqual(First, retraced);
            Goes(500);
            Assert.AreEqual(1, _service.Calls("/v1/turn").Count, "the next wish waits for replay");
            _world.NewWorld(++_stand.Generation, "history", request: retraced);
            Until(() => _service.Said("world").Count > 0, "the replacement");
            Dictionary<string, object> done = _service.Said("played").Single(each => each.Text("over") == "done");
            Dictionary<string, object> changed = _service.Said("world").Single();
            Assert.AreEqual(First, changed.Text("request"));
            Assert.Less(done.Number("n"), changed.Number("n"));
            _stand.Stands = true;
            Room(3, "active");
            var pose = new byte[Wire.PoseSize];
            Assert.IsTrue(Wire.Pose(pose, Hosted.Wearing(), 3, 1, 1, 100));
            _service.Poses(pose);
            Goes(150);
            Assert.AreEqual(1, _service.Calls("/v1/turn").Count, "a pose from before the replay must not start the wish");
            if (poseArrives)
            {
                Assert.IsTrue(Wire.Pose(pose, Hosted.Wearing(), 3, 2, 2, 150));
                _stand.Place = new BuilderPosition("12,7,90", 2, 0, 0);
                _service.Poses(pose);
            }
            else Goes(1000);
            Until(() => _service.Calls("/v1/turn").Count == 2, "the waiting wish");
            List<Service.Call> calls = _service.Calls("/v1/turn");
            Assert.AreEqual(Second, calls[1].Request);
            Assert.AreNotEqual(calls[0].Session, calls[1].Session);
            Assert.AreEqual(poseArrives ? "12,7,90" : null, calls[1].Pose);
        }

        [Test]
        public void AWishIsAskedForUnderALeaseAndOnceMoreWhenTheBuilderHasForgottenThePlace()
        {
            _service.Turn = call => call.Attempt == "1" ? (409, "{\"code\":\"unknown_session\"}") : (200, Service.Built);
            _leases = false;
            Enters();
            _service.Says("k", "wish", "request", First, "to", "rosa");
            Goes(200);
            Assert.AreEqual(0, _service.Calls("/v1/turn").Count, "asked for without a lease");
            _leases = true;
            Until(() => _service.Said("played").Any(said => said.Text("over") == "done"), "it is done");
            List<Service.Call> turns = _service.Calls("/v1/turn"), restored = _service.Calls("/v1/session/restore");
            CollectionAssert.AreEqual(new[] { (First, "1"), (First, "2") }, turns.Select(call => (call.Request, call.Attempt)));
            Assert.IsFalse(turns.Any(call => call.More), "whom it was said to, and what the wearer prefers, is not the world's to say");
            Assert.AreEqual((1, First, _stand.Statements()), (restored.Count, restored[0].Request, restored[0].Body));
            CollectionAssert.AreEqual(new[] { "yes", "yes" }, turns.Select(call => call.Expected));
            Assert.IsNull(restored[0].Expected);
            Assert.AreEqual(restored[0].Session, turns[1].Session);
            Assert.AreNotEqual(turns[0].Session, turns[1].Session);
            CollectionAssert.AreEqual(new[] { First + " 1 sky", First + " 2 done" }, _stand.Played);

            // the time of day moved on, and the world's clock didn't: the Mac slept
            Assert.IsTrue(_world.HasLease);
            _leases = false;
            _day += 5000;
            _world.Tick();
            Assert.IsFalse(_world.HasLease);

            // somebody else: the builder knows nothing of what the last one asked for
            string session = _world.Session;
            Room(3, "connected", "cccc3333dddd4444");
            Assert.AreNotEqual(session, _world.Session);
        }

        [Test]
        public void TheLeaseHoldsAsLongAsTheSharedExamplesSay()
        {
            foreach (var example in Hosted.Shared("hosted-room").Each("leases"))
            {
                string why = example.Text("why");
                var renewals = example.Each("renewals").ToList();
                var stands = example.Get("stands") as List<object> ?? new List<object>();
                var slept = example.Each("slept").ToList();
                var lease = new WorldLease();
                double apart = 0;
                var holds = new Dictionary<double, bool>();
                for (double now = 0; now <= 3000; now++)
                {
                    foreach (var each in slept) if (each.Number("at") == now) apart += each.Number("day_moved_more_by").Value;
                    lease.Look(now, 50000 + now + apart);
                    if (stands.Contains(now)) lease.Over();
                    foreach (var each in renewals.OrderBy(each => each.Number("n"))) if (each.Number("sent") == now) Assert.AreEqual(each.Number("n"), lease.Renew(now), why);
                    foreach (var each in renewals) if (each.Number("came") == now) lease.Came((long)each.Number("n"), each.Number("for_ms").Value);
                    holds[now] = lease.Holds(now);
                }
                foreach (double at in (List<object>)example["may"]) Assert.IsTrue(holds[at], why + " · " + at);
                foreach (double at in (List<object>)example["may_not"]) Assert.IsFalse(holds[at], why + " · " + at);
            }
        }

        [Test]
        public void ALeaseThatWasAskedForInAnEarlierEpochCountsForNothing()
        {
            Enters();
            _leases = false;
            int before = _service.Said("renew").Count;
            Until(() => { _clock += 50; _day += 50; return _service.Said("renew").Count > before; }, "another renewal");
            double n = _service.Said("renew").Last().Number("n").Value;
            Room(3, "active");
            Assert.IsFalse(_world.HasLease, "of the epoch before");
            _service.Says("k", "lease", "e", 2.0, "n", n, "for_ms", 1000.0, "rev", 0.0);
            _service.Says("k", "lease", "e", 3.0, "n", n, "for_ms", 1000.0, "rev", 0.0);
            for (int i = 0; i < 50; i++) { _world.Tick(); Assert.IsFalse(_world.HasLease, "asked for in the epoch before"); Thread.Sleep(2); }
            _leases = true;
            Until(() => _world.HasLease, "a lease of this epoch");
        }

        [Test]
        public void AConnectionThatEndsIsOpenedAgainAndWhatTheServiceMissedIsSaidAgain()
        {
            Enters();
            _service.Says("k", "wish", "request", First, "to", null);
            Until(() => _service.Said("played", 1).Any(said => said.Text("over") == "done"), "it is done");
            _stand.Changes();
            Until(() => _service.Said("commit", 1).Count == 2, "a second commit");
            _service.Cuts();
            Until(() => !_world.Connected, "it is noticed");
            Assert.IsFalse(_world.HasLease);
            Until(() => _service.Links == 2, "it comes again");

            // the service had the first commit of the two, and nothing of the end of the wish
            Enters(3, "recovering", has: 1);
            Hosted.Has(_service.Said("hello", 2)[0], "g", 1.0, "rev", 2.0);
            Assert.AreEqual(_service.Said("hello", 1)[0].Text("authority"), _service.Said("hello", 2)[0].Text("authority"), "it is the same world");
            _service.Says("k", "wish", "request", First, "to", null);
            _service.Says("k", "prepare", "e", 3.0, "holding", Hosted.Said("l", null, "r", 1007.0), "snapshot", false);
            Until(() => _service.Said("ready", 2).Count == 1, "it stands ready");
            Until(() => _service.Said("played", 2).Count == 1, "the end of the wish");
            Hosted.Has(_service.Said("played", 2)[0], "request", First, "over", "done", "line", 2.0, "landed", 1.0, "rev", 1.0);
            CollectionAssert.AreEqual(new[] { 2.0 }, _service.Said("commit", 2).Select(said => said.Number("rev")));
            Hosted.Has(_service.Said("ready", 2)[0], "g", 1.0, "rev", 2.0, "tick", 20.0, "snapshot", null);
            Assert.AreEqual(((long?)null, (long?)1007), _stand.Held);
            Assert.AreEqual(1, _service.Calls("/v1/turn").Count, "a wish that is over is not asked for again");
        }

        /// <summary>Between `ready` and `active` the service takes nothing. It used to lie until the next change: a cart that had come was seen by nobody in the headset.</summary>
        [Test]
        public void WhatChangesBetweenReadyAndActiveIsSaidAsSoonAsTheyPlay()
        {
            Enters(2, "recovering");
            _service.Says("k", "prepare", "e", 2.0, "holding", Hosted.Said("l", null, "r", null), "snapshot", false);
            Until(() => _service.Said("ready").Count == 1, "it stands ready");
            _stand.Changes();
            Goes(200);
            Assert.AreEqual(0, _service.Said("commit").Count, "the service would not take it yet");
            Room(2, "active");
            Until(() => _service.Said("commit").Count == 1, "what changed meanwhile");
            Room(2, "active");
            _stand.Changes();
            Until(() => _service.Said("commit").Count == 2, "the next one");
            Goes(100);
            CollectionAssert.AreEqual(new[] { 1.0, 2.0 }, _service.Said("commit").Select(said => said.Number("rev")), "each once, in their order");
        }

        [Test]
        public void WhatIsSaidGoesOutInTheOrderInWhichItIsSaid()
        {
            Enters();
            _service.Says("k", "wish", "request", First, "to", null);
            _service.Turn = _ => (200, string.Concat(Enumerable.Repeat("{\"op\":\"sky\",\"time\":\"dawn\"}\n{\"op\":\"say\",\"text\":\"so\"}\n", 60)) + "{\"op\":\"done\"}\n");
            Until(() => { for (int i = 0; i < 20; i++) _stand.Changes(); return _service.Said("played").Any(said => said.Text("over") == "done"); }, "it is done");
            double n = 0, rev = 0;
            foreach (var said in _service.Said(null, 1))
            {
                if (said.Text("k") == "hello" || said.Text("k") == "renew") continue;
                Assert.AreEqual(++n, said.Number("n"));
                if (said.Text("k") == "commit") Assert.AreEqual(++rev, said.Number("rev"));
                else Assert.LessOrEqual(said.Number("rev").Value, rev, "it speaks of a commit that hasn't been said");
            }
            Assert.Greater(n, 180);
        }

        [Test]
        public void WhatHasBeenPlayedWaitsBehindTheCommitsItSpeaksOf()
        {
            Enters();
            _service.Says("k", "wish", "request", First, "to", null);
            _service.Holds = true;
            _service.Turn = _ => (200, "");
            Until(() => _service.Calls("/v1/turn").Count == 1, "it is asked for");
            // the room stands, and the service takes no commit; the world had made one just before it heard of it
            Room(3, "suspended");
            _stand.Changes();
            _clock += 11000;
            _day += 11000;
            Goes(200);
            Assert.AreEqual(0, _service.Said("played").Count, "told before the commit");
            Assert.AreEqual(0, _service.Said("commit").Count);
            _service.Says("k", "prepare", "e", 3.0, "holding", Hosted.Said("l", null, "r", null), "snapshot", false);
            Until(() => _service.Said("ready").Count == 1, "it stands ready");
            CollectionAssert.AreEqual(new[] { "commit", "played", "ready" }, _service.Said(null).Select(said => said.Text("k")).Where(kind => kind != "hello" && kind != "renew"));
        }

        [Test]
        public void AnAnswerOfWhichNothingComesFor15SecondsIsGivenUpAndNoOther()
        {
            Enters();
            _service.Holds = true;
            _service.Turn = _ => (200, "{\"op\":\"sky\",\"time\":\"dawn\"}\n");
            _service.Says("k", "wish", "request", First, "to", null);
            Until(() => _stand.Played.Count == 1, "its first line");
            for (int i = 0; i < 6; i++) { _service.Later = "\n"; Until(() => _service.Later == "", "an empty line"); Goes(10000); }
            Assert.IsFalse(_service.Said("played").Any(said => said.Text("over") != null), "a minute of empty lines is no silence");
            Goes(6000);
            Until(() => _service.Said("played").Any(said => said.Text("over") != null), "it is given up");
            Hosted.Has(_service.Said("played").Last(), "over", "failed", "code", "broke", "line", 1.0, "landed", 1.0);
            Until(() => _service.Calls("/v1/turn")[0].Cut, "and closed");
            Assert.Greater(_stand.Ended, 0);
        }

        [Test]
        public void AWishThatIsStoppedIsCutAndOneThatNobodyAnswersIsOver()
        {
            Enters();
            _stand.Current = new BuilderContext(null, null, null, true, (turn, _, _) => MiniJson.Serialize(Hosted.Said(
                "turn", (double)turn, "played", new List<object>(_stand.Numbers.SelectMany(each => new object[] { (double)each.Turn, (double)each.Line })), "of", new List<object>())));
            _service.Holds = true;
            _service.Turn = _ => (200, "{\"op\":\"sky\",\"time\":\"dawn\"}\n");
            _service.Says("k", "wish", "request", First, "to", null);
            Until(() => _stand.Played.Count == 1, "its first line");
            _service.Says("k", "stop", "request", First);
            Until(() => _service.Said("played").Any(said => said.Text("over") == "stopped"), "it is stopped");
            Until(() => _service.Calls("/v1/turn")[0].Cut, "the answer is closed");
            Until(() => _service.Calls("/v1/session/restore").Count == 1, "the builder is told what stands");
            Service.Call first = _service.Calls("/v1/turn").Single(), restore = _service.Calls("/v1/session/restore").Single();
            Assert.IsNotNull(first.Outcomes, "even the first request introduces its stream number");
            CollectionAssert.AreEqual(new[] { (1, 1) }, _stand.Numbers, "each played statement has its turn and line");
            Assert.AreEqual(first.Session, restore.Continues, "stopping keeps the conversation that played the line");
            Dictionary<string, object> outcome = MiniJson.ParseObject(restore.Outcomes);
            Assert.AreEqual(2, outcome.Number("turn"), "the restore reports after the stopped request");
            CollectionAssert.AreEqual(new object[] { 1.0, 1.0 }, (List<object>)outcome.Get("played"));
            _service.Holds = false;
            _service.Turn = _ => throw new IOException();
            _service.Says("k", "wish", "request", Second, "to", null);
            Until(() => _service.Said("played").Any(said => said.Text("request") == Second && said.Text("over") == "failed"), "the second is over as well");
        }

        [Test]
        public void TheStoryOfTheWorldGoesOnByItselfUnlessNobodyPlaysInIt()
        {
            _stand.Directs("nobody is here yet");
            Enters();
            _stand.Place = new BuilderPosition("12,7,90", 1, 0, 0);
            _service.Turn = call => call.Body.Contains("forgets") ? (409, "{\"code\":\"unknown_session\"}") : (200, Service.Built);
            _stand.Directs("the builder forgets");
            Until(() => _service.Calls("/v1/turn").Count == 1, "it is asked for");
            Goes(500);
            Assert.IsEmpty(_service.Calls("/v1/session/restore"), "nobody waits for that one");
            Assert.IsEmpty(_service.Said("played"), "and nobody is told of it");
            _stand.Directs("The \"dusk\" bell rang.");
            Until(() => _service.Said("played").Any(said => said.Text("over") == "done"), "the story goes on");
            Service.Call told = _service.Calls("/v1/turn").Last();
            Assert.AreEqual("The \"dusk\" bell rang.", MiniJson.ParseObject(told.Body).Text("event"));
            StringAssert.IsMatch("^[0-9a-f]{16}$", told.Request);
            Assert.AreEqual("12,7,90", told.Pose);
            Assert.AreEqual(2, _service.Calls("/v1/turn").Count);
            CollectionAssert.AreEqual(new[] { told.Request + " 1 sky", told.Request + " 2 done" }, _stand.Played);

            Room(2, "suspended");
            _stand.Directs("they are away");
            _world.Dispose();
            _stand.Directs("it is another's world");
            Assert.AreEqual(2, _service.Calls("/v1/turn").Count);
        }

        [Test]
        public void OneThatIsToldNotNowAsksAgainOnlyWithANewerLease()
        {
            Enters();
            _service.Turn = _ => _service.Calls("/v1/turn").Count == 1 ? (403, "{\"code\":\"not_now\"}") : (200, Service.Built);
            _leases = false;
            _service.Says("k", "wish", "request", First, "to", null);
            Until(() => _service.Calls("/v1/turn").Count == 1, "it is asked for");
            Goes(400);
            Assert.IsTrue(_world.HasLease);
            Assert.AreEqual(1, _service.Calls("/v1/turn").Count, "asked again with the lease that wasn't enough");
            _leases = true;
            Until(() => { _clock += 50; _day += 50; return _service.Said("played").Any(said => said.Text("over") == "done"); }, "it is done");
            Assert.AreEqual(2, _service.Calls("/v1/turn").Count);
        }

        [Test]
        public void OnlyTheNewestPoseOfThisConnectionAndThisWorldSaysWhereTheyAre()
        {
            void Poses(long e, long g, long n, long t)
            {
                var pose = new byte[Wire.PoseSize];
                Assert.IsTrue(Wire.Pose(pose, Hosted.Wearing(), e, g, n, t));
                _service.Poses(pose);
            }
            Enters();
            Poses(2, 1, 5, 100);
            Poses(2, 1, 4, 101);        // late
            Poses(2, 1, 5, 102);        // twice
            Poses(1, 1, 6, 103);        // of the connection before
            Poses(2, 2, 7, 104);        // of another world
            _service.Poses(new byte[Wire.PoseSize]);
            Poses(2, 1, 8, 105);
            Until(() => _stand.Poses.Contains(105), "the newest is there");
            Assert.AreEqual(new List<long> { 100, 105 }, _stand.Poses);

            Room(2, "suspended");
            Poses(2, 1, 9, 106);
            Goes(200);
            Assert.AreEqual(2, _stand.Poses.Count, "the world stands");
            // The same wearer can restart the app and start its samples at one again.
            Room(3, "active");
            Poses(2, 1, 200, 109);
            Poses(3, 1, 1, 107);
            Until(() => _stand.Poses.Contains(107), "the same wearer is back with new pose numbers");
            Assert.IsFalse(_stand.Poses.Contains(109), "a late packet from the old epoch");
            Room(4, "active", "cccc3333dddd4444");
            Poses(4, 1, 1, 108);
            Until(() => _stand.Poses.Contains(108), "somebody else is there");
        }

        [Test]
        public void AutomaticCheckpointsWaitForAWorldChangeAndCoalesceWhileWaitingForSafety()
        {
            Enters();
            void Changes(string row)
            {
                long rev = ++_stand.Revision;
                _world.Commit(rev, "{\"k\":\"commit\",\"g\":1,\"prev\":" + (rev - 1) + ",\"rev\":" + rev + ",\"changes\":[" + row.Replace('\'', '"') + "]}");
            }

            Changes("{'c':'game','elapsed':2,'hour':11}");
            Goes(500);
            Assert.IsEmpty(_service.Said("saving"), "clocks are not world changes");

            Changes("{'c':'game','vars':{'score':1}}");
            Until(() => _service.Said("saving").Count == 1, "a changed revision is put down by itself");
            Dictionary<string, object> first = _service.Said("saving").Single();
            Assert.AreEqual(2.0, first.Number("rev"));
            Changes("{'c':'game','vars':{'score':2}}");
            Goes(40000);
            Assert.AreEqual(1, _service.Said("saving").Count, "the first one is waiting for durability");

            _service.Says("k", "safe", "e", 2, "g", 1, "rev", 2, "id", first.Text("id"), "code", null);
            Until(() => _service.Said("saving").Count == 2, "a later change gets its own checkpoint");
            Assert.AreEqual(3.0, _service.Said("saving").Last().Number("rev"));
        }

        [Test]
        public void TheMacUploadsOneCheckpointAndTheHeadsetAcknowledgesItsExactRevision()
        {
            const string id = "a011223344556677";
            Enters();
            _stand.Revision = 7;
            _service.Says("k", "save", "e", 2, "g", 1, "id", id);
            Until(() => _service.Said("saving").Count == 1, "the checkpoint was uploaded and announced");
            Dictionary<string, object> saving = _service.Said("saving").Single();
            Hosted.Has(saving, "id", id, "g", 1.0, "rev", 7.0, "tick", 70.0, "begun", false);
            string snapshot = "/control/world/snapshot/" + saving.Text("snapshot");
            var uploaded = _service.Calls(snapshot).Single();
            Assert.AreEqual(7.0, MiniJson.ParseObject(uploaded.Body).Number("rev"));

            _stand.Revision = 8;
            _service.Says("k", "save", "e", 2, "g", 1, "id", id);
            Goes(200);
            Assert.AreEqual(1, _service.Calls(snapshot).Count);
            Assert.AreEqual(1, _service.Said("saving").Count);
            _service.Says("k", "safe", "e", 2, "g", 1, "rev", 7, "id", id, "code", null);
            Goes(200);
            Assert.AreEqual(8, _stand.Revision, "the acknowledgment did not move the working world back");
        }

        [Test]
        public void ThePictureOfTheWorldIsThereBeforeItIsSaidToBeAndIsOfThatRevision()
        {
            _stand.Commits = 2;         // what was in a hand is put down first
            _stand.Stands = false;
            Enters(2, "connected");
            _service.Says("k", "prepare", "e", 2.0, "holding", Hosted.Said("l", null, "r", null), "snapshot", true);
            Goes(200);
            Assert.AreEqual(0, _service.Said("ready").Count, "it is still being built");
            _stand.Stands = true;
            Until(() => _service.Said("ready").Count == 1, "it stands ready");
            Service.Call put = _service.Calls("/control/world/snapshot/").Single();
            Hosted.Has(_service.Said("ready")[0], "snapshot", put.Path.Substring(put.Path.Length - 16), "rev", 2.0, "tick", 20.0);
            Assert.AreEqual("{\"op\":\"snapshot\",\"rev\":2}\n", put.Body);
            Assert.AreEqual(2, _service.Said("commit").Count);
        }
    }
}
