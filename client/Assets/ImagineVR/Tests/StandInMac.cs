using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The service's door for a headset, as far as docs/hosted-play.md goes, for tests: TLS with a certificate of its own, the WebSocket, the spare, the three ways to
    /// pair, and a room with a world of commits that hold nothing. It listens on the loopback address and does everything itself.
    /// </summary>
    public sealed class StandInMac : IDisposable
    {
        // ------------------------------------------------------------------ certificates

        static readonly Dictionary<string, X509Certificate2> Made = new Dictionary<string, X509Certificate2>();

        /// <summary>One for each name, made once in a run by the openssl that the system has. No key is ever kept in the project.</summary>
        public static X509Certificate2 Certificate(string name)
        {
            lock (Made)
            {
                if (Made.TryGetValue(name, out X509Certificate2 made)) return made;
                string folder = Path.Combine(ImagineApp.Data, "stand-in-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                try
                {
                    OpenSsl(folder, "req -x509 -newkey rsa:2048 -nodes -days 30 -subj /CN=" + name + " -keyout k -out c");
                    OpenSsl(folder, "pkcs12 -export -inkey k -in c -out p -passout pass:test -keypbe PBE-SHA1-3DES -certpbe PBE-SHA1-3DES -macalg sha1");
                    return Made[name] = new X509Certificate2(File.ReadAllBytes(Path.Combine(folder, "p")), "test");
                }
                finally { Directory.Delete(folder, true); }
            }
        }

        static void OpenSsl(string folder, string arguments)
        {
            using (Process does = Process.Start(new ProcessStartInfo("/usr/bin/openssl", arguments) { WorkingDirectory = folder, UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true }))
            {
                string said = does.StandardError.ReadToEnd();
                does.WaitForExit();
                if (does.ExitCode != 0) throw new IOException("openssl: " + said);
            }
        }

        // ------------------------------------------------------------------ what a test says and sees

        public string Alias = "ImagineVR K7Q2", Code = "042137", Proof = "IVNDH3VET643H3Y6I7Q4GESLM4";
        /// <summary>The spare is there, and the WebSocket. Without one of them its path is a 401 as with the service of today.</summary>
        public bool Spare, WebSockets = true;
        /// <summary>What it says to a `pair` instead of what it would, by name and value; it is asked with the way.</summary>
        public Func<string, object[]> Refuses;
        /// <summary>It knows nothing of the code and guesses the bits.</summary>
        public bool False;
        /// <summary>It answers nothing any more, and reads nothing.</summary>
        public volatile bool Mute;
        /// <summary>What it says that it can, or null as an older one.</summary>
        public List<object> Can;
        /// <summary>The words that came, as they came, and with what it answers them.</summary>
        public sealed class Came
        {
            public string Request, Type, Check, Checked, To, Body;
            public int Bytes;
        }
        readonly List<Came> _wished = new List<Came>();
        /// <summary>Those until now: more may come while a test looks through them.</summary>
        public List<Came> Wished { get { lock (_gate) return new List<Came>(_wished); } }
        public (int Status, string Code) Answer = (200, null);
        /// <summary>What it says to a line that is to be spoken, the lines that came, the sounds that it has by their address, and what of them was asked for.</summary>
        public Func<string, (int Status, string Audio)> Speaks = _ => (200, null);
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Sounds = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>();
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new System.Collections.Concurrent.ConcurrentQueue<string>(), Listened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        /// <summary>Where a connection is cut: "hello", "rounds" or null.</summary>
        public string Cuts;
        public byte[] Host => Crypto.Sha256(_certificate.GetRawCertData());
        public int Port { get; }
        public int Connections, Hellos, Poses, Beats, Ups, Fetches;
        /// <summary>What is said to it by the spare has come, and it takes its time to answer.</summary>
        public volatile bool Slow;
        /// <summary>Every text that came, on whichever connection.</summary>
        public readonly List<string> Got = new List<string>();
        public readonly Dictionary<string, string> Devices = new Dictionary<string, string>();
        public readonly HashSet<string> Remembered = new HashSet<string>();
        public string State = "waiting", Participant, Pass = "";
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _announced = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        public long E, G = 1, Rev = 40;
        public byte[] World = PlainMac.World;
        /// <summary>The first so many answers to a request for the world break off in the middle.</summary>
        public int BreaksOff;

        readonly TcpListener _listener;
        X509Certificate2 _certificate;
        readonly object _gate = new object();
        readonly List<Socket> _open = new List<Socket>();
        readonly Dictionary<string, End> _lines = new Dictionary<string, End>();
        End _seat;
        long _acts;
        string _device;
        bool _entered;
        volatile bool _over;

        public StandInMac(string certificate = "a", int port = 0)
        {
            _certificate = Certificate(certificate);
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            new Thread(Accepts) { IsBackground = true }.Start();
        }

        /// <summary>From the next connection on somebody else is there.</summary>
        public void Becomes(string certificate) { _certificate = Certificate(certificate); }

        public FoundMac Found => new FoundMac { Alias = Alias, Address = "127.0.0.1", Port = Port };

        public string Qr => "IVR1:192.168.1.20:" + Port + ":" + Crypto.Base32(Host) + ":" + Proof;

        public int Said(string kind) { lock (_gate) return Got.Count(each => each.Contains("\"k\":\"" + kind + "\"")); }

        public string All { get { lock (_gate) return string.Join("\n", Got); } }

        public void Dispose()
        {
            _over = true;
            _listener.Stop();
            Cut();
        }

        /// <summary>Every connection ends, without a word.</summary>
        public void Cut()
        {
            lock (_gate)
            {
                foreach (Socket each in _open) each.Close();
                _open.Clear();
            }
        }

        /// <summary>The lines of the spare break, and nothing else does.</summary>
        public void CutLines() { lock (_gate) foreach (End each in _lines.Values) each.Cut = true; }

        // ------------------------------------------------------------------ connections

        void Accepts()
        {
            while (!_over)
            {
                Socket socket;
                try { socket = _listener.AcceptSocket(); }
                catch (Exception) { return; }
                socket.NoDelay = true;
                Interlocked.Increment(ref Connections);
                lock (_gate) _open.Add(socket);
                new Thread(() =>
                {
                    try { Serves(new NetworkStream(socket)); }
                    catch (Exception) { /* it is gone, or never was one of ours */ }
                    finally { socket.Close(); }
                }) { IsBackground = true }.Start();
            }
        }

        /// <summary>Whoever is connected, by whichever way.</summary>
        sealed class End
        {
            public Action<object> Sends;
            public string Ours, Theirs;
            public long N, Heard;
            public bool Seated;
            public int Part;
            public volatile bool Cut;
            public Func<string> Next;
        }

        void Serves(Stream plain)
        {
            using (var tls = new SslStream(plain, false))
            {
                tls.AuthenticateAsServer(_certificate, false, SslProtocols.Tls12, false);
                while (true)
                {
                    string[] head = Head(tls);
                    if (head == null) return;
                    string what = head[0].Substring(0, head[0].LastIndexOf(' '));
                    int length = int.Parse(Header(head, "content-length") ?? "0");
                    string body = length > 0 ? Encoding.UTF8.GetString(Exactly(tls, length)) : "";
                    if (what == "GET /v1/hosted" && WebSockets) { Upgrades(tls, Header(head, "sec-websocket-key")); return; }
                    if (what == "POST /v1/hosted/line" && Spare)
                    {
                        if (!Streams(tls, body)) return;
                        continue;
                    }
                    if (what == "POST /v1/hosted/line/up" && Spare) { Answers(tls, Takes(head, body), new byte[0]); continue; }
                    if (what.StartsWith("GET /v1/hosted/snapshot/")) Interlocked.Increment(ref Fetches);
                    if (what.StartsWith("GET /v1/hosted/snapshot/") && Header(head, "x-imagine-pass") == Pass && Pass != "")
                    {
                        // as the service does: by the name that the snapshot was announced with, and by no other
                        if (!_announced.ContainsKey(what.Substring("GET /v1/hosted/snapshot/".Length))) { Answers(tls, 404, new byte[0]); continue; }
                        bool breaks = Interlocked.Decrement(ref BreaksOff) >= 0;
                        Write(tls, "HTTP/1.1 200 OK\r\nContent-Length: " + World.Length + "\r\n\r\n");
                        tls.Write(World, 0, breaks ? World.Length / 2 : World.Length);
                        tls.Flush();
                        if (breaks) return;
                        continue;
                    }
                    if (what.StartsWith("POST /v1/hosted/wish/" + Participant + "/") && Header(head, "x-imagine-pass") == Pass && Pass != "")
                    {
                        string request = what.Substring(what.LastIndexOf('/') + 1);
                        var came = new Came { Request = request, Type = Header(head, "content-type"), Check = Header(head, "x-check"), Checked = Header(head, "x-checked"), To = Header(head, "x-talk-to"), Body = body, Bytes = length };
                        lock (_gate) _wished.Add(came);
                        Answers(tls, Answer.Status, Encoding.UTF8.GetBytes(Text("request", request, "state", "heard", "code", Answer.Code, "told", 0)));
                        continue;
                    }
                    if (what == "POST /v1/speak" && Header(head, "x-imagine-pass") == Pass && Pass != "")
                    {
                        Lines.Enqueue(body);
                        (int status, string audio) = Speaks(body);
                        Answers(tls, status, Encoding.UTF8.GetBytes(Text("audio", audio)));
                        continue;
                    }
                    if (what.StartsWith("GET /v1/audio/") && Header(head, "x-imagine-pass") == Pass && Pass != "")
                    {
                        string sound = what.Substring("GET ".Length);
                        Listened.Enqueue(sound);
                        bool there = Sounds.TryGetValue(sound, out byte[] data);
                        Answers(tls, there ? 200 : 404, there ? data : new byte[0]);
                        continue;
                    }
                    Answers(tls, 401, new byte[0]);
                    return;
                }
            }
        }

        static void Answers(Stream to, int status, byte[] body)
        {
            Write(to, "HTTP/1.1 " + status + " X\r\nContent-Length: " + body.Length + (status == 401 ? "\r\nConnection: close" : "") + "\r\n\r\n");
            to.Write(body, 0, body.Length);
            to.Flush();
        }

        static void Write(Stream to, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            to.Write(bytes, 0, bytes.Length);
            to.Flush();
        }

        static byte[] Exactly(Stream from, int length)
        {
            var data = new byte[length];
            for (int at = 0; at < length;)
            {
                int n = from.Read(data, at, length - at);
                if (n == 0) throw new EndOfStreamException();
                at += n;
            }
            return data;
        }

        static string[] Head(Stream from)
        {
            var head = new StringBuilder();
            while (!head.ToString().EndsWith("\r\n\r\n"))
            {
                int one = from.ReadByte();
                if (one < 0) return null;
                head.Append((char)one);
            }
            return head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
        }

        static string Header(string[] head, string name) => head.Skip(1).Where(each => each.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)).Select(each => each.Substring(name.Length + 1).Trim()).FirstOrDefault();

        void Upgrades(Stream tls, string key)
        {
            string accept;
            using (var sha = new SHA1Managed()) accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            Write(tls, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            var end = new End { Sends = said => Frame(tls, said) };
            end.Next = () =>
            {
                while (true)
                {
                    byte[] two = Exactly(tls, 2);
                    int size = two[1] & 127;
                    if (size == 126) { byte[] more = Exactly(tls, 2); size = more[0] << 8 | more[1]; }
                    else if (size == 127) size = (int)Exactly(tls, 8).Aggregate(0L, (sum, each) => sum << 8 | each);
                    byte[] mask = Exactly(tls, 4), data = Exactly(tls, size);
                    for (int i = 0; i < size; i++) data[i] ^= mask[i % 4];
                    int op = two[0] & 15;
                    if (op == 8) throw new EndOfStreamException();
                    if (op == 2) { Interlocked.Increment(ref Poses); continue; }
                    return Encoding.UTF8.GetString(data);
                }
            };
            Talks(end);
        }

        static void Frame(Stream tls, object said)
        {
            byte[] data = said as byte[] ?? Encoding.UTF8.GetBytes((string)said);
            var head = new List<byte> { (byte)(0x80 | (said is string ? 1 : 2)) };
            if (data.Length < 126) head.Add((byte)data.Length);
            else if (data.Length < 65536) head.AddRange(new byte[] { 126, (byte)(data.Length >> 8), (byte)data.Length });
            else throw new NotSupportedException();
            byte[] all = head.Concat(data).ToArray();
            lock (tls)
            {
                tls.Write(all, 0, all.Length);
                tls.Flush();
            }
        }

        /// <summary>True: it has come to its end as it should, and the connection is good for more.</summary>
        bool Streams(Stream tls, string hello)
        {
            string name = Crypto.Hex(Crypto.Random(32));
            var came = new Queue<string>();
            came.Enqueue(hello);
            var end = new End();
            Write(tls, "HTTP/1.1 200 OK\r\nContent-Type: application/x-ndjson\r\nTransfer-Encoding: chunked\r\n\r\n");
            end.Sends = said =>
            {
                string line = (said as string ?? "{\"b\":\"" + Convert.ToBase64String((byte[])said) + "\"}") + "\n";
                lock (tls) Write(tls, Encoding.UTF8.GetByteCount(line).ToString("x") + "\r\n" + line + "\r\n");
            };
            end.Next = () =>
            {
                lock (came)
                {
                    while (came.Count == 0) { if (_over || end.Cut) throw new EndOfStreamException(); Monitor.Wait(came, 100); }
                    return came.Dequeue();
                }
            };
            _came[name] = came;
            lock (_gate) _lines[name] = end;
            end.Sends("{\"line\":\"" + name + "\"}");
            end.Sends("");          // now and then there is an empty one, to see whether anybody is there
            try
            {
                if (!Talks(end)) return false;
                Write(tls, "0\r\n\r\n");
                return true;
            }
            finally { lock (_gate) _lines.Remove(name); }
        }

        readonly System.Collections.Concurrent.ConcurrentDictionary<string, Queue<string>> _came = new System.Collections.Concurrent.ConcurrentDictionary<string, Queue<string>>();

        int Takes(string[] head, string body)
        {
            Interlocked.Increment(ref Ups);
            while (Slow && !_over) Thread.Sleep(5);
            string name = Header(head, "x-imagine-line");
            int part = int.Parse(Header(head, "x-imagine-part"));
            End end;
            lock (_gate) if (!_lines.TryGetValue(name, out end)) return 401;
            lock (end)
            {
                if (part <= end.Part) return 204;
                if (part != end.Part + 1) return 409;
                end.Part = part;
            }
            Queue<string> came = _came[name];
            foreach (string line in body.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("{\"b\":")) { Interlocked.Increment(ref Poses); continue; }
                lock (came) { came.Enqueue(line); Monitor.PulseAll(came); }
            }
            return 204;
        }

        // ------------------------------------------------------------------ what is said

        sealed class Bye : Exception
        {
            public readonly object[] Said;
            public Bye(params object[] said) { Said = said; }
        }

        string Next(End end)
        {
            string text = end.Next();
            while (Mute) Thread.Sleep(20);
            lock (_gate) Got.Add(text);
            return text;
        }

        static string Text(params object[] pairs) => MiniJson.Serialize(Hosted.Said(pairs));

        /// <summary>True: it ended with a goodbye.</summary>
        bool Talks(End end)
        {
            try
            {
                end.Theirs = Next(end);
                Interlocked.Increment(ref Hellos);
                if (Cuts == "hello") return false;
                end.Ours = Text("k", "hello", "v", 1, "build", "1.0.0-stand-in", "alias", Alias, "random", Crypto.Base64Url(Crypto.Random(32)));
                end.Sends(end.Ours);
                Dictionary<string, object> said = MiniJson.ParseObject(Next(end));
                string way = said.Text("way");
                if (Refuses?.Invoke(way) is object[] no) throw new Bye(no);
                LetsIn(end, Meets(end, said, way));
                while (true) Hears(end, MiniJson.ParseObject(Next(end)));
            }
            catch (Bye bye) { end.Sends(Text(new object[] { "k", "bye" }.Concat(bye.Said).Concat(new object[] { "message", "x" }).ToArray())); return true; }
        }

        (string Device, string Secret)? Meets(End end, Dictionary<string, object> said, string way)
        {
            if (way == "device")
            {
                if (!Devices.TryGetValue(said.Text("device"), out string secret) || secret != said.Text("secret")) throw new Bye("code", "unknown_device");
                _device = said.Text("device");
                return null;
            }
            if (way == "qr" && said.Text("proof") != Proof) throw new Bye("code", "wrong_proof");
            if (way == "code" && said.Yes("spent")) { Code = "777777"; throw new Bye("code", "wrong_code"); }
            if (way == "code") Rounds(end);
            _device = Crypto.Hex(Crypto.Random(8));
            Devices[_device] = Crypto.Base64Url(Crypto.Random(32));
            return (_device, Devices[_device]);
        }

        void Rounds(End end)
        {
            byte[] u = Passkey.Binding(end.Theirs, end.Ours), v = Host;
            int code = int.Parse(Code);
            for (int i = 1; i <= 20; i++)
            {
                byte z = (byte)(0x80 | (code >> i - 1 & 1) ^ (False ? 1 : 0));
                byte[] ca = Hosted.Hex(MiniJson.ParseObject(Next(end)).Text("c")), nb = Crypto.Random(16);
                if (i == 1) Code = "555555";
                end.Sends(Text("k", "pass", "i", i, "c", Crypto.Hex(Passkey.F1(v, u, nb, z))));
                byte[] na = Hosted.Hex(MiniJson.ParseObject(Next(end)).Text("x"));
                if (Cuts == "rounds") throw new EndOfStreamException();
                if (!False && !Crypto.Same(ca, Passkey.F1(u, v, na, z))) throw new Bye("code", "wrong_code");
                end.Sends(Text("k", "pass", "i", i, "x", Crypto.Hex(nb)));
            }
        }

        void LetsIn(End end, (string Device, string Secret)? paired)
        {
            lock (_gate)
            {
                if (_seat != null && _seat != end) try { _seat.Sends(Text("k", "bye", "code", "replaced", "message", "x")); } catch (Exception) { /* it is gone already */ }
                _seat = end;
                E++;
                Pass = Crypto.Base64Url(Crypto.Random(32));
                if (Participant == null) (Participant, _entered) = (Crypto.Hex(Crypto.Random(8)), false);
                State = _entered ? "recovering" : "connected";
                var said = Hosted.Said("k", "admitted", "e", E, "instance", "1567546f20ed65b6", "room", "aabb", "participant", Participant, "trace", "5c0f9a1be2d34876", "pass", Pass, "state", State);
                if (Can != null) said["can"] = Can;
                if (paired.HasValue) (said["device"], said["secret"]) = (paired.Value.Device, paired.Value.Secret);
                end.Seated = true;
                end.Sends(MiniJson.Serialize(said));
            }
        }

        /// <summary>To whoever has the seat, with its epoch, and its number if it is ordered.</summary>
        public void Says(params object[] pairs)
        {
            lock (_gate)
            {
                Dictionary<string, object> said = Hosted.Said(pairs);
                said["e"] = (double)E;
                if (said.Text("k") == "snapshot") _announced[said.Text("id")] = true;
                if (said.Text("k") == "saving") _announced[said.Text("snapshot")] = true;
                if (!said.ContainsKey("n") && said.Text("k") != "bye") said["n"] = (double)++_seat.N;
                _seat.Sends(MiniJson.Serialize(said));
            }
        }

        public void Moves(byte[] motion) { lock (_gate) _seat.Sends(motion); }

        public void Commits()
        {
            lock (_gate)
            {
                Rev++;
                Says("k", "commit", "g", G, "prev", Rev - 1, "rev", Rev, "tick", Rev * 10, "changes", new List<object>(), "events", new List<object>());
            }
        }

        /// <summary>The Mac ends it, and the seat is free.</summary>
        public void Ends(string code)
        {
            lock (_gate)
            {
                Says("k", "bye", "code", code, "message", "x");
                Frees();
            }
        }

        public void Frees()
        {
            lock (_gate)
            {
                (_seat, Participant, State) = (null, null, "waiting");
                foreach (string each in Devices.Keys.Where(each => !Remembered.Contains(each)).ToList()) Devices.Remove(each);
            }
        }

        void Hears(End end, Dictionary<string, object> said)
        {
            lock (_gate)
            {
                if (end != _seat || said.Number("e") != E) return;
                switch (said.Text("k"))
                {
                    case "beat":
                        Beats++;
                        Says("k", "beat", "n", said.Number("n"), "t", said.Number("t"), "at", said.Number("t") + 5000.0, "state", State);
                        return;
                    case "enter":
                        if (said.Number("g") == G && said.Number("rev") <= Rev && Rev - said.Number("rev") < 100)
                        {
                            for (long rev = (long)said.Number("rev") + 1; rev <= Rev; rev++) Says("k", "commit", "g", G, "prev", rev - 1, "rev", rev, "tick", rev * 10, "changes", new List<object>(), "events", new List<object>());
                            Says("k", "ready", "g", G, "rev", Rev, "tick", Rev * 10);
                        }
                        else Says("k", "snapshot", "id", "00112233aabbccdd", "g", G, "rev", Rev, "tick", Rev * 10, "bytes", World.Length, "sha256", Crypto.Hex(Crypto.Sha256(World)));
                        return;
                    case "applied":
                        if (said.Number("rev") != Rev || State == "active") return;
                        (_entered, State) = (true, "active");
                        Says("k", "room", "state", State, "why", null, "left_ms", null, "g", G, "rev", Rev, "tick", Rev * 10);
                        return;
                    case "act":
                        long a = (long)said.Number("a");
                        if (a != _acts + 1) { Says("k", "outcome", "g", G, "a", a, "code", "missing", "rev", null, "from", _acts + 1); return; }
                        _acts = a;
                        Commits();
                        Says("k", "outcome", "g", G, "a", a, "code", "done", "rev", Rev);
                        return;
                    case "remember":
                        Remembered.Add(_device);
                        Says("k", "remembered");
                        return;
                    case "leave":
                        Says("k", "room", "state", "ending", "why", "left");
                        Ends("left");
                        return;
                    case "forget":
                        Remembered.Remove(_device);
                        Ends("forgotten");
                        return;
                }
            }
        }
    }
}
