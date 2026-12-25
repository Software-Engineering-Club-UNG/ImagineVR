using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The headset's end of the line and the real service of this repository, on this computer's own network (#278): `scripts/check.sh hosted`. By hand, as it takes a
    /// network at home, and macOS may ask whether the service may be found there. The world on the Mac is a small one that this plays, and in the last of them the real one,
    /// with that of the headset beside it (#280).
    /// </summary>
    public sealed partial class HostedRunTests
    {
        // ------------------------------------------------------------------ the Mac's world

        /// <summary>As far as docs/hosted-play.md goes: whoever does something gets a commit for it.</summary>
        sealed class World : IDisposable
        {
            readonly ClientWebSocket _socket = new ClientWebSocket();
            readonly SemaphoreSlim _one = new SemaphoreSlim(1);
            readonly HttpClient _http = new HttpClient(new HttpClientHandler { UseProxy = false });
            readonly string _where, _token;
            readonly List<Dictionary<string, object>> _kept = new List<Dictionary<string, object>>();     // what the service may not have yet
            long _n, _e, _renewed, _acts, _has;
            public long G = 1, Rev, Seen;
            public volatile string State = "";
            public int Poses, Leases;
            public Exception Fault;
            public volatile bool Here;

            public World(int port, string token)
            {
                (_where, _token) = ("127.0.0.1:" + port, token);
                _socket.Options.SetRequestHeader("X-App-Token", token);
                Task.Run(Runs);
            }

            async Task Says(Dictionary<string, object> said)
            {
                await _one.WaitAsync();
                try
                {
                    if (said.Text("k") != "hello") (said["e"], said["n"]) = (_e, ++_n);
                    await _socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(MiniJson.Serialize(said))), WebSocketMessageType.Text, true, CancellationToken.None);
                }
                finally { _one.Release(); }
            }

            static Dictionary<string, object> Of(params object[] pairs)
            {
                var said = new Dictionary<string, object>();
                for (int i = 0; i < pairs.Length; i += 2) said[(string)pairs[i]] = pairs[i + 1];
                return said;
            }

            async Task Runs()
            {
                try
                {
                    await _socket.ConnectAsync(new Uri("ws://" + _where + "/control/world"), CancellationToken.None);
                    await Says(Of("k", "hello", "authority", "aabbccddeeff0011", "g", G, "rev", Rev));
                    _ = Task.Run(Renews);
                    var buffer = new byte[65536];
                    while (true)
                    {
                        int length = 0;
                        WebSocketReceiveResult got;
                        do
                        {
                            got = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), CancellationToken.None);
                            length += got.Count;
                        }
                        while (!got.EndOfMessage);
                        if (got.MessageType == WebSocketMessageType.Close) return;
                        if (got.MessageType == WebSocketMessageType.Binary) { Poses++; continue; }
                        await Hears(MiniJson.ParseObject(Encoding.UTF8.GetString(buffer, 0, length)));
                    }
                }
                catch (Exception e) { Fault = e; }
            }

            async Task Renews()
            {
                while (!_over)
                {
                    await Task.Delay(250);
                    if (State != "active") continue;
                    await _one.WaitAsync();
                    try { await _socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes("{\"k\":\"renew\",\"e\":" + _e + ",\"n\":" + ++_renewed + ",\"t\":1}")), WebSocketMessageType.Text, true, CancellationToken.None); }
                    finally { _one.Release(); }
                }
            }

            volatile bool _over;

            async Task Hears(Dictionary<string, object> said)
            {
                switch (said.Text("k"))
                {
                    case "hello": Here = true; break;
                    case "lease": Leases++; _has = (long)said.Number("rev"); break;
                    case "room":
                        if (said.Text("participant") is string whose && whose != _whose) (_whose, _acts) = (whose, 0);
                        _e = (long)said.Number("e");
                        _has = (long)said.Number("rev");
                        State = said.Text("state");
                        break;
                    case "prepare":
                        string id = null;
                        Dictionary<string, object>[] lacks;
                        lock (_kept) { _kept.RemoveAll(each => (long)each["rev"] <= _has); lacks = _kept.ToArray(); }
                        foreach (var each in lacks) await Says(each);
                        if (said.Yes("snapshot"))
                        {
                            id = Crypto.Hex(Crypto.Random(8));
                            string lines = "{\"op\":\"snapshot\",\"v\":1,\"g\":" + G + ",\"rev\":" + Rev + ",\"tick\":" + Rev + "}\n" + string.Concat(Enumerable.Repeat("{\"op\":\"state\",\"k\":\"now\",\"list\":[]}\n", 5000));
                            var asks = new HttpRequestMessage(HttpMethod.Put, "http://" + _where + "/control/world/snapshot/" + id) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(lines)) };
                            asks.Headers.Add("X-App-Token", _token);
                            Assert.AreEqual(204, (int)(await _http.SendAsync(asks)).StatusCode);
                        }
                        await Says(Of("k", "ready", "g", G, "rev", Rev, "tick", Rev, "snapshot", id));
                        break;
                    case "act":
                        long a = (long)said.Number("a");
                        if (a != _acts + 1) { await Says(Of("k", "outcome", "g", G, "a", a, "code", "missing", "rev", null, "from", _acts + 1)); break; }
                        _acts = a;
                        await Commits(a);
                        await Says(Of("k", "outcome", "g", G, "a", a, "code", "done", "rev", Rev));
                        break;
                }
            }

            string _whose;
            /// <summary>Whose seat it is, as the service names them.</summary>
            public string Whose => _whose;

            public Task Commits(long? act = null)
            {
                Rev++;
                var said = Of("k", "commit", "g", G, "prev", Rev - 1, "rev", Rev, "tick", Rev, "acts", act.HasValue ? new List<object> { act.Value } : new List<object>(), "changes", new List<object>(), "events", new List<object>());
                lock (_kept) _kept.Add(said);
                return Says(said);
            }

            public void Dispose()
            {
                _over = true;
                _socket.Abort();
                _http.Dispose();
            }
        }

        // ------------------------------------------------------------------ the QR code on the Mac's screen

        /// <summary>The text of a QR code of version 5 at level M in alphanumeric mode, from its modules and with nothing put right: what a camera would read.</summary>
        static string Read(string[] rows)
        {
            const int size = 37;
            Assert.AreEqual(size, rows.Length);
            bool Dark(int y, int x) => rows[y][x] == '1';
            bool Taken(int y, int x) => y == 6 || x == 6 || y < 9 && (x < 9 || x >= size - 8) || y >= size - 8 && x < 9 || y >= 28 && y <= 32 && x >= 28 && x <= 32;
            int format = 0;
            for (int x = 0; x < 6; x++) format = format << 1 | (Dark(8, x) ? 1 : 0);
            format ^= 0b101010;         // the first six bits of the mask that lies over it: level, mask, and one of the check
            Assert.AreEqual(0, format >> 4, "it is not of level M");
            int mask = format >> 1 & 7;
            bool Masked(int y, int x)
            {
                switch (mask)
                {
                    case 0: return (y + x) % 2 == 0;
                    case 1: return y % 2 == 0;
                    case 2: return x % 3 == 0;
                    case 3: return (y + x) % 3 == 0;
                    case 4: return (y / 2 + x / 3) % 2 == 0;
                    case 5: return y * x % 2 + y * x % 3 == 0;
                    case 6: return (y * x % 2 + y * x % 3) % 2 == 0;
                    default: return ((y + x) % 2 + y * x % 3) % 2 == 0;
                }
            }
            var bits = new List<bool>();
            bool up = true;
            for (int right = size - 1; right > 0; right -= 2)
            {
                if (right == 6) right--;
                for (int i = 0; i < size; i++)
                    for (int x = right; x > right - 2; x--)
                    {
                        int y = up ? size - 1 - i : i;
                        if (!Taken(y, x)) bits.Add(Dark(y, x) != Masked(y, x));
                    }
                up = !up;
            }
            int Byte(int at) { int value = 0; for (int i = 0; i < 8; i++) value = value << 1 | (bits[8 * at + i] ? 1 : 0); return value; }
            // two blocks of 43 bytes, one from each in turn
            var data = new List<bool>();
            for (int block = 0; block < 2; block++)
                for (int i = 0; i < 43; i++) { int value = Byte(2 * i + block); for (int k = 7; k >= 0; k--) data.Add((value >> k & 1) == 1); }
            int at_ = 0;
            int Take(int many) { int value = 0; while (many-- > 0) value = value << 1 | (data[at_++] ? 1 : 0); return value; }
            Assert.AreEqual(0b0010, Take(4), "it is not alphanumeric");
            const string letters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
            int count = Take(9);
            var text = new StringBuilder();
            for (; count > 1; count -= 2) { int two = Take(11); text.Append(letters[two / 45]).Append(letters[two % 45]); }
            if (count == 1) text.Append(letters[Take(6)]);
            return text.ToString();
        }

        // ------------------------------------------------------------------ the headset

        sealed class Shown : IReplica
        {
            public long Rev;
            public int Wholes, Lines;
            public void Whole(HostedSnapshot snapshot, Action<bool> then) { Wholes++; Lines = snapshot.Lines.Count(each => each == '\n'); Rev = snapshot.Rev; then(true); }
            public void Commit(HostedCommit commit) { Assert.AreEqual(Rev + 1, commit.Rev); Rev = commit.Rev; }
            public void Moves(HostedMotion motion) { }
            public void Came(HostedAct act) { }
            public void Gone() { }
        }

        /// <summary>What the headset is told, on its way to what shows it: so that a test can say which commits there were.</summary>
        sealed class Overheard : IReplica
        {
            readonly IReplica _to;
            readonly List<HostedCommit> _commits;
            public Overheard(IReplica to, List<HostedCommit> commits) { (_to, _commits) = (to, commits); }
            public void Whole(HostedSnapshot snapshot, Action<bool> then) => _to.Whole(snapshot, then);
            public void Commit(HostedCommit commit) { _commits.Add(commit); _to.Commit(commit); }
            public void Moves(HostedMotion motion) => _to.Moves(motion);
            public void Came(HostedAct act) => _to.Came(act);
            public void Gone() => _to.Gone();
        }

        readonly List<HostedCommit> _commits = new List<HostedCommit>();

        MacLink _link;
        Shown _shown;
        Reach _reach;
        Wearer _wearer;
        HostService _service;
        ServiceDoor _door;
        string _token, _folder;
        World _world;
        HostWorld _real;
        Follower _follower;
        PlayAlong _along;       // what the headset shows of a friend's
        Nearby _nearby;
        readonly ConcurrentQueue<Action> _main = new ConcurrentQueue<Action>();

        /// <summary>However the run went, the service it started is gone after it.</summary>
        [TearDown]
        public void End()
        {
            _commits.Clear();       // (all of these are of one object: the next would find what this one heard)
            if (_service == null) return;
            _link?.Dispose();
            while (_main.TryDequeue(out Action cleanup)) cleanup();
            _nearby?.Dispose();
            _world?.Dispose();
            _follower?.Dispose();
            if (_real != null) _real.End();
            _service.End();
            double until = Time.realtimeSinceStartupAsDouble + 10.0;
            while (!_service.Gone && Time.realtimeSinceStartupAsDouble < until) { _service.Tick(Time.realtimeSinceStartupAsDouble); Thread.Sleep(20); }
            if (!_service.Gone) _service.EndNow();
            if (Environment.GetEnvironmentVariable("CHECK_OUT") is string kept && Directory.Exists(_folder))
            {
                string to = Path.Combine(kept, "traces", TestContext.CurrentContext.Test.Name);
                if (Directory.Exists(to)) Directory.Delete(to, true);
                Directory.CreateDirectory(to);
                foreach (string each in Directory.GetFiles(_folder, "trace-*.ndjson", SearchOption.AllDirectories)) File.Copy(each, Path.Combine(to, Path.GetFileName(each)));
            }
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
            _link = null;
            _nearby = null;
            _world = null;
            _follower = null;
            _along = null;
            _real = null;
            _service = null;
        }

        /// <summary>The app, opened with what it has kept. (With the one before that goes what it searched with.)</summary>
        void Opens(string folder, Nearby nearby, bool noWebSocket = false, IReplica shown = null, IHostedSaveDisk saveDisk = null)
        {
            _link?.Dispose();
            _shown = new Shown();
            var keep = new HostedKeep(Path.Combine(folder, "headset"), "1.0.0-run");
            var trace = new HeadsetTrace(Path.Combine(folder, "headset", "logs"), "1.0.0-run", () => HostedClock.Now);
            _link = new MacLink(HeadsetSelf.Here(keep.Label), keep, new Overheard(shown ?? _shown, _commits), nearby, trace, null, (by, reach) =>
            {
                _reach = reach;
                if (by == CarrierKind.WebSocket) return noWebSocket ? Task.FromException<ICarrier>(new CarrierFailure("tls_failed", true)) : WebSocketCarrier.Open(reach);
                return SpareCarrier.Open(reach, _main.Enqueue);
            }, saveDisk: saveDisk);
        }

        IEnumerator Until(Func<bool> done, string what, double seconds = 15.0)
        {
            double until = Time.realtimeSinceStartupAsDouble + seconds;
            while (true)
            {
                _service.Tick(Time.realtimeSinceStartupAsDouble);
                while (_main.TryDequeue(out Action does)) does();
                if (_follower != null && _follower.World != null) _follower.World.Shows();
                if (_play != null) _wearer = _play.Wearing(true, true, true, true, true);
                _link?.Tick(_wearer);
                if (_follower != null) Follows();
                _along?.Tick(PlayAlong.Passed);
                if (done()) yield break;
                Assert.Less(Time.realtimeSinceStartupAsDouble, until, what + ". The link is " + _link?.State + ", " + _link?.Trouble?.Code);
                yield return null;
            }
        }

        IEnumerator Until(LinkState state) => Until(() => _link.State == state, "it is not " + state);

        Dictionary<string, object> _said;

        IEnumerator Asks(string path, string body = null)
        {
            ServiceAnswer? answer = null;
            _door.Ask(path, body != null, body, 10f, said => answer = said);
            yield return Until(() => answer != null, path);
            Assert.IsTrue(answer.Value.Good, path + ": " + answer.Value.Status);
            _said = answer.Value.Said;
        }

        static void Note(string what) => TestContext.WriteLine(what);

        /// <summary>The service runs, its door is open on this computer's own address, and there is a world. `program`: another way to start it, made in the folder of the test.</summary>
        IEnumerator Begins(bool small = true, Func<string, string> program = null)
        {
            string folder = _folder = Path.Combine(Path.GetTempPath(), "imaginevr hosted run " + Guid.NewGuid().ToString("N"));
            string starts = program?.Invoke(folder) ?? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "scripts", "service.sh"));
            _wearer = Hosted.Wearing();
            _service = HostService.OfThisMac();
            _service.Start = hello => new ServiceProcess(starts, hello);
            _service.Data = Path.Combine(folder, "service");
            _service.Door = (port, secret) => { _token = secret; return _door = new ServiceDoor(port, secret); };
            yield return Until(() => _service.Runs, "the service does not run", 60.0);
            string address = Addresses.Own().FirstOrDefault();
            Assert.IsNotNull(address, "this computer is on no network at home");
            yield return Asks("/control/room/open", MiniJson.Serialize(new Dictionary<string, object> { ["address"] = address, ["port"] = 0 }));
            yield return Asks("/control/room");
            _mac = new FoundMac { Alias = _said.Text("alias"), Address = address, Port = (int)_said.Number("port") };
            if (!small) yield break;
            _world = new World(_service.World, _token);
            yield return Until(() => _world.Here || _world.Fault != null, "the world is not let in");
            Assert.IsNull(_world.Fault);
            Note("ClientWebSocket reaches the way in for the world, with its header");
        }

        /// <summary>That, by a voice of this Mac, as a headset would send it.</summary>
        byte[] Spoken(string words)
        {
            string file = Path.Combine(_folder, "spoken.wav");
            using (var says = System.Diagnostics.Process.Start("/usr/bin/say", "-o \"" + file + "\" --file-format=WAVE --data-format=LEI16@16000 \"" + words + "\"")) says.WaitForExit();
            byte[] all = File.ReadAllBytes(file);
            int at = 12;
            while (System.Text.Encoding.ASCII.GetString(all, at, 4) != "data") at += 8 + BitConverter.ToInt32(all, at + 4);
            var samples = new float[BitConverter.ToInt32(all, at + 4) / 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(all, at + 8 + 2 * i) / 32768f;
            return Voice.EncodeWav(samples, 1, 16000);
        }

        IEnumerator SendsOneWishAndOneTestAndStopsBeforeAnyProvider()
        {
            var notices = new List<WishNotice>();
            _link.WishChanged += notices.Add;
            string request = _link.Wish("A scripted test wish");
            Assert.IsNotNull(request);
            yield return Until(() => notices.Any(each => each.Request == request && each.State == "heard"), "the wish was not admitted");
            _link.StopWishes();
            yield return Until(() => notices.Any(each => each.Request == request && each.State == "stopped"), "the wish did not stop");
            Assert.AreEqual(false, notices.Single(each => each.Request == request && each.State == "stopped").MayHaveCost);

            // what somebody says to try their microphone (#186) is taken as well, told apart from their wishes, and let go of
            var tried = new List<WishNotice>();
            _link.Tried += tried.Add;
            int told = notices.Count;
            Assert.IsTrue(_link.CanTry, "this Mac doesn't say that it can");
            request = _link.Try(Voice.EncodeWav(new float[16000], 1, 16000));
            yield return Until(() => tried.Any(each => each.Request == request && each.State == "heard"), "the test of a microphone was not taken: " + tried.LastOrDefault()?.Code);
            _link.Drop(request);
            yield return Until(() => tried.Any(each => each.Request == request && each.Final), "it was not let go of");
            Assert.AreEqual(("stopped", (bool?)false, told), (tried.Last().State, tried.Last().MayHaveCost, notices.Count));
            _link.Tried -= tried.Add;
            _link.WishChanged -= notices.Add;
        }

        FoundMac _mac;

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator AHeadsetFindsTheRealServicePairsPlaysAndComesBack()
        {
            yield return Begins();
            string folder = _folder, alias = _mac.Alias;
            World world = _world;

            // found
            Nearby nearby = _nearby = new Nearby();
            Opens(folder, nearby);
            nearby.Search(this, true);
            yield return Until(() => nearby.Macs.Any(each => each.Alias == alias) || nearby.Trouble != null, "nothing came of the search");
            yield return Asks("/control/room");
            Note("advertised: " + _said.Text("advertised") + ", found: " + nearby.Macs.Count + ", trouble: " + nearby.Trouble);
            FoundMac found = nearby.Macs.FirstOrDefault(each => each.Alias == alias);
            Assert.IsNotNull(found, "it is not found");
            Assert.AreEqual((_mac.Address, _mac.Port, true), (found.Address, found.Port, found.Speaks));

            // paired by the digits
            yield return Asks("/control/pairing/open", "{}");
            string code = _said.Text("code");
            _link.Choose(found);
            yield return Until(LinkState.WantsCode);
            Assert.AreEqual(alias, _link.Alias);
            yield return Asks("/control/pairing");
            CollectionAssert.Contains((List<object>)_said.Get("asking"), _link.Label);
            string wrong = code == "111111" ? "222222" : "111111";
            _link.Type(wrong);
            yield return Until(() => _link.Trouble?.Code == "wrong_code" && _link.State == LinkState.WantsCode, "a wrong code was not told");
            yield return Asks("/control/pairing");
            Assert.AreNotEqual(code, _said.Text("code"), "the Mac still shows a code of which somebody may know a part");
            _link.Type(_said.Text("code"));
            yield return Until(LinkState.Lobby);
            _link.Remember();
            yield return Until(() => _link.Remembered == true, "it is not remembered");
            Note("paired by the six digits, after a wrong code; remembered");

            // in the world
            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.AreEqual((1, 5001), (_shown.Wholes, _shown.Lines));
            yield return SendsOneWishAndOneTestAndStopsBeforeAnyProvider();
            Task commits = world.Commits();
            yield return Until(() => _shown.Rev == 1, "no commit came");
            HostedAct act = _link.Act("grab", new Dictionary<string, object> { ["hand"] = "r", ["i"] = 1007 });
            yield return Until(() => act.Code == "done" && _shown.Rev == act.Rev, "no outcome");
            yield return Until(() => world.Poses > 5 && world.Leases > 2, "no poses, or no lease");
            Note("a world of " + _shown.Lines + " lines, a commit, an action and its outcome, poses");

            // the line breaks
            _reach.Stop();
            yield return Until(() => _link.State != LinkState.Playing, "nobody noticed");
            yield return world.Commits() is Task late ? Until(() => late.IsCompleted, "a commit") : null;
            yield return Until(LinkState.Playing);
            Assert.AreEqual(1, _shown.Wholes, "it was sent all of it again");
            Note("the line was cut, and it is back where it was, at revision " + _shown.Rev);

            // taken off and put on again: the connection holds
            _wearer.Ready = false;
            yield return Until(LinkState.Paused);
            _wearer.Ready = true;
            yield return Until(LinkState.Playing);
            Reach before = _reach;
            double on = Time.realtimeSinceStartupAsDouble;
            yield return Until(() => Time.realtimeSinceStartupAsDouble - on > 7.0, "", 10.0);
            Assert.AreEqual(LinkState.Playing, _link.State);
            Assert.AreSame(before, _reach, "it had to connect again");
            Note("taken off and put on again on the same connection");

            // the app is closed and opened again
            Opens(folder, null);
            KnownMac known = _link.Known.Single();
            _link.Join(known);
            yield return Until(LinkState.Playing, 20.0);
            act = _link.Act("release", new Dictionary<string, object> { ["hand"] = "r", ["i"] = 1007 });
            yield return Until(() => act.Code == "done", "no outcome after the app was opened anew");
            Note("the app was opened again and is in the world by itself; its first action got number " + act.Number);
            _link.Leave();
            yield return Until(LinkState.Idle);
            Assert.IsNull(_link.Trouble);

            // paired by the QR code
            yield return Until(() => world.State == "waiting", "the room is not free");
            yield return Asks("/control/pairing/open", "{}");
            string text = Read(((List<object>)_said.Get("qr")).Cast<string>().ToArray());
            Assert.IsTrue(_link.Scan(text));
            yield return Until(LinkState.WantsYes);
            _link.Confirm();
            yield return Until(LinkState.Lobby);
            _link.Leave();
            yield return Until(LinkState.Idle);
            _link.Scan(text + "A");
            Assert.AreEqual("bad_qr", _link.Trouble.Code);
            Note("paired by the text of the QR code");

            // forgotten by the Mac
            bool forgotten = false;         // (it answers with a list, which the app's door has no way to tell yet)
            _door.Ask("/control/devices/forget", true, MiniJson.Serialize(new Dictionary<string, object> { ["device"] = known.Device }), 10f, _ => forgotten = true);
            yield return Until(() => forgotten, "no answer");
            _link.Join(known);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("unknown_device", _link.Trouble.Code);
            yield return Until(() => _link.Known.Count == 0, "the headset still knows a Mac that doesn't know it");

            // and when the door is shut nobody finds it any more
            nearby = _nearby = new Nearby();
            nearby.Search(this, true);
            yield return Until(() => nearby.Macs.Any(each => each.Alias == alias), "it is not found again");
            yield return Asks("/control/room/close", "{}");
            yield return Until(() => nearby.Macs.All(each => each.Alias != alias), "it is still found", 12.0);
            Note("the door is shut, and it is not found any more");
        }

        /// <summary>The same Mac for a headset that can't have a WebSocket: all of it goes by the spare.</summary>
        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator ByTheSpareItPairsPlaysAndComesBackToTheSameSeat()
        {
            yield return Begins();
            Opens(_folder, null, noWebSocket: true);
            yield return Asks("/control/pairing/open", "{}");
            string code = _said.Text("code");
            _link.Choose(_mac);
            yield return Until(() => _link.State == LinkState.WantsCode || _link.State == LinkState.Idle, "nothing came of it");
            Assert.AreEqual((LinkState.WantsCode, (string)null), (_link.State, _link.Trouble?.Code), "it was not greeted by the spare");
            Assert.AreEqual((CarrierKind.Spare, "tls_failed"), _link.Carrier);
            _link.Type(code);
            yield return Until(LinkState.Lobby);
            Note("by the spare: paired by the six digits");

            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.AreEqual((1, 5001), (_shown.Wholes, _shown.Lines));
            yield return SendsOneWishAndOneTestAndStopsBeforeAnyProvider();
            HostedAct act = _link.Act("grab", new Dictionary<string, object> { ["hand"] = "r", ["i"] = 1007 });
            yield return Until(() => act.Code == "done" && _shown.Rev == act.Rev, "no outcome");
            int posed = _world.Poses;
            double on = Time.realtimeSinceStartupAsDouble;
            yield return Until(() => Time.realtimeSinceStartupAsDouble - on > 5.0, "", 10.0);
            Assert.AreEqual(LinkState.Playing, _link.State);
            Assert.Greater(_world.Poses, posed, "no poses");
            Note("by the spare: a world, an action and its outcome, and " + ((_world.Poses - posed) / 5.0).ToString("0.0") + " poses a second");

            // the line breaks, and the seat is the same
            string whose = _world.Whose;
            Reach before = _reach;
            before.Stop();
            yield return Until(LinkState.Paused);
            yield return Until(LinkState.Playing);
            Assert.AreNotSame(before, _reach);
            Assert.AreEqual((whose, 1), (_world.Whose, _shown.Wholes), "it is somebody else there, or was sent all of it again");
            act = _link.Act("release", new Dictionary<string, object> { ["hand"] = "r", ["i"] = 1007 });
            yield return Until(() => act.Code == "done" && _shown.Rev == act.Rev, "no outcome after it came back");
            Assert.AreEqual((2L, CarrierKind.Spare), (act.Number, _link.Carrier.By));
            Note("by the spare: the line was cut, and it is back in the same seat");
            _link.Leave();
            yield return Until(LinkState.Idle);
            Assert.IsNull(_link.Trouble);
        }

        // ------------------------------------------------------------------ the real worlds of both

        ImagineVR.World Make()
        {
            ImagineVR.World world = new GameObject("TheHeadsetsWorld").AddComponent<ImagineVR.World>();
            world.Init(null, null);
            world.Roads = new RoadSystem(world);
            return world;
        }

        void Follows()
        {
            if (_play != null) _play.Tick(Time.unscaledDeltaTime, _link != null && _link.State == LinkState.Playing);
            else _follower.Tick(Time.unscaledDeltaTime);
            if (_real != null) _real.World.Shows();
            // both are in one scene, where the headset's would stand in the way of the Mac's
            foreach (ImagineVR.World world in UnityEngine.Object.FindObjectsByType<ImagineVR.World>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (_real == null || world != _real.World) foreach (Collider c in world.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            // and so would the Mac's image of whoever wears it: its hands are where theirs are, and would push them along for ever
            if (_rig != null && _real != null && _real.Authority.Wearer != null)
                foreach (Collider mine in _rig.GetComponentsInChildren<Collider>(true)) foreach (Collider its in _real.Authority.Wearer.GetComponentsInChildren<Collider>(true)) Physics.IgnoreCollision(mine, its);
            // (but for the toy car, which only a hand finds, and only here)
            if (_follower.Rover != null) _follower.Rover.Prop.GetComponent<Collider>().enabled = true;
        }

        IEnumerator Same(string when)
        {
            string differ = "no world";
            double until = Time.realtimeSinceStartupAsDouble + 15.0;
            yield return Until(() =>
            {
                if (_follower.World != null) differ = Followed.Differ(_real.World, _follower.World, _real.Authority.Tick, _follower.Clock);
                return differ == "" || Time.realtimeSinceStartupAsDouble > until;
            }, "", 20.0);
            if (differ != "") Assert.Fail(when + "\n" + differ);
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator TheBallGoesThroughTheGoalOnceInTheMacsWorldAndInTheOneTheHeadsetShows([Values(false, true)] bool spare)
        {
            yield return Begins(small: false);
            _real = HostWorld.Of(null, _service.Speaks);
            ImagineVR.World mac = _real.World;
            yield return Until(() => _real.Connected && _real.RoomState == "waiting", "the world is not let in");
            _follower = new Follower(Make);
            Opens(_folder, null, spare, _follower);
            yield return Asks("/control/pairing/open", "{}");
            string code = _said.Text("code");
            _link.Choose(_mac);
            yield return Until(LinkState.WantsCode);
            _link.Type(code);
            yield return Until(LinkState.Lobby);
            _link.Remember();
            yield return Until(() => _link.Remembered == true, "it is not remembered");
            Assert.AreEqual(0, _real.Authority.Tick, "it went on before they were in it");
            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.AreEqual(spare ? CarrierKind.Spare : CarrierKind.WebSocket, _link.Carrier.By);

            // what a wish would play, without anybody being asked for one
            int line = 0;
            foreach (string each in OwnWorld.Goal)
            {
                yield return Until(() => _real.Authority.Stands, "the ground is not made");
                Assert.IsTrue(Statement.TryParse(each.Replace('\'', '"'), out Statement s), each);
                _real.Authority.Play(s, OwnWorld.Wish, ++line);
            }
            yield return Same("when it is built");
            ImagineVR.World shown = _follower.World;
            Note("a place of " + mac.Objects.Groups.Count + " groups, the same in both, at revision " + _real.Authority.Revision);

            // somebody tries their microphone (#186): what they said goes all the way through the Mac's world, comes back as words, and leaves nothing there
            var tried = new List<WishNotice>();
            _link.Tried += tried.Add;
            yield return Until(() => _link.CanTry, "the microphone panel is not ready", 20.0);
            string test = _link.Try(Spoken("Build a small red boat."));
            Assert.IsNotNull(test, "the microphone trial was not sent");
            yield return Until(() => tried.Any(each => each.Request == test && each.Final), "the Mac never said what it heard", 30.0);
            string heard = tried.Select(each => each.Line.Text("text")).LastOrDefault(each => !string.IsNullOrEmpty(each));
            Note("tried the microphone: " + tried.Last().State + ", " + tried.Last().Code + ", " + heard);
            Assert.AreEqual(false, tried.Last().MayHaveCost);
            if (tried.Last().Code != "speech_not_ready")        // (as it is where the files for speech are missing)
            {
                Assert.AreEqual(("stopped", "check"), (tried.Last().State, tried.Last().Code));
                StringAssert.Contains("red boat", heard);
            }
            yield return Same("after somebody tried their microphone");

            // and a wish of theirs is shown before it is built (#185). It waits here, is sent once when they say so, and is no draft any more when it is let go of
            var told = new List<WishNotice>();
            _link.WishChanged += told.Add;
            _link.ChecksWords = true;
            foreach (bool yes in new[] { false, true })
            {
                yield return Until(() => _link.CanTry, "the room is not ready for checked speech", 20.0);
                string said = _link.Wish(Spoken("Build a small red boat."));
                Assert.IsNotNull(said, "the recording was not sent");
                yield return Until(() => told.Any(each => each.Request == said && each.Final), "the Mac never said what it heard", 30.0);
                WishNotice end = told.Single(each => each.Request == said && each.Final);
                Note("said to be shown first: " + end.State + ", " + end.Code + ", " + _link.Draft?.Text);
                Assert.AreEqual(false, end.MayHaveCost);
                if (end.Code == "speech_not_ready") break;
                HostedDraft draft = _link.Draft;
                Assert.IsNotNull(draft, "the checked recording ended without a draft");
                Assert.AreEqual((said, "check", false), (draft.Request, end.Code, draft.Unsure));
                StringAssert.Contains("red boat", draft.Text);
                if (!yes)
                {
                    _link.LetGo(draft);
                    Assert.IsNull(_link.Build(draft));
                    continue;
                }
                string built = _link.Build(draft);
                Assert.IsNull(_link.Build(draft), "pressed twice");
                yield return Until(() => told.Any(each => each.Request == built && each.Final), "what they said yes to has no end", 30.0);
                WishNotice ended = told.Last(each => each.Request == built);
                Note("they said yes: " + ended.State + ", " + ended.Code);
                Assert.AreNotEqual("stale", ended.Code, "the Mac doesn't know it any more");
                Assert.AreEqual(false, ended.MayHaveCost, "there is no key here, and nobody is asked");
                Assert.IsNull(_link.Draft);
            }
            _link.ChecksWords = false;
            _link.WishChanged -= told.Add;
            yield return Same("after somebody was shown their words");

            Prop ball = mac.Props.All.Single(p => p.GroupId == "ball");
            _wearer.Rig = new Vector3(ball.transform.position.x, 0f, ball.transform.position.z);
            _wearer.Right.At = ball.transform.position - _wearer.Rig + Vector3.up * 0.06f;
            _wearer.Right.Turn = _wearer.Right.Points = Quaternion.Euler(0f, 180f, 0f);
            _wearer.Jump++;
            yield return Until(() => _real.Authority.Wearer.Is.Jump == _wearer.Jump, "the Mac did not hear the reach");
            Vector3 at = _wearer.Rig + _wearer.Right.At;
            Quaternion turn = _wearer.Right.Turn;
            var fields = new Dictionary<string, object>
            {
                ["hand"] = "r", ["i"] = (double)ball.Number, ["how"] = "touch", ["in"] = 0.0, ["jump"] = (double)_wearer.Jump,
                ["at"] = HostedState.Numbers(at.x, at.y, at.z, turn.x, turn.y, turn.z, turn.w)
            };
            double started = Time.realtimeSinceStartupAsDouble;
            HostedAct grab = _link.Act("grab", fields);
            Assert.IsNotNull(grab);
            yield return Until(() => grab.Code != null, "no grab outcome");
            Assert.AreEqual("done", grab.Code);
            Assert.IsTrue(ball.Held);
            Note("grab confirmation on " + _link.Carrier.By + ": " + Math.Round((Time.realtimeSinceStartupAsDouble - started) * 1000) + " ms");
            fields["thrown"] = true;
            fields["v"] = HostedState.Numbers(0, 0.85f, -7.5f);
            fields["spin"] = HostedState.Numbers(0, 0, 0);
            HostedAct release = _link.Act("release", fields);
            Assert.IsNotNull(release);
            yield return Until(() => release.Code != null, "no throw outcome");
            Assert.AreEqual("done", release.Code);
            Assert.IsFalse(ball.Held);
            bool Open(ImagineVR.World world) => HostedState.Doors(world).TryGetValue("way", out var door) && door.Open;
            object Score(ImagineVR.World world) => world.Play.Progress().Under("vars").Get("score");
            yield return Until(() => Equals(Score(mac), 1.0), "no goal");
            // the line breaks before the door opens: the world stands, and goes on where it was
            _reach.Stop();
            yield return Until(() => _link.State != LinkState.Playing, "nobody noticed");
            Assert.IsFalse(Open(mac), "precondition: the door is still to open");
            yield return Until(LinkState.Playing);
            yield return Until(() => Open(mac), "the door does not open");
            // (on this floor it would roll for minutes, and the headset sees it where it was a tenth of a second ago)
            ball.Body.linearVelocity = ball.Body.angularVelocity = Vector3.zero;
            yield return Same("after the goal");
            Assert.AreSame(shown, _follower.World, "it was sent all of it again");
            foreach (ImagineVR.World world in new[] { mac, shown })
            {
                Assert.AreEqual(1.0, Score(world));
                Assert.IsTrue(Open(world));
                Assert.AreEqual(1, world.Objects.Groups.Where(g => g.Id == "cup").Sum(g => g.Items.Count) + world.Props.All.Count(p => p.GroupId == "cup"));
            }
            Note("one goal, one door and one prize in both, with the line cut between them, at step " + _real.Authority.Tick);

            // the app is opened again, and has nothing of it
            _follower.Dispose();
            _follower = new Follower(Make);
            Opens(_folder, null, spare, _follower);
            _link.Join(_link.Known.Single());
            yield return Until(LinkState.Playing, 20.0);
            yield return Same("when the app was opened again");
            Assert.AreEqual(1.0, Score(_follower.World));
            Note("the app was opened again, and has the same world");

            yield return Until(() => _real.Authority.Wearer.Here, "the Mac does not see the wearer after reentry");
            HostedAct reset = _link.Act("reset", null);
            Assert.IsNotNull(reset);
            yield return Until(() => reset.Code != null, "no reset outcome");
            Assert.AreEqual("done", reset.Code);
            yield return Until(() => _real.Authority.Generation == 2 && _link.State == LinkState.Playing &&
                _follower.World != null && _follower.World != shown && !_follower.World.Props.All.Any(p => p.GroupId == "ball"), "reset did not show a new empty world");
            yield return Same("after reset");
            yield return RidesAndParks();

            // they leave, and nothing of it is shown any more. Another one comes with another headset, gets in, and there is nothing of theirs
            _link.Leave();
            yield return Until(LinkState.Idle);
            yield return Until(() => _follower.World == null, "it is still shown");      // (told in the frame after)
            _follower.Dispose();
            _follower = new Follower(Make);
            Opens(Path.Combine(_folder, "another"), null, spare, _follower);
            Assert.AreEqual(0, _link.Known.Count);
            yield return Until(() => _real.RoomState == "waiting", "the seat is not free");
            yield return Asks("/control/pairing/open", "{}");
            code = _said.Text("code");
            _link.Choose(_mac);
            yield return Until(LinkState.WantsCode);
            _link.Type(code);
            yield return Until(LinkState.Lobby);
            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.IsTrue(mac == null, "the world of the one before is still there");
            foreach (ImagineVR.World world in new[] { _real.World, _follower.World })
                Assert.AreEqual((0, 0, 0), (world.Objects.Groups.Count, world.Props.All.Count, world.Play.Progress().Under("vars").Count));
            Note("another one is in, and has an empty place");
        }

        IEnumerator Until(LinkState state, double seconds) => Until(() => _link.State == state, "it is not " + state, seconds);

        [Test]
        public void TheQrCodeOfTheMacIsReadHereAsACameraWould()
        {
            // made by the library that the service has, for a text of the examples
            string[] rows = File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "HostedQr.txt"));
            Assert.AreEqual(Hosted.Shared("hosted-pairing").Each("qr").First().Text("text"), Read(rows));
        }

        IEnumerator RidesAndParks()
        {
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"asset\":\"golf_cart\",\"id\":\"cart\",\"at\":[5,0,8]}", out Statement line));
            _real.Authority.Play(line, OwnWorld.Wish, 1);
            yield return Same("with a parked cart");
            Placement cart = _real.World.Objects.Get("cart").Items.Single();
            Vector3 reach = cart.Position + Vector3.up * 0.6f - Vector3.forward * 2f;
            _wearer.Rig = new Vector3(reach.x, 0f, reach.z - 0.3f);
            _wearer.Right.At = reach - _wearer.Rig;
            _wearer.Right.Turn = _wearer.Right.Points = Quaternion.identity;
            _wearer.Jump++;
            yield return Until(() => _real.Authority.Wearer.Is.Jump == _wearer.Jump, "no fresh reach for the cart");
            var fields = Hosted.Said("hand", "r", "i", cart.Number, "in", 0, "jump", _wearer.Jump,
                "at", HostedState.Numbers(reach.x, reach.y, reach.z, 0, 0, 0, 1));
            HostedAct on = _link.Act("board", fields);
            Assert.IsNotNull(on);
            yield return Until(() => on.Code != null && _follower.Riding?.I == cart.Number, "boarding did not reach both worlds");
            Assert.AreEqual("done", on.Code);

            Vector3 start = _real.World.Vehicle.transform.position;
            _wearer.In = cart.Number;
            _wearer.Rig = _follower.Riding.Value.Seat;
            _wearer.Right.At = new Vector3(0.25f, 1.1f, 0.3f);
            _wearer.Left = _wearer.Right;
            _wearer.Right.Trigger = 1f;
            _wearer.Jump++;
            yield return Until(() => Vector3.Distance(start, _real.World.Vehicle.transform.position) > 1f, "the cart did not drive");
            Vector3 hand = _wearer.Rig + _wearer.Right.At;
            fields = Hosted.Said("hand", "r", "i", null, "in", cart.Number, "jump", _wearer.Jump,
                "at", HostedState.Numbers(hand.x, hand.y, hand.z, 0, 0, 0, 1));
            HostedAct off = _link.Act("board", fields);
            Assert.IsNotNull(off);
            yield return Until(() => off.Code != null && !_follower.Riding.HasValue, "parking did not reach both worlds");
            Assert.AreEqual("done", off.Code);
            _wearer.In = 0;
            _wearer.Rig = _real.Authority.Wearer.transform.position;
            _wearer.Right.Trigger = 0f;
            _wearer.Jump++;
            yield return Same("the same cart is parked");
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator SavesReconnectsLoadsAndRevokesWatchOverTheRealService([Values(false, true)] bool spare)
        {
            yield return Begins(small: false);
            _real = HostWorld.Of(null, _service.Speaks);
            ImagineVR.World mac = _real.World;
            yield return Until(() => _real.Connected && _real.RoomState == "waiting", "the world is not let in");

            string saveFolder = Path.Combine(_folder, "saves");
            Directory.CreateDirectory(saveFolder);
            var saveDisk = new HostedSaveDisk(saveFolder);
            _follower = new Follower(Make);
            Opens(_folder, null, spare, _follower, saveDisk);
            var notices = new List<(string Name, string Code)>();
            _link.SaveChanged += (name, code) => notices.Add((name, code));

            yield return Asks("/control/pairing/open", "{}");
            string code = _said.Text("code");
            _link.Choose(_mac);
            yield return Until(LinkState.WantsCode);
            _link.Type(code);
            yield return Until(LinkState.Lobby);
            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.IsFalse(_real.Watch.Watch, "Watch must default to Host only");
            Assert.IsNull(_real.Spectator, "no spectator camera before consent");

            int line = 0;
            foreach (string each in OwnWorld.Goal)
            {
                yield return Until(() => _real.Authority.Stands, "the ground is not made");
                Assert.IsTrue(Statement.TryParse(each.Replace('\'', '"'), out Statement s), each);
                _real.Authority.Play(s, OwnWorld.Wish, ++line);
            }
            yield return Same("when it is built");

            _link.SetWatch(true, true, false);
            yield return Until(() => _real.Watch.Watch && _real.Watch.Help && !_real.Watch.Mischief && _real.Spectator != null, "Watch grant did not reach HostWorld");
            SpectatorCamera live = _real.Spectator;
            Assert.AreEqual(SpectatorCamera.ViewMode.Eyes, live.Mode);
            live.SetVisible(true);
            Assert.IsNotNull(live.Texture);

            Prop ball = mac.Props.All.Single(p => p.GroupId == "ball");
            _wearer.Rig = new Vector3(ball.transform.position.x, 0f, ball.transform.position.z);
            _wearer.Right.At = ball.transform.position - _wearer.Rig + Vector3.up * 0.06f;
            _wearer.Right.Turn = _wearer.Right.Points = Quaternion.Euler(0f, 180f, 0f);
            _wearer.Jump++;
            yield return Until(() => _real.Authority.Wearer.Is.Jump == _wearer.Jump, "the Mac did not hear the reach");
            Vector3 at = _wearer.Rig + _wearer.Right.At;
            Quaternion turn = _wearer.Right.Turn;
            yield return Until(() => Vector3.Distance(live.transform.position, _real.Authority.Wearer.Head.position) < 0.01f,
                "the live eye camera did not take the incoming pose");
            var fields = new Dictionary<string, object>
            {
                ["hand"] = "r", ["i"] = (double)ball.Number, ["how"] = "touch", ["in"] = 0.0, ["jump"] = (double)_wearer.Jump,
                ["at"] = HostedState.Numbers(at.x, at.y, at.z, turn.x, turn.y, turn.z, turn.w)
            };
            HostedAct grab = _link.Act("grab", fields);
            Assert.IsNotNull(grab);
            yield return Until(() => grab.Code != null, "no grab outcome");
            Assert.AreEqual("done", grab.Code);
            fields["thrown"] = true;
            fields["v"] = HostedState.Numbers(0, 0.85f, -7.5f);
            fields["spin"] = HostedState.Numbers(0, 0, 0);
            HostedAct release = _link.Act("release", fields);
            Assert.IsNotNull(release);
            yield return Until(() => release.Code != null, "no throw outcome");
            Assert.AreEqual("done", release.Code);

            bool Open(ImagineVR.World world) => HostedState.Doors(world).TryGetValue("way", out var door) && door.Open;
            object Score(ImagineVR.World world) => world.Play.Progress().Under("vars").Get("score");
            int Cups(ImagineVR.World world) => world.Objects.Groups.Where(g => g.Id == "cup").Sum(g => g.Items.Count) + world.Props.All.Count(p => p.GroupId == "cup");
            yield return Until(() => Equals(Score(mac), 1.0) && Open(mac), "goal and delayed door did not finish");
            ball.Body.linearVelocity = ball.Body.angularVelocity = Vector3.zero;
            yield return Same("after goal and door");

            long rev = _real.Authority.Revision;
            live.SetMode(SpectatorCamera.ViewMode.Follow);
            live.SetVisible(false);
            Assert.IsNull(live.Texture);
            Assert.AreEqual(rev, _real.Authority.Revision);
            CollectionAssert.AreEqual(new object[] { 1.0, true, 1 }, new object[] { Score(mac), Open(mac), Cups(mac) });
            live.SetVisible(true);
            Assert.IsNotNull(live.Texture);
            _link.ReturnToHostOnly();
            yield return Until(() => !_real.Watch.Watch && _real.Spectator == null, "the headset could not end Live view");
            Assert.IsTrue(live == null || live.Texture == null, "a revoked frame survived");
            Note("live eye pose, one goal, and active Watch revocation on " + _link.Carrier.By);
            _link.SetWatch(true, false, false);
            yield return Until(() => _real.Watch.Watch && _real.Spectator != null, "Watch re-grant failed before saving");

            Assert.IsNotNull(_link.SaveWorld("gate-b-real"));
            yield return Until(() => notices.Any(n => n.Code == "saved") && _link.LastSavedUtc != null, "save did not become durable", 25.0);
            string returnPath = _link.PathOf(_link.ReturnPoint);
            Assert.IsTrue(!string.IsNullOrEmpty(returnPath) && File.Exists(returnPath), "return point save file missing");
            Note("durable save confirmed on " + _link.Carrier.By + " at " + _link.ReturnPoint.Rev);

            // each kind of mark that the panel offers is one that the Mac takes
            _link.SetResearch(true);
            yield return Until(() => _link.ResearchEnabled && _link.ResearchVersion > 0, "nobody said that research is on");
            var marks = ((string Id, string Label)[])typeof(QuestLobby).GetField("FeedbackCategories", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            Assert.AreEqual(10, marks.Length);
            foreach (var mark in marks)
            {
                (bool Taken, string Said)? answer = null;
                _link.SendFeedback(mark.Id, null, null, (ok, message) => answer = (ok, message));
                yield return Until(() => answer != null, "no answer to a mark: " + mark.Id);
                Assert.AreEqual((true, "Feedback recorded."), answer.Value, mark.Id);
            }
            _link.DeleteResearch();
            yield return Until(() => _link.ResearchDeleted == true && !_link.ResearchEnabled, "nobody said that the research is gone");
            yield return Same("after marks and research");

            // Disconnect immediately revokes Watch and stays off across reconnect
            _reach.Stop();
            yield return Until(() => _link.State != LinkState.Playing && !_real.Watch.Watch && _real.Spectator == null, "Watch was not revoked on disconnect");
            yield return Until(LinkState.Playing);
            Assert.IsFalse(_real.Watch.Watch, "Watch must stay off after reconnect");
            Assert.IsNull(_real.Spectator);

            // Re-grant Watch, then load the saved world back over the real service
            _link.SetWatch(true, false, false);
            yield return Until(() => _real.Watch.Watch && _real.Spectator != null, "Watch re-grant failed");
            notices.Clear();
            Assert.IsNotNull(_link.BringWorld("gate-b-real"));
            yield return Until(() => _real.Authority.Generation >= 2 && _link.State == LinkState.Playing && _real.Authority.Stands &&
                notices.Any(n => n.Code == "loaded"), "bringing saved world did not complete", 30.0);
            Assert.IsFalse(_real.Watch.Watch, "Watch must be revoked on world replacement");
            Assert.IsNull(_real.Spectator);
            yield return Same("after loading saved world");
            foreach (ImagineVR.World world in new[] { mac, _follower.World })
            {
                Assert.AreEqual(1.0, Score(world), "score must persist without duplicate reward");
                Assert.IsTrue(Open(world), "door state must persist");
                Assert.AreEqual(1, Cups(world), "once-only prize must not duplicate");
            }
            Note("save -> disconnect -> reconnect -> load passed on " + _link.Carrier.By + " at gen " + _real.Authority.Generation);
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator WhatAFriendAtTheMacSendsIsSeenInBothAndTheWearerEndsIt([Values(false, true)] bool spare)
        {
            yield return Begins(small: false);
            _real = HostWorld.Of(null, _service.Speaks);
            yield return Until(() => _real.Connected && _real.RoomState == "waiting", "the world is not let in");
            _follower = new Follower(Make);
            Opens(_folder, null, spare, _follower);
            yield return Asks("/control/pairing/open", "{}");
            string code = _said.Text("code");
            _link.Choose(_mac);
            yield return Until(LinkState.WantsCode);
            _link.Type(code);
            yield return Until(LinkState.Lobby);
            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.AreEqual(spare ? CarrierKind.Spare : CarrierKind.WebSocket, _link.Carrier.By);
            int line = 0;
            foreach (string each in new[]
            {
                "{'op':'sky','preset':'morning','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.1}", "{'op':'spawn','id':'man','asset':'snowman','at':[-2,0,5]}",
                "{'op':'spawn','id':'ball','asset':'basketball','at':[3,0,5],'physics':true}"
            })
            {
                yield return Until(() => _real.Authority.Stands, "the ground is not made");
                Assert.IsTrue(Statement.TryParse(each.Replace('\'', '"'), out Statement s), each);
                _real.Authority.Play(s, OwnWorld.Wish, ++line);
            }
            yield return Same("when it is built");
            _along = new PlayAlong(_follower.World);
            _link.Sent += _along.Hears;
            Offers offers = _real.Offers;
            Assert.AreEqual("watch_off", offers.No(Effect.Ducks), "nobody has allowed anything");
            _link.SetWatch(true, true, true);
            yield return Until(() => offers.No(Effect.Ducks) == null && offers.No(Effect.Fireflies) == null, "the leave did not come");

            string Where(string kind, float x, float z, out Effect effect)
            {
                Places.Choice choice = _real.Places.Under(kind, new Ray(new Vector3(x, 6f, z), Vector3.down), 7);
                effect = new Effect { Kind = kind, Seed = 7, Ms = 15000, I = choice.I };
                effect.Points.AddRange(choice.Points);
                return choice.No;
            }
            IEnumerator Sends(string kind, float x, float z)
            {
                yield return Until(() => offers.Wait <= 0.0 && _real.Authority.Wearer.Here, "it never may");
                Assert.IsNull(Where(kind, x, z, out Effect effect), kind);
                Assert.IsNotNull(offers.Ask(effect, _real.Authority.Generation), kind);
                yield return Until(() => _real.Along.Count == 1 && _along.Count == 1, kind + " is not on show in both: " + offers.Last.State + " " + offers.Last.Why);
                (Effect here, Effect there) = (_real.Along.At(0), _along.At(0));
                Assert.AreEqual(MiniJson.Serialize(here.Said()), MiniJson.Serialize(there.Said()));
                float apart = Mathf.Abs(_real.Along.Left(here.Id) - _along.Left(there.Id));
                Note(kind + " on " + _link.Carrier.By + ": in both, " + Math.Round(apart * 1000) + " ms apart");
                Assert.Less(apart, 0.35f);
            }
            IEnumerator Ends(string why)
            {
                yield return Until(() => _real.Along.Count == 0 && _along.Count == 0, "it is still there");
                Assert.AreEqual((Offers.Stands.Over, why), (offers.Last.State, offers.Last.Why));
            }

            // the ball comes to rest first, which is told: from then on nothing happens in the world but what is sent
            long rev = -1;
            double still = 0.0;
            yield return Until(() =>
            {
                if (rev != _real.Authority.Revision) (rev, still) = (_real.Authority.Revision, Time.realtimeSinceStartupAsDouble);
                return Time.realtimeSinceStartupAsDouble - still > 4.0;
            }, "it never comes to rest");
            yield return Sends(Effect.Hat, -2f, 5f);
            Assert.AreEqual("cooldown", offers.No(Effect.Ducks));
            _link.Dismiss();
            yield return Until(() => _along.Count == 0, "they press it away", 0.1);
            yield return Ends("dismissed");

            yield return Sends(Effect.Ducks, 0f, 3.5f);
            _link.SetWatch(true, true, false);
            yield return Ends("revoked");
            Assert.AreEqual("mischief_off", offers.No(Effect.Ducks));
            yield return Sends(Effect.Fireflies, 1f, 9f);
            Assert.AreEqual(rev, _real.Authority.Revision, "none of it is anything that happened in the world");
            yield return Same("with fireflies in it");
            _link.SetWatch(false);
            yield return Ends("revoked");

            _link.SetWatch(true, true, true);
            yield return Until(() => offers.No(Effect.Hat) is null or "cooldown", "the leave did not come again");
            Prop ball = _real.World.Props.All.Single(p => p.GroupId == "ball");
            yield return Sends(Effect.Hat, ball.transform.position.x, ball.transform.position.z);
            _wearer.Rig = new Vector3(ball.transform.position.x, 0f, ball.transform.position.z);
            _wearer.Right.At = ball.transform.position - _wearer.Rig + Vector3.up * 0.06f;
            _wearer.Jump++;
            yield return Until(() => _real.Authority.Wearer.Is.Jump == _wearer.Jump, "the Mac did not hear the reach");
            Vector3 at = _wearer.Rig + _wearer.Right.At;
            HostedAct grab = _link.Act("grab", new Dictionary<string, object>
            {
                ["hand"] = "r", ["i"] = (double)ball.Number, ["how"] = "touch", ["in"] = 0.0, ["jump"] = (double)_wearer.Jump, ["at"] = HostedState.Numbers(at.x, at.y, at.z, 0, 0, 0, 1)
            });
            Assert.IsNotNull(grab);
            yield return Until(() => grab.Code != null, "no grab outcome");
            Assert.AreEqual("done", grab.Code);
            yield return Ends("held");

            yield return Sends(Effect.Ducks, 0f, 9f);
            HostedAct reset = _link.Act("reset", null);
            Assert.IsNotNull(reset);
            yield return Until(() => _real.Along.Count == 0 && _along.Count == 0, "it is still there in the new world");
            Assert.AreEqual((Offers.Stands.Over, "new_world"), (offers.Last.State, offers.Last.Why));
            yield return Until(() => _real.Authority.Generation == 2 && _link.State == LinkState.Playing, "no new world");
            yield return Until(() => offers.No(Effect.Ducks) != "not_playing", "the Mac was not told that they play again");
            Assert.AreEqual("watch_off", offers.No(Effect.Ducks), "a new world begins with nothing allowed");
            Note("dismissed, revoked twice, taken in a hand and a new world: each over in both on " + _link.Carrier.By);
        }
    }
}
