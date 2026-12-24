using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ImagineVR
{
    /// <summary>Addresses as the QR code and the network name them.</summary>
    public static class Addresses
    {
        /// <summary>Four numbers with no zero in front, of a network at home or of one without a router. No other is ever connected to.</summary>
        public static bool Private(string address)
        {
            string[] parts = (address ?? "").Split('.');
            if (parts.Length != 4) return false;
            var n = new int[4];
            for (int i = 0; i < 4; i++)
            {
                if (parts[i].Length == 0 || parts[i].Length > 3 || parts[i].Length > 1 && parts[i][0] == '0') return false;
                foreach (char c in parts[i]) { if (c < '0' || c > '9') return false; n[i] = 10 * n[i] + (c - '0'); }
                if (n[i] > 255) return false;
            }
            return n[0] == 10 || n[0] == 172 && n[1] >= 16 && n[1] <= 31 || n[0] == 192 && n[1] == 168 || n[0] == 169 && n[1] == 254;
        }

        /// <summary>This device's own by which it could reach a Mac at home. A headset has one, and a system that won't tell them all tells the one that it speaks from.</summary>
        public static List<string> Own()
        {
            var own = new List<string>();
            try
            {
                foreach (NetworkInterface each in NetworkInterface.GetAllNetworkInterfaces())
                    if (each.OperationalStatus != OperationalStatus.Down && each.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                        own.AddRange(each.GetIPProperties().UnicastAddresses.Select(one => one.Address).Where(one => one.AddressFamily == AddressFamily.InterNetwork).Select(one => one.ToString()));
            }
            catch (Exception) { own.Clear(); }
            if (own.Count == 0 && Speaking() is string mine) own.Add(mine);
            return own.Where(Private).Distinct().ToList();
        }

        /// <summary>The address that this device would speak to the network from, or null. Nothing is sent for that.</summary>
        static string Speaking()
        {
            try
            {
                using (var ask = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    ask.Connect(IPAddress.Parse("192.0.2.1"), 9);
                    return ((IPEndPoint)ask.LocalEndPoint).Address.ToString();
                }
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>A Mac that says on the network that it hosts. Whether it is the one it says it is shows only when it is connected to.</summary>
    public sealed class FoundMac
    {
        public string Alias, Address;
        public int Port;
        /// <summary>It speaks a version that this app does too. If not, one of the two has to be brought up to date.</summary>
        public bool Speaks = true;
    }

    /// <summary>
    /// Finds the Macs on this network that are open to a headset: docs/hosted-play.md, "Being found". It asks by multicast DNS and has the answers
    /// sent to itself alone (RFC 6762, 6.7), as a program does that is no responder. So it needs nothing of the system but a socket: no
    /// NsdManager, no permission beside that for the network and no lock on multicast, and on a Mac it is the same code that a headset runs.
    /// Everything is done on a thread of its own, and `Macs` can be read at any time.
    /// </summary>
    public sealed class Nearby : IDisposable
    {
        public const string Service = "_imaginevr._tcp.local";
        /// <summary>In seconds: between two questions, at first and later; how long one stays that doesn't answer; and after how long nobody is said to be there.</summary>
        public const double Often = 1.0, Later = 2.0, Stays = 7.0, Nobody = 5.0;

        static readonly IPEndPoint Everybody = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);

        sealed class Seen { public FoundMac Mac; public double At; }

        readonly Func<double> _clock;
        readonly IPEndPoint _whom;
        readonly Func<List<string>> _own;
        readonly object _gate = new object();
        readonly Dictionary<string, Seen> _seen = new Dictionary<string, Seen>();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly HashSet<object> _wanted = new HashSet<object>();
        Thread _thread;
        double _since;
        bool _sent;
        volatile bool _over;

        /// <summary>Those that have answered lately, by name. Another list each time that something about them changes.</summary>
        public IReadOnlyList<FoundMac> Macs { get; private set; } = new FoundMac[0];

        /// <summary>
        /// Null as long as there is nothing to be said, or what is the matter: `no_network`, this device is on none; `cannot_search`, the system lets no question out;
        /// `none_found`, nobody has answered for a while. In all three the QR code is the way.
        /// </summary>
        public string Trouble { get; private set; }

        /// <summary>`whom` and `own` are for tests: who is asked, and from which of this device's addresses.</summary>
        public Nearby(Func<double> clock = null, IPEndPoint whom = null, Func<List<string>> own = null)
        {
            _clock = clock ?? (() => HostedClock.Now);
            _whom = whom ?? Everybody;
            _own = own ?? Addresses.Own;
        }

        /// <summary>Looks for them as long as anybody wants it: the list on the screen, or a connection that has to be found again.</summary>
        public void Search(object who, bool wanted)
        {
            lock (_gate)
            {
                bool before = _wanted.Count > 0;
                if (!(wanted ? _wanted.Add(who) : _wanted.Remove(who)) || before == _wanted.Count > 0) return;
                _seen.Clear();
                Macs = new FoundMac[0];
                Trouble = null;
                _since = _clock();
                _sent = false;
                if (_thread == null && !_over)
                {
                    _thread = new Thread(Run) { IsBackground = true, Name = "nearby" };
                    _thread.Start();
                }
            }
            _wake.Set();
        }

        public void Dispose()
        {
            _over = true;
            _wake.Set();
        }

        // ------------------------------------------------------------------ the thread

        void Run()
        {
            var sockets = new List<Socket>();
            List<string> from = null;
            var buffer = new byte[9000];
            double next = 0.0;
            while (!_over)
            {
                bool wanted;
                double since;
                lock (_gate) { wanted = _wanted.Count > 0; since = _since; }
                if (!wanted)
                {
                    Shut(sockets);
                    from = null;
                    _wake.WaitOne();
                    next = 0.0;
                    continue;
                }
                double now = _clock();
                if (now >= next)
                {
                    next = now + (now - since < 10.0 ? Often : Later);
                    List<string> own = _own();
                    if (from == null || !own.SequenceEqual(from) || sockets.Count == 0)
                    {
                        Shut(sockets);
                        if (from != null && !own.SequenceEqual(from)) lock (_gate) _seen.Clear();       // another network has others on it
                        from = own;
                        Open(own, sockets);
                    }
                    bool sent = false;
                    byte[] question = Question(Service, 12);
                    foreach (Socket each in sockets) sent |= Send(each, question);
                    lock (_gate) _sent |= sent;
                    Look(own.Count > 0, sent);
                }
                if (sockets.Count == 0) { _wake.WaitOne(200); continue; }
                Hear(sockets, buffer);
            }
            Shut(sockets);
        }

        static void Shut(List<Socket> sockets)
        {
            foreach (Socket each in sockets) each.Close();
            sockets.Clear();
        }

        static void Open(List<string> own, List<Socket> sockets)
        {
            foreach (string address in own)
            {
                Socket socket = null;
                try
                {
                    socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    IPAddress mine = IPAddress.Parse(address);
                    socket.Bind(new IPEndPoint(mine, 0));
                    try { socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, mine.GetAddressBytes()); }
                    catch (Exception) { /* then it goes out where the system sends it, which on a headset is the only way there is */ }
                    sockets.Add(socket);
                }
                catch (Exception) { socket?.Close(); }
            }
        }

        bool Send(Socket socket, byte[] question)
        {
            try { return socket.SendTo(question, _whom) == question.Length; }
            catch (Exception) { return false; }
        }

        void Hear(List<Socket> sockets, byte[] buffer)
        {
            var ready = new List<Socket>(sockets);
            try { Socket.Select(ready, null, null, 200000); }
            catch (Exception) { Shut(sockets); return; }
            foreach (Socket each in ready)
            {
                EndPoint who = new IPEndPoint(IPAddress.Any, 0);
                int length;
                try { length = each.ReceiveFrom(buffer, ref who); }
                catch (Exception) { continue; }         // the answer to an earlier question: nobody listens there
                foreach (Answer one in Answers(buffer, length, ((IPEndPoint)who).Address.ToString()))
                {
                    if (one.Mac != null) Found(one.Name, one.Mac);
                    else Send(each, Question(one.Name, 33, 16));       // it has a name and has not told the rest
                }
            }
        }

        void Found(string name, FoundMac mac)
        {
            lock (_gate)
            {
                if (_wanted.Count == 0) return;
                bool news = !_seen.TryGetValue(name, out Seen was) || (was.Mac.Address, was.Mac.Port, was.Mac.Speaks) != (mac.Address, mac.Port, mac.Speaks);
                _seen[name] = new Seen { Mac = news ? mac : was.Mac, At = _clock() };
                Trouble = null;
                if (news) List();
            }
        }

        void List() { Macs = _seen.Values.Select(each => each.Mac).OrderBy(each => each.Alias, StringComparer.Ordinal).ThenBy(each => each.Address, StringComparer.Ordinal).ToArray(); }

        void Look(bool network, bool sent)
        {
            lock (_gate)
            {
                double now = _clock();
                foreach (string gone in _seen.Where(each => now - each.Value.At > Stays).Select(each => each.Key).ToList()) _seen.Remove(gone);
                if (_seen.Count != Macs.Count) List();
                if (_seen.Count > 0) Trouble = null;
                else if (!network) Trouble = "no_network";
                else if (!sent && !_sent) Trouble = "cannot_search";
                else if (now - _since >= Nobody) Trouble = "none_found";
            }
        }

        // ------------------------------------------------------------------ DNS

        /// <summary>A question for the network: 12 is PTR, 33 SRV and 16 TXT.</summary>
        static byte[] Question(string name, params ushort[] types)
        {
            var all = new List<byte> { 0x49, 0x56, 0, 0, 0, (byte)types.Length, 0, 0, 0, 0, 0, 0 };
            foreach (ushort type in types)
            {
                int dots = name.EndsWith("." + Service, StringComparison.Ordinal) ? name.Length - Service.Length - 1 : -1;       // what is before it is one label, whatever is in it
                var labels = new List<string>();
                if (dots > 0) labels.Add(name.Substring(0, dots));
                labels.AddRange(Service.Split('.'));
                foreach (string label in labels)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(label);
                    all.Add((byte)bytes.Length);
                    all.AddRange(bytes);
                }
                all.AddRange(new byte[] { 0, (byte)(type >> 8), (byte)type, 0, 1 });
            }
            return all.ToArray();
        }

        public struct Answer
        {
            public string Name;
            /// <summary>Null: it is there, and the packet doesn't say where.</summary>
            public FoundMac Mac;
        }

        /// <summary>The Macs that a packet tells of. Anybody can send one, so what is not as it has to be is passed over, and nothing in it is looked for twice.</summary>
        public static List<Answer> Answers(byte[] packet, int length, string sender)
        {
            var names = new List<string>();
            var places = new Dictionary<string, (string Host, int Port)>();
            var speaks = new Dictionary<string, bool>();
            var hosts = new Dictionary<string, string>();
            var found = new List<Answer>();
            try
            {
                if (length < 12 || (packet[2] & 0x80) == 0) return found;
                int questions = packet[4] << 8 | packet[5], records = (packet[6] << 8 | packet[7]) + (packet[8] << 8 | packet[9]) + (packet[10] << 8 | packet[11]), at = 12;
                for (int i = 0; i < questions; i++) { Name(packet, length, ref at); at += 4; }
                for (int i = 0; i < records && at < length; i++)
                {
                    string name = Name(packet, length, ref at);
                    int type = packet[at] << 8 | packet[at + 1], size = packet[at + 8] << 8 | packet[at + 9], data = at += 10;
                    at += size;
                    if (at > length) break;
                    bool ours = name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase);
                    if (type == 12 && name.Equals(Service, StringComparison.OrdinalIgnoreCase)) { string one = Name(packet, length, ref data); if (!names.Contains(one)) names.Add(one); }
                    else if (type == 33 && ours) { int port = packet[data + 4] << 8 | packet[data + 5]; data += 6; places[name] = (Name(packet, length, ref data), port); if (!names.Contains(name)) names.Add(name); }
                    else if (type == 16 && ours) speaks[name] = Speaks(packet, data, at);
                    else if (type == 1 && size == 4) hosts[name.ToLowerInvariant()] = packet[data] + "." + packet[data + 1] + "." + packet[data + 2] + "." + packet[data + 3];
                }
            }
            catch (IndexOutOfRangeException) { }        // it breaks off. What was whole of it counts
            catch (ArgumentException) { }
            foreach (string name in names)
            {
                if (!name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase)) continue;
                if (!places.TryGetValue(name, out var place)) { found.Add(new Answer { Name = name }); continue; }
                if (!hosts.TryGetValue(place.Host.ToLowerInvariant(), out string address)) address = sender;
                string alias = Plain(name.Substring(0, name.Length - Service.Length - 1));
                if (alias.Length > 0 && Addresses.Private(address) && place.Port >= 1024)
                    found.Add(new Answer { Name = name, Mac = new FoundMac { Alias = alias, Address = address, Port = place.Port, Speaks = !speaks.TryGetValue(name, out bool does) || does } });
            }
            return found;
        }

        /// <summary>A name with its dots. A pointer only ever leads backwards, so that it comes to an end.</summary>
        static string Name(byte[] packet, int length, ref int at)
        {
            var name = new StringBuilder();
            int here = at, first = -1, lowest = at;
            while (true)
            {
                if (here >= length) throw new IndexOutOfRangeException();
                int size = packet[here];
                if (size == 0) { here++; break; }
                if ((size & 0xC0) == 0xC0)
                {
                    int to = (size & 0x3F) << 8 | packet[here + 1];
                    if (first < 0) first = here + 2;
                    if (to >= lowest) throw new ArgumentException("a pointer that leads on");
                    here = lowest = to;
                    continue;
                }
                if ((size & 0xC0) != 0 || here + 1 + size > length || name.Length > 255) throw new IndexOutOfRangeException();
                if (name.Length > 0) name.Append('.');
                name.Append(Encoding.UTF8.GetString(packet, here + 1, size));
                here += 1 + size;
            }
            at = first < 0 ? here : first;
            return name.ToString();
        }

        /// <summary>`v=1`, or `v=1-2`. A Mac that says nothing of it is asked by hello.</summary>
        static bool Speaks(byte[] packet, int from, int to)
        {
            while (from < to)
            {
                int size = packet[from];
                string text = Encoding.UTF8.GetString(packet, from + 1, Math.Min(size, to - from - 1));
                from += 1 + size;
                if (!text.StartsWith("v=", StringComparison.Ordinal)) continue;
                string[] range = text.Substring(2).Split('-');
                return !int.TryParse(range[0], out int first) || !int.TryParse(range[range.Length - 1], out int last) || first <= Knock.Speaks && last >= Knock.Speaks;
            }
            return true;
        }

        /// <summary>A name that somebody on the network has given themselves, as it can be shown: letters, digits and what a name or a build has between them, and no more than fits.</summary>
        public static string Plain(string said)
        {
            var plain = new StringBuilder();
            foreach (char c in said ?? "")
                if ((char.IsLetterOrDigit(c) || " -().+_".IndexOf(c) >= 0) && plain.Length < 64) plain.Append(c);
            return plain.ToString().Trim();
        }
    }
}
