using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ImagineVR
{
    /// <summary>What carries the messages: a WebSocket, or if this device can't have one the requests that docs/hosted-play.md calls the spare.</summary>
    public enum CarrierKind { WebSocket, Spare }

    /// <summary>How far a connection has got. What it broke at says whose fault that was.</summary>
    public enum Stage { Reaching, Shaking, Upgrading, Talking }

    /// <summary>One message as it came. `Data` is good until the next one is asked for.</summary>
    public struct Carried
    {
        public string Text;
        public byte[] Data;
        public int Length;
        /// <summary>The other end has closed the connection, and nothing more comes.</summary>
        public bool Over;
    }

    /// <summary>An open connection. One thread at a time receives, one sends, and anybody may close it at any time: then whatever waits in it fails.</summary>
    public interface ICarrier
    {
        /// <summary>The longest message that is taken, in bytes: few, as long as it isn't known who speaks.</summary>
        int Longest { set; }
        Task<Carried> Receive();
        /// <summary>Texts and bytes, in that order.</summary>
        Task Send(IReadOnlyList<object> said);
        /// <summary>Something long, by a connection of its own to the same Mac.</summary>
        Task<byte[]> Fetch(string path, string pass, int most);
        Task<(int Status, byte[] Body)> Post(HostedWishes.Upload wish);
        Task<(int Status, byte[] Body)> PostSave(HostedShelf.Upload save);
        /// <summary>Asks for the voice of a line (docs/hosted-play.md, "What no wearer asked for").</summary>
        Task<(int Status, byte[] Body)> Speak(string pass, byte[] line);
        Task<(int Status, byte[] Body)> PostFeedback(string pass, byte[] body);
        Task<(int Status, byte[] Body)> TranscribeFeedback(string pass, byte[] wav);
        void Close();
    }

    /// <summary>Why there is no connection. `Code` is one of those that `Trouble` has words for.</summary>
    public sealed class CarrierFailure : Exception
    {
        public string Code { get; }
        /// <summary>It lies in this device and not in the network or the Mac, so the other way may still work.</summary>
        public bool Platform { get; }

        public CarrierFailure(string code, bool platform = false, Exception inner = null) : base(code, inner) { Code = code; Platform = platform; }
    }

    /// <summary>Where a connection goes, and how far it has got. Whether the certificate is the right one is decided here, for every carrier and every request.</summary>
    public sealed class Reach
    {
        public readonly string Hello;
        /// <summary>Only a test changes it, whose Mac is somewhere else than its QR code says.</summary>
        public string Address;
        public readonly int Port;
        /// <summary>The hash of the only certificate that will do. Null: none is known yet, and nothing that is worth anything may be said.</summary>
        public readonly byte[] Pin;

        /// <summary>Where there is no pin: the certificate that was there when the wearer was on this same way in the last time.</summary>
        public byte[] Before;

        volatile Stage _stage;
        volatile byte[] _shown;
        volatile bool _another, _stopped;
        Action _stop;

        public Stage Stage { get => _stage; set => _stage = value; }
        /// <summary>The hash of the certificate that the other end has.</summary>
        public byte[] Shown => _shown;
        /// <summary>It was another one than the only one that will do. Nothing was sent.</summary>
        public bool Another => _another;

        public Reach(string address, int port, byte[] pin, string hello)
        {
            Address = address;
            Port = port;
            Pin = pin;
            Hello = hello;
        }

        public string Where => Address + ":" + Port;

        /// <summary>Asked in the TLS handshake, with the certificate as it came. False ends it there.</summary>
        public bool Takes(byte[] certificate)
        {
            byte[] hash = certificate != null && certificate.Length > 0 ? Crypto.Sha256(certificate) : null;
            if (hash == null || Pin != null && !Crypto.Same(hash, Pin) || _shown != null && !Crypto.Same(hash, _shown)) { _another = true; return false; }
            _shown = hash;
            return true;
        }

        /// <summary>
        /// It goes by a connection that was open already, so that nobody was asked, and `host` is the one certificate that all of those to there were let through with.
        /// That will do if it is the only one that will.
        /// </summary>
        public void Stands(byte[] host) { if (Crypto.Same(host, Pin ?? Before)) _shown = host; }

        /// <summary>For more of the same connection, which has to be to the same Mac.</summary>
        public Reach Again() => new Reach(Address, Port, Shown, null);

        /// <summary>What has to be shut if it is given up while it is still being opened.</summary>
        public void Holds(Action stop)
        {
            lock (this) { _stop = stop; if (!_stopped) return; }
            stop();
        }

        public void Stop()
        {
            Action stop;
            lock (this) { _stopped = true; stop = _stop; }
            stop?.Invoke();
        }
    }

    /// <summary>
    /// The WebSocket over TLS, docs/hosted-play.md, "The headset's door". The upgrade is written by hand over a TLS stream of our own, as Unity's
    /// ClientWebSocket never asks anybody about the certificate.
    /// </summary>
    public sealed class WebSocketCarrier : ICarrier
    {
        public const string Path = "/v1/hosted";

        readonly Reach _reach;
        readonly TcpClient _tcp;
        readonly WebSocket _socket;
        byte[] _buffer = new byte[Wire.LongestBefore + 1];

        public int Longest { private get; set; } = Wire.LongestBefore;

        WebSocketCarrier(Reach reach, TcpClient tcp, WebSocket socket) { _reach = reach; _tcp = tcp; _socket = socket; }

        /// <summary>Says hello as soon as it is open.</summary>
        public static async Task<ICarrier> Open(Reach reach)
        {
            var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            reach.Holds(tcp.Close);
            try
            {
                Stream stream = await Secure(reach, tcp).ConfigureAwait(false);
                reach.Stage = Stage.Upgrading;
                await Upgrade(reach, stream).ConfigureAwait(false);
                var carrier = new WebSocketCarrier(reach, tcp, WebSocket.CreateFromStream(stream, false, null, Timeout.InfiniteTimeSpan));
                reach.Stage = Stage.Talking;
                await carrier.Send(new object[] { reach.Hello }).ConfigureAwait(false);
                return carrier;
            }
            catch (Exception e)
            {
                tcp.Close();
                throw Why(reach, e);
            }
        }

        /// <summary>TLS to the one Mac that will do. When the certificate is another one not a byte of ours has been sent.</summary>
        static async Task<Stream> Secure(Reach reach, TcpClient tcp)
        {
            await tcp.ConnectAsync(reach.Address, reach.Port).ConfigureAwait(false);
            reach.Stage = Stage.Shaking;
            var tls = new SslStream(tcp.GetStream(), false, (_, certificate, __, ___) => reach.Takes(certificate?.GetRawCertData()));
            await tls.AuthenticateAsClientAsync("imaginevr.local", null, SslProtocols.Tls12, false).ConfigureAwait(false);
            if (reach.Shown == null) throw new CarrierFailure("tls_failed", true);      // it is open, and nobody was asked about the certificate
            return tls;
        }

        static async Task Upgrade(Reach reach, Stream stream)
        {
            string key = Convert.ToBase64String(Crypto.Random(16));
            await Write(stream, "GET " + Path + " HTTP/1.1\r\nHost: " + reach.Where + "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: " + key + "\r\nSec-WebSocket-Version: 13\r\n\r\n").ConfigureAwait(false);
            string[] head = await Head(stream).ConfigureAwait(false);
            string accept;
            using (var hash = new SHA1Managed()) accept = Convert.ToBase64String(hash.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            if (Status(head) != 101) throw new CarrierFailure("not_a_mac");
            if (Header(head, "sec-websocket-accept") != accept) throw new CarrierFailure("not_a_mac");
        }

        static Task Write(Stream stream, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            return stream.WriteAsync(bytes, 0, bytes.Length);
        }

        /// <summary>The lines of an answer up to the empty one, and not a byte more: what follows is somebody else's to read.</summary>
        static async Task<string[]> Head(Stream stream)
        {
            var head = new StringBuilder();
            var one = new byte[1];
            while (head.Length < 4 || head[head.Length - 1] != '\n' || head[head.Length - 3] != '\n')
            {
                if (await stream.ReadAsync(one, 0, 1).ConfigureAwait(false) == 0) throw new EndOfStreamException();
                head.Append((char)one[0]);
                if (head.Length > 8192) throw new CarrierFailure("not_a_mac");
            }
            return head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        }

        static int Status(string[] head) => head.Length > 0 && head[0].StartsWith("HTTP/1.1 ", StringComparison.Ordinal) && head[0].Length >= 12 && int.TryParse(head[0].Substring(9, 3), out int status) ? status : 0;

        static string Header(string[] head, string name)
        {
            for (int i = 1; i < head.Length; i++)
                if (head[i].Length > name.Length && head[i][name.Length] == ':' && head[i].StartsWith(name, StringComparison.OrdinalIgnoreCase)) return head[i].Substring(name.Length + 1).Trim();
            return null;
        }

        public async Task<Carried> Receive()
        {
            int length = 0;
            while (true)
            {
                if (length == _buffer.Length) Array.Resize(ref _buffer, Math.Min(2 * _buffer.Length, Wire.Longest + 1));
                WebSocketReceiveResult got = await _socket.ReceiveAsync(new ArraySegment<byte>(_buffer, length, _buffer.Length - length), CancellationToken.None).ConfigureAwait(false);
                if (got.MessageType == WebSocketMessageType.Close) return new Carried { Over = true };
                length += got.Count;
                if (length > Longest) throw new WireFault("too_long");
                if (!got.EndOfMessage) continue;
                if (got.MessageType == WebSocketMessageType.Text) return new Carried { Text = Encoding.UTF8.GetString(_buffer, 0, length), Length = length };
                return new Carried { Data = _buffer, Length = length };
            }
        }

        public async Task Send(IReadOnlyList<object> said)
        {
            foreach (object each in said)
            {
                byte[] bytes = each as byte[] ?? Encoding.UTF8.GetBytes((string)each);
                await _socket.SendAsync(new ArraySegment<byte>(bytes), each is string ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false);
            }
        }

        public async Task<byte[]> Fetch(string path, string pass, int most)
        {
            var answer = await Request("GET", path, pass, "", null, most, 20000).ConfigureAwait(false);
            return answer.Status == 200 ? answer.Body : null;
        }

        public Task<(int Status, byte[] Body)> Post(HostedWishes.Upload wish)
        {
            string headers = "Content-Type: " + wish.ContentType + "\r\nContent-Length: " + wish.Body.Length + "\r\n";
            if (wish.To != null) headers += "X-Talk-To: " + wish.To + "\r\n";
            if (wish.Preferences != null) headers += "X-Preferences: " + wish.Preferences + "\r\n";
            if (wish.Check != null) headers += "X-Check: " + wish.Check + "\r\n";
            if (wish.Checked != null) headers += "X-Checked: " + wish.Checked + "\r\n";
            return Request("POST", wish.Path, wish.Pass, headers, wish.Body, Wire.Longest, 35000);
        }

        public Task<(int Status, byte[] Body)> PostSave(HostedShelf.Upload save)
        {
            string headers = "Content-Type: application/x-ndjson\r\nContent-Length: " + save.Body.Length + "\r\nX-Imagine-Sha256: " + save.Sha256 + "\r\n";
            if (save.Request != null) headers += "X-Imagine-Request: " + save.Request + "\r\n";
            return Request("POST", save.Path, save.Pass, headers, save.Body, Wire.Longest, 35000);
        }

        public Task<(int Status, byte[] Body)> Speak(string pass, byte[] line)
        {
            string headers = "Content-Type: application/json\r\nContent-Length: " + line.Length + "\r\n";
            return Request("POST", "/v1/speak", pass, headers, line, Wire.Longest, 15000);
        }

        public Task<(int Status, byte[] Body)> PostFeedback(string pass, byte[] body)
        {
            string headers = "Content-Type: application/json\r\nContent-Length: " + body.Length + "\r\n";
            return Request("POST", "/v1/hosted/feedback", pass, headers, body, Wire.Longest, 15000);
        }

        public Task<(int Status, byte[] Body)> TranscribeFeedback(string pass, byte[] wav)
        {
            string headers = "Content-Type: audio/wav\r\nContent-Length: " + wav.Length + "\r\n";
            return Request("POST", "/v1/hosted/feedback/transcribe", pass, headers, wav, Wire.Longest, 30000);
        }

        async Task<(int Status, byte[] Body)> Request(string method, string path, string pass, string headers, byte[] body, int most, int timeout)
        {
            Reach reach = _reach.Again();
            using (var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true })
            using (new Timer(_ => tcp.Close(), null, timeout, Timeout.Infinite))
            using (Stream stream = await Secure(reach, tcp).ConfigureAwait(false))
            {
                await Write(stream, method + " " + path + " HTTP/1.1\r\nHost: " + reach.Where + "\r\nX-Imagine-Pass: " + pass + "\r\n" + headers + "Connection: close\r\n\r\n").ConfigureAwait(false);
                if (body != null) await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
                string[] head = await Head(stream).ConfigureAwait(false);
                int status = Status(head);
                if (!int.TryParse(Header(head, "content-length"), out int length) || length < 0 || length > most) return (status, null);
                var data = new byte[length];
                for (int at = 0; at < length;)
                {
                    int read = await stream.ReadAsync(data, at, length - at).ConfigureAwait(false);
                    if (read == 0) return (0, null);
                    at += read;
                }
                return (status, data);
            }
        }

        public void Close() { _tcp.Close(); }

        /// <summary>
        /// What it was that went wrong. The network's faults and the Mac's word are known for what they are; what is left happened between the first byte of TLS
        /// and the first message, in what this device brings along. A connection that was cut there may be either, and is told as `cut_off`.
        /// </summary>
        public static CarrierFailure Why(Reach reach, Exception e)
        {
            if (reach.Another) return new CarrierFailure("another_mac");
            for (Exception each = e; each != null; each = each.InnerException)
            {
                if (each is CarrierFailure known) return known;
                if (each is SocketException socket)
                {
                    if (reach.Stage != Stage.Reaching) return new CarrierFailure("cut_off", false, e);
                    switch (socket.SocketErrorCode)
                    {
                        case SocketError.ConnectionRefused: return new CarrierFailure("nobody_there", false, e);
                        case SocketError.NetworkDown: case SocketError.NetworkUnreachable: case SocketError.AddressNotAvailable: return new CarrierFailure("no_network", false, e);
                        case SocketError.AccessDenied: return new CarrierFailure("not_allowed", false, e);
                        default: return new CarrierFailure("unreachable", false, e);
                    }
                }
            }
            if (e is AuthenticationException) return new CarrierFailure("tls_failed", true, e);
            if (e is ObjectDisposedException || e is IOException || e is WebSocketException) return new CarrierFailure(reach.Stage == Stage.Reaching ? "unreachable" : "cut_off", false, e);
            return new CarrierFailure(reach.Stage == Stage.Shaking ? "tls_failed" : reach.Stage == Stage.Reaching ? "socket_failed" : "websocket_failed", true, e);
        }
    }
}
