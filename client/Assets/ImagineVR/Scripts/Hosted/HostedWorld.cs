using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ImagineVR
{
    /// <summary>
    /// The Mac's headless authoritative connection to the local service (docs/hosted-play.md, "The lease" and "The turn"):
    /// owns one lease-gated WorldWishQueue over ws://127.0.0.1:&lt;worldPort&gt;/control/world and POST /v1/turn {"wish":true}.
    /// Creates no player rig, microphone, terminal or desktop input bindings.
    /// </summary>
    public sealed class HostedWorld : IDisposable
    {
        public const double RenewSeconds = 0.25, DefaultLeaseMs = 1000.0, SleepJumpSeconds = 1.0;

        readonly int _servicePort, _worldPort;
        readonly string _token, _capabilities;
        readonly Func<double> _monotonic, _wall;
        readonly Func<Statement, WorldWishQueue.Applied> _apply;
        readonly Func<string> _statements;
        readonly Func<long, string> _onWorld;
        readonly object _gate = new object();
        readonly WorldWishQueue _queue;
        readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        readonly HttpClient _http;
        readonly ClientWebSocket _socket = new ClientWebSocket();
        readonly Dictionary<string, CancellationTokenSource> _inFlight = new Dictionary<string, CancellationTokenSource>();
        readonly Dictionary<long, double> _renewSentAt = new Dictionary<long, double>();
        readonly ConcurrentQueue<Action> _errors = new ConcurrentQueue<Action>();
        readonly CancellationTokenSource _lifetime = new CancellationTokenSource();

        public readonly string Authority = Crypto.Hex(Crypto.Random(8));
        public string SessionId { get; private set; } = Guid.NewGuid().ToString("N");
        public string RoomState { get { lock (_gate) return _state; } }
        public string Participant { get { lock (_gate) return _participant; } }
        public bool Connected { get { lock (_gate) return _helloed; } }
        public bool HasLease => LeaseValid(_monotonic(), _wall());
        public long Generation { get { lock (_gate) return _g; } }
        public long Revision { get { lock (_gate) return _rev; } }

        long _e, _n, _renewN, _lastLeaseN, _g = 1, _rev, _serviceRev;
        string _state = "", _participant;
        bool _helloed, _disposed;
        double _leaseUntil = double.NegativeInfinity, _lastRenewAt = double.NegativeInfinity;
        double _lastMono, _lastWall;

        /// <summary>`onSnapshot` optionally returns an NDJSON snapshot ID when `prepare` requests one (wired by #280).</summary>
        public Func<bool, Task<string>> PrepareSnapshot;

        public HostedWorld(
            int servicePort,
            int worldPort,
            string token,
            Func<Statement, WorldWishQueue.Applied> apply,
            Func<string> statements = null,
            Func<double> monotonic = null,
            Func<double> wall = null,
            Func<long, string> onWorld = null,
            string capabilities = null)
        {
            if (string.IsNullOrEmpty(token)) throw new ArgumentException("missing service token", nameof(token));
            _servicePort = servicePort;
            _worldPort = worldPort;
            _token = token;
            _capabilities = capabilities ?? TurnClient.Capabilities;
            _apply = apply ?? throw new ArgumentNullException(nameof(apply));
            _statements = statements ?? (() => "");
            _monotonic = monotonic ?? (() => HostedClock.Now);
            _wall = wall ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
            _onWorld = onWorld;
            _lastMono = _monotonic();
            _lastWall = _wall();
            _http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
            _socket.Options.SetRequestHeader("X-App-Token", token);
            _queue = new WorldWishQueue(OnAsk, OnCut, OnRestore, OnTell, _apply);
        }

        public Task StartAsync() => Task.Run(RunAsync, _lifetime.Token);

        public void Tick()
        {
            double mono = _monotonic();
            double wall = _wall();
            bool lease;
            lock (_gate)
            {
                if (_disposed) return;
                // Unity/monotonic clocks pause during sleep; drop the lease immediately if wall time jumped ahead.
                if (wall - _lastWall - (mono - _lastMono) > SleepJumpSeconds) _leaseUntil = double.NegativeInfinity;
                _lastMono = mono;
                _lastWall = wall;
                lease = _state == "active" && mono < _leaseUntil;
                _queue.Lease(lease);
                _queue.Time(mono);
                _queue.Play();
            }
            if (_helloed && _state == "active" && mono - _lastRenewAt >= RenewSeconds) _ = SendRenewAsync(mono);
        }

        bool LeaseValid(double mono, double wall)
        {
            lock (_gate)
            {
                if (wall - _lastWall - (mono - _lastMono) > SleepJumpSeconds) _leaseUntil = double.NegativeInfinity;
                return _state == "active" && mono < _leaseUntil;
            }
        }

        async Task RunAsync()
        {
            var buffer = new byte[65536];
            try
            {
                await _socket.ConnectAsync(new Uri("ws://127.0.0.1:" + _worldPort + "/control/world"), _lifetime.Token).ConfigureAwait(false);
                await SendAsync(new Dictionary<string, object> { ["k"] = "hello", ["authority"] = Authority, ["g"] = _g, ["rev"] = _rev }).ConfigureAwait(false);
                while (!_lifetime.IsCancellationRequested)
                {
                    int length = 0;
                    WebSocketReceiveResult got;
                    do
                    {
                        got = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), _lifetime.Token).ConfigureAwait(false);
                        length += got.Count;
                    }
                    while (!got.EndOfMessage && length < buffer.Length);
                    if (got.MessageType == WebSocketMessageType.Close) return;
                    if (got.MessageType != WebSocketMessageType.Text) continue;
                    Dictionary<string, object> said = MiniJson.ParseObject(Encoding.UTF8.GetString(buffer, 0, length));
                    if (said != null) await HandleAsync(said).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { SessionLog.Write("hosted_world", "what", "socket_ended", "type", e.GetType().Name); }
            finally
            {
                lock (_gate)
                {
                    _helloed = false;
                    _leaseUntil = double.NegativeInfinity;
                    _queue.Lease(false);
                }
            }
        }

        async Task HandleAsync(Dictionary<string, object> said)
        {
            string kind = said.Text("k");
            switch (kind)
            {
                case "hello":
                    lock (_gate)
                    {
                        _helloed = true;
                        if (said.Number("rev") is double helloRev) _serviceRev = (long)helloRev;
                        _queue.Again();
                    }
                    break;
                case "lease":
                    lock (_gate)
                    {
                        long n = (long)(said.Number("n") ?? 0);
                        if (n <= _lastLeaseN || _state != "active") break;
                        _lastLeaseN = n;
                        if (_renewSentAt.TryGetValue(n, out double sentAt))
                        {
                            double forSeconds = (said.Number("for_ms") ?? DefaultLeaseMs) / 1000.0;
                            _leaseUntil = sentAt + forSeconds;
                            _renewSentAt.Remove(n);
                        }
                        if (said.Number("rev") is double leaseRev) _serviceRev = (long)leaseRev;
                        _queue.Lease(_monotonic() < _leaseUntil);
                    }
                    break;
                case "room":
                    lock (_gate)
                    {
                        string nextState = said.Text("state") ?? "";
                        string nextParticipant = said.Text("participant");
                        if (said.Number("e") is double e) _e = (long)e;
                        if (said.Number("rev") is double roomRev) _serviceRev = (long)roomRev;
                        if (_participant != null && nextParticipant != _participant)
                        {
                            _queue.Gone();
                            SessionId = Guid.NewGuid().ToString("N");
                            _leaseUntil = double.NegativeInfinity;
                        }
                        _participant = nextParticipant;
                        _state = nextState;
                        if (_state != "active")
                        {
                            _leaseUntil = double.NegativeInfinity;
                            _queue.Lease(false);
                        }
                    }
                    break;
                case "prepare":
                    string snapshotId = PrepareSnapshot != null ? await PrepareSnapshot(said.Yes("snapshot")).ConfigureAwait(false) : null;
                    long g, rev;
                    lock (_gate) (g, rev) = (_g, _rev);
                    await SendAsync(new Dictionary<string, object> { ["k"] = "ready", ["g"] = g, ["rev"] = rev, ["tick"] = rev, ["snapshot"] = snapshotId }).ConfigureAwait(false);
                    break;
                case "wish":
                    lock (_gate) _queue.Arrives(said.Text("request"), said.Text("to"));
                    break;
                case "stop":
                    lock (_gate) _queue.Stop(said.Text("request"));
                    break;
            }
        }

        async Task SendRenewAsync(double sentAt)
        {
            long n, e;
            lock (_gate)
            {
                if (!_helloed || _state != "active" || _disposed) return;
                _lastRenewAt = sentAt;
                n = ++_renewN;
                e = _e;
                _renewSentAt[n] = sentAt;
                if (_renewSentAt.Count > 32)
                {
                    foreach (long old in new List<long>(_renewSentAt.Keys))
                        if (old < n - 16) _renewSentAt.Remove(old);
                }
            }
            string json = "{\"k\":\"renew\",\"e\":" + e + ",\"n\":" + n + ",\"t\":" + (long)Math.Round(sentAt * 1000.0) + "}";
            await SendRawAsync(json).ConfigureAwait(false);
        }

        Task SendAsync(Dictionary<string, object> said)
        {
            lock (_gate)
            {
                if (said.Text("k") != "hello")
                {
                    said["e"] = _e;
                    said["n"] = ++_n;
                }
            }
            return SendRawAsync(MiniJson.Serialize(said));
        }

        async Task SendRawAsync(string json)
        {
            if (_disposed || _socket.State != WebSocketState.Open) return;
            await _sendLock.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            try
            {
                if (_socket.State == WebSocketState.Open)
                    await _socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, _lifetime.Token).ConfigureAwait(false);
            }
            catch (Exception) { }
            finally { _sendLock.Release(); }
        }

        // ------------------------------------------------------------------ WorldWishQueue callbacks

        void OnAsk(WorldWishQueue.Wish wish)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _inFlight[wish.Request] = cts;
            string session = SessionId;
            _ = Task.Run(() => AskTurnAsync(wish, session, cts.Token), cts.Token);
        }

        void OnCut(WorldWishQueue.Wish wish)
        {
            if (_inFlight.TryGetValue(wish.Request, out CancellationTokenSource cts))
            {
                _inFlight.Remove(wish.Request);
                cts.Cancel();
                cts.Dispose();
            }
        }

        void OnRestore(WorldWishQueue.Wish wish)
        {
            string body = _statements();
            _ = Task.Run(() => RestoreAsync(wish, body, _lifetime.Token), _lifetime.Token);
        }

        void OnTell(Dictionary<string, object> played)
        {
            if (played.Get("g") is object g && Convert.ToInt64(g) is long gen && gen > 0) _g = gen;
            if (played.Get("rev") is object rev) _rev = Convert.ToInt64(rev);
            _ = SendAsync(played);
        }

        async Task AskTurnAsync(WorldWishQueue.Wish wish, string session, CancellationToken token)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + _servicePort + "/v1/turn")
                {
                    Content = new StringContent("{\"wish\":true}", Encoding.UTF8, "application/json")
                };
                request.Headers.Add("X-App-Token", _token);
                request.Headers.Add("X-Session-Id", session);
                request.Headers.Add("X-Request-Id", wish.Request);
                request.Headers.Add("X-Request-Attempt", wish.Attempt.ToString());
                request.Headers.Add("X-Client-Capabilities", _capabilities);
                // X-Preferences and X-Talk-To are intentionally never sent by the Mac world (docs/hosted-play.md).
                using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if (status != 200)
                {
                    string errorBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    string code = MiniJson.ParseObject(errorBody).Text("code");
                    lock (_gate) _queue.Answer(wish, status, code);
                    return;
                }
                lock (_gate) _queue.Answer(wish, 200);
                using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (!token.IsCancellationRequested)
                {
                    string line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (!Statement.TryParse(line, out Statement statement)) continue;
                    while (!token.IsCancellationRequested)
                    {
                        bool accepted;
                        lock (_gate)
                        {
                            if (_queue.Current != wish) return;
                            accepted = _queue.Line(wish, statement);
                        }
                        if (accepted) break;
                        await Task.Delay(10, token).ConfigureAwait(false);
                    }
                }
                lock (_gate) _queue.End(wish);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                SessionLog.Write("hosted_world", "what", "turn_failed", "type", e.GetType().Name);
                lock (_gate) _queue.End(wish);
            }
            finally
            {
                lock (_gate)
                {
                    if (_inFlight.TryGetValue(wish.Request, out CancellationTokenSource cts) && cts.Token == token)
                    {
                        _inFlight.Remove(wish.Request);
                        cts.Dispose();
                    }
                }
            }
        }

        async Task RestoreAsync(WorldWishQueue.Wish wish, string ndjson, CancellationToken token)
        {
            string freshSession = Guid.NewGuid().ToString("N");
            bool ok = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + _servicePort + "/v1/session/restore")
                {
                    Content = new StringContent(ndjson ?? "", Encoding.UTF8, "application/x-ndjson")
                };
                request.Headers.Add("X-App-Token", _token);
                request.Headers.Add("X-Session-Id", freshSession);
                request.Headers.Add("X-Request-Id", wish.Request);
                request.Headers.Add("X-Client-Capabilities", _capabilities);
                using HttpResponseMessage response = await _http.SendAsync(request, token).ConfigureAwait(false);
                ok = response.IsSuccessStatusCode;
            }
            catch (Exception) { ok = false; }
            lock (_gate)
            {
                if (ok) SessionId = freshSession;
                _queue.Restored(wish, ok);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _queue.Gone();
            }
            _lifetime.Cancel();
            _socket.Abort();
            _socket.Dispose();
            _http.Dispose();
            _sendLock.Dispose();
            _lifetime.Dispose();
        }
    }
}
