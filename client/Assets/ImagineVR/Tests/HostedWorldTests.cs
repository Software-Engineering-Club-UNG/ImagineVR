using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    public sealed class HostedWorldTests
    {
        sealed class FakeLoopback : IDisposable
        {
            readonly System.Net.Sockets.TcpListener _tcp;
            public readonly int Port;
            public readonly List<Dictionary<string, object>> Received = new List<Dictionary<string, object>>();
            public readonly List<(string Path, string Session, string Request, string Attempt, bool HasPrefs, bool HasTalkTo, string Body)> HttpCalls =
                new List<(string, string, string, string, bool, bool, string)>();
            public Func<int, (int Status, string Body)> TurnReply = _ => (200, "{\"op\":\"sky\",\"time\":\"dawn\"}\n{\"op\":\"done\",\"outcome\":\"built\"}\n");
            WebSocket _worldSocket;
            readonly TaskCompletionSource<bool> _connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            readonly CancellationTokenSource _cts = new CancellationTokenSource();
            int _turnCalls;

            public FakeLoopback()
            {
                _tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
                _tcp.Start();
                Port = ((IPEndPoint)_tcp.LocalEndpoint).Port;
                Task.Run(ServeAsync);
            }

            public Task WaitConnectedAsync() => _connected.Task;

            public async Task SendWorldAsync(Dictionary<string, object> said)
            {
                await _connected.Task.ConfigureAwait(false);
                byte[] bytes = Encoding.UTF8.GetBytes(MiniJson.Serialize(said));
                await _worldSocket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token).ConfigureAwait(false);
            }

            async Task ServeAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    System.Net.Sockets.TcpClient client;
                    try { client = await _tcp.AcceptTcpClientAsync().ConfigureAwait(false); }
                    catch (Exception) { return; }
                    _ = Task.Run(() => HandleClientAsync(client));
                }
            }

            static async Task<string[]> ReadHeadAsync(Stream stream)
            {
                var bytes = new List<byte>();
                var one = new byte[1];
                while (bytes.Count < 16384)
                {
                    int n = await stream.ReadAsync(one, 0, 1).ConfigureAwait(false);
                    if (n == 0) return null;
                    bytes.Add(one[0]);
                    int count = bytes.Count;
                    if (count >= 4 && bytes[count - 4] == '\r' && bytes[count - 3] == '\n' && bytes[count - 2] == '\r' && bytes[count - 1] == '\n')
                        return Encoding.ASCII.GetString(bytes.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                }
                return null;
            }

            static string Header(string[] head, string name)
            {
                string prefix = name + ":";
                return head.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?.Substring(prefix.Length).Trim();
            }

            async Task HandleClientAsync(System.Net.Sockets.TcpClient client)
            {
                using (client)
                {
                    Stream stream = client.GetStream();
                    string[] head = await ReadHeadAsync(stream).ConfigureAwait(false);
                    if (head == null || head.Length == 0) return;
                    string[] requestLine = head[0].Split(' ');
                    string method = requestLine[0], path = requestLine[1];
                    if (method == "GET" && path == "/control/world")
                    {
                        string key = Header(head, "Sec-WebSocket-Key");
                        string accept;
                        using (var sha = System.Security.Cryptography.SHA1.Create())
                            accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                        byte[] upgrade = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
                        await stream.WriteAsync(upgrade, 0, upgrade.Length).ConfigureAwait(false);
                        _worldSocket = WebSocket.CreateFromStream(stream, true, null, Timeout.InfiniteTimeSpan);
                        _connected.TrySetResult(true);
                        var buf = new byte[65536];
                        while (_worldSocket.State == WebSocketState.Open && !_cts.IsCancellationRequested)
                        {
                            var got = await _worldSocket.ReceiveAsync(new ArraySegment<byte>(buf), _cts.Token).ConfigureAwait(false);
                            if (got.MessageType == WebSocketMessageType.Close) return;
                            Dictionary<string, object> said = MiniJson.ParseObject(Encoding.UTF8.GetString(buf, 0, got.Count));
                            if (said != null) lock (Received) Received.Add(said);
                        }
                        return;
                    }
                    int len = int.TryParse(Header(head, "Content-Length"), out int parsed) ? parsed : 0;
                    var bodyBytes = new byte[len];
                    for (int at = 0; at < len;)
                    {
                        int read = await stream.ReadAsync(bodyBytes, at, len - at).ConfigureAwait(false);
                        if (read == 0) break;
                        at += read;
                    }
                    string body = Encoding.UTF8.GetString(bodyBytes);
                    lock (HttpCalls)
                    {
                        HttpCalls.Add((
                            path,
                            Header(head, "X-Session-Id"),
                            Header(head, "X-Request-Id"),
                            Header(head, "X-Request-Attempt"),
                            Header(head, "X-Preferences") != null,
                            Header(head, "X-Talk-To") != null,
                            body));
                    }
                    int status = 200;
                    string reply = "{}";
                    if (path == "/v1/turn") (status, reply) = TurnReply(Interlocked.Increment(ref _turnCalls));
                    byte[] bytes = Encoding.UTF8.GetBytes(reply);
                    byte[] responseHead = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " OK\r\nContent-Type: application/x-ndjson\r\nContent-Length: " + bytes.Length + "\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(responseHead, 0, responseHead.Length).ConfigureAwait(false);
                    await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                }
            }

            public void Dispose()
            {
                _cts.Cancel();
                _tcp.Stop();
                _cts.Dispose();
            }
        }

        static async Task WaitUntil(Func<bool> check, int timeoutMs = 4000)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!check())
            {
                if (watch.ElapsedMilliseconds > timeoutMs) Assert.Fail("timed out waiting for HostedWorld condition");
                await Task.Delay(10).ConfigureAwait(false);
            }
        }

        [Test]
        public void LeaseGatedWishRestoresOnceAfter409AndDropsOnSleepOrNewParticipant()
        {
            double mono = 10.0, wall = 100.0;
            long rev = 0;
            var applied = new List<string>();
            using var server = new FakeLoopback
            {
                TurnReply = call => call == 1
                    ? (409, "{\"code\":\"unknown_session\"}")
                    : (200, "{\"op\":\"sky\",\"time\":\"dawn\"}\n{\"op\":\"done\",\"outcome\":\"built\"}\n")
            };
            using var world = new HostedWorld(
                server.Port, server.Port, "test-token",
                line =>
                {
                    applied.Add(line.Op);
                    if (line.Op == "sky") rev++;
                    return new WorldWishQueue.Applied(line.Op == "sky", false, 1, rev);
                },
                () => "{\"op\":\"sky\",\"time\":\"day\"}\n",
                () => mono, () => wall);

            world.StartAsync();
            Assert.IsTrue(server.WaitConnectedAsync().Wait(3000), "world websocket did not connect");
            Assert.IsTrue(server.SendWorldAsync(new Dictionary<string, object> { ["k"] = "hello", ["g"] = 1, ["rev"] = 0 }).Wait(2000));
            Assert.IsTrue(server.SendWorldAsync(new Dictionary<string, object> { ["k"] = "room", ["e"] = 2, ["state"] = "active", ["participant"] = "aaaa1111bbbb2222", ["rev"] = 0 }).Wait(2000));
            Assert.IsTrue(server.SendWorldAsync(new Dictionary<string, object> { ["k"] = "wish", ["request"] = "1111222233334444", ["to"] = "rosa" }).Wait(2000));

            WaitUntil(() => world.RoomState == "active").Wait();
            world.Tick(); // triggers renew #1
            WaitUntil(() => { lock (server.Received) return server.Received.Any(m => m.Text("k") == "renew"); }).Wait();
            server.SendWorldAsync(new Dictionary<string, object> { ["k"] = "lease", ["n"] = 1, ["for_ms"] = 1000, ["rev"] = 0 }).Wait(2000);
            WaitUntil(() => world.HasLease).Wait();

            WaitUntil(() =>
            {
                world.Tick();
                lock (server.Received)
                    return server.Received.Any(m => m.Text("k") == "played" && m.Text("over") == "done");
            }).Wait();

            lock (server.HttpCalls)
            {
                Assert.AreEqual(3, server.HttpCalls.Count);
                Assert.AreEqual(("/v1/turn", "1111222233334444", "1", false, false),
                    (server.HttpCalls[0].Path, server.HttpCalls[0].Request, server.HttpCalls[0].Attempt, server.HttpCalls[0].HasPrefs, server.HttpCalls[0].HasTalkTo));
                Assert.AreEqual("/v1/session/restore", server.HttpCalls[1].Path);
                Assert.AreEqual(("/v1/turn", "1111222233334444", "2", false, false),
                    (server.HttpCalls[2].Path, server.HttpCalls[2].Request, server.HttpCalls[2].Attempt, server.HttpCalls[2].HasPrefs, server.HttpCalls[2].HasTalkTo));
                Assert.AreNotEqual(server.HttpCalls[0].Session, server.HttpCalls[2].Session);
            }
            CollectionAssert.AreEqual(new[] { "sky", "done" }, applied);

            // Simulated macOS sleep (wall jumped +5s while mono stood still) revokes lease immediately.
            wall += 5.0;
            world.Tick();
            Assert.IsFalse(world.HasLease);

            // Participant change resets builder session ID.
            string oldSession = world.SessionId;
            server.SendWorldAsync(new Dictionary<string, object> { ["k"] = "room", ["e"] = 3, ["state"] = "connected", ["participant"] = "cccc3333dddd4444", ["rev"] = 0 }).Wait(2000);
            WaitUntil(() => world.Participant == "cccc3333dddd4444").Wait();
            Assert.AreNotEqual(oldSession, world.SessionId);
        }
    }
}
